using System.Text.Json.Nodes;
using WinImager.Core;
using WinImager.Core.Drivers;

namespace WinImager.Tests;

/// <summary>Orchestrator, StepRunner, boot.wim- und Payload-Konfiguration mit Fakes (kein Windows, kein DISM noetig).</summary>
public sealed class OrchestratorTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "winimager-orch-" + Guid.NewGuid().ToString("N"));
    public OrchestratorTests() { Directory.CreateDirectory(_tmp); }
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    // ---------- Fakes ----------

    sealed class Fakes
    {
        public readonly List<string> Events = new();
        public readonly List<string> DismCalls = new();
        public Action<string>? OnPrereq;
        public Func<string, Exception?>? FailOn;   // Ereignisname -> Ausnahme
        public Func<string, string[]?>? DismOutput;   // DISM-Aufruf -> Ausgabezeilen (null = keine); wirft = DISM-Fehler
        public string SmokeVerdict = SmokeOutcome.Passed;
        public bool Lcu = true;
        public int CatalogCalls;
        public AdkTools Tools = null!;
        public string MediaRoot = "";

        public void Hit(string name) { Events.Add(name); var ex = FailOn?.Invoke(name); if (ex != null) throw ex; }
    }

    sealed class FakePrereq : IPrerequisites
    {
        readonly Fakes _f; public FakePrereq(Fakes f) { _f = f; }
        public bool IsAdministrator() => true;
        public PrerequisiteOutcome Check(WinImagerConfig config, string root, bool smokeTestRequested)
        {
            _f.Hit("prereq"); _f.OnPrereq?.Invoke("prereq");
            return new PrerequisiteOutcome(new[] { new BuildCheckResult("OK", "Administratorrechte"), new BuildCheckResult("Warn", "Beispiel", "Detail") }, _f.Tools);
        }
    }
    sealed class FakeDetect : IIsoDetector
    {
        readonly Fakes _f; public FakeDetect(Fakes f) { _f = f; }
        public IsoDetectOutcome DetectAndApply(WinImagerConfig config, string root) { _f.Hit("detect"); return new IsoDetectOutcome(new[] { "Windows-ISO bestätigt: x" }, new[] { "Hinweis y" }); }
    }
    sealed class FakeUpdates : IUpdateSource
    {
        readonly Fakes _f; public FakeUpdates(Fakes f) { _f = f; }
        public List<UpdateItem> GetCatalogUpdates(WinImagerConfig config, string folder)
        {
            _f.CatalogCalls++; _f.Hit("catalog");
            return _f.Lcu ? new List<UpdateItem> { new(Path.Combine(folder, "windows11-kb5000001-x64.msu"), "LCU", 0, "KB5000001", "t", "26100.2000") } : new();
        }
    }
    sealed class FakeDrivers : IDriverOps
    {
        readonly Fakes _f; public FakeDrivers(Fakes f) { _f = f; }
        public DriverUpdateResult Update(IReadOnlyList<DriverModelConfig> models, bool winpeAuto) { _f.Hit("drivers.update"); return new DriverUpdateResult(new(), new(), new(), ""); }
        public IReadOnlyList<DriverModelStatus> Status(IReadOnlyList<DriverModelConfig> models) => models.Select(m => new DriverModelStatus(m.Id, m.Path, true, 3, 1)).ToList();
        public void CopyToMedia(IReadOnlyList<DriverModelConfig> models, string mediaDir) { _f.Hit("drivers.copy"); Directory.CreateDirectory(Path.Combine(mediaDir, "WinImager", "Drivers")); }
    }
    sealed class FakeMedia : IMediaOps
    {
        readonly Fakes _f; public FakeMedia(Fakes f) { _f = f; }
        public string MountIso(string isoPath) { _f.Hit("iso.mount " + Path.GetFileName(isoPath)); return _f.MediaRoot; }
        public void DismountIso(string isoPath) => _f.Events.Add("iso.dismount " + Path.GetFileName(isoPath));
        public void DismountAllIsos() => _f.Events.Add("iso.dismountAll");
        public int RecoverIsoMounts() { _f.Events.Add("iso.recover"); return 0; }
        public string? FindSourceWim(string mediaRoot) => Path.Combine(mediaRoot, "sources", "install.wim");
        public WimImageInfo GetEditionDetail(string wimPath, string edition) => new(1, edition, "", "10.0.26100.1", 26100, 0, "Professional", Array.Empty<string>());
        public void CopyMediaTree(string source, string destination)
        {
            _f.Hit("media.copy");
            Directory.CreateDirectory(Path.Combine(destination, "sources"));
            File.WriteAllText(Path.Combine(destination, "sources", "boot.wim"), "boot");
        }
        public void ExportEditionImage(string sourceWim, int index, string destinationWim) { _f.Hit("media.export"); File.WriteAllText(destinationWim, "wim"); }
    }
    sealed class FakeServicing : IServicing
    {
        readonly Fakes _f; public FakeServicing(Fakes f) { _f = f; }
        public void InstallLanguages(string mountDir, string? lpRoot, LanguageSettings settings) => _f.Hit("servicing.languages");
        public void SetFeatures(string mountDir, IReadOnlyCollection<string> enable, IReadOnlyCollection<string> disable, string source, bool removePayload, bool failOnUnknown) => _f.Hit("servicing.features");
        public void UpdateCapabilities(string mountDir, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, string source) => _f.Hit("servicing.capabilities");
        public int RemoveApps(string mountDir, IReadOnlyCollection<string> patterns) { _f.Hit("servicing.apps"); return 4; }
        public Version? InstallUpdates(string mountDir, IEnumerable<UpdateItem> items, bool resetBase, IReadOnlyCollection<string>? onlyKinds)
        { _f.Hit("servicing.updates " + string.Join(",", onlyKinds ?? Array.Empty<string>())); return new Version(10, 0, 26100, 2000); }
        public ImageSettingsResult InstallImageSettings(string mountDir, WinImagerConfig config, string root, string workDir) { _f.Hit("servicing.settings"); return new ImageSettingsResult(0, false, Array.Empty<string>()); }
        public void ClearOfflineHives() => _f.Events.Add("hives.clear");
    }
    sealed class FakeIso : IIsoBuilder
    {
        readonly Fakes _f; public FakeIso(Fakes f) { _f = f; }
        public void WriteMediaFiles(string mediaDir, WinImagerConfig config, WimImageInfo? image) => _f.Hit("iso.mediafiles");
        public bool ShouldSplitWim(long wimSizeBytes, string mode) => false;
        public int SplitInstallWim(string mediaDir, int sizeMb) => 0;
        public IReadOnlyList<string> FindOversizedFiles(string mediaDir) => Array.Empty<string>();
        public FileInfo CreateIso(AdkTools tools, string mediaDir, string isoPath, string label)
        { _f.Hit("iso.create"); Directory.CreateDirectory(Path.GetDirectoryName(isoPath)!); File.WriteAllText(isoPath, "ISO"); return new FileInfo(isoPath); }
        public void WriteManifest(string path, JsonObject data) { _f.Hit("manifest"); File.WriteAllText(path, data.ToJsonString()); }
        public void RemoveOldBuildLogs(string logRoot, int keep) => _f.Hit("logs.prune");
    }
    sealed class FakeSmoke : ISmokeTest
    {
        readonly Fakes _f; public FakeSmoke(Fakes f) { _f = f; }
        public SmokeOutcome Run(WinImagerConfig config, string isoPath, string mediaDir, AdkTools? tools, string root, string workDir, int expectedBuild)
        {
            _f.Hit("smoke " + expectedBuild);
            var failed = _f.SmokeVerdict == SmokeOutcome.Failed;
            var json = new JsonObject
            {
                ["verdict"] = _f.SmokeVerdict, ["reason"] = failed ? "Check fehlgeschlagen" : "", ["testIsoDerived"] = false, ["seconds"] = 1,
                ["checks"] = new JsonArray(new JsonObject { ["check"] = "Boot", ["result"] = failed ? "FAIL" : "PASS", ["detail"] = "d" }),
            };
            return new SmokeOutcome(_f.SmokeVerdict, failed ? "Check fehlgeschlagen" : "", json);
        }
    }

    sealed class Harness
    {
        public Fakes F = new();
        public string Root = TestSupport.RepoRoot;
        public string ConfigPath = "";
        public string Work = "", Out = "", Logs = "";
        public BuildLog Log = new();
        public BuildOrchestrator Orch = null!;
        public List<string> Console = new();
        public string LogText => File.ReadAllText(Log.LogFile!);
    }

    Harness Make(Action<JsonObject>? tweak = null, BuildOptions? options = null, string name = "t")
    {
        var h = new Harness();
        var dir = Path.Combine(_tmp, name);
        Directory.CreateDirectory(dir);
        h.Work = Path.Combine(dir, "work"); h.Out = Path.Combine(dir, "out"); h.Logs = Path.Combine(dir, "logs");
        var oc = Path.Combine(dir, "ocs");
        foreach (var c in BootWim.OcOrder)
        {
            Directory.CreateDirectory(Path.Combine(oc, "de-de"));
            File.WriteAllText(Path.Combine(oc, c + ".cab"), "");
            File.WriteAllText(Path.Combine(oc, "de-de", c + "_de-de.cab"), "");
        }
        h.F.Tools = new AdkTools(dir, Path.Combine(dir, "dism.exe"), Path.Combine(dir, "oscdimg.exe"), Path.Combine(dir, "etfs"), Path.Combine(dir, "efisys"), oc);
        h.F.MediaRoot = Path.Combine(dir, "isoRoot");
        Directory.CreateDirectory(Path.Combine(h.F.MediaRoot, "sources"));

        var cfg = new JsonObject
        {
            ["paths"] = new JsonObject { ["workDir"] = h.Work, ["outputDir"] = h.Out, ["logDir"] = h.Logs },
            ["source"] = new JsonObject { ["isoPath"] = Path.Combine(dir, "win.iso") },
            ["languages"] = new JsonObject { ["additional"] = new JsonArray("en-US"), ["lpFodIsoPath"] = Path.Combine(dir, "lp.iso") },
            ["updates"] = new JsonObject
            {
                ["folder"] = Path.Combine(dir, "updates"), ["requireLcu"] = true,
                ["catalog"] = new JsonObject { ["enabled"] = true },
            },
            ["software"] = new JsonObject { ["items"] = new JsonArray() },
            ["drivers"] = new JsonObject { ["dell"] = new JsonObject { ["winpeAuto"] = false } },
            ["logging"] = new JsonObject { ["level"] = "Debug" },
        };
        tweak?.Invoke(cfg);
        h.ConfigPath = Path.Combine(dir, "config.json");
        File.WriteAllText(h.ConfigPath, cfg.ToJsonString());

        var f = h.F;
        h.Orch = new BuildOrchestrator(options is null ? new BuildOptions(h.ConfigPath) : options with { ConfigPath = h.ConfigPath }, h.Root, h.Log, (c, ct) =>
        {
            var runner = new ProcessRunner(h.Log);
            var dism = new DismTool(h.Log, runner)
            {
                Executor = (args, activity, allowed, noLog) =>
                {
                    f.DismCalls.Add(string.Join(' ', args));
                    var dst = args.FirstOrDefault(a => a.StartsWith("/DestinationImageFile:"));
                    if (dst != null) File.WriteAllText(dst.Substring("/DestinationImageFile:".Length).Trim('"'), "wim");   // DISM erzeugt die Zieldatei
                    return new ProcResult(0, f.DismOutput?.Invoke(string.Join(' ', args)) ?? Array.Empty<string>());
                },
            };
            return new BuildServices
            {
                Log = h.Log, Runner = runner, Dism = dism,
                Prerequisites = new FakePrereq(f), IsoDetector = new FakeDetect(f), UpdateSource = new FakeUpdates(f), Drivers = new FakeDrivers(f),
                Media = new FakeMedia(f), Servicing = new FakeServicing(f), IsoBuilder = new FakeIso(f), Smoke = new FakeSmoke(f),
            };
        }, (m, l) => h.Console.Add(m)) { AdkFinder = _ => f.Tools };
        return h;
    }

    static void Go(Harness h, int expected)
    {
        var code = h.Orch.Run();
        if (code != expected) throw new Xunit.Sdk.XunitException($"Exitcode {code}, erwartet {expected}. Konsole: {string.Join(" | ", h.Console)}\n{(h.Log.LogFile != null && File.Exists(h.Log.LogFile) ? File.ReadAllText(h.Log.LogFile) : "")}");
    }

    static List<string> StepLines(string log) => log.Split('\n').Where(l => l.Contains("=== Schritt ")).Select(l => l.Substring(l.IndexOf("=== Schritt ") + 12).Trim()).ToList();

    // ---------- Orchestrator ----------

    [Fact]
    public void VollerBuild_FuehrtAlle17SchritteInOriginalReihenfolgeAus()
    {
        Assert.Equal(17, BuildOrchestrator.StepNames.Length);
        var h = Make(c => { c["apps"] = new JsonObject { ["remove"] = new JsonArray("Microsoft.Clipchamp*") }; c["settings"] = new JsonObject { ["telemetry"] = new JsonObject { ["level"] = "basic" } }; },
            new BuildOptions("x", SmokeTest: true));
        Go(h, 0);
        Assert.Empty(h.Console);
        var steps = StepLines(h.LogText);
        Assert.Equal(BuildOrchestrator.StepNames.Select((n, i) => $"{i + 1}/17: {n} ===").ToList().Where((s, i) => i != 2).ToList(), steps);  // Dell-Schritt uebersprungen
        // Reihenfolge der Dienste
        var ev = h.F.Events;
        int I(string e) => ev.FindIndex(x => x.StartsWith(e));
        Assert.True(I("prereq") < I("catalog")); Assert.True(I("catalog") < I("media.copy"));
        Assert.True(I("media.export") < I("servicing.languages")); Assert.True(I("servicing.languages") < I("servicing.features"));
        Assert.True(I("servicing.features") < I("servicing.apps")); Assert.True(I("servicing.apps") < I("servicing.updates"));
        Assert.True(I("servicing.updates") < I("servicing.settings")); Assert.True(I("servicing.settings") < I("drivers.copy"));
        Assert.True(I("drivers.copy") < I("iso.create")); Assert.True(I("iso.create") < I("manifest")); Assert.True(I("manifest") < I("smoke"));
        Assert.True(I("smoke") < I("logs.prune"));
        Assert.Contains("servicing.updates SSU,LCU,NET,Other", ev);
        Assert.Contains("servicing.updates LCU", ev);          // boot.wim
        Assert.Contains("smoke 26100", ev);
        // Mounts: Image-Mount, Commit, Rekomprimieren, boot.wim mit Index 2
        var d = h.F.DismCalls;
        Assert.Contains(d, x => x.Contains("/Mount-Image") && x.Contains("/Index:2"));
        Assert.Contains(d, x => x.Contains("/Unmount-Image") && x.Contains("/Commit"));
        Assert.Contains(d, x => x.Contains("/Export-Image") && x.Contains("/Compress:max"));
        Assert.Equal(10, d.Count(x => x.Contains("/Add-Package")));  // 5 WinPE-Komponenten + 5 Sprachvarianten
    }

    [Fact]
    public void FortschrittsdateiUndEndstatus()
    {
        var h = Make(options: new BuildOptions("x"));
        Go(h, 0);
        var p = JsonNode.Parse(File.ReadAllText(Path.Combine(h.Log.LogDir!, "progress.json")))!.AsObject();
        Assert.Equal(17, (int)p["step"]!); Assert.Equal(17, (int)p["total"]!);
        Assert.Equal("Ende", (string)p["name"]!); Assert.Equal("done", (string)p["status"]!);
        Assert.True(DateTime.TryParse((string)p["time"]!, out _));
        Assert.False(File.Exists(Path.Combine(h.Work, "abort.flag")));
        Assert.Contains("Smoke-Test", h.LogText);   // Schritt wird als uebersprungen gemeldet
        Assert.Contains("Schritt 16/17 übersprungen: Smoke-Test (Hyper-V)", h.LogText);
        Assert.Contains("Schritt 3/17 übersprungen: Treiberpakete laden/aktualisieren (Herstellerkatalog)", h.LogText);
        Assert.Contains("Schritt 7/17 übersprungen: Windows-Features, Capabilities und Apps", h.LogText);
        Assert.Contains("Schritt 9/17 übersprungen: Image-Einstellungen (Registry, Standard-Apps, Startmenü)", h.LogText);
        Assert.Contains("Build erfolgreich. Vor Einsatz auf Geräten", h.LogText);
    }

    [Fact]
    public void CheckOnly_FuehrtNurDiePruefungAus()
    {
        var h = Make(options: new BuildOptions("x", CheckOnly: true));
        Go(h, 0);
        Assert.Equal(new[] { "iso.recover", "hives.clear", "prereq" }, h.F.Events.Where(e => e != "iso.dismountAll").ToArray());   // zuerst Reste früherer Läufe aufräumen
        Assert.Contains("Prüfung erfolgreich.", h.LogText);
        for (int i = 2; i <= 17; i++) Assert.Contains($"Schritt {i}/17 übersprungen", h.LogText);
        Assert.DoesNotContain(h.F.DismCalls, x => x.Contains("/Mount-Image"));
    }

    [Fact]
    public void SkipCatalog_RuftDenKatalogNichtAuf_UndRequireLcuBrichtAb()
    {
        var h = Make(options: new BuildOptions("x", SkipCatalog: true));
        Go(h, 1);
        Assert.Equal(0, h.F.CatalogCalls);
        Assert.Contains("Kein kumulatives Update (LCU) beschafft", h.LogText);
        Assert.Contains("BUILD FEHLGESCHLAGEN", h.LogText);
        var p = JsonNode.Parse(File.ReadAllText(Path.Combine(h.Log.LogDir!, "progress.json")))!;
        Assert.Equal("failed", (string)p["status"]!); Assert.Equal(2, (int)p["step"]!);
        // Mit requireLcu=false laeuft der Build trotz fehlendem LCU durch (Warnung)
        var h2 = Make(c => c["updates"]!["requireLcu"] = false, new BuildOptions("x", SkipCatalog: true), "t2");
        Go(h2, 0);
        Assert.Contains("Kein kumulatives Update (LCU) vorhanden", h2.LogText);
    }

    [Fact]
    public void ManuelleUpdates_WerdenAufgeloestUndEntdoppelt()
    {
        var h = Make(c =>
        {
            c["updates"]!["catalog"]!["enabled"] = false;
            c["updates"]!["items"] = new JsonArray(new JsonObject { ["file"] = "b.msu", ["kind"] = "LCU" }, new JsonObject { ["file"] = "a.msu", ["kind"] = "SSU" }, new JsonObject { ["file"] = "A.MSU", ["kind"] = "SSU" });
        });
        Go(h, 0);
        Assert.Equal(0, h.F.CatalogCalls);
        var lines = h.LogText.Split('\n').Where(l => l.Contains("] Update [")).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Contains("Update [SSU] a.msu", lines[0]); Assert.Contains("Update [LCU] b.msu", lines[1]);
    }

    [Fact]
    public void Abbruchflag_StopptVorDemNaechstenSchritt_UndWirdEntfernt()
    {
        var h = Make();
        h.F.OnPrereq = _ => File.WriteAllText(Path.Combine(h.Work, "abort.flag"), "");
        Go(h, 1);
        Assert.Contains("Abbruch angefordert (vor Schritt 'Updates beschaffen').", h.LogText);
        Assert.DoesNotContain("catalog", h.F.Events);
        Assert.False(File.Exists(Path.Combine(h.Work, "abort.flag")));
        var p = JsonNode.Parse(File.ReadAllText(Path.Combine(h.Log.LogDir!, "progress.json")))!;
        Assert.Equal("Ende", (string)p["name"]!); Assert.Equal("failed", (string)p["status"]!);
    }

    [Fact]
    public void Fehler_RaeumtMountsUndIsosAuf()
    {
        var h = Make();
        h.F.FailOn = e => e == "servicing.languages" ? new InvalidOperationException("LP kaputt") : null;
        Go(h, 1);
        Assert.Contains("Schritt 'Sprachen und Features on Demand' fehlgeschlagen: LP kaputt", h.LogText);
        var d = h.F.DismCalls;
        Assert.Contains(d, x => x.Contains("/Unmount-Image") && x.Contains("/Discard"));
        Assert.Contains(d, x => x.Contains("/Cleanup-Wim"));
        Assert.Contains("hives.clear", h.F.Events);
        Assert.Contains("iso.dismountAll", h.F.Events);
        Assert.Contains("iso.dismount lp.iso", h.F.Events);   // finally im Schritt
        Assert.DoesNotContain("iso.create", h.F.Events);
    }

    [Fact]
    public void ZweiterLauf_im_selben_Arbeitsverzeichnis_wird_abgelehnt()
    {
        var h = Make();
        Directory.CreateDirectory(h.Work);
        using (new FileStream(Path.Combine(h.Work, "build.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Go(h, 1);
            Assert.Contains("läuft bereits ein anderer Build", h.LogText);
            Assert.Empty(h.F.Events);
        }
        var h2 = Make(name: "t2");
        Go(h2, 0);
        Assert.False(File.Exists(Path.Combine(h2.Work, "build.lock")));   // Sperre wird mit dem Lauf entfernt
    }

    [Fact]
    public void Recover_raeumt_nur_auf_und_baut_nicht()
    {
        var h = Make(options: new BuildOptions("x", RecoverOnly: true));
        h.F.DismOutput = a => a.Contains("/Get-MountedWimInfo") ? new[] { "Mount Dir : " + Path.Combine(h.Work, "mount"), @"Mount Dir : Q:\fremd\mount" } : null;
        Go(h, 0);
        Assert.Equal(new[] { "iso.recover", "hives.clear" }, h.F.Events.ToArray());
        Assert.Contains(h.F.DismCalls, x => x.Contains("/Unmount-Image") && x.Contains(Path.Combine(h.Work, "mount")) && x.Contains("/Discard"));
        Assert.DoesNotContain(h.F.DismCalls, x => x.Contains("fremd") && x.Contains("/Unmount-Image"));
        Assert.DoesNotContain(h.F.DismCalls, x => x.Contains("/Mount-Image") || x.Contains("/Export-Image"));
        Assert.Contains("Aufräumen abgeschlossen.", h.LogText);
    }

    [Fact]
    public void Haengender_Mount_eines_abgebrochenen_Laufs()
    {
        // wird vor dem Export ausgehängt ...
        var h = Make();
        var stale = Path.Combine(h.Work, "mount");
        h.F.DismOutput = a => a.Contains("/Get-MountedWimInfo") ? new[] { "Mount Dir : " + stale } : null;
        Go(h, 0);
        var d = h.F.DismCalls;
        var unmount = d.FindIndex(x => x.Contains("/Unmount-Image") && x.Contains(stale) && x.Contains("/Discard"));
        Assert.True(unmount >= 0 && unmount < d.FindIndex(x => x.Contains("/Export-Image")));
        // ... und lässt er sich nicht aushängen, bricht der Build vor dem Löschen des Verzeichnisses ab
        var bad = Make(name: "stuck");
        var stuck = Path.Combine(bad.Work, "mount");
        bad.F.DismOutput = a => a.Contains("/Get-MountedWimInfo") ? new[] { "Mount Dir : " + stuck }
            : a.Contains("/Unmount-Image") && a.Contains(stuck) ? throw new InvalidOperationException("DISM 0xc1420117") : null;
        Directory.CreateDirectory(stuck); File.WriteAllText(Path.Combine(stuck, "datei"), "x");
        Go(bad, 1);
        Assert.Contains("Noch eingehängt und nicht aushängbar", bad.LogText);
        Assert.True(File.Exists(Path.Combine(stuck, "datei")));
        var recover = Make(options: new BuildOptions("x", RecoverOnly: true), name: "stuck2");
        recover.F.DismOutput = bad.F.DismOutput = a => a.Contains("/Get-MountedWimInfo") ? new[] { "Mount Dir : " + Path.Combine(recover.Work, "mount") }
            : a.Contains("/Unmount-Image") ? throw new InvalidOperationException("DISM 0xc1420117") : null;
        Go(recover, 1);
        Assert.Contains("Nicht aufgeräumt", recover.LogText);
    }

    [Fact]
    public void Iso_Name_folgt_der_Edition()
    {
        var h = Make(c => c["source"]!["edition"] = "Windows 11 Enterprise", name: "ent");
        Go(h, 0);
        Assert.Matches(@"WinImager_Win11Enterprise_\d{8}-\d{4}\.iso$", h.Orch.IsoPath);
    }

    [Fact]
    public void Exitcodes_SmokeTest()
    {
        Assert.Equal(0, BuildOrchestrator.SmokeExitCode("", false));
        Assert.Equal(3, BuildOrchestrator.SmokeExitCode("", true));
        Assert.Equal(3, BuildOrchestrator.SmokeExitCode("Nicht ausgeführt", true));
        Assert.Equal(0, BuildOrchestrator.SmokeExitCode("Nicht ausgeführt", false));
        Assert.Equal(3, BuildOrchestrator.SmokeExitCode("Durchgefallen", false));
        Assert.Equal(0, BuildOrchestrator.SmokeExitCode("Bestanden", true));

        var ok = Make(options: new BuildOptions("x", SmokeTest: true), name: "ok");
        Go(ok, 0);
        Assert.Contains("Smoke-Test BESTANDEN", ok.LogText);

        var fail = Make(options: new BuildOptions("x", SmokeTest: true), name: "fail");
        fail.F.SmokeVerdict = SmokeOutcome.Failed;
        Go(fail, 3);
        Assert.Contains("SMOKE-TEST: DURCHGEFALLEN - Check fehlgeschlagen", fail.LogText);
        Assert.Contains("  FAIL: Boot d", fail.LogText);
        Assert.Contains("Exitcode 3:", fail.LogText);
        Assert.True(File.Exists(Path.ChangeExtension(fail.Orch.IsoPath!, ".smoketest.json")));
        var mf = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(fail.Orch.IsoPath!, ".manifest.json")))!;
        Assert.Equal("Durchgefallen", (string)mf["smokeTest"]!["verdict"]!);

        var notRun = Make(c => c["smokeTest"] = new JsonObject { ["enabled"] = true, ["required"] = true }, new BuildOptions("x"), "nr");
        notRun.F.SmokeVerdict = SmokeOutcome.NotRun;
        Go(notRun, 3);
    }

    [Fact]
    public void KonfigurationFehlt_OderUngueltig_Exit2_NoSmokeTestKonflikt_Exit2()
    {
        var h = Make();
        File.Delete(h.ConfigPath);
        Go(h, 2);
        Assert.Contains("Konfigurationsdatei nicht gefunden", h.Console[0]);

        var bad = Make(c => c["account"] = new JsonObject { ["name"] = "Administrator" }, name: "bad");
        Go(bad, 2);
        Assert.Equal("Konfiguration ungültig:", bad.Console[0]);
        Assert.StartsWith("  - ", bad.Console[1]);

        var conflict = Make(c => c["smokeTest"] = new JsonObject { ["enabled"] = true, ["required"] = true }, new BuildOptions("x", NoSmokeTest: true), "cf");
        Go(conflict, 2);
        Assert.Contains("smokeTest.required ist aktiv", conflict.Console[0]);
        Assert.Empty(conflict.F.Events);
    }

    [Fact]
    public void IsoErkennung_NurMitAutoDetect()
    {
        var off = Make(name: "off");
        off.Orch.Run();
        Assert.DoesNotContain("detect", off.F.Events);
        var on = Make(c => c["source"]!["autoDetect"] = true, name: "on");
        on.Orch.Run();
        Assert.Contains("detect", on.F.Events);
        Assert.Contains("ISO-Erkennung (source.autoDetect): suche Windows- und Sprach-/FoD-ISO ...", on.LogText);
        Assert.Contains("[WARN ] Hinweis y", on.LogText);
    }

    [Fact]
    public void Wrapper_UndPayload_EnthaltenKeineGeheimnisse()
    {
        var inst = Path.Combine(_tmp, "geheim-ordner"); Directory.CreateDirectory(inst);
        var setup = Path.Combine(inst, "SetupClient.exe"); File.WriteAllText(setup, "binary");
        var dat = Path.Combine(inst, "agent-init.dat"); File.WriteAllText(dat, "SECRET-CONTENT");
        var h = Make(c =>
        {
            c["software"] = new JsonObject { ["items"] = new JsonArray(new JsonObject
            {
                ["name"] = "Beispiel-Agent", ["enabled"] = true, ["installer"] = setup, ["files"] = new JsonArray(dat), ["args"] = "/S", ["type"] = "exe",
                ["successCodes"] = new JsonArray(0, 3010), ["detectService"] = "Beispiel-Agent", ["timeoutMin"] = 15, ["deleteStagingAfterInstall"] = true,
            }) };
        }, new BuildOptions("x"));
        Go(h, 0);
        var rt = File.ReadAllText(Path.Combine(h.Work, "mount_boot", "WinImager", "runtime.json"));
        Assert.DoesNotMatch("(?i)password\"|agent|SetupClient|SECRET", rt);
        Assert.Contains("random-at-install", rt);
        var pj = File.ReadAllText(Path.Combine(h.Work, "mount", "Windows", "Setup", "Scripts", "payload.json"));
        Assert.Contains("SetupClient.exe", pj);
        Assert.DoesNotContain("geheim-ordner", pj); Assert.DoesNotContain("agent-init.dat", pj); Assert.DoesNotContain("SECRET", pj);
        Assert.True(File.Exists(Path.Combine(h.Work, "mount", "Windows", "Setup", "Scripts", "Software", "01_Beispiel-Agent", "SetupClient.exe")));
        Assert.True(File.Exists(Path.Combine(h.Work, "mount", "Windows", "Setup", "Scripts", "Software", "01_Beispiel-Agent", "agent-init.dat")));
        Assert.True(File.Exists(Path.Combine(h.Work, "mount", "Windows", "Setup", "Scripts", "SetupComplete.cmd")));
        // Manifest: Hash des Installers, nie der Inhalt der Konfigdatei
        var mf = File.ReadAllText(Path.ChangeExtension(h.Orch.IsoPath!, ".manifest.json"));
        Assert.Contains("installerSha256", mf); Assert.DoesNotContain("SECRET", mf);
        Assert.Contains("\"classification\":\"INTERN\"", mf);
        Assert.Contains("Programm im Image: Beispiel-Agent (SetupClient.exe, 6 Byte, SHA-256 ", h.LogText);
        // Wrapper-Dateien und winpeshl.ini
        var tel = Path.Combine(h.Work, "mount_boot", "WinImager");
        foreach (var f in new[] { "Start-WinImagerSetup.ps1", "Start-WinImager.cmd", "unattend.template.xml", Path.Combine("lib", "Unattend.ps1"), Path.Combine("lib", "WinPE.ps1") })
            Assert.True(File.Exists(Path.Combine(tel, f)), f);
        Assert.Equal(BootWim.WinpeshlContent, File.ReadAllText(Path.Combine(h.Work, "mount_boot", "Windows", "System32", "winpeshl.ini")));
        Assert.Contains("Keine winpeshl.ini in boot.wim Index 2 gefunden", h.LogText);
        Assert.Contains("Kein WinPE-Speichertreiberpaket konfiguriert", h.LogText);
    }

    // ---------- BootWim / Payload (rein) ----------

    [Fact]
    public void RuntimeConfig_Inhalt_DomainJoinNurMitEnabledUndModeDomain()
    {
        var c = ConfigDefaults.Create();
        var j = BootWim.NewRuntimeConfig(c).ToJsonString();
        Assert.DoesNotMatch("(?i)password\"|agent|SetupClient", j);
        Assert.Contains("random-at-install", j);
        Assert.False((bool)BootWim.NewRuntimeConfig(c)["domainJoin"]!["enabled"]!);
        c.SetString("phase2.mode", "domain"); c.SetString("phase2.domain.name", "corp.example.com");
        Assert.False((bool)BootWim.NewRuntimeConfig(c)["domainJoin"]!["enabled"]!);
        c.SetBool("phase2.enabled", true);
        var rt = BootWim.NewRuntimeConfig(c);
        Assert.True((bool)rt["domainJoin"]!["enabled"]!);
        Assert.Contains("corp.example.com", rt.ToJsonString());
        Assert.DoesNotMatch("(?i)password\"|passwort|kennwort|credential", rt.ToJsonString());
        Assert.Equal(new[] { "languages", "edition", "oobe", "account", "productKey", "disk", "safety", "drivers", "domainJoin" }, rt.Select(k => k.Key));
    }

    [Fact]
    public void WinPEOcPlan_ReihenfolgeUndFehlendeDateien()
    {
        var oc = Path.Combine(_tmp, "oc"); Directory.CreateDirectory(Path.Combine(oc, "de-de"));
        File.WriteAllText(Path.Combine(oc, "WinPE-WMI.cab"), ""); File.WriteAllText(Path.Combine(oc, "de-de", "WinPE-WMI_de-de.cab"), "");
        File.WriteAllText(Path.Combine(oc, "WinPE-NetFx.cab"), "");
        var p = BootWim.GetOcPlan(oc, "de-DE");
        Assert.Equal(new[] { "WinPE-WMI", "WinPE-WMI (de-de)", "WinPE-NetFx" }, p.Plan.Select(x => x.Label));
        Assert.Equal(1 + 2 * 3, p.Missing.Count);   // NetFx-Sprache + 3 Komponenten * 2
        Assert.Contains(Path.Combine(oc, "de-de", "WinPE-NetFx_de-de.cab"), p.Missing);
    }

    [Fact]
    public void BootWim_FehlendeKomponenten_BrechenAbUndVerwerfenDenMount()
    {
        var log = new BuildLog(); var calls = new List<string>();
        var dism = new DismTool(log, new ProcessRunner(log), new AdkTools("r", "d", "o", "e", "f", "w")) { Executor = (a, _, _, _) => { calls.Add(string.Join(' ', a)); return new ProcResult(0, Array.Empty<string>()); } };
        var tools = new AdkTools(_tmp, "d", "o", "e", "f", Path.Combine(_tmp, "leer"));
        var bw = new BootWim(log, dism, new FakeServicing(new Fakes()));
        var ex = Assert.Throws<InvalidOperationException>(() => bw.Update(Path.Combine(_tmp, "boot.wim"), Path.Combine(_tmp, "mnt"), ConfigDefaults.Create(), tools, TestSupport.RepoRoot));
        Assert.StartsWith("WinPE-Komponenten fehlen im ADK-Add-on: ", ex.Message);
        Assert.Contains(calls, x => x.Contains("/Unmount-Image") && x.Contains("/Discard"));
    }

    [Fact]
    public void PayloadConfig_NurNamenUndOptionen()
    {
        var c = ConfigDefaults.Create();
        c.Set("software.items", new JsonArray(new JsonObject
        {
            ["name"] = "Beispiel-Agent", ["enabled"] = true, ["installer"] = @"C:\geheim\pfad\SetupClient.exe", ["files"] = new JsonArray(@"C:\geheim\pfad\agent-init.dat"),
            ["args"] = "/S", ["type"] = "exe", ["successCodes"] = new JsonArray(0), ["detectService"] = "Beispiel-Agent", ["timeoutMin"] = 15, ["deleteStagingAfterInstall"] = true,
        }));
        var j = Payload.NewPayloadConfig(c).ToJsonString();
        Assert.Contains("SetupClient.exe", j); Assert.DoesNotContain("geheim", j); Assert.DoesNotContain("agent-init.dat", j);
        c.SetBool("settings.power.enabled", true); c.SetString("settings.power.scheme", "balanced");
        var pc = Payload.NewPayloadConfig(c);
        Assert.Equal(3, (int)pc["version"]!);
        Assert.Single(pc["power"]!["commands"]!.AsArray());
        Assert.Equal("/setactive", (string)pc["power"]!["commands"]![0]!["args"]![0]!);
        Assert.Equal("SCHEME_BALANCED", (string)pc["power"]!["commands"]![0]!["args"]![1]!);
    }

    [Fact]
    public void Payload_FehlenderInstaller_Fehlermeldung()
    {
        var log = new BuildLog();
        var dism = new DismTool(log, new ProcessRunner(log), new AdkTools("r", "d", "o", "e", "f", "w"));
        var c = ConfigDefaults.Create();
        c.Set("software.items", new JsonArray(new JsonObject { ["name"] = "X", ["enabled"] = true, ["installer"] = Path.Combine(_tmp, "fehlt.exe"), ["type"] = "exe", ["timeoutMin"] = 5 }));
        var ex = Assert.Throws<FileNotFoundException>(() => new Payload(log, dism, new FakeServicing(new Fakes())).InstallIntoImage(Path.Combine(_tmp, "m"), c, TestSupport.RepoRoot));
        Assert.Equal("Installer fehlt für 'X': fehlt.exe", ex.Message);
    }

    [Fact]
    public void WinRe_Update_UeberspringtOhneSafeOsUndOhneWinre()
    {
        var log = new BuildLog(); log.Initialize(Path.Combine(_tmp, "l"), LogLevel.Info);
        var calls = new List<string>();
        var dism = new DismTool(log, new ProcessRunner(log), new AdkTools("r", "d", "o", "e", "f", "w")) { Executor = (a, _, _, _) => { calls.Add(string.Join(' ', a)); return new ProcResult(0, Array.Empty<string>()); } };
        var pl = new Payload(log, dism, new FakeServicing(new Fakes()));
        var mount = Path.Combine(_tmp, "img");
        pl.UpdateWinRe(mount, Path.Combine(_tmp, "re"), Array.Empty<UpdateItem>());
        var re = Path.Combine(mount, "Windows", "System32", "Recovery", "winre.wim");
        Directory.CreateDirectory(Path.GetDirectoryName(re)!); File.WriteAllText(re, "x");
        pl.UpdateWinRe(mount, Path.Combine(_tmp, "re"), Array.Empty<UpdateItem>());
        Assert.Empty(calls);
        var txt = File.ReadAllText(log.LogFile!);
        Assert.Contains("winre.wim nicht im Image - WinRE-Update übersprungen.", txt);
        Assert.Contains("Kein Safe-OS-Dynamic-Update vorhanden - WinRE bleibt unverändert.", txt);
        // mit Update: mounten, Updates, Commit, Export
        File.WriteAllText(re + ".new", "neu");   // vom Fake-DISM nicht erzeugt
        pl.UpdateWinRe(mount, Path.Combine(_tmp, "re"), new[] { new UpdateItem("a.cab", "SafeOS") });
        Assert.Contains(calls, x => x.Contains("/Mount-Image") && x.Contains("/Index:1"));
        Assert.Contains(calls, x => x.Contains("/Unmount-Image") && x.Contains("/Commit"));
        Assert.Contains(calls, x => x.Contains("/Export-Image"));
        Assert.Equal("neu", File.ReadAllText(re));
    }

    // ---------- StepRunner ----------

    [Fact]
    public void StepRunner_Fortschritt_Skip_Fehler_Abbruch()
    {
        var log = new BuildLog(); log.Initialize(Path.Combine(_tmp, "sr"), LogLevel.Info);
        var sr = new StepRunner(log) { AbortFile = Path.Combine(_tmp, "abort.flag") };
        string Progress() => File.ReadAllText(Path.Combine(log.LogDir!, "progress.json"));
        sr.Start(4);
        sr.Run("A", () => { Assert.Contains("\"status\": \"running\"", Progress()); });
        var p = JsonNode.Parse(Progress())!;
        Assert.Equal(1, (int)p["step"]!); Assert.Equal(4, (int)p["total"]!); Assert.Equal("A", (string)p["name"]!); Assert.Equal("ok", (string)p["status"]!);
        var ran = false;
        sr.Run("B", () => ran = true, enabled: false);
        Assert.False(ran); Assert.Equal("skipped", (string)JsonNode.Parse(Progress())!["status"]!); Assert.Equal(2, sr.Index);
        Assert.Throws<InvalidOperationException>(() => sr.Run("C", () => throw new InvalidOperationException("kaputt")));
        Assert.Equal("failed", (string)JsonNode.Parse(Progress())!["status"]!);
        File.WriteAllText(sr.AbortFile!, "");
        var ex = Assert.Throws<BuildAbortedException>(() => sr.Run("D", () => ran = true));
        Assert.Equal("Abbruch angefordert (vor Schritt 'D').", ex.Message);
        Assert.False(ran);
        var txt = File.ReadAllText(log.LogFile!);
        Assert.Contains("=== Schritt 1/4: A ===", txt); Assert.Contains("Schritt 2/4 übersprungen: B", txt);
        Assert.Contains("Schritt 'A' abgeschlossen in 0 s.", txt); Assert.Contains("Schritt 'C' fehlgeschlagen: kaputt", txt);
    }

    [Fact]
    public void StepRunner_OhneLogOrdner_SchreibtKeineFortschrittsdatei()
    {
        var sr = new StepRunner(new BuildLog());
        sr.Start(1);
        sr.Run("A", () => { });   // darf nicht werfen
        Assert.Equal(1, sr.Index);
    }
}
