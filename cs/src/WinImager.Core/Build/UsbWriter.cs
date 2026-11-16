using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinImager.Core;

/// <summary>Ein Datenträger, wie ihn Get-Disk meldet.</summary>
public sealed record UsbDisk(int Number, string FriendlyName, long SizeBytes, string BusType, bool IsBoot, bool IsSystem, bool IsOffline, string UniqueId)
{
    public string Display => $"Datenträger {Number}: {FriendlyName} ({UsbWriter.FormatSize(SizeBytes)})";
}

/// <summary>Schreibt eine ISO bootfähig auf einen USB-Stick (UEFI und BIOS): Stick löschen, MBR + aktive FAT32-Partition,
/// Inhalt der ISO kopieren, install.wim &gt; 4 GB automatisch in .swm teilen, Bootsektor für BIOS setzen.
/// Sicherheit: nur Datenträger mit BusType USB, nie Boot-/Systemplatte; die Identität wird direkt vor dem Löschen erneut geprüft.</summary>
public sealed class UsbWriter
{
    public const long MinBytes = 8L * 1000 * 1000 * 1000;           // kleinere Sticks reichen für Windows 11 nicht
    public const long MaxBytes = 512L * 1024 * 1024 * 1024;          // größer = vermutlich externe Festplatte, nicht löschen
    public const long Fat32PartitionBytes = 32000L * 1024 * 1024;     // Windows formatiert FAT32 nur bis 32 GB
    public const long Fat32MaxFileBytes = 4294967295;
    public const int SwmSizeMb = 3800;
    public const string DefaultLabel = "WINIMAGER";

    readonly BuildLog _log;
    readonly ProcessRunner _runner;

    public UsbWriter(BuildLog log, ProcessRunner runner) { _log = log; _runner = runner; }

    // ---------- rein, testbar ----------

    public static string FormatSize(long bytes) => bytes >= 1000L * 1000 * 1000
        ? (bytes / 1e9).ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) + " GB"
        : (bytes / 1e6).ToString("0", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) + " MB";

    /// <summary>Darf dieser Datenträger beschrieben werden? reason = Grund für "nein" (für die Anzeige).</summary>
    public static bool IsEligible(UsbDisk d, out string reason)
    {
        reason = "";
        if (!string.Equals(d.BusType, "USB", StringComparison.OrdinalIgnoreCase)) reason = $"kein USB-Laufwerk (Anschluss {d.BusType})";
        else if (d.IsBoot || d.IsSystem) reason = "Start- oder Systemplatte dieses PCs";
        else if (d.IsOffline) reason = "Datenträger ist offline";
        else if (d.SizeBytes < MinBytes) reason = $"zu klein ({FormatSize(d.SizeBytes)}, mindestens {FormatSize(MinBytes)})";
        else if (d.SizeBytes > MaxBytes) reason = $"zu groß für einen USB-Stick ({FormatSize(d.SizeBytes)}) - vermutlich externe Festplatte";
        else if (string.IsNullOrWhiteSpace(d.UniqueId)) reason = "keine eindeutige Kennung (UniqueId)";
        return reason.Length == 0;
    }

    public static IReadOnlyList<UsbDisk> Eligible(IEnumerable<UsbDisk> disks) => disks.Where(d => IsEligible(d, out _)).OrderBy(d => d.Number).ToList();

    /// <summary>Partitionsgröße: ganzer Stick, höchstens 32000 MB (FAT32-Grenze von Windows), 8 MB Reserve für Partitionstabelle/Ausrichtung.</summary>
    public static long PartitionBytes(long diskBytes) => Math.Min(diskBytes - 8L * 1024 * 1024, Fat32PartitionBytes) / (1024 * 1024) * (1024 * 1024);

    public static string ListScript =>
        "$ErrorActionPreference = 'Stop'\n" +
        "$d = @(Get-Disk | ForEach-Object { [pscustomobject]@{ Number = [int]$_.Number; FriendlyName = [string]$_.FriendlyName; Size = [int64]$_.Size; " +
        "BusType = [string]$_.BusType; IsBoot = [bool]$_.IsBoot; IsSystem = [bool]$_.IsSystem; IsOffline = [bool]$_.IsOffline; UniqueId = [string]$_.UniqueId } })\n" +
        "Write-Output ('WINIMAGER_DISKS=' + (ConvertTo-Json -InputObject $d -Compress -Depth 3))\n";

    public static List<UsbDisk> ParseDiskList(IEnumerable<string> output)
    {
        var line = output.Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("WINIMAGER_DISKS=", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Datenträgerliste konnte nicht gelesen werden (Get-Disk).");
        var json = line["WINIMAGER_DISKS=".Length..];
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
        static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static bool B(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
        static long L(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
        return items.Select(e => new UsbDisk((int)L(e, "Number"), S(e, "FriendlyName").Trim(), L(e, "Size"), S(e, "BusType"), B(e, "IsBoot"), B(e, "IsSystem"), B(e, "IsOffline"), S(e, "UniqueId"))).ToList();
    }

    static string Lit(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>Löscht den Stick per diskpart (von Microsoft für startfähige USB-Sticks dokumentiert) und legt eine aktive FAT32-Partition an.
    /// Prüft direkt davor erneut Nummer + UniqueId + USB + nicht Boot/System (Exit 5 = Datenträger hat sich geändert, nichts gelöscht).
    /// Exit 6 = diskpart fehlgeschlagen, Exit 4 = kein Laufwerksbuchstabe. Gibt WINIMAGER_DRIVE=&lt;Buchstabe&gt; aus.</summary>
    public static string BuildPrepareScript(UsbDisk d, string label = DefaultLabel)
    {
        if (!Regex.IsMatch(label, "^[A-Z0-9_]{1,11}$")) throw new ArgumentException("Volumebezeichnung: 1-11 Zeichen A-Z, 0-9, _", nameof(label));
        var sizeMb = PartitionBytes(d.SizeBytes) / (1024 * 1024);
        return "$ErrorActionPreference = 'Stop'\n" +
               $"$n = {d.Number}\n" +
               "$d = Get-Disk -Number $n\n" +
               $"if ($d.UniqueId -ne {Lit(d.UniqueId)} -or [string]$d.BusType -ne 'USB' -or $d.IsBoot -or $d.IsSystem) {{ exit 5 }}\n" +
               "$f = [System.IO.Path]::GetTempFileName()\n" +
               "Set-Content -LiteralPath $f -Encoding Ascii -Value @(\n" +
               "  \"select disk $n\", 'attributes disk clear readonly', 'clean',\n" +
               $"  'create partition primary size={sizeMb}', 'select partition 1', 'active',\n" +
               $"  'format fs=fat32 quick label={label}', 'assign', 'exit')\n" +
               "$out = & \"$env:SystemRoot\\System32\\diskpart.exe\" /s $f 2>&1\n" +
               "$rc = $LASTEXITCODE\n" +
               "Remove-Item -LiteralPath $f -Force -ErrorAction SilentlyContinue\n" +
               "$out | ForEach-Object { Write-Output ('diskpart: ' + $_) }\n" +
               "if ($rc -ne 0) { exit 6 }\n" +
               "$l = $null\n" +
               "for ($i = 0; $i -lt 20 -and -not $l; $i++) { Update-HostStorageCache -ErrorAction SilentlyContinue; $l = (Get-Partition -DiskNumber $n -PartitionNumber 1 -ErrorAction SilentlyContinue).DriveLetter; if (-not $l -or $l -eq [char]0) { $l = $null; Start-Sleep -Milliseconds 500 } }\n" +
               "if (-not $l) { exit 4 }\n" +
               "Write-Output ('WINIMAGER_DRIVE=' + $l)\n";
    }

    public sealed record CopyPlan(IReadOnlyList<(string Source, string Relative, long Bytes)> Files, string? WimToSplit, long TotalBytes);

    /// <summary>Was wird kopiert? Dateien über 4 GB gehen nicht auf FAT32: install.wim wird geteilt, alles andere ist ein Fehler.</summary>
    public static CopyPlan PlanCopy(string mediaRoot, long partitionBytes)
    {
        var files = new List<(string, string, long)>();
        string? split = null; long total = 0;
        foreach (var f in new DirectoryInfo(mediaRoot).EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase))
        {
            var rel = Path.GetRelativePath(mediaRoot, f.FullName);
            total += f.Length;
            if (f.Length > Fat32MaxFileBytes)
            {
                if (string.Equals(rel.Replace('/', '\\'), @"sources\install.wim", StringComparison.OrdinalIgnoreCase)) { split = f.FullName; continue; }
                throw new InvalidOperationException($"{rel} ist größer als 4 GB und passt nicht auf FAT32. Nur install.wim kann automatisch geteilt werden.");
            }
            files.Add((f.FullName, rel, f.Length));
        }
        if (total > partitionBytes - 64L * 1024 * 1024)
            throw new InvalidOperationException($"Der Inhalt der ISO ({FormatSize(total)}) passt nicht auf den Stick ({FormatSize(partitionBytes)} nutzbar).");
        return new CopyPlan(files, split, total);
    }

    // ---------- Windows ----------

    static string[] PsArgs(string script)
        => new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) };

    static void RequireWindows()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("USB-Sticks lassen sich nur unter Windows beschreiben.");
    }

    /// <summary>Alle Datenträger (für die Auswahl Eligible() verwenden).</summary>
    public List<UsbDisk> ListDisks()
    {
        RequireWindows();
        var r = _runner.Run("powershell.exe", PsArgs(ListScript), activity: "Datenträger auflisten", noLogOutput: true);
        return ParseDiskList(r.Output);
    }

    /// <summary>Schreibt die ISO auf den Stick. Alle Daten auf dem Stick gehen verloren.</summary>
    public void Write(UsbDisk disk, string isoPath, CancellationToken ct = default)
    {
        RequireWindows();
        if (!IsEligible(disk, out var why)) throw new InvalidOperationException($"{disk.Display} wird nicht beschrieben: {why}.");
        if (!File.Exists(isoPath)) throw new FileNotFoundException($"ISO nicht gefunden: {isoPath}");

        var mountRun = _runner.Run("powershell.exe", PsArgs(ImageTools.BuildMountScript(isoPath)), new[] { 0, 3 }, "ISO einhängen", noLogOutput: true);
        var isoLetter = mountRun.Output.Select(l => Regex.Match(l, @"^\s*WINIMAGER_DRIVE=([A-Za-z])\s*$")).FirstOrDefault(m => m.Success)?.Groups[1].Value
            ?? throw new InvalidOperationException("ISO wurde eingehängt, aber kein Laufwerksbuchstabe vergeben.");
        try
        {
            var media = isoLetter + ":\\";
            if (!File.Exists(Path.Combine(media, "efi", "boot", "bootx64.efi")) && !File.Exists(Path.Combine(media, "efi", "boot", "bootaa64.efi")))
                throw new InvalidOperationException("Die ISO enthält keine UEFI-Startdatei (efi\\boot\\bootx64.efi) - ist das ein Windows-Installationsmedium?");
            var plan = PlanCopy(media, PartitionBytes(disk.SizeBytes));
            ct.ThrowIfCancellationRequested();

            _log.Info($"Lösche {disk.Display} und lege eine FAT32-Partition an ...");
            var prep = _runner.Run("powershell.exe", PsArgs(BuildPrepareScript(disk)), new[] { 0, 4, 5, 6 }, "USB-Stick vorbereiten", ct: ct);
            if (prep.ExitCode == 5) throw new InvalidOperationException("Der Datenträger hat sich seit der Auswahl geändert (anderer Stick oder andere Nummer). Abbruch, nichts gelöscht.");
            if (prep.ExitCode == 6) throw new InvalidOperationException("diskpart konnte den Stick nicht vorbereiten (Details im Log). Stick ggf. schreibgeschützt oder defekt.");
            var usbLetter = prep.Output.Select(l => Regex.Match(l, @"^\s*WINIMAGER_DRIVE=([A-Za-z])\s*$")).FirstOrDefault(m => m.Success)?.Groups[1].Value;
            if (prep.ExitCode == 4 || usbLetter == null) throw new InvalidOperationException("Der Stick wurde formatiert, hat aber keinen Laufwerksbuchstaben bekommen. Stick neu einstecken und erneut versuchen.");
            var target = usbLetter + ":\\";

            CopyFiles(plan, target, ct);
            if (plan.WimToSplit != null)
            {
                _log.Info($"install.wim ist größer als 4 GB - wird in Teile zu {SwmSizeMb} MB geteilt (dauert einige Minuten) ...");
                var dism = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Dism.exe");
                _runner.Run(dism, new[] { "/Split-Image", ProcessRunner.Option("/ImageFile", plan.WimToSplit), ProcessRunner.Option("/SWMFile", Path.Combine(target, "sources", "install.swm")), $"/FileSize:{SwmSizeMb}" }, activity: "install.wim teilen", ct: ct);
            }

            var bootsect = Path.Combine(media, "boot", "bootsect.exe");
            if (File.Exists(bootsect))
            {
                var bs = _runner.Run(bootsect, new[] { "/nt60", usbLetter + ":", "/force", "/mbr" }, new[] { 0, 1, 2, 3 }, "Bootsektor (BIOS)", ct: ct);
                if (bs.ExitCode != 0) _log.Warn($"Bootsektor für BIOS-Start nicht gesetzt (Exit {bs.ExitCode}) - UEFI-Start funktioniert trotzdem.");
            }
            else _log.Warn("bootsect.exe nicht in der ISO - der Stick startet nur per UEFI.");
            _log.Info($"Fertig: {disk.FriendlyName} ist startfähig (UEFI{(File.Exists(bootsect) ? " und BIOS" : "")}). Stick über \"Auswerfen\" entfernen.");
        }
        finally
        {
            try { _runner.Run("powershell.exe", PsArgs(ImageTools.BuildDismountScript(isoPath)), activity: "ISO aushängen", noLogOutput: true); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"ISO konnte nicht ausgehängt werden: {ex.Message}"); }
        }
    }

    void CopyFiles(CopyPlan plan, string target, CancellationToken ct)
    {
        long done = 0, total = plan.Files.Sum(f => f.Bytes); var lastPct = -10;
        var buffer = new byte[4 * 1024 * 1024];
        foreach (var (src, rel, bytes) in plan.Files)
        {
            ct.ThrowIfCancellationRequested();
            var dst = Path.Combine(target, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
            using (var o = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1))
            {
                int n;
                while ((n = i.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    o.Write(buffer, 0, n);
                    done += n;
                    var pct = total > 0 ? (int)(done * 100 / total) : 100;
                    if (pct >= lastPct + 10) { lastPct = pct - pct % 10; _log.Info($"Kopiere auf den Stick ... {lastPct} % ({FormatSize(done)} von {FormatSize(total)})"); }
                }
            }
            File.SetAttributes(dst, FileAttributes.Normal);   // ISO-Dateien sind schreibgeschützt
        }
    }
}
