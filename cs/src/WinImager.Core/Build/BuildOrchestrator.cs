using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WinImager.Core.Drivers;

namespace WinImager.Core;

/// <summary>Optionen des Builds.</summary>
/// <param name="RecoverOnly">nur Reste eines abgebrochenen Laufs aufräumen (eingehängte Images/ISOs, Registry-Hives), kein Build</param>
public sealed record BuildOptions(string ConfigPath, bool CheckOnly = false, bool SkipCatalog = false, bool KeepWork = false, bool SmokeTest = false, bool NoSmokeTest = false,
    bool RecoverOnly = false);

/// <summary>Baut die angepasste Windows-11-ISO (Edition laut source.edition).
/// Exitcodes: 0 = ok, 1 = Build fehlgeschlagen, 2 = Konfiguration ungueltig, 3 = ISO erstellt, aber Smoke-Test durchgefallen
/// (bzw. bei smokeTest.required nicht ausgefuehrt) - ISO dann nicht einsetzen.
/// ISO und Logs können Netzwerk-/Domänenangaben enthalten und gehören nicht in öffentliche Ablagen. Zugangsdaten werden nie gespeichert oder protokolliert.</summary>
public sealed class BuildOrchestrator
{
    public const int ExitOk = 0, ExitBuildFailed = 1, ExitConfigInvalid = 2, ExitSmokeFailed = 3;

    public static readonly string[] StepNames =
    {
        "Voraussetzungen prüfen",
        "Updates beschaffen",
        "Treiberpakete laden/aktualisieren (Herstellerkatalog)",
        "Quellmedium vorbereiten",
        "Windows-Image mounten",
        "Sprachen und Features on Demand",
        "Windows-Features, Capabilities und Apps",
        "Updates integrieren",
        "Image-Einstellungen (Registry, Standard-Apps, Startmenü)",
        "Programme und SetupComplete ins Image",
        "Image speichern (Commit)",
        "boot.wim (Wrapper, PowerShell, Speichertreiber)",
        "Treiber und Mediendateien",
        "ISO erzeugen",
        "Manifest schreiben",
        "Smoke-Test (Hyper-V)",
        "Aufräumen",
    };

    readonly BuildOptions _opt;
    readonly string _root;
    readonly BuildLog _log;
    readonly Func<WinImagerConfig, CancellationToken, BuildServices> _factory;
    readonly Action<string, LogLevel>? _console;

    /// <summary>ADK-Suche fuer das Aufraeumen vor der Voraussetzungspruefung (Test-Einhaengepunkt).</summary>
    public Func<string, AdkTools?> AdkFinder { get; init; } = root => DismTool.FindAdk(root);

    /// <param name="console">Ausgabe fuer Meldungen vor dem Start des Logs (Konfigurationsfehler); null = keine.</param>
    public BuildOrchestrator(BuildOptions options, string root, BuildLog log, Func<WinImagerConfig, CancellationToken, BuildServices> servicesFactory, Action<string, LogLevel>? console = null)
    {
        _opt = options; _root = root; _log = log; _factory = servicesFactory; _console = console;
        Steps = new StepRunner(log);
    }

    public StepRunner Steps { get; }
    /// <summary>Zielpfad der ISO (nach Run gesetzt).</summary>
    public string? IsoPath { get; private set; }
    /// <summary>Ergebnis des Smoke-Tests, falls ausgefuehrt.</summary>
    public SmokeOutcome? Smoke { get; private set; }

    /// <summary>Exitcode des Builds (rein): 0 = ok, 3 = Smoke-Test durchgefallen oder (bei required) nicht ausgefuehrt.</summary>
    public static int SmokeExitCode(string? verdict, bool required)
    {
        verdict ??= "";
        if (verdict == SmokeOutcome.Failed) return ExitSmokeFailed;
        if ((verdict.Length == 0 || verdict == SmokeOutcome.NotRun) && required) return ExitSmokeFailed;
        return ExitOk;
    }

    sealed class Context
    {
        public SmokeOutcome? Smoke;
        public string WinPEPack = "";
        public int AppsRemoved;
        public List<UpdateItem> Updates = new();
        public Version? Lcu;
        public WimImageInfo? Image;
        public Dictionary<string, string> Hashes = new();
        public AdkTools? Tools;
        public FileInfo? IsoFile;
        public bool Split;
    }

    public int Run(CancellationToken ct = default)
    {
        if (!File.Exists(_opt.ConfigPath)) { _console?.Invoke($"Konfigurationsdatei nicht gefunden: {_opt.ConfigPath}", LogLevel.Error); return ExitConfigInvalid; }
        WinImagerConfig cfg;
        try { cfg = ConfigStore.Load(_opt.ConfigPath); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _console?.Invoke($"Konfiguration nicht lesbar: {ex.Message}", LogLevel.Error);
            return ExitConfigInvalid;
        }
        var errs = ConfigValidator.Validate(cfg);
        if (errs.Count > 0)
        {
            _console?.Invoke("Konfiguration ungültig:", LogLevel.Error);
            foreach (var e in errs) _console?.Invoke($"  - {e}", LogLevel.Error);
            return ExitConfigInvalid;
        }

        if (_opt.NoSmokeTest && cfg.Bool("smokeTest.required") && !_opt.RecoverOnly)
        {
            _console?.Invoke("Konflikt: smokeTest.required ist aktiv, aber --no-smoke-test wurde angegeben.", LogLevel.Error);
            return ExitConfigInvalid;
        }

        var logRoot = ConfigStore.ResolvePath(cfg.Str("paths.logDir"), _root);
        _log.Initialize(logRoot, ParseLevel(cfg.Str("logging.level")));
        var workDir = ConfigStore.ResolvePath(cfg.Str("paths.workDir"), _root);
        var outDir = ConfigStore.ResolvePath(cfg.Str("paths.outputDir"), _root);
        Directory.CreateDirectory(workDir);
        // Nur ein Lauf je Arbeitsverzeichnis: die Sperre gibt das Betriebssystem auch nach einem harten Abbruch frei.
        using var buildLock = TryLockWorkDir(workDir);
        if (buildLock == null)
        {
            _log.Error($"Im Arbeitsverzeichnis läuft bereits ein anderer Build: {workDir}");
            return ExitBuildFailed;
        }
        var abortFile = Path.Combine(workDir, "abort.flag");
        TryDelete(abortFile);
        Steps.AbortFile = abortFile;
        Steps.Cancellation = ct;
        _log.Info($"WinImager ISO Builder gestartet. Konfiguration: {_opt.ConfigPath}");
        _log.Info("Hinweis: ISO und Logs können Angaben zu deinem Netzwerk enthalten (z. B. Domäne) - nicht öffentlich weitergeben.");

        BuildServices services;
        try { services = _factory(cfg, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Error("BUILD FEHLGESCHLAGEN: " + ex.Message);
            _log.Debug(ex.ToString());
            return ExitBuildFailed;
        }
        using var _ = services;

        // Reste eines hart abgebrochenen Laufs (eingehängte Images/ISOs, geladene Hives) zuerst aufräumen - sonst scheitert der Build später.
        if (_opt.RecoverOnly)
        {
            if (!services.PrerequisitesOrThrow.IsAdministrator()) { _log.Error("Aufräumen braucht Administratorrechte."); return ExitBuildFailed; }
            var left = RecoverStaleState(services, workDir, cfg);
            if (left.Count > 0) { _log.Error("Nicht aufgeräumt: " + string.Join(", ", left) + " - Rechner neu starten und erneut versuchen."); return ExitBuildFailed; }
            _log.Info("Aufräumen abgeschlossen.");
            return ExitOk;
        }
        if (services.PrerequisitesOrThrow.IsAdministrator()) RecoverStaleState(services, workDir, cfg);

        // Erste Funktion: ISOs automatisch erkennen (nur mit source.autoDetect = true; sonst gelten die konfigurierten Pfade).
        if (cfg.Bool("source.autoDetect"))
        {
            try
            {
                if (!services.PrerequisitesOrThrow.IsAdministrator())
                    _log.Warn("ISO-Erkennung übersprungen: Administratorrechte fehlen (ISOs müssen eingehängt werden). Es gelten die konfigurierten Pfade.");
                else
                {
                    _log.Info("ISO-Erkennung (source.autoDetect): suche Windows- und Sprach-/FoD-ISO ...");
                    var det = services.IsoDetectorOrThrow.DetectAndApply(cfg, _root);
                    foreach (var m in det.Messages) _log.Info(m);
                    foreach (var w in det.Warnings) _log.Warn(w);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { _log.Warn($"ISO-Erkennung fehlgeschlagen ({ex.Message}) - es gelten die konfigurierten Pfade."); }
        }

        var mediaDir = Path.Combine(workDir, "media");
        var wimWork = Path.Combine(workDir, "install.wim");
        var mountDir = Path.Combine(workDir, "mount");
        var bootMount = Path.Combine(workDir, "mount_boot");
        var reMount = Path.Combine(workDir, "mount_re");
        var runBuild = !_opt.CheckOnly;
        var customize = cfg.Strings("apps.remove").Length + cfg.Strings("features.enable").Length + cfg.Strings("features.disable").Length
            + cfg.Strings("capabilities.remove").Length + cfg.Strings("capabilities.add").Length > 0;
        var models = DriverManager.ReadModels(cfg);
        var dellAuto = (models.Any(DriverManager.CanAutoDownload) && DriverManager.AutoUpdateEnabled(cfg))
            || (cfg.Bool("drivers.dell.winpeAuto") && cfg.Str("drivers.winpeStoragePack").Length == 0);
        var hasSettings = ImageSettings.GetRegistryPlan(cfg).Count > 0
            || cfg.Str("settings.defaultApps.associationsFile").Length > 0 || cfg.Strings("settings.defaultApps.associations").Length > 0
            || cfg.Str("settings.startMenu.layoutFile").Length > 0 || cfg.Str("settings.startMenu.taskbarLayoutFile").Length > 0;
        var smokeEnabled = (cfg.Bool("smokeTest.enabled") || _opt.SmokeTest) && !_opt.NoSmokeTest;
        var ctx = new Context();
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm");
        var isoPath = Path.Combine(outDir, $"WinImager_{WindowsEditions.FileTag(cfg.Str("source.edition"))}_{stamp}.iso");
        IsoPath = isoPath;
        var success = false;

        var dism = services.Dism;
        var servicing = services.ServicingOrThrow;
        var media = services.MediaOrThrow;
        var payload = new Payload(_log, dism, servicing);
        var bootWim = new BootWim(_log, dism, servicing);
        string lpIsoPath() => ConfigStore.ResolvePath(cfg.Str("languages.lpFodIsoPath"), _root);

        try
        {
            Steps.Start(StepNames.Length);

            Steps.Run(StepNames[0], () =>
            {
                var outcome = services.PrerequisitesOrThrow.Check(cfg, _root, _opt.SmokeTest);
                foreach (var x in outcome.Results)
                {
                    var lvl = x.Status switch { "OK" => LogLevel.Info, "Warn" => LogLevel.Warn, _ => LogLevel.Error };
                    _log.Write($"[{x.Status}] {x.Name} {x.Detail}", lvl);
                }
                ctx.Tools = outcome.Tools;
                if (outcome.Tools != null) dism.Tools = outcome.Tools;
                if (outcome.Results.Any(x => x.Status == "Fail")) throw new InvalidOperationException("Voraussetzungen nicht erfüllt (siehe Log).");
                _log.Info("Alle Voraussetzungen erfüllt.");
            });

            Steps.Run(StepNames[1], () =>
            {
                var uf = ConfigStore.ResolvePath(cfg.Str("updates.folder"), _root);
                Directory.CreateDirectory(uf);
                var items = new List<UpdateItem>();
                foreach (var it in cfg.Arr("updates.items"))
                {
                    var file = Jx.Str(Jx.Get(it, "file"));
                    var p = Path.IsPathRooted(file) ? file : Path.Combine(uf, file);
                    items.Add(new UpdateItem(p, Jx.Str(Jx.Get(it, "kind")), 0, null, Path.GetFileName(p)));
                }
                if (cfg.Bool("updates.catalog.enabled") && !_opt.SkipCatalog)
                    items.AddRange(services.UpdateSourceOrThrow.GetCatalogUpdates(cfg, uf));
                ctx.Updates = items.GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                    .OrderBy(i => i.Path, StringComparer.InvariantCultureIgnoreCase).ToList();
                if (!ctx.Updates.Any(u => IsKind(u, "LCU")))
                {
                    if (cfg.Bool("updates.requireLcu"))
                        throw new InvalidOperationException("Kein kumulatives Update (LCU) beschafft. Katalog prüfen, MSU manuell nach input\\updates legen (updates.items) oder updates.requireLcu bewusst auf false setzen.");
                    _log.Warn("Kein kumulatives Update (LCU) vorhanden - das Image wird ohne aktuelles Update gebaut (updates.requireLcu=false).");
                }
                foreach (var u in ctx.Updates) _log.Info($"Update [{u.Kind}] {Path.GetFileName(u.Path)}");
            }, runBuild);

            Steps.Run(StepNames[2], () =>
            {
                // autoUpdate: Modelle mit dellSystemId auf den neuesten Stand; winpeAuto: WinPE-Speichertreiber automatisch.
                // Ohne autoUpdate werden nur fehlende WinPE-Treiber geholt, vorhandene Modellpakete bleiben unveraendert.
                var drvModels = DriverManager.AutoUpdateEnabled(cfg) ? models : Array.Empty<DriverModelConfig>();
                var winpeAuto = cfg.Bool("drivers.dell.winpeAuto") && cfg.Str("drivers.winpeStoragePack").Length == 0;
                var res = services.DriversOrThrow.Update(drvModels, winpeAuto);
                ctx.WinPEPack = res.WinPEPath ?? "";
                _log.Info($"Treiberpakete: {res.Updated.Count} aktualisiert, {res.Current.Count} aktuell, {res.Failed.Count} fehlgeschlagen.");
            }, runBuild && dellAuto);

            Steps.Run(StepNames[3], () =>
            {
                // Erst verwaiste Mounts aushaengen, dann Verzeichnisse loeschen (ein noch eingehaengtes Image darf nie geloescht werden)
                var stuck = dism.RecoverMounts(workDir);
                if (stuck.Count > 0)
                    throw new InvalidOperationException("Noch eingehängt und nicht aushängbar: " + string.Join(", ", stuck) +
                        ". Rechner neu starten oder 'dism /Unmount-Image /MountDir:<Pfad> /Discard' ausführen.");
                foreach (var d in new[] { mediaDir, mountDir, bootMount, reMount })
                    if (Directory.Exists(d)) Directory.Delete(d, true);
                TryDelete(wimWork);
                var iso = ConfigStore.ResolvePath(cfg.Str("source.isoPath"), _root);
                var mediaRoot = media.MountIso(iso);
                try
                {
                    var src = media.FindSourceWim(mediaRoot) ?? throw new FileNotFoundException("Weder install.wim noch install.esd im Quellmedium gefunden.");
                    var ed = media.GetEditionDetail(src, cfg.Str("source.edition"));
                    ctx.Image = ed;
                    _log.Info($"Quelle: {ed.Name} (Index {ed.Index}, Version {ed.Version}, EditionID {ed.Edition})");
                    // Edition und Schluesselmodus vor dem langen Export pruefen (sonst scheitert Setup erst auf dem Geraet)
                    if (!WindowsEditions.Check(WindowsEditions.ResolveEditionId(ed, cfg.Str("source.edition")), cfg.Str("productKey.mode"), out var keyInfo))
                        throw new InvalidOperationException(keyInfo);
                    _log.Info("Produktschlüssel: " + keyInfo);
                    media.CopyMediaTree(mediaRoot, mediaDir);
                    if (cfg.Strings("features.enable").Contains("NetFx3"))
                    {
                        var sxsSrc = Path.Combine(mediaRoot, "sources", "sxs");
                        if (Directory.Exists(sxsSrc)) media.CopyMediaTree(sxsSrc, Path.Combine(workDir, "sxs"));
                        else _log.Warn("sources\\sxs fehlt in der Windows-ISO - NetFx3 kann nicht offline aktiviert werden.");
                    }
                    media.ExportEditionImage(src, ed.Index, wimWork);
                }
                finally { media.DismountIso(iso); }
            }, runBuild);

            Steps.Run(StepNames[4], () => dism.MountWim(wimWork, 1, mountDir), runBuild);

            Steps.Run(StepNames[5], () =>
            {
                var lpIso = lpIsoPath();
                if (!File.Exists(lpIso) && !LanguageTools.IsLanguageIsoNeeded(cfg, ctx.Image?.Languages))
                {
                    servicing.InstallLanguages(mountDir, null, LanguageSettings.FromConfig(cfg));
                    return;
                }
                var lpm = media.MountIso(lpIso);
                try { servicing.InstallLanguages(mountDir, lpm, LanguageSettings.FromConfig(cfg)); }
                finally { media.DismountIso(lpIso); }
            }, runBuild);

            Steps.Run(StepNames[6], () =>
            {
                var sxs = Path.Combine(workDir, "sxs");
                servicing.SetFeatures(mountDir, cfg.Strings("features.enable"), cfg.Strings("features.disable"),
                    Directory.Exists(sxs) ? sxs : "", cfg.Bool("features.removePayload"), cfg.Bool("features.failOnUnknown"));
                var capSource = "";
                string? lpIso2 = null;
                if (cfg.Strings("capabilities.add").Length > 0) { lpIso2 = lpIsoPath(); capSource = media.MountIso(lpIso2); }
                try { servicing.UpdateCapabilities(mountDir, cfg.Strings("capabilities.remove"), cfg.Strings("capabilities.add"), capSource); }
                finally { if (lpIso2 != null) media.DismountIso(lpIso2); }
                ctx.AppsRemoved = servicing.RemoveApps(mountDir, cfg.Strings("apps.remove"));
            }, runBuild && customize);

            Steps.Run(StepNames[7], () =>
            {
                ctx.Lcu = servicing.InstallUpdates(mountDir, ctx.Updates, cfg.Bool("updates.resetBase"), new[] { "SSU", "LCU", "NET", "Other" });
                if (cfg.Bool("updates.updateWinRe"))
                    payload.UpdateWinRe(mountDir, reMount, ctx.Updates.Where(u => IsKind(u, "SafeOS")).ToList());
            }, runBuild);

            Steps.Run(StepNames[8], () => servicing.InstallImageSettings(mountDir, cfg, _root, workDir), runBuild && hasSettings);

            Steps.Run(StepNames[9], () => ctx.Hashes = payload.InstallIntoImage(mountDir, cfg, _root), runBuild);

            Steps.Run(StepNames[10], () =>
            {
                dism.DismountWim(mountDir, true);
                if (cfg.Bool("iso.recompressWim"))
                {
                    // Nach dem Servicing neu komprimieren (verkleinert die WIM; ResetBase/Updates blaehen sie sonst auf)
                    var tmpWim = wimWork + ".new";
                    dism.Invoke(new[] { "/Export-Image", ProcessRunner.Option("/SourceImageFile", wimWork), "/SourceIndex:1", ProcessRunner.Option("/DestinationImageFile", tmpWim), "/Compress:max" }, "Export-Image (Rekomprimieren)");
                    File.Move(tmpWim, wimWork, true);
                }
            }, runBuild);

            Steps.Run(StepNames[11], () =>
                bootWim.Update(Path.Combine(mediaDir, "sources", "boot.wim"), bootMount, cfg, ctx.Tools ?? dism.Tools ?? throw new InvalidOperationException("ADK-Werkzeuge nicht initialisiert."),
                    _root, ctx.Updates.Where(u => IsKind(u, "LCU")).ToList(), ctx.WinPEPack, ctx.Image), runBuild);

            Steps.Run(StepNames[12], () =>
            {
                var iso = services.IsoBuilderOrThrow;
                services.DriversOrThrow.CopyToMedia(models, mediaDir);
                var installWim = Path.Combine(mediaDir, "sources", "install.wim");
                File.Move(wimWork, installWim, true);
                iso.WriteMediaFiles(mediaDir, cfg, ctx.Image);
                var wimSize = new FileInfo(installWim).Length;
                if (iso.ShouldSplitWim(wimSize, cfg.Str("iso.splitWim")))
                {
                    var n = iso.SplitInstallWim(mediaDir, cfg.Int("iso.splitSizeMb"));
                    ctx.Split = true;
                    _log.Info($"install.wim in {n} SWM-Teile gesplittet.");
                }
                foreach (var big in iso.FindOversizedFiles(mediaDir))
                    _log.Warn($"Datei > 4 GiB (nicht FAT32-tauglich): {big.Substring(mediaDir.Length)}");
            }, runBuild);

            Steps.Run(StepNames[13], () =>
            {
                var tools = ctx.Tools ?? dism.Tools ?? throw new InvalidOperationException("ADK-Werkzeuge nicht initialisiert.");
                tools = BootWim.ToolsForMedia(tools, mediaDir);   // UEFI-Start mit Zertifikat 2023, falls im Medium vorhanden
                ctx.IsoFile = services.IsoBuilderOrThrow.CreateIso(tools, mediaDir, isoPath, cfg.Str("iso.label"));
                _log.Info($"ISO: {ctx.IsoFile.FullName} ({ctx.IsoFile.Length / 1073741824.0:N2} GB)");
            }, runBuild);

            Steps.Run(StepNames[14], () =>
            {
                var isoFile = ctx.IsoFile!;
                var sha = BuildUtil.Sha256(isoFile.FullName);
                services.IsoBuilderOrThrow.WriteManifest(ManifestPath(isoFile.FullName), BuildUtil.Clean(BuildManifest(cfg, ctx, services, models, isoFile, sha)));
                _log.Info($"ISO SHA-256: {sha}");
            }, runBuild);

            Steps.Run(StepNames[15], () =>
            {
                var isoFile = ctx.IsoFile!;
                var build = 0;
                var vm = Regex.Match(ctx.Image?.Version ?? "", @"^\d+\.\d+\.(\d+)");
                if (vm.Success) build = int.Parse(vm.Groups[1].Value);
                if (File.Exists(BootWim.Efisys2023Path(mediaDir)))
                    _log.Info("Smoke-Test mit Startdateien Zertifikat 2023: Startet die VM nicht, fehlt dem Hyper-V-Host vermutlich das Zertifikat in der Secure-Boot-Vorlage (Windows-Updates des Hosts einspielen).");
                var smoke = services.SmokeOrThrow.Run(cfg, isoFile.FullName, mediaDir, ctx.Tools ?? dism.Tools, _root, workDir, build);
                ctx.Smoke = smoke; Smoke = smoke;
                var lvl = smoke.Verdict == SmokeOutcome.Passed ? LogLevel.Info : LogLevel.Warn;
                _log.Write($"SMOKE-TEST: {smoke.Verdict.ToUpperInvariant()}{(smoke.Reason.Length > 0 ? " - " + smoke.Reason : "")}", lvl);
                if (smoke.Json["checks"] is JsonArray checks)
                    foreach (var c in checks.Where(c => !string.Equals(Jx.Str(Jx.Get(c, "result")), "PASS", StringComparison.Ordinal)))
                        _log.Warn($"  FAIL: {Jx.Str(Jx.Get(c, "check"))} {Jx.Str(Jx.Get(c, "detail"))}");
                // Ergebnis sofort festhalten (ein Abbruch danach darf es nicht verlieren)
                var mfPath = ManifestPath(isoFile.FullName);
                var mf = JsonNode.Parse(File.ReadAllText(mfPath, System.Text.Encoding.UTF8))!.AsObject();
                mf["smokeTest"] = smoke.Json.DeepClone();
                BuildUtil.WriteJson(mfPath, mf);
                BuildUtil.WriteJson(Path.ChangeExtension(isoFile.FullName, ".smoketest.json"), smoke.Json);
            }, runBuild && smokeEnabled);

            Steps.Run(StepNames[16], () =>
            {
                if (!_opt.KeepWork && Directory.Exists(mediaDir)) { try { Directory.Delete(mediaDir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
                services.IsoBuilderOrThrow.RemoveOldBuildLogs(logRoot, cfg.Int("logging.keepBuilds"));
            }, runBuild);
            success = true;
        }
        catch (Exception ex)
        {
            _log.Error("BUILD FEHLGESCHLAGEN: " + ex.Message);
            _log.Debug(ex.ToString());
        }
        finally
        {
            try { dism.DismountAll(servicing.ClearOfflineHives); } catch (Exception ex) { _log.Error($"Aufräumen der Mounts fehlgeschlagen: {ex.Message}"); }
            try { media.DismountAllIsos(); } catch (Exception ex) { _log.Error($"Aufräumen der ISO-Mounts fehlgeschlagen: {ex.Message}"); }
            TryDelete(abortFile);
            Steps.SetProgress("Ende", success ? StepStatus.Done : StepStatus.Failed);
        }

        if (!success) return ExitBuildFailed;
        if (_opt.CheckOnly) { _log.Info("Prüfung erfolgreich."); return ExitOk; }
        var verdict = ctx.Smoke?.Verdict ?? "";
        if (verdict.Length == 0) _log.Info("Build erfolgreich. Vor Einsatz auf Geräten: Test in Hyper-V (Gen 2) - automatisch mit --smoke-test oder per tests\\Test-HyperV.ps1.");
        else if (verdict == SmokeOutcome.Passed) _log.Info("Build erfolgreich, Smoke-Test BESTANDEN.");
        else if (verdict == SmokeOutcome.Failed) _log.Warn("Build hat die ISO erstellt, aber der Smoke-Test ist DURCHGEFALLEN. ISO NICHT einsetzen, bevor die Ursache geklärt ist (siehe Log und .smoketest.json).");
        else _log.Warn("Smoke-Test wurde nicht ausgeführt (Grund siehe oben). Bitte manuell in Hyper-V testen (tests\\Test-HyperV.ps1).");
        _log.Info($"Ausgabe: {isoPath}");
        var code = SmokeExitCode(verdict, cfg.Bool("smokeTest.required"));
        if (code != 0) { _log.Warn("Exitcode 3: Smoke-Test nicht bestanden bzw. (smokeTest.required) nicht ausgeführt."); return code; }
        return ExitOk;
    }

    /// <summary>Sperrdatei im Arbeitsverzeichnis exklusiv öffnen (wird beim Schließen gelöscht); null, wenn ein anderer Lauf sie hält.</summary>
    static FileStream? TryLockWorkDir(string workDir)
    {
        try { return new FileStream(Path.Combine(workDir, "build.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException) { return null; }
    }

    /// <summary>Räumt Reste früherer, hart abgebrochener Läufe auf: ISOs aus der Mount-Liste aushängen, WIM_*-Hives entladen,
    /// Image-Mounts unter workDir verwerfen, /Cleanup-Wim. Wirft nie; liefert, was sich nicht aushängen ließ.</summary>
    IReadOnlyList<string> RecoverStaleState(BuildServices services, string workDir, WinImagerConfig cfg)
    {
        var left = new List<string>();
        try
        {
            var isos = services.Media?.RecoverIsoMounts() ?? 0;
            services.Servicing?.ClearOfflineHives();   // ein geladener Hive blockiert das Aushängen
            // Die ADK-Werkzeuge setzt sonst erst die Voraussetzungsprüfung; zum Aufräumen werden sie vorher gebraucht.
            if (services.Dism.Tools == null)
            {
                try { services.Dism.Tools = AdkFinder(cfg.Str("paths.adkRoot", "auto")); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.Debug($"ADK-Suche: {ex.Message}"); }
            }
            if (services.Dism.Tools == null) { _log.Warn("Windows ADK nicht gefunden - eingehängte Images früherer Läufe können nicht geprüft werden."); left.Add("(ADK fehlt)"); }
            else left.AddRange(services.Dism.RecoverMounts(workDir));
            if (isos > 0) _log.Info($"{isos} ISO(s) eines abgebrochenen Laufs ausgehängt.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"Aufräumen von Resten früherer Läufe unvollständig: {ex.Message}"); }
        return left;
    }

    static string ManifestPath(string isoFile) => Path.ChangeExtension(isoFile, ".manifest.json");
    static bool IsKind(UpdateItem u, string kind) => string.Equals(u.Kind, kind, StringComparison.OrdinalIgnoreCase);
    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    static LogLevel ParseLevel(string s) => Enum.TryParse<LogLevel>(s, true, out var l) ? l : LogLevel.Info;

    static JsonArray Arr(IEnumerable<string> items) => new(items.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());

    /// <summary>Manifest neben der ISO: Versionen, KB-Liste, Hashes. Keine Geheimnisse, keine Agent-Inhalte.</summary>
    static JsonObject BuildManifest(WinImagerConfig cfg, Context ctx, BuildServices services, IReadOnlyList<DriverModelConfig> models, FileInfo iso, string sha)
    {
        var drv = new JsonArray();
        foreach (var s in services.DriversOrThrow.Status(models)) drv.Add(new JsonObject { ["id"] = s.Id, ["infCount"] = s.InfCount, ["sizeMb"] = s.SizeMb });
        var sw = new JsonArray();
        foreach (var it in cfg.Arr("software.items").Where(i => Jx.Truthy(Jx.Get(i, "enabled"))))
        {
            var name = Jx.Str(Jx.Get(it, "name"));
            sw.Add(new JsonObject { ["name"] = name, ["installerSha256"] = ctx.Hashes.TryGetValue(name, out var h) ? h : null, ["detectService"] = Jx.Str(Jx.Get(it, "detectService")) });
        }
        var upd = new JsonArray();
        foreach (var u in ctx.Updates) upd.Add(new JsonObject { ["file"] = Path.GetFileName(u.Path), ["kind"] = u.Kind, ["kb"] = u.Kb });
        var expected = ctx.Updates.Select(u => u.ExpectedVersion).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "";
        return new JsonObject
        {
            ["built"] = DateTime.Now.ToString("s"),
            ["iso"] = new JsonObject { ["file"] = iso.Name, ["sizeBytes"] = iso.Length, ["sha256"] = sha, ["wimSplit"] = ctx.Split },
            ["image"] = new JsonObject { ["edition"] = ctx.Image?.Name, ["editionId"] = WindowsEditions.ResolveEditionId(ctx.Image, cfg.Str("source.edition")), ["sourceVersion"] = ctx.Image?.Version, ["cumulativeUpdate"] = ctx.Lcu?.ToString() ?? "", ["expectedCumulativeUpdate"] = expected },
            ["languages"] = new JsonObject { ["base"] = cfg.Str("languages.base"), ["additional"] = Arr(cfg.Strings("languages.additional")) },
            ["requireLcu"] = cfg.Bool("updates.requireLcu"),
            ["updates"] = upd,
            ["drivers"] = drv,
            ["software"] = sw,
            ["customization"] = new JsonObject
            {
                ["appsRemoved"] = ctx.AppsRemoved, ["featuresEnabled"] = Arr(cfg.Strings("features.enable")), ["featuresDisabled"] = Arr(cfg.Strings("features.disable")),
                ["capabilitiesRemoved"] = Arr(cfg.Strings("capabilities.remove")), ["capabilitiesAdded"] = Arr(cfg.Strings("capabilities.add")),
            },
            ["settings"] = ImageSettings.GetVerification(cfg),
            ["wrapper"] = new JsonObject
            {
                ["accountName"] = cfg.Str("account.name"), ["passwordSource"] = cfg.Str("account.passwordSource"), ["confirmationMode"] = cfg.Str("safety.confirmationMode"),
                ["domainJoin"] = Phase2.GetDomainJoinRuntime(cfg)["enabled"]?.GetValue<bool>() ?? false,
                ["onNoMatch"] = cfg.Str("drivers.onNoMatch"), ["cleanupMode"] = cfg.Str("account.cleanup.mode"),
                ["baseLanguage"] = cfg.Str("languages.base"), ["additionalLanguages"] = Arr(cfg.Strings("languages.additional")),
                ["timeZone"] = cfg.Str("languages.timeZone"), ["inputLocale"] = cfg.Str("languages.inputLocale"),
            },
            ["classification"] = "INTERN",
        };
    }
}
