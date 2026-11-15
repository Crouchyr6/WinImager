using System.Text.RegularExpressions;

namespace WinImager.Core;

public enum IsoKind { Unknown, Windows, LanguagePack }

/// <summary>Was eine ISO enthaelt (Port von Get-IsoInfo). Fehler beim Lesen landen in Error; die ISO wird dann nicht gewaehlt.</summary>
public sealed record IsoInfo(string Path, string Name, long Size, DateTime LastWriteUtc, IsoKind Kind = IsoKind.Unknown, int Build = 0, string Version = "",
    bool HasEdition = false, IReadOnlyList<string>? Languages = null, string Error = "")
{
    public IReadOnlyList<string> LanguageList => Languages ?? Array.Empty<string>();
}

public sealed record IsoSelection(IsoInfo? Windows, IsoInfo? LanguagePack, IReadOnlyList<string> Warnings);
public sealed record IsoDetectResult(IsoInfo? Windows, IsoInfo? LanguagePack, IReadOnlyList<IsoInfo> Candidates, IReadOnlyList<string> Folders, IReadOnlyList<string> Warnings);

/// <summary>Automatische ISO-Erkennung (Port von IsoDetect.ps1): findet die Windows-11-ISO und die Languages-and-Optional-Features-ISO in den
/// Suchordnern, erkennt die Art am INHALT (nicht am Dateinamen) und waehlt je Art die passende ISO. Die ISOs werden nur kurz schreibgeschuetzt eingehaengt.
/// Schalter: source.autoDetect (Standard: aus), source.autoDetectFolders (leer = input/iso und input/langpack).</summary>
public sealed class IsoDetector
{
    readonly BuildLog _log;
    readonly ImageTools _images;
    readonly LanguageTools _lang;
    readonly DismTool _dism;

    /// <summary>Testnaht: ADK suchen (Argument: paths.adkRoot).</summary>
    public Func<string, AdkTools?> AdkFinder { get; set; } = root => DismTool.FindAdk(root);

    public IsoDetector(BuildLog log, ImageTools images, LanguageTools lang, DismTool dism) { _log = log; _images = images; _lang = lang; _dism = dism; }

    static readonly Regex LpCab = new(@"(^|\\)microsoft-windows-client-language-pack_[^\\]*\.cab$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // ---------- rein, testbar ----------

    /// <summary>Art des Mediums aus der Dateiliste (Pfade relativ zum Medienstamm).</summary>
    public static IsoKind GetKind(IEnumerable<string>? relativeFiles)
    {
        var norm = (relativeFiles ?? Array.Empty<string>()).Select(f => f.Replace('/', '\\').TrimStart('\\').ToLowerInvariant()).ToList();
        if (norm.Contains(@"sources\install.wim") || norm.Contains(@"sources\install.esd") || norm.Contains(@"sources\install.swm")) return IsoKind.Windows;
        if (norm.Any(f => LpCab.IsMatch(f))) return IsoKind.LanguagePack;
        return IsoKind.Unknown;
    }

    /// <summary>Waehlt je Art die beste ISO.
    /// Windows: nur mit der gewuenschten Edition und - sofern bekannt - der Basissprache, hoechster Build, bei Gleichstand die neueste Datei.
    /// Sprach-ISO: Build wie die gewaehlte Windows-ISO, dann hoechster Build, dann die neueste Datei.</summary>
    public static IsoSelection SelectBest(IEnumerable<IsoInfo>? candidates, string baseLanguage = "")
    {
        var cands = (candidates ?? Array.Empty<IsoInfo>()).ToList();
        var warn = new List<string>();
        var win = cands.Where(c => c.Kind == IsoKind.Windows).ToList();
        foreach (var w in win.Where(w => !w.HasEdition))
        {
            var why = w.Error.Length > 0 ? w.Error : "gewünschte Edition nicht enthalten";
            warn.Add($"Windows-ISO übersprungen ({why}): {w.Name}");
        }
        var winOk = win.Where(w => w.HasEdition).ToList();
        // Sprache: ist sie bekannt und enthaelt nicht die Basissprache, wird die ISO nicht gewaehlt (keine stille Ersetzung durch eine andere Sprache)
        if (baseLanguage.Length > 0)
        {
            bool Matches(IsoInfo w) => w.LanguageList.Count == 0 || w.LanguageList.Any(l => string.Equals(l, baseLanguage, StringComparison.OrdinalIgnoreCase));
            foreach (var w in winOk.Where(w => !Matches(w)))
                warn.Add($"Windows-ISO übersprungen (Sprache {string.Join(", ", w.LanguageList)}, erwartet {baseLanguage}): {w.Name}");
            winOk = winOk.Where(Matches).ToList();
        }
        IsoInfo? bestWin = null;
        if (winOk.Count > 0)
        {
            var sorted = winOk.OrderByDescending(w => w.Build).ThenByDescending(w => w.LastWriteUtc).ToList();
            bestWin = sorted[0];
            if (sorted.Count(w => w.Build == bestWin.Build) > 1)
                warn.Add($"Mehrere Windows-ISOs mit Build {bestWin.Build}: die neueste Datei wurde gewählt ({bestWin.Name}).");
        }
        var lp = cands.Where(c => c.Kind == IsoKind.LanguagePack).ToList();
        IsoInfo? bestLp = null;
        if (lp.Count > 0)
        {
            int winBuild = bestWin?.Build ?? 0;
            bestLp = lp.OrderByDescending(l => winBuild > 0 && l.Build == winBuild ? 1 : 0).ThenByDescending(l => l.Build).ThenByDescending(l => l.LastWriteUtc).First();
            if (bestWin != null && bestLp.Build > 0 && bestWin.Build > 0 && bestLp.Build != bestWin.Build)
                warn.Add($"Keine Sprach-ISO mit passendem Build: Windows-ISO Build {bestWin.Build}, Sprach-ISO Build {bestLp.Build} ({bestLp.Name}). Der Build bricht bei Abweichung ab (prerequisites.allowBuildMismatch).");
        }
        return new IsoSelection(bestWin, bestLp, warn);
    }

    /// <summary>Pfad fuer die Konfiguration: relativ zum Projektstamm (mit /), wenn er darunter liegt; sonst voller Pfad.</summary>
    public static string ToConfigPath(string path, string root)
    {
        var r = Path.GetFullPath(root).TrimEnd('\\', '/');
        var full = Path.GetFullPath(path);
        foreach (var sep in new[] { '\\', '/' })
        {
            var prefix = r + sep;
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return full.Substring(prefix.Length).Replace('\\', '/');
        }
        return full;
    }

    /// <summary>Suchordner: source.autoDetectFolders (leer = input/iso und input/langpack) plus die Ordner der konfigurierten ISOs; nur vorhandene.</summary>
    public static IReadOnlyList<string> GetSearchFolders(WinImagerConfig config, string root)
    {
        var list = new List<string>();
        var custom = config.Strings("source.autoDetectFolders");
        if (custom.Length > 0) list.AddRange(custom.Select(c => ConfigStore.ResolvePath(c, root)));
        else { var inDir = Path.Combine(root, "input"); list.Add(Path.Combine(inDir, "iso")); list.Add(Path.Combine(inDir, "langpack")); }
        foreach (var key in new[] { "source.isoPath", "languages.lpFodIsoPath" })
        {
            var p = config.Str(key);
            if (p.Length > 0) { var d = Path.GetDirectoryName(ConfigStore.ResolvePath(p, root)); if (!string.IsNullOrEmpty(d)) list.Add(d); }
        }
        return list.Where(p => p.Length > 0).Select(Path.GetFullPath).Where(Directory.Exists).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>*.iso direkt in den Ordnern (nicht rekursiv), ohne Doppelte.</summary>
    public static IReadOnlyList<FileInfo> FindIsoFiles(IEnumerable<string> folders)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var res = new List<FileInfo>();
        var opt = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true };
        foreach (var d in folders)
        {
            IEnumerable<FileInfo> files;
            try { files = new DirectoryInfo(d).EnumerateFiles("*.iso", opt).ToList(); } catch { continue; }
            foreach (var f in files) if (seen.Add(f.FullName)) res.Add(f);
        }
        return res;
    }

    /// <summary>Relative Dateiliste (mit Backslash) fuer die Erkennung. Windows-Medien erkennt man an install.wim/esd/swm (kein Scan des ganzen Mediums);
    /// sonst werden die CABs aufgelistet (Sprach-/FoD-ISO).</summary>
    public static IReadOnlyList<string> GetProbeFiles(string mediaRoot)
    {
        var root = mediaRoot;
        if (root.Length > 3) root = root.TrimEnd('\\', '/');   // Laufwerkswurzel "E:\" bleibt unveraendert
        var sources = Path.Combine(root, "sources");
        var found = new[] { "install.wim", "install.esd", "install.swm" }.Where(n => ServicingUtil.Exists(Path.Combine(sources, n))).Select(n => @"sources\" + n).ToList();
        if (found.Count > 0) return found;
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        var cabs = new List<string>();
        try { foreach (var c in Directory.EnumerateFiles(root, "*.cab", opt)) cabs.Add(c.Substring(root.Length).Replace('/', '\\').TrimStart('\\')); } catch { }
        return cabs;
    }

    // ---------- Einlesen / Erkennen ----------

    /// <summary>Haengt die ISO schreibgeschuetzt ein, bestimmt Art, Build und (Windows) Edition bzw. (Sprach-ISO) Sprachen und haengt sie wieder aus.
    /// Fehler beim Lesen brechen nicht ab, sondern landen in Error.</summary>
    public IsoInfo GetInfo(string path, string edition = "Windows 11 Pro", string architecture = "amd64")
    {
        var f = new FileInfo(path);
        var info = new IsoInfo(f.FullName, f.Name, f.Length, f.LastWriteTimeUtc);
        bool mounted = false;
        try
        {
            var media = _images.MountIso(f.FullName); mounted = true;
            var files = GetProbeFiles(media);
            var kind = GetKind(files);
            info = info with { Kind = kind };
            if (kind == IsoKind.Windows)
            {
                var wim = ImageTools.GetSourceWimFile(media) ?? throw new InvalidOperationException(@"Weder sources\install.wim noch install.esd gefunden.");
                var hit = _images.GetWimImages(wim).Where(i => string.Equals(i.Name, edition, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hit.Count == 1)
                {
                    var d = _images.GetWimImageDetail(wim, hit[0].Index);
                    info = info with { HasEdition = true, Build = d.Build, Version = d.Version ?? "", Languages = d.Languages.ToList() };
                }
            }
            else if (kind == IsoKind.LanguagePack)
            {
                var leafs = files.Select(x => x.Substring(x.LastIndexOf('\\') + 1)).ToList();
                info = info with { Languages = LanguageTools.GetLanguageSourceFiles(leafs, architecture).Languages.ToList() };
                var first = files.FirstOrDefault(x => LpCab.IsMatch(x));
                if (first != null)
                {
                    var cab = Path.Combine(media, first.Replace('\\', Path.DirectorySeparatorChar));
                    var ver = _lang.GetCabVersion(cab);
                    if (ver != null) info = info with { Build = ver.Build, Version = ver.ToString() };
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { info = info with { Error = ex.Message }; }
        finally { if (mounted) _images.DismountIso(f.FullName); }
        return info;
    }

    /// <summary>DISM (Windows-ISO lesen) braucht die ADK-Werkzeuge; sie werden sonst erst in den Voraussetzungen gesetzt, also NACH der Erkennung.
    /// Liefert false, wenn kein ADK gefunden wird (dann sind nur Sprach-ISOs lesbar).</summary>
    public bool InitializeTools(WinImagerConfig config)
    {
        if (_dism.Tools != null) return true;
        var t = AdkFinder(config.Str("paths.adkRoot", "auto"));
        if (t == null) return false;
        _dism.Tools = t;
        return true;
    }

    /// <summary>Sucht in den Suchordnern, liest jede ISO und waehlt die passenden. Aendert die Konfiguration NICHT (dafuer <see cref="SetDetectedPaths"/>).
    /// infoProvider: Einhaengepunkt fuer Tests (Standard: <see cref="GetInfo"/>; Argumente: Pfad, Edition, Architektur).</summary>
    public IsoDetectResult Detect(WinImagerConfig config, string root, Func<string, string, string, IsoInfo>? infoProvider = null)
    {
        var arch = config.Str("updates.catalog.architecture") == "arm64" ? "arm64" : "amd64";
        var warn = new List<string>();
        if (infoProvider == null && !InitializeTools(config))
            warn.Add("Windows-ADK nicht gefunden (paths.adkRoot): Windows-ISOs können nicht gelesen werden, nur Sprach-/FoD-ISOs.");
        infoProvider ??= GetInfo;
        var folders = GetSearchFolders(config, root);
        if (folders.Count == 0) warn.Add(@"Keine Suchordner vorhanden (erwartet: input\iso und input\langpack oder source.autoDetectFolders).");
        var cands = new List<IsoInfo>();
        foreach (var f in FindIsoFiles(folders))
        {
            try { cands.Add(infoProvider(f.FullName, config.Str("source.edition"), arch)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { warn.Add($"ISO nicht lesbar ({f.Name}): {ex.Message}"); }
        }
        foreach (var c in cands.Where(c => c.Kind == IsoKind.Unknown))
            warn.Add($"ISO nicht zugeordnet ({(c.Error.Length > 0 ? c.Error : "weder Windows- noch Sprach-/FoD-ISO")}): {c.Name}");
        foreach (var c in cands.Where(c => c.Kind == IsoKind.LanguagePack && c.Error.Length > 0))
            warn.Add($"Sprach-ISO nur teilweise gelesen ({c.Error}): {c.Name}");
        var sel = SelectBest(cands, config.Str("languages.base"));
        warn.AddRange(sel.Warnings);
        if (sel.Windows == null) warn.Add("Keine passende Windows-ISO gefunden - source.isoPath bleibt unverändert.");
        if (sel.LanguagePack == null) warn.Add("Keine Sprach-/FoD-ISO gefunden - languages.lpFodIsoPath bleibt unverändert.");
        return new IsoDetectResult(sel.Windows, sel.LanguagePack, cands, folders, warn);
    }

    /// <summary>Traegt die erkannten ISOs in die Konfiguration ein (nur fuer gefundene Arten) und liefert Meldungen fuer Log/GUI.</summary>
    public static IReadOnlyList<string> SetDetectedPaths(WinImagerConfig config, IsoDetectResult result, string root)
    {
        var msg = new List<string>();
        if (result.Windows != null)
        {
            var np = ToConfigPath(result.Windows.Path, root);
            var state = string.Equals(config.Str("source.isoPath"), np, StringComparison.OrdinalIgnoreCase) ? "bestätigt" : "übernommen";
            config.SetString("source.isoPath", np);
            msg.Add($"Windows-ISO {state}: {np} (Build {result.Windows.Build})");
        }
        if (result.LanguagePack != null)
        {
            var np = ToConfigPath(result.LanguagePack.Path, root);
            var state = string.Equals(config.Str("languages.lpFodIsoPath"), np, StringComparison.OrdinalIgnoreCase) ? "bestätigt" : "übernommen";
            config.SetString("languages.lpFodIsoPath", np);
            msg.Add($"Sprach-/FoD-ISO {state}: {np} (Build {result.LanguagePack.Build}, {result.LanguagePack.LanguageList.Count} Sprachen)");
        }
        return msg;
    }
}
