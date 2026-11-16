using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinImager.Core;

/// <summary>Ein Volume auf einem Datenträger (für die Sicherheitsabfrage: was geht verloren?).</summary>
public sealed record UsbVolume(string Letter, string Label, long SizeBytes, long FreeBytes)
{
    public long UsedBytes => Math.Max(0, SizeBytes - FreeBytes);
    public string Display => $"{(Letter.Length > 0 ? Letter + ": " : "")}{(Label.Length > 0 ? "\"" + Label + "\" " : "")}{UsbWriter.FormatSize(UsedBytes)} belegt";
}

/// <summary>Ein Datenträger, wie ihn Get-Disk meldet.</summary>
public sealed record UsbDisk(int Number, string FriendlyName, long SizeBytes, string BusType, bool IsBoot, bool IsSystem, bool IsOffline, string UniqueId,
    IReadOnlyList<UsbVolume>? Volumes = null)
{
    public IReadOnlyList<UsbVolume> VolumeList => Volumes ?? Array.Empty<UsbVolume>();
    public string Display => $"Datenträger {Number}: {FriendlyName} ({UsbWriter.FormatSize(SizeBytes)})";
    /// <summary>Inhalt für die Sicherheitsabfrage, z. B. "E: "BACKUP" 120 GB belegt".</summary>
    public string ContentText => VolumeList.Count == 0 ? "keine Partitionen erkannt" : string.Join(", ", VolumeList.Select(v => v.Display));
    /// <summary>Größer als ein typischer Stick oder mit nennenswerten Daten: zusätzliche Bestätigung verlangen.</summary>
    public bool NeedsExtraConfirm => SizeBytes > UsbWriter.ExtraConfirmBytes || VolumeList.Sum(v => v.UsedBytes) > UsbWriter.ExtraConfirmUsedBytes;
}

/// <summary>Schreibt eine ISO bootfähig auf einen USB-Stick (UEFI und BIOS): Stick löschen, MBR + aktive FAT32-Partition,
/// Inhalt der ISO kopieren, install.wim &gt; 4 GB automatisch in .swm teilen, Bootsektor für BIOS setzen.
/// Sicherheit: nur Datenträger mit BusType USB, nie Boot-/Systemplatte, nie der Datenträger, auf dem die ISO liegt;
/// die Identität (Nummer, UniqueId, Größe) wird direkt vor dem Löschen im selben Skript erneut geprüft.</summary>
public sealed class UsbWriter
{
    public const long MinBytes = 7_500_000_000;                       // "8-GB"-Sticks haben oft nur 7,7-7,9 GB; ob der Inhalt passt, prüft PlanCopy
    public const long MaxBytes = 512L * 1024 * 1024 * 1024;          // größer = vermutlich externe Festplatte, nicht anbieten
    public const long ExtraConfirmBytes = 128L * 1000 * 1000 * 1000;  // ab hier (oder mit Daten) zweite Bestätigung
    public const long ExtraConfirmUsedBytes = 1L * 1000 * 1000 * 1000;
    public const long Fat32PartitionBytes = 32000L * 1024 * 1024;     // Windows formatiert FAT32 nur bis 32 GB
    public const long Fat32MaxFileBytes = 4294967295;
    public const int SwmSizeMb = 3800;
    public const string DefaultLabel = "WINIMAGER";

    readonly BuildLog _log;
    readonly IProcessExec _runner;
    readonly Func<string, string> _driveRoot;
    readonly bool _requireWindows;

    public UsbWriter(BuildLog log, ProcessRunner runner) : this(log, runner, null, true) { }

    /// <summary>Für Tests: eigene Prozessausführung und Zuordnung Laufwerksbuchstabe → Ordner.</summary>
    public UsbWriter(BuildLog log, IProcessExec runner, Func<string, string>? driveRoot, bool requireWindows)
    {
        _log = log; _runner = runner; _driveRoot = driveRoot ?? (l => l + ":\\"); _requireWindows = requireWindows;
    }

    /// <summary>true, sobald der Stick gelöscht wurde (für die Meldung nach Abbruch/Fehler).</summary>
    public bool DiskErased { get; private set; }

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
        else if (d.SizeBytes < MinBytes) reason = $"zu klein ({FormatSize(d.SizeBytes)}, mindestens ein 8-GB-Stick)";
        else if (d.SizeBytes > MaxBytes) reason = $"zu groß für einen USB-Stick ({FormatSize(d.SizeBytes)}) - vermutlich externe Festplatte";
        else if (string.IsNullOrWhiteSpace(d.UniqueId)) reason = "keine eindeutige Kennung (UniqueId)";
        return reason.Length == 0;
    }

    public static IReadOnlyList<UsbDisk> Eligible(IEnumerable<UsbDisk> disks) => disks.Where(d => IsEligible(d, out _)).OrderBy(d => d.Number).ToList();

    /// <summary>Liegt die ISO auf diesem Datenträger? Dann würde sie beim Löschen mit zerstört.</summary>
    public static bool IsoOnDisk(UsbDisk d, string isoPath)
    {
        var m = Regex.Match(isoPath.Trim(), @"^([A-Za-z]):");
        return m.Success && d.VolumeList.Any(v => string.Equals(v.Letter, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Partitionsgröße: ganzer Stick, höchstens 32000 MB (FAT32-Grenze von Windows), 8 MB Reserve für Partitionstabelle/Ausrichtung.</summary>
    public static long PartitionBytes(long diskBytes) => Math.Min(diskBytes - 8L * 1024 * 1024, Fat32PartitionBytes) / (1024 * 1024) * (1024 * 1024);

    public static string ListScript =>
        "$ErrorActionPreference = 'Stop'\n" +
        "$d = @(Get-Disk | ForEach-Object {\n" +
        "  $v = @(Get-Partition -DiskNumber $_.Number -ErrorAction SilentlyContinue | Get-Volume -ErrorAction SilentlyContinue | ForEach-Object {\n" +
        "    [pscustomobject]@{ Letter = [string]$_.DriveLetter; Label = [string]$_.FileSystemLabel; Size = [int64]$_.Size; Free = [int64]$_.SizeRemaining } })\n" +
        "  [pscustomobject]@{ Number = [int]$_.Number; FriendlyName = [string]$_.FriendlyName; Size = [int64]$_.Size; " +
        "BusType = [string]$_.BusType; IsBoot = [bool]$_.IsBoot; IsSystem = [bool]$_.IsSystem; IsOffline = [bool]$_.IsOffline; UniqueId = [string]$_.UniqueId; Volumes = $v } })\n" +
        PsText.WriteBase64("WINIMAGER_DISKS_B64=", "ConvertTo-Json -InputObject $d -Compress -Depth 4") + "\n";

    public static List<UsbDisk> ParseDiskList(IEnumerable<string> output)
    {
        // WINIMAGER_DISKS_B64= (Base64, UTF-8: unabhängig von der Konsolen-Codepage) oder WINIMAGER_DISKS= (JSON direkt)
        var line = output.Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("WINIMAGER_DISKS", StringComparison.Ordinal) && l.Contains('='))
            ?? throw new InvalidOperationException("Datenträgerliste konnte nicht gelesen werden (Get-Disk).");
        var json = line.StartsWith("WINIMAGER_DISKS_B64=", StringComparison.Ordinal)
            ? Encoding.UTF8.GetString(Convert.FromBase64String(line["WINIMAGER_DISKS_B64=".Length..]))
            : line[(line.IndexOf('=') + 1)..];
        using var doc = JsonDocument.Parse(json);
        static List<JsonElement> Items(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Array => e.EnumerateArray().ToList(),
            // Windows PowerShell 5.1 serialisiert Arrays mit Zusatzeigenschaften als {"value":[...],"Count":n}
            JsonValueKind.Object when e.TryGetProperty("value", out var inner) && inner.ValueKind == JsonValueKind.Array && e.TryGetProperty("Count", out _) => inner.EnumerateArray().ToList(),
            JsonValueKind.Object => new List<JsonElement> { e },
            _ => new List<JsonElement>()
        };
        static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim('\0', ' ') : "";
        static bool B(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
        static long L(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
        static List<UsbVolume> Vols(JsonElement e) => e.TryGetProperty("Volumes", out var v)
            ? Items(v).Select(x => new UsbVolume(S(x, "Letter"), S(x, "Label"), L(x, "Size"), L(x, "Free"))).ToList()
            : new List<UsbVolume>();
        return Items(doc.RootElement).Select(e => new UsbDisk((int)L(e, "Number"), S(e, "FriendlyName"), L(e, "Size"), S(e, "BusType"),
            B(e, "IsBoot"), B(e, "IsSystem"), B(e, "IsOffline"), S(e, "UniqueId"), Vols(e))).ToList();
    }

    /// <summary>Löscht den Stick per diskpart (von Microsoft für startfähige USB-Sticks dokumentiert) und legt eine aktive FAT32-Partition an.
    /// Prüft direkt davor im selben Skript: Nummer + UniqueId + Größe + USB + online + nicht Boot/System (Exit 5) und ob die ISO
    /// auf diesem Datenträger liegt (Exit 7) – in beiden Fällen wird nichts gelöscht.
    /// Exit 6 = diskpart meldet Fehler, Exit 4 = kein Laufwerksbuchstabe. Gibt WINIMAGER_DRIVE=&lt;Buchstabe&gt; aus.</summary>
    public static string BuildPrepareScript(UsbDisk d, string isoPath, string label = DefaultLabel)
    {
        if (!Regex.IsMatch(label, "^[A-Z0-9_]{1,11}$")) throw new ArgumentException("Volumebezeichnung: 1-11 Zeichen A-Z, 0-9, _", nameof(label));
        var sizeMb = PartitionBytes(d.SizeBytes) / (1024 * 1024);
        return "$ErrorActionPreference = 'Stop'\n" +
               $"$n = {d.Number}\n" +
               "$d = Get-Disk -Number $n\n" +
               $"if ([string]$d.UniqueId -cne {PsText.Literal(d.UniqueId)} -or [int64]$d.Size -ne {d.SizeBytes} -or [string]$d.BusType -ne 'USB' -or $d.IsBoot -or $d.IsSystem -or $d.IsOffline) {{ exit 5 }}\n" +
               $"$iso = {PsText.Literal(isoPath)}\n" +
               "if ($iso -match '^([A-Za-z]):') {\n" +
               "  $pp = Get-Partition -DriveLetter $Matches[1] -ErrorAction SilentlyContinue\n" +
               "  if ($pp -and [int]$pp.DiskNumber -eq $n) { exit 7 }\n" +
               "}\n" +
               "$f = [System.IO.Path]::GetTempFileName()\n" +
               "Set-Content -LiteralPath $f -Encoding Ascii -Value @(\n" +
               "  \"select disk $n\", 'attributes disk clear readonly', 'clean',\n" +
               $"  'create partition primary size={sizeMb}', 'select partition 1', 'active',\n" +
               $"  'format fs=fat32 quick label={label}', 'assign', 'exit')\n" +
               "$ErrorActionPreference = 'Continue'\n" +
               "$out = & \"$env:SystemRoot\\System32\\diskpart.exe\" /s $f 2>&1\n" +
               "$rc = $LASTEXITCODE\n" +
               "$ErrorActionPreference = 'Stop'\n" +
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

    /// <summary>Fehlt auf dem fertigen Stick etwas, das Windows Setup braucht? Liefert die fehlenden Teile (leer = vollständig).</summary>
    public static IReadOnlyList<string> MissingOnTarget(string target)
    {
        bool Has(params string[] rel) => rel.Any(r => File.Exists(Path.Combine(target, r.Replace('\\', Path.DirectorySeparatorChar))));
        var missing = new List<string>();
        if (!Has(@"efi\boot\bootx64.efi", @"efi\boot\bootaa64.efi")) missing.Add(@"efi\boot\bootx64.efi");
        if (!Has(@"sources\boot.wim")) missing.Add(@"sources\boot.wim");
        if (!Has(@"sources\install.wim", @"sources\install.swm", @"sources\install.esd")) missing.Add(@"sources\install.wim/.swm");
        if (!Has("setup.exe")) missing.Add("setup.exe");
        return missing;
    }

    // ---------- Windows ----------

    static string[] PsArgs(string script)
        => new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) };

    void RequireWindows()
    {
        if (_requireWindows && !OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("USB-Sticks lassen sich nur unter Windows beschreiben.");
    }

    static string? DriveFrom(ProcResult r) => r.Output.Select(l => Regex.Match(l, @"^\s*WINIMAGER_DRIVE=([A-Za-z])\s*$")).FirstOrDefault(m => m.Success)?.Groups[1].Value;

    /// <summary>Alle Datenträger (für die Auswahl Eligible() verwenden).</summary>
    public List<UsbDisk> ListDisks()
    {
        RequireWindows();
        var r = _runner.Run("powershell.exe", PsArgs(ListScript), null, "Datenträger auflisten", true, default);
        return ParseDiskList(r.Output);
    }

    /// <summary>Schreibt die ISO auf den Stick. Alle Daten auf dem Stick gehen verloren.
    /// Ein Abbruch über <paramref name="ct"/> wirkt vor dem Löschen und beim Kopieren, nicht mitten in diskpart.</summary>
    public void Write(UsbDisk disk, string isoPath, CancellationToken ct = default)
    {
        RequireWindows();
        DiskErased = false;
        if (!IsEligible(disk, out var why)) throw new InvalidOperationException($"{disk.Display} wird nicht beschrieben: {why}.");
        if (IsoOnDisk(disk, isoPath)) throw new InvalidOperationException("Die ISO liegt auf genau diesem USB-Stick und würde beim Löschen zerstört. Die ISO zuerst auf die Festplatte kopieren.");
        if (!File.Exists(isoPath)) throw new FileNotFoundException($"ISO nicht gefunden: {isoPath}");

        var mountRun = _runner.Run("powershell.exe", PsArgs(ImageTools.BuildMountScript(isoPath)), new[] { 0, 3 }, "ISO einhängen", true, default);
        var isoLetter = DriveFrom(mountRun) ?? throw new InvalidOperationException("ISO wurde eingehängt, aber kein Laufwerksbuchstabe vergeben.");
        try
        {
            var media = _driveRoot(isoLetter);
            if (!File.Exists(Path.Combine(media, "efi", "boot", "bootx64.efi")) && !File.Exists(Path.Combine(media, "efi", "boot", "bootaa64.efi")))
                throw new InvalidOperationException("Die ISO enthält keine UEFI-Startdatei (efi\\boot\\bootx64.efi) - ist das ein Windows-Installationsmedium?");
            var plan = PlanCopy(media, PartitionBytes(disk.SizeBytes));
            ct.ThrowIfCancellationRequested();

            _log.Info($"Lösche {disk.Display} und lege eine FAT32-Partition an ...");
            // bewusst ohne Abbruch: diskpart mitten in clean/format zu beenden, hinterlässt einen unbrauchbaren Stick
            var prep = _runner.Run("powershell.exe", PsArgs(BuildPrepareScript(disk, isoPath)), new[] { 0, 4, 5, 6, 7 }, "USB-Stick vorbereiten", false, default);
            switch (prep.ExitCode)
            {
                case 5: throw new InvalidOperationException("Der Datenträger hat sich seit der Auswahl geändert (anderer Stick, andere Nummer oder Größe). Abbruch, nichts gelöscht.");
                case 7: throw new InvalidOperationException("Die ISO liegt auf genau diesem USB-Stick und würde beim Löschen zerstört. Abbruch, nichts gelöscht.");
            }
            DiskErased = true;
            if (prep.ExitCode == 6) throw new InvalidOperationException("diskpart meldete einen Fehler (Details im Log). Der Stick ist möglicherweise bereits gelöscht. Erneut versuchen oder einen anderen Stick verwenden.");
            var usbLetter = DriveFrom(prep);
            if (prep.ExitCode == 4 || usbLetter == null) throw new InvalidOperationException("Der Stick wurde formatiert, hat aber keinen Laufwerksbuchstaben bekommen. Stick neu einstecken und erneut versuchen.");
            var target = _driveRoot(usbLetter);

            CopyFiles(plan, target, ct);
            if (plan.WimToSplit != null)
            {
                _log.Info($"install.wim ist größer als 4 GB - wird in Teile zu {SwmSizeMb} MB geteilt (dauert einige Minuten) ...");
                var dism = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Dism.exe");
                _runner.Run(dism, new[] { "/Split-Image", ProcessRunner.Option("/ImageFile", plan.WimToSplit), ProcessRunner.Option("/SWMFile", Path.Combine(target, "sources", "install.swm")), $"/FileSize:{SwmSizeMb}" }, null, "install.wim teilen", false, ct);
                ct.ThrowIfCancellationRequested();
            }

            var bootsect = Path.Combine(media, "boot", "bootsect.exe");
            var bios = false;
            if (File.Exists(bootsect))
            {
                var bs = _runner.Run(bootsect, new[] { "/nt60", usbLetter + ":", "/force", "/mbr" }, new[] { 0, 1, 2, 3 }, "Bootsektor (BIOS)", false, ct);
                ct.ThrowIfCancellationRequested();
                bios = bs.ExitCode == 0;
                if (!bios) _log.Warn($"Bootsektor für BIOS-Start nicht gesetzt (Exit {bs.ExitCode}) - UEFI-Start funktioniert trotzdem.");
            }
            else _log.Warn("bootsect.exe nicht in der ISO - der Stick startet nur per UEFI.");

            var missing = MissingOnTarget(target);
            if (missing.Count > 0) throw new InvalidOperationException("Der Stick ist unvollständig, es fehlt: " + string.Join(", ", missing) + ". Bitte erneut schreiben.");
            _log.Info($"Fertig: {disk.FriendlyName} ist startfähig (UEFI{(bios ? " und BIOS" : "")}). Stick über \"Auswerfen\" entfernen.");
        }
        finally
        {
            try { _runner.Run("powershell.exe", PsArgs(ImageTools.BuildDismountScript(isoPath)), null, "ISO aushängen", true, default); }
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
