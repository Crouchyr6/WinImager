using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using WinImager.Core.Drivers;

namespace WinImager.Core;

public enum PrereqStatus { OK, Warn, Fail }

/// <summary>Ein Ergebnis der Voraussetzungspruefung.</summary>
public sealed record PrereqResult(string Id, string Name, PrereqStatus Status, string Detail = "");

/// <summary>Host-Abfragen (Rechte, freier Platz, PowerShell), hinter einem Interface, damit die Pruefung unter Linux testbar ist.</summary>
public interface IHostEnvironment
{
    bool IsAdministrator();
    /// <summary>Freie Bytes des Laufwerks zu einem Pfad; null bei UNC-Pfaden oder Fehlern (Aufrufer meldet "nicht prüfbar").</summary>
    long? FreeBytes(string path);
    /// <summary>Version der Windows-PowerShell (null = nicht vorhanden).</summary>
    Version? PowerShellVersion();
}

/// <summary>Echte Host-Abfragen.</summary>
public sealed class HostEnvironment : IHostEnvironment
{
    public bool IsAdministrator()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public long? FreeBytes(string path)
    {
        // UNC-Pfade (\\server\share) kennt DriveInfo nicht -> null
        try
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return null; }
    }

    public Version? PowerShellVersion()
    {
        // Die ISO wird ueber powershell.exe (Windows PowerShell 5.1, Bestandteil von Windows 10/11) eingehaengt.
        if (!OperatingSystem.IsWindows()) return null;
        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return File.Exists(Path.Combine(sys, "WindowsPowerShell", "v1.0", "powershell.exe")) ? new Version(5, 1) : null;
    }
}

/// <summary>Voraussetzungspruefung: Admin, ADK, DISM-Version, Platz, Quell-ISO, Sprach-ISO, Updates, Treiber, Programme.</summary>
public sealed class Prerequisites
{
    readonly BuildLog _log;
    readonly DismTool _dism;
    readonly ImageTools _images;
    readonly LanguageTools _lang;
    readonly IHostEnvironment _host;
    readonly IHyperV _hyperV;
    readonly Func<IReadOnlyList<DriverModelConfig>, IReadOnlyList<DriverModelStatus>> _driverStatus;

    /// <summary>Testnaht: ADK suchen (Argument: paths.adkRoot).</summary>
    public Func<string, AdkTools?> AdkFinder { get; set; } = root => DismTool.FindAdk(root);
    /// <summary>Testnaht: Version der ADK-dism.exe.</summary>
    public Func<string, Version?> DismVersionReader { get; set; } = p => { try { return DismTool.GetDismVersion(p); } catch { return null; } };
    /// <summary>Testnaht: Datei/Ordner vorhanden?</summary>
    public Func<string, bool> Exists { get; set; } = ServicingUtil.Exists;

    public Prerequisites(BuildLog log, DismTool dism, ImageTools images, LanguageTools lang, IHostEnvironment host, IHyperV hyperV,
        Func<IReadOnlyList<DriverModelConfig>, IReadOnlyList<DriverModelStatus>> driverStatus)
    {
        _log = log; _dism = dism; _images = images; _lang = lang; _host = host; _hyperV = hyperV; _driverStatus = driverStatus;
    }

    // ---------- rein, testbar ----------

    /// <summary>ADK-DISM muss mindestens so neu sein wie der Build des Images (Build-Nummer).</summary>
    public static bool TestDismCompatible(Version? dismVersion, int imageBuild) => dismVersion != null && dismVersion.Build >= imageBuild;

    public static bool TestFreeSpace(long freeBytes, int needGb) => freeBytes >= (long)needGb * 1024L * 1024L * 1024L;

    static PrereqResult R(string id, string name, PrereqStatus st, string detail = "") => new(id, name, st, detail);
    static string Gb(long bytes) => (bytes / (1024.0 * 1024 * 1024)).ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>Existiert die Datei und ist sie gueltiges XML bzw. JSON? (Nur Syntax, der Inhalt wird nicht protokolliert.)</summary>
    public PrereqResult TestSettingsFile(string id, string name, string path, bool json)
    {
        var leaf = ServicingUtil.Leaf(path);
        if (!Exists(path)) return R(id, name, PrereqStatus.Fail, $"Fehlt: {leaf}");
        try
        {
            var raw = File.ReadAllText(path);
            if (json) JsonNode.Parse(raw);
            else
            {
                using var xr = XmlReader.Create(new StringReader(raw), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                new XmlDocument { XmlResolver = null }.Load(xr);
            }
            return R(id, name, PrereqStatus.OK, leaf);
        }
        catch (Exception ex) when (ex is JsonException or XmlException or IOException or UnauthorizedAccessException)
        {
            return R(id, name, PrereqStatus.Fail, $"{leaf} ist kein gültiges {(json ? "JSON" : "XML")}: {ex.Message}");
        }
    }

    // ---------- Pruefung ----------

    public IReadOnlyList<PrereqResult> Test(WinImagerConfig config, string root, bool skipImageChecks = false, bool smokeTestRequested = false)
    {
        var r = new List<PrereqResult>();
        bool allowMismatch = config.Bool("prerequisites.allowBuildMismatch");

        // 1. Host / Rechte
        var ps = _host.PowerShellVersion();
        if (ps == null || ps < new Version(5, 1)) r.Add(R("ps", "PowerShell >= 5.1", PrereqStatus.Fail, $"Gefunden: {ps?.ToString() ?? "nicht vorhanden"}"));
        else r.Add(R("ps", "PowerShell >= 5.1", PrereqStatus.OK, ps.ToString()));
        r.Add(_host.IsAdministrator() ? R("admin", "Administratorrechte", PrereqStatus.OK) : R("admin", "Administratorrechte", PrereqStatus.Fail, "Bitte als Administrator starten."));

        // 2. ADK
        var tools = AdkFinder(config.Str("paths.adkRoot", "auto"));
        if (tools == null)
        {
            r.Add(R("adk", "Windows ADK (Deployment Tools)", PrereqStatus.Fail, "ADK nicht gefunden. Installieren (Deployment Tools + WinPE-Add-on) oder paths.adkRoot setzen."));
            return r;
        }
        var missing = new[] { tools.Dism, tools.Oscdimg, tools.Etfsboot, tools.EfisysNP }.Where(p => !Exists(p)).ToList();
        if (missing.Count > 0) r.Add(R("adk", "Windows ADK (Deployment Tools)", PrereqStatus.Fail, "Fehlende Dateien: " + string.Join(", ", missing.Select(ServicingUtil.Leaf))));
        else r.Add(R("adk", "Windows ADK (Deployment Tools)", PrereqStatus.OK, tools.Root));
        if (!Exists(tools.WinPEOCs)) r.Add(R("adkpe", "ADK WinPE-Add-on", PrereqStatus.Fail, "WinPE_OCs nicht gefunden - das WinPE-Add-on zum ADK installieren."));
        else r.Add(R("adkpe", "ADK WinPE-Add-on", PrereqStatus.OK));
        _dism.Tools = tools;
        var dismVer = DismVersionReader(tools.Dism);

        // 3. Platz
        int minFree = config.Int("source.minFreeGb");
        foreach (var (label, path) in new[] { ("Arbeitsverzeichnis", ConfigStore.ResolvePath(config.Str("paths.workDir"), root)), ("Ausgabeverzeichnis", ConfigStore.ResolvePath(config.Str("paths.outputDir"), root)) })
        {
            var free = _host.FreeBytes(path);
            if (free == null) { r.Add(R($"space-{label}", $"Freier Platz: {label}", PrereqStatus.Warn, "Pfad nicht prüfbar (UNC) - Platz manuell sicherstellen.")); continue; }
            if (TestFreeSpace(free.Value, minFree)) r.Add(R($"space-{label}", $"Freier Platz: {label}", PrereqStatus.OK, $"{Gb(free.Value)} GB frei"));
            else r.Add(R($"space-{label}", $"Freier Platz: {label}", PrereqStatus.Fail, $"{Gb(free.Value)} GB frei, benötigt {minFree} GB"));
        }

        // 4. Mounts
        try
        {
            var mi = _dism.Invoke(new[] { "/Get-MountedImageInfo" }, "Get-MountedImageInfo", noLogOutput: true);
            if (string.Join("\n", mi.Output).Contains("Mount Dir", StringComparison.OrdinalIgnoreCase))
                r.Add(R("mounts", "Keine verwaisten DISM-Mounts", PrereqStatus.Warn, "Es sind Images gemountet; Build ruft /Cleanup-Wim auf."));
            else r.Add(R("mounts", "Keine verwaisten DISM-Mounts", PrereqStatus.OK));
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { r.Add(R("mounts", "Keine verwaisten DISM-Mounts", PrereqStatus.Warn, ex.Message)); }

        // 5. Quell-ISO, DISM-Version, Edition
        int imageBuild = 0;
        IReadOnlyList<string>? imageLangs = null;
        var iso = ConfigStore.ResolvePath(config.Str("source.isoPath"), root);
        if (!Exists(iso)) r.Add(R("iso", "Quell-ISO", PrereqStatus.Fail, $"Nicht gefunden: {iso}"));
        else if (skipImageChecks) r.Add(R("iso", "Quell-ISO", PrereqStatus.OK, "vorhanden (Inhalt nicht geprüft)"));
        else
        {
            try
            {
                var media = _images.MountIso(iso);
                try
                {
                    var wim = ImageTools.GetSourceWimFile(media) ?? throw new InvalidOperationException(@"Weder sources\install.wim noch install.esd gefunden.");
                    var imgs = _images.GetWimImages(wim);
                    var ed = _images.GetWimImageDetail(wim, ImageTools.FindEditionIndex(imgs, config.Str("source.edition")).Index);
                    imageBuild = ed.Build; imageLangs = ed.Languages;
                    r.Add(R("iso", "Quell-ISO", PrereqStatus.OK, $"{ed.Name}, Build {ed.Version}"));
                    var keyOk = WindowsEditions.Check(WindowsEditions.ResolveEditionId(ed, config.Str("source.edition")), config.Str("productKey.mode"), out var keyInfo);
                    r.Add(R("edition", "Edition und Produktschlüssel", keyOk ? PrereqStatus.OK : PrereqStatus.Fail, keyInfo));
                    if (TestDismCompatible(dismVer, imageBuild)) r.Add(R("dism", "ADK-DISM >= Image-Build", PrereqStatus.OK, $"DISM {dismVer}, Image {ed.Version}"));
                    else r.Add(R("dism", "ADK-DISM >= Image-Build", allowMismatch ? PrereqStatus.Warn : PrereqStatus.Fail,
                        $"DISM {dismVer} ist älter als Image-Build {imageBuild}. Passendes ADK installieren (oder prerequisites.allowBuildMismatch setzen, wenn kompatibel)."));
                    if (!Exists(Path.Combine(media, "sources", "boot.wim"))) r.Add(R("bootwim", "boot.wim im Medium", PrereqStatus.Fail, @"sources\boot.wim fehlt."));
                }
                finally { _images.DismountIso(iso); }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { r.Add(R("iso", "Quell-ISO", PrereqStatus.Fail, ex.Message)); }
        }

        // 6. Sprach-/FoD-ISO
        var lp = ConfigStore.ResolvePath(config.Str("languages.lpFodIsoPath"), root);
        bool lpNeeded = LanguageTools.IsLanguageIsoNeeded(config, imageLangs);
        if (!Exists(lp) && !lpNeeded) r.Add(R("lp", "Sprach-/FoD-ISO", PrereqStatus.OK, "Nicht nötig (keine Zusatzsprachen oder Features, Basissprache ist im Image)."));
        else if (!Exists(lp)) r.Add(R("lp", "Sprach-/FoD-ISO", PrereqStatus.Fail, $"Nicht gefunden: {lp} - für Zusatzsprachen, Features on Demand oder eine andere Basissprache wird die Sprach-/FoD-ISO gebraucht."));
        else if (skipImageChecks) r.Add(R("lp", "Sprach-/FoD-ISO", PrereqStatus.OK, "vorhanden (Inhalt nicht geprüft)"));
        else
        {
            try
            {
                var lpm = _images.MountIso(lp);
                try
                {
                    var langs = new[] { config.Str("languages.base") }.Concat(config.Strings("languages.additional")).ToList();
                    var plan = LanguageTools.GetLanguagePackPlan(lpm, langs, LanguageTools.EffectiveFods(config));
                    if (plan.Missing.Count > 0) r.Add(R("lp", "Sprach-/FoD-ISO", PrereqStatus.Fail, "Fehlt: " + string.Join("; ", plan.Missing)));
                    else
                    {
                        var first = plan.Plan.FirstOrDefault(p => p.Kind == "LanguagePack");
                        var ver = first == null ? null : _lang.GetCabVersion(first.Path);
                        if (imageBuild > 0 && !LanguageTools.TestPackageBuildMatch(ver, imageBuild))
                            r.Add(R("lp", "Sprach-/FoD-ISO", allowMismatch ? PrereqStatus.Warn : PrereqStatus.Fail,
                                $"Build-Mismatch: Sprachpaket {ver}, Image-Build {imageBuild}. Passende 'Languages and Optional Features'-ISO verwenden (oder prerequisites.allowBuildMismatch setzen, wenn kompatibel)."));
                        else r.Add(R("lp", "Sprach-/FoD-ISO", PrereqStatus.OK, $"Pakete vollständig, Version {ver}"));
                        foreach (var w in plan.Warnings) r.Add(R("lp-fod", "FoD", PrereqStatus.Warn, w));
                    }
                }
                finally { _images.DismountIso(lp); }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { r.Add(R("lp", "Sprach-/FoD-ISO", PrereqStatus.Fail, ex.Message)); }
        }

        // 7. Updates
        var uf = ConfigStore.ResolvePath(config.Str("updates.folder"), root);
        var manual = config.Arr("updates.items").OfType<JsonObject>().ToList();
        foreach (var it in manual)
        {
            var file = it["file"]?.ToString() ?? "";
            var p = Path.IsPathRooted(file) ? file : Path.Combine(uf, file);
            if (!Exists(p)) r.Add(R("upd", $"Update {file}", PrereqStatus.Fail, "Datei fehlt."));
        }
        bool catalog = config.Bool("updates.catalog.enabled");
        if (manual.Count == 0 && !catalog) r.Add(R("upd", "Updates", PrereqStatus.Warn, "Weder manuelle Updates noch Katalog-Download konfiguriert - Image bleibt ohne aktuelles Update."));
        else if (catalog) r.Add(R("upd", "Updates", PrereqStatus.OK, "Download aus dem Microsoft Update Catalog beim Build (Internetzugang nötig)."));
        else r.Add(R("upd", "Updates", PrereqStatus.OK, $"{manual.Count} manuelle Datei(en)"));

        // 8. Treiber
        var models = DriverManager.ReadModels(config);
        if (models.Count == 0) r.Add(R("drv", "Treiberpakete", PrereqStatus.Warn, "Keine Modelle konfiguriert."));
        foreach (var s in _driverStatus(models))
        {
            bool auto = models.Any(m => m.Id == s.Id && DriverManager.CanAutoDownload(m)) && DriverManager.AutoUpdateEnabled(config);
            if (!s.Exists && auto) r.Add(R("drv", $"Treiber {s.Id}", PrereqStatus.Warn, "Wird beim Build aus dem Herstellerkatalog geladen (Internet nötig)."));
            else if (!s.Exists) r.Add(R("drv", $"Treiber {s.Id}", PrereqStatus.Fail, $"Ordner fehlt: {s.Path}"));
            else if (s.InfCount == 0) r.Add(R("drv", $"Treiber {s.Id}", PrereqStatus.Fail, "Keine .inf-Dateien (Paket entpackt?)"));
            else r.Add(R("drv", $"Treiber {s.Id}", PrereqStatus.OK, $"{s.InfCount} INF, {s.SizeMb} MB"));
        }
        var pack = config.Str("drivers.winpeStoragePack");
        if (pack.Length > 0)
        {
            var wp = ConfigStore.ResolvePath(pack, root);
            r.Add(Exists(wp) ? R("drv-pe", "WinPE-Speichertreiber", PrereqStatus.OK, wp) : R("drv-pe", "WinPE-Speichertreiber", PrereqStatus.Fail, $"Fehlt: {wp}"));
        }
        else if (config.Bool("drivers.dell.winpeAuto")) r.Add(R("drv-pe", "WinPE-Speichertreiber", PrereqStatus.OK, "Wird automatisch aus dem Dell-Katalog geladen (WinPE 11)."));
        else r.Add(R("drv-pe", "WinPE-Speichertreiber", PrereqStatus.Warn, "Nicht konfiguriert (RAID/VMD-Geräte könnten die Platte nicht sehen)."));

        // 9. Vorinstallierte Programme (nur Existenz und Namen, nie Inhalt)
        var enabledSw = config.Arr("software.items").OfType<JsonObject>().Where(o => o["enabled"] is JsonValue v && v.TryGetValue<bool>(out var b) && b).ToList();
        if (enabledSw.Count == 0) r.Add(R("sw", "Vorinstallierte Programme", PrereqStatus.Warn, "Keine Programme aktiviert."));
        foreach (var it in enabledSw)
        {
            var name = it["name"]?.ToString() ?? "";
            var entries = new List<string>();
            if (it["installer"]?.ToString() is { Length: > 0 } inst) entries.Add(inst);
            if (it["files"] is JsonArray fa) entries.AddRange(fa.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0));
            foreach (var f in entries)
            {
                var p2 = ConfigStore.ResolvePath(f, root);
                if (Exists(p2)) r.Add(R("sw", $"Programm '{name}'", PrereqStatus.OK, ServicingUtil.Leaf(p2)));
                else r.Add(R("sw", $"Programm '{name}'", PrereqStatus.Fail, $"Fehlt: {ServicingUtil.Leaf(p2)}"));
            }
        }
        if (config.Strings("features.enable").Contains("NetFx3")) r.Add(R("netfx3", "NetFx3-Quelle", PrereqStatus.OK, @"sources\sxs wird aus der Windows-ISO verwendet."));

        // 10. Weitere Image-Einstellungen: Dateien vorhanden und lesbar; Smoke-Test-Voraussetzungen
        var da = config.Str("settings.defaultApps.associationsFile");
        if (da.Length > 0) r.Add(TestSettingsFile("set-da", "Standard-Apps-Datei", ConfigStore.ResolvePath(da, root), json: false));
        var sm = config.Str("settings.startMenu.layoutFile");
        if (sm.Length > 0) r.Add(TestSettingsFile("set-sm", "Startmenü-Layout (JSON)", ConfigStore.ResolvePath(sm, root), json: true));
        var tb = config.Str("settings.startMenu.taskbarLayoutFile");
        if (tb.Length > 0) r.Add(TestSettingsFile("set-tb", "Taskleisten-Layout (XML)", ConfigStore.ResolvePath(tb, root), json: false));
        if (config.Bool("smokeTest.enabled") || smokeTestRequested)
        {
            var h = _hyperV.CheckHost();
            bool req = config.Bool("smokeTest.required");
            if (h.Available) r.Add(R("smoke", "Smoke-Test (Hyper-V)", PrereqStatus.OK, "Hyper-V verfügbar."));
            else r.Add(R("smoke", "Smoke-Test (Hyper-V)", req ? PrereqStatus.Fail : PrereqStatus.Warn,
                "Nicht möglich: " + string.Join("; ", h.Reasons) + (req ? " (smokeTest.required ist aktiv)." : " - der Test wird übersprungen.")));
        }
        return r;
    }
}
