using System.Text;
using System.Text.RegularExpressions;

namespace WinImager.Core;

/// <summary>Quell-ISO einhängen, Medienbaum kopieren, Pro-Edition exportieren.</summary>
public sealed class ImageTools
{
    readonly BuildLog _log;
    readonly ProcessRunner _runner;
    readonly DismTool _dism;
    readonly List<string> _mountedIsos = new();
    readonly object _lock = new();

    public ImageTools(BuildLog log, ProcessRunner runner, DismTool dism) { _log = log; _runner = runner; _dism = dism; }

    public IReadOnlyList<string> MountedIsos { get { lock (_lock) return _mountedIsos.ToArray(); } }

    /// <summary>Datei, in der eingehängte ISOs festgehalten werden (null = keine). Nach einem harten Abbruch hängt
    /// <see cref="RecoverIsoMounts"/> die dort stehenden ISOs aus; ein normales Ende leert die Liste.</summary>
    public string? MountStateFile { get; set; }

    /// <summary>Liest die festgehaltenen ISO-Pfade (fehlende oder unlesbare Datei = leer).</summary>
    public static IReadOnlyList<string> ReadMountState(string file)
    {
        try
        {
            if (!File.Exists(file)) return Array.Empty<string>();
            return System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(file, Encoding.UTF8))?.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray()
                ?? Array.Empty<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return Array.Empty<string>(); }
    }

    void SaveMountState()
    {
        if (MountStateFile == null) return;
        try
        {
            var list = MountedIsos;
            if (list.Count == 0) { if (File.Exists(MountStateFile)) File.Delete(MountStateFile); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(MountStateFile))!);
            File.WriteAllText(MountStateFile, System.Text.Json.JsonSerializer.Serialize(list), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Warn($"Liste eingehängter ISOs nicht speicherbar: {ex.Message}"); }
    }

    /// <summary>Hängt ISOs aus, die ein abgebrochener früherer Lauf eingehängt hinterlassen hat (laut <see cref="MountStateFile"/>). Liefert deren Zahl.</summary>
    public int RecoverIsoMounts()
    {
        if (MountStateFile == null) return 0;
        var own = MountedIsos;
        var stale = ReadMountState(MountStateFile).Where(p => !own.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var p in stale)
        {
            _log.Warn($"ISO eines abgebrochenen Laufs noch eingehängt: {p} - wird ausgehängt.");
            DismountIso(p);
        }
        SaveMountState();
        return stale.Count;
    }

    // ---------- ISO ----------

    /// <summary>PowerShell-Skript (Storage-Modul) zum schreibgeschützten Einhängen; der Pfad steckt als Literal im Skript (kein Argument-Quoting nötig).</summary>
    public static string BuildMountScript(string isoPath)
    {
        var lit = PsText.Literal(isoPath);
        return "$ErrorActionPreference = 'Stop'\n" +
               $"$p = {lit}\n" +
               "$img = Mount-DiskImage -ImagePath $p -StorageType ISO -Access ReadOnly -PassThru\n" +
               "$vol = $null\n" +
               "for ($i = 0; $i -lt 20 -and -not $vol; $i++) {\n" +
               "  $vol = Get-Volume -DiskImage $img -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter } | Select-Object -First 1\n" +
               "  if (-not $vol) { Start-Sleep -Milliseconds 500 }\n" +
               "}\n" +
               "if (-not $vol) { Dismount-DiskImage -ImagePath $p | Out-Null; exit 3 }\n" +
               "Write-Output ('WINIMAGER_DRIVE=' + $vol.DriveLetter)\n";
    }

    public static string BuildDismountScript(string isoPath)
        => "$ErrorActionPreference = 'Stop'\nDismount-DiskImage -ImagePath " + PsText.Literal(isoPath) + " | Out-Null\n";

    static string[] PsArgs(string script)
        => new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) };

    /// <summary>Hängt eine ISO schreibgeschützt ein und liefert das Laufwerks-Root (z. B. "E:\").</summary>
    public string MountIso(string isoPath)
    {
        if (!File.Exists(isoPath)) throw new FileNotFoundException($"ISO nicht gefunden: {isoPath}");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("ISO einhängen (Mount-DiskImage) ist nur unter Windows möglich.");
        var r = _runner.Run("powershell.exe", PsArgs(BuildMountScript(isoPath)), new[] { 0, 3 }, "ISO einhängen", noLogOutput: true);
        string? letter = null;
        foreach (var l in r.Output)
        {
            var m = Regex.Match(l, @"^\s*WINIMAGER_DRIVE=([A-Za-z])\s*$");
            if (m.Success) letter = m.Groups[1].Value;
        }
        if (r.ExitCode == 3 || letter == null)
            throw new InvalidOperationException($"ISO wurde eingehängt, aber kein Laufwerksbuchstabe vergeben: {isoPath}");
        lock (_lock) _mountedIsos.Add(isoPath);
        SaveMountState();
        return $"{letter}:\\";
    }

    public void DismountIso(string isoPath)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("nur unter Windows");
            _runner.Run("powershell.exe", PsArgs(BuildDismountScript(isoPath)), activity: "ISO aushängen", noLogOutput: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"ISO konnte nicht ausgehängt werden ({isoPath}): {ex.Message}"); }
        lock (_lock) _mountedIsos.Remove(isoPath);
        SaveMountState();
    }

    public void DismountAllIsos() { foreach (var i in MountedIsos) DismountIso(i); }

    // ---------- WIM ----------

    /// <summary>install.wim oder install.esd im Medium (null, wenn keins vorhanden).</summary>
    public static string? GetSourceWimFile(string mediaRoot)
    {
        foreach (var n in new[] { "install.wim", "install.esd" })
        {
            var p = Path.Combine(mediaRoot, "sources", n);
            if (File.Exists(p) || Directory.Exists(p)) return p;
        }
        return null;
    }

    public List<WimImageInfo> GetWimImages(string wimPath)
    {
        var r = _dism.Invoke(new[] { "/Get-WimInfo", ProcessRunner.Option("/WimFile", wimPath) }, "Get-WimInfo", noLogOutput: true);
        return DismTool.ParseWimInfo(r.Output);
    }

    /// <summary>/Get-WimInfo ohne /Index liefert KEINE Version - erst die Detailabfrage mit /Index:N enthält Version/Build.</summary>
    public WimImageInfo GetWimImageDetail(string wimPath, int index)
    {
        var r = _dism.Invoke(new[] { "/Get-WimInfo", ProcessRunner.Option("/WimFile", wimPath), $"/Index:{index}" }, $"Get-WimInfo Index {index}", noLogOutput: true);
        var d = DismTool.ParseWimInfo(r.Output);
        if (d.Count != 1) throw new InvalidOperationException($"Detailinformationen zu Index {index} nicht lesbar.");
        if (d[0].Build == 0) throw new InvalidOperationException($"Image-Build zu Index {index} nicht ermittelbar.");
        return d[0];
    }

    /// <summary>Exakter Namensvergleich: "Windows 11 Pro" darf nicht "Windows 11 Pro N" treffen.</summary>
    public static WimImageInfo FindEditionIndex(IEnumerable<WimImageInfo> images, string edition)
    {
        var list = images.ToList();
        var hit = list.Where(i => string.Equals(i.Name, edition, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hit.Count == 1) return hit[0];
        if (hit.Count > 1) throw new InvalidOperationException($"Edition '{edition}' ist im Image mehrdeutig.");
        var names = string.Join("; ", list.Select(i => $"[{i.Index}] {i.Name}"));
        throw new InvalidOperationException($"Edition '{edition}' nicht im Image gefunden. Vorhanden: {names}");
    }

    // ---------- Medienbaum ----------

    public static string[] BuildRobocopyArgs(string source, string destination) => new[]
    {
        ProcessRunner.Quote(source.TrimEnd('\\')), ProcessRunner.Quote(destination.TrimEnd('\\')),
        "/E", "/R:1", "/W:1", "/NFL", "/NDL", "/NJH", "/NJS", "/NP", "/XF", "install.wim", "install.esd"
    };

    /// <summary>Kopiert den Medieninhalt ohne install.wim/esd (wird neu erzeugt). Unter Windows robocopy, sonst verwaltete Kopie.</summary>
    public void CopyMediaTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        if (OperatingSystem.IsWindows())
        {
            var r = _runner.Run("robocopy.exe", BuildRobocopyArgs(source, destination), new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, "Medienbaum kopieren", noLogOutput: true);
            _log.Info($"Medienbaum kopiert (robocopy Exit {r.ExitCode}).");
        }
        else
        {
            CopyTree(new DirectoryInfo(source), new DirectoryInfo(destination));
            _log.Info("Medienbaum kopiert (verwaltete Kopie, kein robocopy).");
        }
        // Kopierte Dateien sind schreibgeschützt (ISO) - Attribute zurücksetzen
        foreach (var f in new DirectoryInfo(destination).EnumerateFiles("*", SearchOption.AllDirectories))
            if (f.IsReadOnly) f.IsReadOnly = false;
    }

    static void CopyTree(DirectoryInfo src, DirectoryInfo dst)
    {
        dst.Create();
        foreach (var f in src.EnumerateFiles())
        {
            if (string.Equals(f.Name, "install.wim", StringComparison.OrdinalIgnoreCase) || string.Equals(f.Name, "install.esd", StringComparison.OrdinalIgnoreCase)) continue;
            f.CopyTo(Path.Combine(dst.FullName, f.Name), true);
        }
        foreach (var d in src.EnumerateDirectories()) CopyTree(d, new DirectoryInfo(Path.Combine(dst.FullName, d.Name)));
    }

    /// <summary>temporary: für eine Wegwerf-WIM (Inventar) schnell komprimieren und ohne Integritätsprüfung exportieren.</summary>
    public void ExportEditionImage(string sourceWim, int index, string destinationWim, bool temporary = false)
    {
        if (File.Exists(destinationWim)) File.Delete(destinationWim);
        var args = new List<string>
        {
            "/Export-Image", ProcessRunner.Option("/SourceImageFile", sourceWim), $"/SourceIndex:{index}",
            ProcessRunner.Option("/DestinationImageFile", destinationWim), temporary ? "/Compress:fast" : "/Compress:max"
        };
        if (!temporary) args.Add("/CheckIntegrity");
        _dism.Invoke(args, "Export-Image (Pro)");
    }
}
