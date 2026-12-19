using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace WinImager.Core;

/// <summary>Gefundene ADK-Werkzeuge.</summary>
public sealed record AdkTools(string Root, string Dism, string Oscdimg, string Etfsboot, string EfisysNP, string WinPEOCs);

/// <summary>Eintrag aus "dism /Get-WimInfo".</summary>
public sealed record WimImageInfo(int Index, string Name, string Description, string? Version, int Build, long Size, string Edition, IReadOnlyList<string> Languages);

/// <summary>Eintrag aus "dism /Get-Packages /Format:List".</summary>
public sealed record DismPackage(string Identity, string State, string ReleaseType);

/// <summary>Kleine Hilfsfunktionen, die das PowerShell-Verhalten nachbilden (intern).</summary>
internal static class ServicingUtil
{
    /// <summary>Dateiname unabhängig vom Trennzeichen (\ oder /), wie Get-LeafName.</summary>
    public static string Leaf(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var parts = path.Split('\\', '/');
        return parts[^1];
    }

    /// <summary>PowerShell -like (ohne Beachtung der Groß-/Kleinschreibung): * ? [abc] und `-Escape.</summary>
    public static bool Like(string? text, string pattern)
    {
        var sb = new StringBuilder("^");
        for (int i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            switch (c)
            {
                case '*': sb.Append(".*"); break;
                case '?': sb.Append('.'); break;
                case '`':
                    if (i + 1 < pattern.Length) { i++; sb.Append(Regex.Escape(pattern[i].ToString())); }
                    break;
                case '[':
                {
                    int end = pattern.IndexOf(']', i + 1);
                    if (end > i + 1)
                    {
                        var set = pattern.Substring(i + 1, end - i - 1);
                        sb.Append('[').Append(set.Replace("\\", "\\\\").Replace("^", "\\^")).Append(']');
                        i = end;
                    }
                    else sb.Append("\\[");
                    break;
                }
                default: sb.Append(Regex.Escape(c.ToString())); break;
            }
        }
        sb.Append('$');
        return Regex.IsMatch(text ?? "", sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
    }

    public static bool Eq(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    public static bool ContainsCi(IEnumerable<string> list, string? value) => list.Any(x => Eq(x, value));
    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}

/// <summary>ADK-Werkzeuge finden, DISM aufrufen, DISM-Ausgaben parsen, Mounts verfolgen.</summary>
public sealed class DismTool
{
    readonly BuildLog _log;
    readonly ProcessRunner _runner;
    readonly List<string> _trackedMounts = new();
    readonly object _lock = new();

    public DismTool(BuildLog log, ProcessRunner runner, AdkTools? tools = null)
    {
        _log = log; _runner = runner; Tools = tools;
    }

    /// <summary>Gesetzte ADK-Werkzeuge (Set-WinImagerTools).</summary>
    public AdkTools? Tools { get; set; }
    public CancellationToken Cancellation { get; set; }

    /// <summary>Testnaht: ersetzt den Prozessaufruf. Parameter: komplette Argumentliste, Aktivität, erlaubte Exitcodes, NoLogOutput.</summary>
    public Func<IReadOnlyList<string>, string, int[], bool, ProcResult>? Executor { get; set; }

    public IReadOnlyList<string> TrackedMounts { get { lock (_lock) return _trackedMounts.ToArray(); } }

    // ---------- ADK ----------

    /// <summary>Sucht das ADK (Deployment Tools + WinPE-Add-on). "auto" = Registry, dann Standardpfad.</summary>
    public static AdkTools? FindAdk(string adkRoot = "auto", Func<string?>? kitsRootReader = null, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        var roots = new List<string>();
        if (!string.IsNullOrEmpty(adkRoot) && adkRoot != "auto") roots.Add(adkRoot);
        else
        {
            string? kits = null;
            try { kits = kitsRootReader != null ? kitsRootReader() : ReadKitsRoot(); } catch { /* ADK-Registry nicht lesbar */ }
            if (!string.IsNullOrEmpty(kits)) roots.Add(Path.Combine(kits, "Assessment and Deployment Kit"));
            var pf = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            if (!string.IsNullOrEmpty(pf)) roots.Add(Path.Combine(pf, "Windows Kits", "10", "Assessment and Deployment Kit"));
        }
        foreach (var r in roots)
        {
            var dt = Path.Combine(r, "Deployment Tools", "amd64");
            var dism = Path.Combine(dt, "DISM", "dism.exe");
            if (fileExists(dism))
                return new AdkTools(r, dism, Path.Combine(dt, "Oscdimg", "oscdimg.exe"), Path.Combine(dt, "Oscdimg", "etfsboot.com"),
                    Path.Combine(dt, "Oscdimg", "efisys_noprompt.bin"), Path.Combine(r, "Windows Preinstallation Environment", "amd64", "WinPE_OCs"));
        }
        return null;
    }

    static string? ReadKitsRoot()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Kits\Installed Roots");
        return k?.GetValue("KitsRoot10") as string;
    }

    /// <summary>Version der ADK-dism.exe (null, wenn nicht lesbar).</summary>
    public static Version? GetDismVersion(string dismPath)
    {
        var fv = FileVersionInfo.GetVersionInfo(dismPath).FileVersion;
        var m = Regex.Match(fv ?? "", @"(\d+)\.(\d+)\.(\d+)\.(\d+)");
        if (!m.Success) return null;
        return new Version($"{m.Groups[1].Value}.{m.Groups[2].Value}.{m.Groups[3].Value}.{m.Groups[4].Value}");
    }

    // ---------- Aufruf ----------

    public ProcResult Invoke(IEnumerable<string> arguments, string activity = "DISM", int[]? allowedExitCodes = null, bool noLogOutput = false)
    {
        if (Tools == null) throw new InvalidOperationException("ADK-Werkzeuge nicht initialisiert (Set-WinImagerTools).");
        var all = new List<string> { "/English" };
        all.AddRange(arguments);
        if (!string.IsNullOrEmpty(_log.LogDir))
        {
            all.Add(ProcessRunner.Option("/LogPath", Path.Combine(_log.LogDir, "dism.log")));
            all.Add("/LogLevel:3");
        }
        allowedExitCodes ??= new[] { 0 };
        if (Executor != null) return Executor(all, activity, allowedExitCodes, noLogOutput);
        return _runner.Run(Tools.Dism, all, allowedExitCodes, activity, noLogOutput, Cancellation);
    }

    // ---------- Parser (rein, testbar) ----------

    static readonly Regex RxIndex = new(@"^\s*Index\s*:\s*(\d+)", RegexOptions.IgnoreCase);
    static readonly Regex RxName = new(@"^\s*Name\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
    static readonly Regex RxDesc = new(@"^\s*Description\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
    static readonly Regex RxSize = new(@"^\s*Size\s*:\s*([\d.,]+)\s*bytes", RegexOptions.IgnoreCase);
    static readonly Regex RxVer = new(@"^\s*Version\s*:\s*(\d+\.\d+\.(\d+)(?:\.\d+)?)", RegexOptions.IgnoreCase);
    static readonly Regex RxEdition = new(@"^\s*Edition\s*:\s*(\S+)", RegexOptions.IgnoreCase);
    static readonly Regex RxLang = new(@"^\s*([a-z]{2,3}-[A-Z]{2})\b", RegexOptions.IgnoreCase);

    /// <summary>Parst "dism /English /Get-WimInfo /WimFile:x" (Index, Name, Description, Version, Size ...).</summary>
    public static List<WimImageInfo> ParseWimInfo(IEnumerable<string> lines)
    {
        var items = new List<WimImageInfo>();
        int idx = 0; string name = "", desc = "", edition = ""; string? version = null; int build = 0; long size = 0; var langs = new List<string>();
        bool have = false;
        void Flush() { if (have) items.Add(new WimImageInfo(idx, name, desc, version, build, size, edition, langs.ToArray())); }
        foreach (var l in lines)
        {
            Match m;
            if ((m = RxIndex.Match(l)).Success)
            {
                Flush();
                have = true; idx = int.Parse(m.Groups[1].Value); name = ""; desc = ""; version = null; build = 0; size = 0; edition = ""; langs = new List<string>();
            }
            else if (have)
            {
                if ((m = RxName.Match(l)).Success) name = m.Groups[1].Value;
                else if ((m = RxDesc.Match(l)).Success) desc = m.Groups[1].Value;
                else if ((m = RxSize.Match(l)).Success) size = long.Parse(Regex.Replace(m.Groups[1].Value, "[.,]", ""));
                else if ((m = RxVer.Match(l)).Success) { version = m.Groups[1].Value; build = int.Parse(m.Groups[2].Value); }
                else if ((m = RxEdition.Match(l)).Success) edition = m.Groups[1].Value;
                else if ((m = RxLang.Match(l)).Success && !ServicingUtil.ContainsCi(langs, m.Groups[1].Value)) langs.Add(m.Groups[1].Value);
            }
        }
        Flush();
        return items;
    }

    /// <summary>Parst "dism /English /Get-Packages /Format:List".</summary>
    public static List<DismPackage> ParsePackages(IEnumerable<string> lines)
    {
        var items = new List<DismPackage>();
        string? id = null; string state = "", rel = "";
        foreach (var l in lines)
        {
            Match m;
            if ((m = Regex.Match(l, @"^\s*Package Identity\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase)).Success)
            {
                if (id != null) items.Add(new DismPackage(id, state, rel));
                id = m.Groups[1].Value; state = ""; rel = "";
            }
            else if (id != null && (m = Regex.Match(l, @"^\s*State\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase)).Success) state = m.Groups[1].Value;
            else if (id != null && (m = Regex.Match(l, @"^\s*Release Type\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase)).Success) rel = m.Groups[1].Value;
        }
        if (id != null) items.Add(new DismPackage(id, state, rel));
        return items;
    }

    /// <summary>Höchste Version eines Package_for_RollupFix (= installiertes kumulatives Update).</summary>
    public static Version? GetRollupFixVersion(IEnumerable<DismPackage> packages)
    {
        Version? best = null;
        foreach (var p in packages)
        {
            if (!Regex.IsMatch(p.State, "Installed|Install Pending", RegexOptions.IgnoreCase)) continue;
            var m = Regex.Match(p.Identity, @"Package_for_RollupFix~[^~]*~[^~]*~~(\d+\.\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                var v = Version.Parse(m.Groups[1].Value);
                if (best == null || v > best) best = v;
            }
        }
        return best;
    }

    /// <summary>Version aus "dism /Get-PackageInfo /PackagePath:x.cab".</summary>
    public static Version? ParsePackageInfo(IEnumerable<string> lines)
    {
        foreach (var l in lines)
        {
            var m = Regex.Match(l, @"^\s*Package Identity\s*:\s*.*~(\d+\.\d+\.\d+\.\d+)\s*$", RegexOptions.IgnoreCase);
            if (m.Success) return Version.Parse(m.Groups[1].Value);
        }
        return null;
    }

    /// <summary>Basissprache aus "dism /Get-Intl".</summary>
    public static string? ParseIntl(IEnumerable<string> lines)
    {
        foreach (var l in lines)
        {
            var m = Regex.Match(l, @"^\s*Default system UI language\s*:\s*([a-z]{2,3}-[A-Z]{2})", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }

    // ---------- Mount-Verwaltung ----------

    public void MountWim(string wimPath, int index, string mountDir, bool readOnly = false, bool optimize = false)
    {
        if (Directory.Exists(mountDir) || File.Exists(mountDir))
        {
            if (Directory.Exists(mountDir) && Directory.EnumerateFileSystemEntries(mountDir).Any())
                throw new InvalidOperationException($"Mount-Verzeichnis ist nicht leer: {mountDir}");
        }
        else Directory.CreateDirectory(mountDir);
        var args = new List<string> { "/Mount-Image", ProcessRunner.Option("/ImageFile", wimPath), $"/Index:{index}", ProcessRunner.Option("/MountDir", mountDir) };
        if (readOnly) args.Add("/ReadOnly");
        if (optimize) args.Add("/Optimize");
        Invoke(args, "Mount-Image");
        lock (_lock) _trackedMounts.Add(mountDir);
    }

    public void DismountWim(string mountDir, bool commit = false)
    {
        var mode = commit ? "/Commit" : "/Discard";
        Invoke(new[] { "/Unmount-Image", ProcessRunner.Option("/MountDir", mountDir), mode }, "Unmount-Image");
        lock (_lock) _trackedMounts.Remove(mountDir);
    }

    /// <summary>Aufräumen nach Fehler/Abbruch: zuerst verwaiste Registry-Hives entladen (clearHives), dann alle verfolgten Mounts verwerfen, dann /Cleanup-Wim.</summary>
    public void DismountAll(Action? clearHives = null)
    {
        var mounts = TrackedMounts;
        if (mounts.Count > 0 && clearHives != null) clearHives();
        foreach (var m in mounts)
        {
            try
            {
                _log.Warn($"Räume Mount auf (verwerfen): {m}");
                DismountWim(m);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.Error($"Unmount von '{m}' fehlgeschlagen: {ex.Message}"); }
        }
        try { Invoke(new[] { "/Cleanup-Wim" }, "Cleanup-Wim", new[] { 0, 1 }); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"Cleanup-Wim: {ex.Message}"); }
    }

    static readonly Regex RxMountDir = new(@"^\s*Mount Dir\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase);

    /// <summary>Mount-Verzeichnisse aus "dism /English /Get-MountedWimInfo".</summary>
    public static List<string> ParseMountedDirs(IEnumerable<string> lines)
    {
        var dirs = new List<string>();
        foreach (var l in lines)
        {
            var m = RxMountDir.Match(l);
            if (m.Success && !ServicingUtil.ContainsCi(dirs, m.Groups[1].Value)) dirs.Add(m.Groups[1].Value);
        }
        return dirs;
    }

    /// <summary>Liegt path innerhalb von root (oder ist root)? Ohne Dateisystemzugriff; / und \ gleichwertig, Groß-/Kleinschreibung egal.</summary>
    public static bool IsUnder(string path, string root)
    {
        static string N(string s) => s.Replace('/', '\\').TrimEnd('\\');
        var p = N(path); var r = N(root);
        if (r.Length == 0) return false;
        return p.Equals(r, StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Räumt Image-Mounts früherer, hart abgebrochener Läufe unterhalb von workDir auf (Änderungen werden verworfen), dann /Cleanup-Wim.
    /// /Cleanup-Wim allein entfernt nur beschädigte Mounts, keine noch eingehängten. Liefert die Mounts, die sich NICHT aushängen ließen.</summary>
    public IReadOnlyList<string> RecoverMounts(string workDir)
    {
        var failed = new List<string>();
        List<string> stale;
        try { stale = ParseMountedDirs(Invoke(new[] { "/Get-MountedWimInfo" }, "Get-MountedWimInfo", noLogOutput: true).Output).Where(d => IsUnder(d, workDir)).ToList(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"Eingehängte Images nicht ermittelbar: {ex.Message}"); stale = new List<string>(); }
        foreach (var d in stale)
        {
            if (TrackedMounts.Any(t => IsUnder(d, t) && IsUnder(t, d))) continue;   // gehört zu diesem Lauf
            _log.Warn($"Image eines abgebrochenen Laufs noch eingehängt: {d} - wird ausgehängt (Änderungen verworfen).");
            try { Invoke(new[] { "/Unmount-Image", ProcessRunner.Option("/MountDir", d), "/Discard" }, "Unmount-Image (Aufräumen)"); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.Error($"Aushängen von '{d}' fehlgeschlagen: {ex.Message}"); failed.Add(d); }
        }
        try { Invoke(new[] { "/Cleanup-Wim" }, "Cleanup-Wim", new[] { 0, 1 }); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"Cleanup-Wim: {ex.Message}"); }
        return failed;
    }

    /// <summary>Fügt ein Paket (cab/msu) ein. 0x800f081e = bereits installiert bzw. nicht anwendbar.</summary>
    public ProcResult AddPackage(string mountDir, string packagePath, string label = "", bool tolerateNotApplicable = false)
    {
        var allowed = new List<int> { 0, 3010 };
        if (tolerateNotApplicable) allowed.Add(unchecked((int)0x800F081E));   // -2146498530
        var name = ServicingUtil.Leaf(packagePath);
        _log.Info($"Integriere Paket: {name} {label}");
        var r = Invoke(new[] { ProcessRunner.Option("/Image", mountDir), "/Add-Package", ProcessRunner.Option("/PackagePath", packagePath) },
            $"Add-Package {name}", allowed.ToArray());
        if (r.ExitCode != 0 && r.ExitCode != 3010) _log.Warn($"Paket '{name}' nicht anwendbar/bereits vorhanden (Exit {r.ExitCode}).");
        return r;
    }
}
