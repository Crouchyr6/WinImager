using System.Text.Json.Nodes;
using WinImager.Core;
using WinImager.Core.Drivers;

namespace WinImager.Tests;

// Nachbildung der Pester-Faelle zu Prereq.ps1, IsoDetect.ps1, IsoBuild.ps1 und SmokeTest.ps1.

internal static class BuildFixtures
{
    public static readonly AdkTools FakeTools = new(@"C:\Kits", @"C:\Kits\dism.exe", @"C:\Kits\oscdimg.exe", @"C:\Kits\etfsboot.com", @"C:\Kits\efisys_noprompt.bin", @"C:\Kits\WinPE_OCs");

    public static IsoInfo Cand(string name, IsoKind kind, int build = 0, string date = "2026-01-01", bool edition = true, string err = "", string[]? langs = null)
        => new($@"C:\iso\{name}", name, 0, DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), kind, build, "", edition, langs ?? Array.Empty<string>(), err);

    public static string NewDetectRoot()
    {
        var r = ServicingFixtures.TempDir("det-");
        Directory.CreateDirectory(Path.Combine(r, "input", "iso"));
        Directory.CreateDirectory(Path.Combine(r, "input", "langpack"));
        return r;
    }

    public static void Rm(string dir) { try { Directory.Delete(dir, true); } catch { } }

    public static IsoDetector Detector(ServicingFixtures.Harness h)
    {
        var runner = new ProcessRunner(h.Log);
        var images = new ImageTools(h.Log, runner, h.Dism);
        return new IsoDetector(h.Log, images, new LanguageTools(h.Log, h.Dism, images, runner), h.Dism);
    }

    public static IsoBuilder Builder(ServicingFixtures.Harness h) => new(h.Log, new ProcessRunner(h.Log), h.Dism);
}

public class IsoBuildTests
{
    [Fact]
    public void WimSplitEntscheidung()
    {
        long gb = 1024L * 1024 * 1024;
        Assert.True(IsoBuilder.GetWimSplitDecision(5 * gb, "auto"));
        Assert.False(IsoBuilder.GetWimSplitDecision(3 * gb, "auto"));
        Assert.False(IsoBuilder.GetWimSplitDecision(IsoBuilder.Fat32MaxFileBytes, "auto"));
        Assert.True(IsoBuilder.GetWimSplitDecision(IsoBuilder.Fat32MaxFileBytes + 1, "auto"));
        Assert.True(IsoBuilder.GetWimSplitDecision(1 * gb, "always"));
        Assert.False(IsoBuilder.GetWimSplitDecision(9 * gb, "never"));
        Assert.Throws<ArgumentException>(() => IsoBuilder.GetWimSplitDecision(1, "vielleicht"));
    }

    [Fact]
    public void OscdimgUdfBiosUefiNopromptLabel()
    {
        var a = IsoBuilder.GetOscdimgArguments(BuildFixtures.FakeTools, @"D:\work\media", @"D:\out\x.iso", "WINIMAGER_W11");
        Assert.Contains("-udfver102", a);
        Assert.Contains("-lWINIMAGER_W11", a);
        Assert.Contains("-m", a); Assert.Contains("-o", a); Assert.Contains("-u2", a);
        Assert.Contains(@"-bootdata:2#p0,e,b""C:\Kits\etfsboot.com""#pEF,e,b""C:\Kits\efisys_noprompt.bin""", string.Join(' ', a));
        Assert.Equal(@"D:\work\media", a[^2]);
        Assert.Equal(@"D:\out\x.iso", a[^1]);
    }

    [Fact]
    public void OscdimgQuotetPfadeMitLeerzeichen()
    {
        var a = IsoBuilder.GetOscdimgArguments(BuildFixtures.FakeTools, @"D:\my work\media", @"D:\out dir\x.iso", "L");
        Assert.Equal(@"""D:\my work\media""", a[^2]);
        Assert.Equal(@"""D:\out dir\x.iso""", a[^1]);
    }

    [Fact]
    public void EiCfgJeSchluesselmodus()
    {
        Assert.Matches(@"Professional[\s\S]*Retail", IsoBuilder.NewEiCfgContent("generic-pro"));
        Assert.Contains("OEM", IsoBuilder.NewEiCfgContent("none"));
        Assert.Equal("[EditionID]\r\nProfessional\r\n[Channel]\r\nRetail\r\n[VL]\r\n0\r\n", IsoBuilder.NewEiCfgContent("generic-pro"));
        Assert.Throws<ArgumentException>(() => IsoBuilder.NewEiCfgContent("anders"));
    }

    [Fact]
    public void ArgumentQuoting()
    {
        Assert.Equal(@"""C:\a b\c""", ProcessRunner.Quote(@"C:\a b\c"));
        Assert.Equal(@"/ImageFile:C:\x\y.wim", ProcessRunner.Option("/ImageFile", @"C:\x\y.wim"));
        Assert.Equal(@"/MountDir:""C:\a b""", ProcessRunner.Option("/MountDir", @"C:\a b"));
    }

    [Fact]
    public void MedienDateienSchreibenUndAutounattendEntfernen()
    {
        var h = new ServicingFixtures.Harness(); var d = ServicingFixtures.TempDir("media-");
        try
        {
            Directory.CreateDirectory(Path.Combine(d, "sources"));
            File.WriteAllText(Path.Combine(d, "autounattend.xml"), "<x/>");
            var warned = new List<string>(); h.Log.LineWritten += (l, t) => { if (l == LogLevel.Warn) warned.Add(t); };
            var cfg = ConfigStore.Defaults(); cfg.SetString("productKey.mode", "none");
            BuildFixtures.Builder(h).WriteMediaFiles(d, cfg);
            Assert.Contains("OEM", File.ReadAllText(Path.Combine(d, "sources", "ei.cfg")));
            Assert.StartsWith("WinImager Windows 11 Pro media ", File.ReadAllText(Path.Combine(d, "WinImager", "media.marker")));
            Assert.False(File.Exists(Path.Combine(d, "autounattend.xml")));
            Assert.Contains(warned, w => w.Contains("autounattend.xml aus dem Medium entfernt"));
        }
        finally { BuildFixtures.Rm(d); }
    }

    [Fact]
    public void WimSplitRuftDismAufUndLoeschtDieWim()
    {
        var h = new ServicingFixtures.Harness(); var d = ServicingFixtures.TempDir("split-");
        try
        {
            Directory.CreateDirectory(Path.Combine(d, "sources"));
            var wim = Path.Combine(d, "sources", "install.wim"); File.WriteAllText(wim, "x");
            h.Responder = _ => { File.WriteAllText(Path.Combine(d, "sources", "install.swm"), "1"); File.WriteAllText(Path.Combine(d, "sources", "install2.swm"), "2"); return new ProcResult(0, Array.Empty<string>()); };
            Assert.Equal(2, BuildFixtures.Builder(h).SplitInstallWim(d, 3800));
            Assert.False(File.Exists(wim));
            var call = Assert.Single(h.Calls);
            Assert.Contains("/Split-Image", call); Assert.Contains("/FileSize:3800", call); Assert.Contains("/SWMFile:", call);
        }
        finally { BuildFixtures.Rm(d); }
    }

    [Fact]
    public void ZuGrosseDateienWerdenGefunden()
    {
        var d = ServicingFixtures.TempDir("big-");
        try
        {
            File.WriteAllText(Path.Combine(d, "klein.txt"), "x");
            using (var fs = new FileStream(Path.Combine(d, "gross.wim"), FileMode.Create)) fs.SetLength(IsoBuilder.Fat32MaxFileBytes + 1);
            using (var fs = new FileStream(Path.Combine(d, "genau.wim"), FileMode.Create)) fs.SetLength(IsoBuilder.Fat32MaxFileBytes);
            Assert.Equal(new[] { "gross.wim" }, IsoBuilder.FindOversizedFiles(d).Select(f => f.Name).ToArray());
        }
        finally { BuildFixtures.Rm(d); }
    }

    [Fact]
    public void AltlogsBleibenNurDieNeuesten()
    {
        var d = ServicingFixtures.TempDir("logs-");
        try
        {
            for (int i = 1; i <= 5; i++) Directory.CreateDirectory(Path.Combine(d, $"2026010{i}-000000"));
            IsoBuilder.RemoveOldBuildLogs(d, 2);
            Assert.Equal(new[] { "20260104-000000", "20260105-000000" }, Directory.GetDirectories(d).Select(Path.GetFileName).OrderBy(x => x).ToArray());
            IsoBuilder.RemoveOldBuildLogs(Path.Combine(d, "gibt-es-nicht"));   // wirft nicht
        }
        finally { BuildFixtures.Rm(d); }
    }

    [Fact]
    public void ManifestWirdAlsJsonGeschrieben()
    {
        var f = TestSupport.TempFile();
        try
        {
            IsoBuilder.WriteBuildManifest(f, new JsonObject { ["iso"] = new JsonObject { ["file"] = "a.iso" }, ["text"] = "Größe <ok>" });
            var o = JsonNode.Parse(File.ReadAllText(f))!;
            Assert.Equal("a.iso", (string?)o["iso"]!["file"]);
            Assert.Equal("Größe <ok>", (string?)o["text"]);
        }
        finally { File.Delete(f); }
    }

    // ---- NewIso mit einem Shell-Skript als oscdimg-Attrappe (nur Linux/macOS) ----

    static AdkTools ScriptTools(string dir, string scriptBody)
    {
        var osc = Path.Combine(dir, "oscdimg"); File.WriteAllText(osc, "#!/bin/sh\n" + scriptBody + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(osc, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var et = Path.Combine(dir, "etfsboot.com"); var ef = Path.Combine(dir, "efisys_noprompt.bin"); File.WriteAllText(et, "x"); File.WriteAllText(ef, "x");
        return new AdkTools(dir, "dism.exe", osc, et, ef, dir);
    }

    [Fact]
    public void NewIsoErzeugtDieIsoUeberOscdimg()
    {
        if (OperatingSystem.IsWindows()) return;
        var h = new ServicingFixtures.Harness(); var d = ServicingFixtures.TempDir("iso-");
        try
        {
            var tools = ScriptTools(d, "for a; do last=\"$a\"; done\necho \"$@\" > \"$last.args\"\n: > \"$last\"");
            var media = Path.Combine(d, "media"); Directory.CreateDirectory(media);
            var iso = Path.Combine(d, "out", "neu.iso"); Directory.CreateDirectory(Path.GetDirectoryName(iso)!); File.WriteAllText(iso, "alt");
            var fi = BuildFixtures.Builder(h).NewIso(tools, media, iso, "WINIMAGER_W11");
            Assert.Equal(0, fi.Length);   // alte Datei wurde ersetzt
            Assert.Contains("-udfver102", File.ReadAllText(iso + ".args"));
            Assert.Contains("-lWINIMAGER_W11", File.ReadAllText(iso + ".args"));
        }
        finally { BuildFixtures.Rm(d); }
    }

    [Fact]
    public void NewIsoMeldetFehlendeAdkDateiUndFehlendeIso()
    {
        if (OperatingSystem.IsWindows()) return;
        var h = new ServicingFixtures.Harness(); var d = ServicingFixtures.TempDir("iso2-");
        try
        {
            var tools = ScriptTools(d, "exit 0");   // erzeugt keine ISO
            var ex = Assert.Throws<InvalidOperationException>(() => BuildFixtures.Builder(h).NewIso(tools, d, Path.Combine(d, "x.iso"), "L"));
            Assert.Equal("ISO wurde nicht erzeugt.", ex.Message);
            File.Delete(tools.Etfsboot);
            var ex2 = Assert.Throws<InvalidOperationException>(() => BuildFixtures.Builder(h).NewIso(tools, d, Path.Combine(d, "x.iso"), "L"));
            Assert.StartsWith("ADK-Datei fehlt:", ex2.Message);
        }
        finally { BuildFixtures.Rm(d); }
    }
}

public class IsoDetectTests
{
    static IsoInfo C(string n, IsoKind k, int b = 0, string d = "2026-01-01", bool e = true, string err = "", string[]? l = null) => BuildFixtures.Cand(n, k, b, d, e, err, l);

    [Fact]
    public void ErkenntDieArtAmInhaltNichtAmDateinamen()
    {
        Assert.Equal(IsoKind.Windows, IsoDetector.GetKind(new[] { @"boot\bcd", @"sources\install.wim", "setup.exe" }));
        Assert.Equal(IsoKind.Windows, IsoDetector.GetKind(new[] { "sources/install.ESD" }));
        Assert.Equal(IsoKind.Windows, IsoDetector.GetKind(new[] { @"sources\install.swm" }));
        Assert.Equal(IsoKind.LanguagePack, IsoDetector.GetKind(new[] { @"LanguagesAndOptionalFeatures\Microsoft-Windows-Client-Language-Pack_x64_de-de.cab" }));
        Assert.Equal(IsoKind.Windows, IsoDetector.GetKind(new[] { @"sources\install.wim", @"x\Microsoft-Windows-Client-Language-Pack_x64_de-de.cab" }));
        Assert.Equal(IsoKind.Unknown, IsoDetector.GetKind(new[] { "readme.txt", "tool.cab" }));
        Assert.Equal(IsoKind.Unknown, IsoDetector.GetKind(Array.Empty<string>()));
    }

    [Fact]
    public void WaehltJeArtDieIsoHoechsterBuildMitEditionUndSprachIsoMitPassendemBuild()
    {
        var r = IsoDetector.SelectBest(new[]
        {
            C("old.iso", IsoKind.Windows, 26100), C("new.iso", IsoKind.Windows, 26200), C("andere-edition.iso", IsoKind.Windows, 26300, e: false),
            C("lp-alt.iso", IsoKind.LanguagePack, 26100), C("lp-passt.iso", IsoKind.LanguagePack, 26200, "2025-01-01"), C("x.iso", IsoKind.Unknown)
        });
        Assert.Equal("new.iso", r.Windows!.Name);
        Assert.Equal("lp-passt.iso", r.LanguagePack!.Name);
        Assert.Contains("andere-edition.iso", string.Join(' ', r.Warnings));
        Assert.Contains("gewünschte Edition nicht enthalten", string.Join(' ', r.Warnings));
    }

    [Fact]
    public void BeiGleichstandGewinntDieNeuesteDateiOhneTrefferBleibtEsLeer()
    {
        var r = IsoDetector.SelectBest(new[] { C("a.iso", IsoKind.Windows, 26200, "2026-01-01"), C("b.iso", IsoKind.Windows, 26200, "2026-03-01") });
        Assert.Equal("b.iso", r.Windows!.Name);
        Assert.Contains("Mehrere", string.Join(' ', r.Warnings));
        var none = IsoDetector.SelectBest(Array.Empty<IsoInfo>());
        Assert.Null(none.Windows); Assert.Null(none.LanguagePack);
    }

    [Fact]
    public void WarntWennDieSprachIsoNichtZumBuildPasst()
    {
        var r = IsoDetector.SelectBest(new[] { C("w.iso", IsoKind.Windows, 26200), C("lp.iso", IsoKind.LanguagePack, 26100) });
        Assert.Equal("lp.iso", r.LanguagePack!.Name);
        Assert.Contains("passendem Build", string.Join(' ', r.Warnings));
    }

    [Fact]
    public void WindowsIsoAndererSpracheWirdNichtGewaehlt()
    {
        var en = C("en.iso", IsoKind.Windows, 26300, l: new[] { "en-US" });
        var de = C("de.iso", IsoKind.Windows, 26200, l: new[] { "de-DE" });
        var r = IsoDetector.SelectBest(new[] { en, de }, "de-DE");
        Assert.Equal("de.iso", r.Windows!.Name);
        Assert.Contains("en.iso", string.Join(' ', r.Warnings));
        Assert.Null(IsoDetector.SelectBest(new[] { en }, "de-DE").Windows);
        Assert.Equal("unbekannt.iso", IsoDetector.SelectBest(new[] { en, C("unbekannt.iso", IsoKind.Windows, 26200) }, "de-DE").Windows!.Name);   // unbekannte Sprache bleibt zulaessig
        Assert.Equal("en.iso", IsoDetector.SelectBest(new[] { en }).Windows!.Name);   // ohne Basissprache keine Pruefung
    }

    [Fact]
    public void PfadeFuerDieKonfigurationRelativMitSchraegstrich()
    {
        var root = Path.Combine(Path.GetTempPath(), "proj");
        Assert.Equal("input/iso/a.iso", IsoDetector.ToConfigPath(Path.Combine(root, "input", "iso", "a.iso"), root));
        var outside = Path.Combine(Path.GetTempPath(), "anderswo", "b.iso");
        Assert.Equal(Path.GetFullPath(outside), IsoDetector.ToConfigPath(outside, root));
    }

    [Fact]
    public void ProbeDateilisteWindowsUeberInstallWimSprachMediumUeberCabs()
    {
        var d = ServicingFixtures.TempDir("probe-");
        try
        {
            var w = Path.Combine(d, "win"); var l = Path.Combine(d, "lp", "LanguagesAndOptionalFeatures");
            Directory.CreateDirectory(Path.Combine(w, "sources")); Directory.CreateDirectory(l);
            File.WriteAllText(Path.Combine(w, "sources", "install.wim"), "x"); File.WriteAllText(Path.Combine(w, "a.cab"), "x");
            File.WriteAllText(Path.Combine(l, "Microsoft-Windows-Client-Language-Pack_x64_de-de.cab"), "x");
            var pw = IsoDetector.GetProbeFiles(w);
            Assert.Equal(new[] { @"sources\install.wim" }, pw);
            Assert.Equal(IsoKind.Windows, IsoDetector.GetKind(pw));
            var pl = IsoDetector.GetProbeFiles(Path.Combine(d, "lp"));
            Assert.Equal(new[] { @"LanguagesAndOptionalFeatures\Microsoft-Windows-Client-Language-Pack_x64_de-de.cab" }, pl);
            Assert.Equal(IsoKind.LanguagePack, IsoDetector.GetKind(pl));
        }
        finally { BuildFixtures.Rm(d); }
    }

    [Fact]
    public void SuchordnerStandardNurVorhandeneEigeneErsetzenDenStandard()
    {
        var root = BuildFixtures.NewDetectRoot();
        try
        {
            var c = ConfigStore.Defaults();
            Assert.Equal(2, IsoDetector.GetSearchFolders(c, root).Count);
            Directory.Delete(Path.Combine(root, "input", "langpack"));
            Assert.Single(IsoDetector.GetSearchFolders(c, root));
            var extra = Path.Combine(root, "meine-isos"); Directory.CreateDirectory(extra);
            c.SetStrings("source.autoDetectFolders", new[] { extra });
            var f = IsoDetector.GetSearchFolders(c, root);
            Assert.Contains(Path.GetFullPath(extra), f);
            Assert.DoesNotContain(Path.Combine(root, "input", "langpack"), f);
        }
        finally { BuildFixtures.Rm(root); }
    }

    static IsoInfo Provider(string p, string e, string a)
    {
        var n = Path.GetFileName(p);
        var kind = n.StartsWith("win") ? IsoKind.Windows : n.StartsWith("sprachen") ? IsoKind.LanguagePack : IsoKind.Unknown;
        return new IsoInfo(p, n, 0, new DateTime(2026, 1, 1), kind, n == "win-alt.iso" ? 26100 : 26200, "", true, new[] { "de-DE", "en-US" });
    }

    [Fact]
    public void EndeZuEndeErkenntUebernimmtNurGefundeneArtenUndAendertSonstNichts()
    {
        var root = BuildFixtures.NewDetectRoot();
        try
        {
            var iso = Path.Combine(root, "input", "iso"); var lp = Path.Combine(root, "input", "langpack");
            foreach (var n in new[] { "win-alt.iso", "win-neu.iso", "egal.iso" }) File.WriteAllText(Path.Combine(iso, n), "x");
            File.WriteAllText(Path.Combine(lp, "sprachen.iso"), "x"); File.WriteAllText(Path.Combine(iso, "notiz.txt"), "x");
            var det = BuildFixtures.Detector(new ServicingFixtures.Harness());
            var c = ConfigStore.Defaults();
            var r = det.Detect(c, root, Provider);
            Assert.Equal(4, r.Candidates.Count);
            Assert.Equal("win-neu.iso", r.Windows!.Name);
            Assert.Contains("egal.iso", string.Join(' ', r.Warnings));
            var msg = IsoDetector.SetDetectedPaths(c, r, root);
            Assert.Equal("input/iso/win-neu.iso", c.Str("source.isoPath"));
            Assert.Equal("input/langpack/sprachen.iso", c.Str("languages.lpFodIsoPath"));
            Assert.Equal(2, msg.Count);
            Assert.StartsWith("Windows-ISO übernommen: input/iso/win-neu.iso (Build 26200)", msg[0]);
            Assert.Equal(3, msg.Count + 1);
            // zweiter Lauf mit gleicher Konfiguration: bestaetigt
            Assert.StartsWith("Windows-ISO bestätigt", IsoDetector.SetDetectedPaths(c, r, root)[0]);
            // ohne Sprach-ISO bleibt der konfigurierte Pfad
            File.Delete(Path.Combine(lp, "sprachen.iso"));
            var c2 = ConfigStore.Defaults();
            var r2 = det.Detect(c2, root, Provider);
            Assert.Single(IsoDetector.SetDetectedPaths(c2, r2, root));
            Assert.Equal(ConfigStore.Defaults().Str("languages.lpFodIsoPath"), c2.Str("languages.lpFodIsoPath"));
            Assert.Contains("Keine Sprach-/FoD-ISO gefunden", string.Join(' ', r2.Warnings));
        }
        finally { BuildFixtures.Rm(root); }
    }

    [Fact]
    public void UnlesbareIsoBrichtDieErkennungNichtAbSondernWirdGemeldet()
    {
        var root = BuildFixtures.NewDetectRoot();
        try
        {
            File.WriteAllText(Path.Combine(root, "input", "iso", "kaputt.iso"), "x");
            var r = BuildFixtures.Detector(new ServicingFixtures.Harness()).Detect(ConfigStore.Defaults(), root, (p, e, a) => throw new InvalidOperationException("Mount fehlgeschlagen"));
            Assert.Null(r.Windows);
            var w = string.Join(' ', r.Warnings);
            Assert.Contains("kaputt.iso", w); Assert.Contains("Mount fehlgeschlagen", w);
        }
        finally { BuildFixtures.Rm(root); }
    }

    [Fact]
    public void AdkWerkzeugeOhneAdkFalseMitGesetztenWerkzeugenTrue()
    {
        var h = new ServicingFixtures.Harness(); var det = BuildFixtures.Detector(h);
        var c = ConfigStore.Defaults();
        h.Dism.Tools = null; det.AdkFinder = _ => null;
        Assert.False(det.InitializeTools(c));
        h.Dism.Tools = BuildFixtures.FakeTools;
        Assert.True(det.InitializeTools(c));
        h.Dism.Tools = null; det.AdkFinder = _ => BuildFixtures.FakeTools;
        Assert.True(det.InitializeTools(c));
        Assert.Same(BuildFixtures.FakeTools, h.Dism.Tools);
    }

    [Fact]
    public void OhneAdkWarntDieErkennungMitStandardLeser()
    {
        var root = BuildFixtures.NewDetectRoot();
        try
        {
            var h = new ServicingFixtures.Harness(); h.Dism.Tools = null;
            var det = BuildFixtures.Detector(h); det.AdkFinder = _ => null;
            var r = det.Detect(ConfigStore.Defaults(), root);
            Assert.Contains("Windows-ADK nicht gefunden", string.Join(' ', r.Warnings));
        }
        finally { BuildFixtures.Rm(root); }
    }
}

sealed class FakeHost : IHostEnvironment
{
    public bool Admin = true; public long? Free = 100L * 1024 * 1024 * 1024; public Version? Ps = new(5, 1);
    public bool IsAdministrator() => Admin;
    public long? FreeBytes(string path) => Free;
    public Version? PowerShellVersion() => Ps;
}

sealed class FakeHyperV : IHyperV
{
    public HyperVHostStatus Host = new(true, Array.Empty<string>());
    public Func<HyperVTestRequest, HyperVRunResult>? OnRun;
    public List<HyperVTestRequest> Requests = new();
    public HyperVHostStatus CheckHost() => Host;
    public HyperVRunResult RunTest(HyperVTestRequest request, CancellationToken ct = default) { Requests.Add(request); return OnRun!(request); }
}

public class PrerequisitesTests
{
    [Fact]
    public void VersionsvergleichDismImageUndPlatzpruefung()
    {
        Assert.True(Prerequisites.TestDismCompatible(new Version("10.0.26200.1"), 26200));
        Assert.False(Prerequisites.TestDismCompatible(new Version("10.0.26100.1"), 26200));
        Assert.False(Prerequisites.TestDismCompatible(null, 26200));
        Assert.True(Prerequisites.TestFreeSpace(70L << 30, 60));
        Assert.False(Prerequisites.TestFreeSpace(10L << 30, 60));
        Assert.True(Prerequisites.TestFreeSpace(60L << 30, 60));
    }

    sealed class Env : IDisposable
    {
        public ServicingFixtures.Harness H = new();
        public FakeHost Host = new(); public FakeHyperV HyperV = new();
        public string Root = ServicingFixtures.TempDir("prq-");
        public Prerequisites P;
        public Env(bool adk = true)
        {
            H.Dism.Tools = null;
            var runner = new ProcessRunner(H.Log); var images = new ImageTools(H.Log, runner, H.Dism);
            P = new Prerequisites(H.Log, H.Dism, images, new LanguageTools(H.Log, H.Dism, images, runner), Host, HyperV,
                models => models.Select(m => new DriverModelStatus(m.Id, Path.Combine(Root, "drv", m.Path), Directory.Exists(Path.Combine(Root, "drv", m.Path)), 0, 0)).ToList())
            {
                AdkFinder = _ => adk ? BuildFixtures.FakeTools : null,
                DismVersionReader = _ => new Version("10.0.26200.1"),
                Exists = p => p.StartsWith(@"C:\Kits") ? !p.EndsWith("efisys_noprompt.bin") && !p.EndsWith("WinPE_OCs") : ServicingUtil_Exists(p)
            };
        }
        static bool ServicingUtil_Exists(string p) => File.Exists(p) || Directory.Exists(p);
        public WinImagerConfig Cfg()
        {
            var c = ConfigStore.Defaults();
            c.SetString("paths.workDir", Path.Combine(Root, "work")); c.SetString("paths.outputDir", Path.Combine(Root, "out"));
            return c;
        }
        public void Dispose() => BuildFixtures.Rm(Root);
    }

    [Fact]
    public void OhneAdkEndetDieListeNachDemAdkEintrag()
    {
        using var e = new Env(adk: false); e.Host.Admin = false;
        var r = e.P.Test(e.Cfg(), e.Root);
        Assert.Equal(new[] { "ps", "admin", "adk" }, r.Select(x => x.Id).ToArray());
        Assert.Equal(PrereqStatus.Fail, r[1].Status); Assert.Equal("Bitte als Administrator starten.", r[1].Detail);
        Assert.Equal(PrereqStatus.Fail, r[2].Status); Assert.StartsWith("ADK nicht gefunden.", r[2].Detail);
    }

    [Fact]
    public void FehlendeAdkDateienUndPowerShellVersion()
    {
        using var e = new Env(); e.Host.Ps = new Version(5, 0);
        var r = e.P.Test(e.Cfg(), e.Root, skipImageChecks: true);
        Assert.Equal(PrereqStatus.Fail, r.First(x => x.Id == "ps").Status);
        var adk = r.First(x => x.Id == "adk");
        Assert.Equal(PrereqStatus.Fail, adk.Status); Assert.Equal("Fehlende Dateien: efisys_noprompt.bin", adk.Detail);
        Assert.Equal(PrereqStatus.Fail, r.First(x => x.Id == "adkpe").Status);   // WinPE_OCs existiert in der Attrappe nicht
    }

    [Fact]
    public void PlatzpruefungOkFailUndUncWarnung()
    {
        using var e = new Env(); var c = e.Cfg();
        var r = e.P.Test(c, e.Root, skipImageChecks: true);
        Assert.All(r.Where(x => x.Id.StartsWith("space-")), x => Assert.Equal(PrereqStatus.OK, x.Status));
        Assert.EndsWith("GB frei", r.First(x => x.Id == "space-Arbeitsverzeichnis").Detail);
        e.Host.Free = 10L << 30;
        var f = e.P.Test(c, e.Root, skipImageChecks: true).First(x => x.Id == "space-Ausgabeverzeichnis");
        Assert.Equal(PrereqStatus.Fail, f.Status); Assert.EndsWith("benötigt 60 GB", f.Detail);
        e.Host.Free = null;
        var w = e.P.Test(c, e.Root, skipImageChecks: true).First(x => x.Id == "space-Arbeitsverzeichnis");
        Assert.Equal(PrereqStatus.Warn, w.Status); Assert.Contains("UNC", w.Detail);
    }

    [Fact]
    public void VerwaisteMountsWerdenAlsWarnungGemeldet()
    {
        using var e = new Env();
        e.H.Responder = l => new ProcResult(0, new[] { "Mount Dir : C:\\x" });
        Assert.Equal(PrereqStatus.Warn, e.P.Test(e.Cfg(), e.Root, true).First(x => x.Id == "mounts").Status);
        e.H.Responder = l => new ProcResult(0, new[] { "Es gibt keine Images." });
        Assert.Equal(PrereqStatus.OK, e.P.Test(e.Cfg(), e.Root, true).First(x => x.Id == "mounts").Status);
        e.H.Responder = l => throw new InvalidOperationException("dism kaputt");
        var m = e.P.Test(e.Cfg(), e.Root, true).First(x => x.Id == "mounts");
        Assert.Equal(PrereqStatus.Warn, m.Status); Assert.Equal("dism kaputt", m.Detail);
    }

    [Fact]
    public void IsoSprachIsoUpdatesTreiberProgrammeUndEinstellungsdateien()
    {
        using var e = new Env(); var c = e.Cfg();
        c.SetStrings("languages.additional", new[] { "en-US" });   // Zusatzsprache -> Sprach-ISO wird gebraucht
        // Quell-ISO / Sprach-ISO fehlen
        var r = e.P.Test(c, e.Root, skipImageChecks: true);
        Assert.Equal(PrereqStatus.Fail, r.First(x => x.Id == "iso").Status); Assert.StartsWith("Nicht gefunden: ", r.First(x => x.Id == "iso").Detail);
        Assert.Equal(PrereqStatus.Fail, r.First(x => x.Id == "lp").Status);
        var iso = Path.Combine(e.Root, "w.iso"); var lp = Path.Combine(e.Root, "l.iso"); File.WriteAllText(iso, "x"); File.WriteAllText(lp, "x");
        c.SetString("source.isoPath", iso); c.SetString("languages.lpFodIsoPath", lp);
        r = e.P.Test(c, e.Root, skipImageChecks: true);
        Assert.Equal("vorhanden (Inhalt nicht geprüft)", r.First(x => x.Id == "iso").Detail);
        Assert.Equal(PrereqStatus.OK, r.First(x => x.Id == "lp").Status);
        // Updates: Katalog an (Standard) -> OK; aus ohne Eintraege -> Warn; manuell fehlend -> Fail + Anzahl
        Assert.Equal(PrereqStatus.OK, r.First(x => x.Id == "upd").Status);
        c.SetBool("updates.catalog.enabled", false);
        Assert.Equal(PrereqStatus.Warn, e.P.Test(c, e.Root, true).First(x => x.Id == "upd").Status);
        c.Set("updates.items", new JsonArray(new JsonObject { ["file"] = "kb1.msu" }));
        var upd = e.P.Test(c, e.Root, true).Where(x => x.Id == "upd").ToList();
        Assert.Equal(2, upd.Count); Assert.Equal("Update kb1.msu", upd[0].Name); Assert.Equal("Datei fehlt.", upd[0].Detail); Assert.Equal("1 manuelle Datei(en)", upd[1].Detail);
        // Treiber: keine Modelle = Warn; Ordner fehlt = Fail; Dell-Auto = Warn
        r = e.P.Test(c, e.Root, true);
        Assert.Equal("Keine Modelle konfiguriert.", r.First(x => x.Id == "drv").Detail);
        c.Set("drivers.models", new JsonArray(new JsonObject { ["id"] = "m1", ["match"] = new JsonArray("X"), ["path"] = "m1" }));
        Assert.Equal(PrereqStatus.Fail, e.P.Test(c, e.Root, true).First(x => x.Id == "drv").Status);
        c.Set("drivers.models", new JsonArray(new JsonObject { ["id"] = "m1", ["match"] = new JsonArray("X"), ["path"] = "m1", ["dellSystemId"] = "0A1B" }));
        c.SetBool("drivers.dell.autoUpdate", true);
        Assert.Equal(PrereqStatus.Warn, e.P.Test(c, e.Root, true).First(x => x.Id == "drv").Status);
        Directory.CreateDirectory(Path.Combine(e.Root, "drv", "m1"));
        var empty = e.P.Test(c, e.Root, true).First(x => x.Id == "drv");
        Assert.Equal(PrereqStatus.Fail, empty.Status); Assert.StartsWith("Keine .inf-Dateien", empty.Detail);
        // WinPE-Treiber: winpeAuto Standard = OK; Pack fehlt = Fail; beides aus = Warn
        Assert.Equal(PrereqStatus.OK, r.First(x => x.Id == "drv-pe").Status);
        c.SetString("drivers.winpeStoragePack", Path.Combine(e.Root, "gibtsnicht"));
        Assert.Equal(PrereqStatus.Fail, e.P.Test(c, e.Root, true).First(x => x.Id == "drv-pe").Status);
        c.SetString("drivers.winpeStoragePack", ""); c.SetBool("drivers.dell.winpeAuto", false);
        Assert.Equal(PrereqStatus.Warn, e.P.Test(c, e.Root, true).First(x => x.Id == "drv-pe").Status);
        // Programme: nur Name und Dateiname im Detail (kein Pfad)
        var sw = e.P.Test(c, e.Root, true).Where(x => x.Id == "sw").ToList();
        Assert.Equal(2, sw.Count);
        Assert.All(sw, x => { Assert.Equal(PrereqStatus.Fail, x.Status); Assert.DoesNotContain("input", x.Detail); });
        Assert.Equal("Fehlt: SetupClient.exe", sw[0].Detail);
        c.Set("software.items", new JsonArray());
        Assert.Equal(PrereqStatus.Warn, e.P.Test(c, e.Root, true).First(x => x.Id == "sw").Status);
        // NetFx3 und Einstellungsdateien
        c.SetStrings("features.enable", new[] { "NetFx3" });
        Assert.Contains(e.P.Test(c, e.Root, true), x => x.Id == "netfx3");
        var xml = Path.Combine(e.Root, "a.xml"); File.WriteAllText(xml, "<a/>");
        var json = Path.Combine(e.Root, "l.json"); File.WriteAllText(json, "{ kaputt");
        c.SetString("settings.defaultApps.associationsFile", xml); c.SetString("settings.startMenu.layoutFile", json); c.SetString("settings.startMenu.taskbarLayoutFile", Path.Combine(e.Root, "nix.xml"));
        r = e.P.Test(c, e.Root, true);
        Assert.Equal(PrereqStatus.OK, r.First(x => x.Id == "set-da").Status);
        Assert.Equal(PrereqStatus.Fail, r.First(x => x.Id == "set-sm").Status); Assert.Contains("ist kein gültiges JSON", r.First(x => x.Id == "set-sm").Detail);
        Assert.Equal("Fehlt: nix.xml", r.First(x => x.Id == "set-tb").Detail);
        File.WriteAllText(xml, "<a>"); 
        Assert.Contains("ist kein gültiges XML", e.P.Test(c, e.Root, true).First(x => x.Id == "set-da").Detail);
    }

    [Fact]
    public void ImageChecksOhneWindowsSchlagenMitMeldungFehlUndDismountetNicht()
    {
        if (OperatingSystem.IsWindows()) return;   // unter Windows wuerde wirklich eingehaengt
        using var e = new Env(); var c = e.Cfg();
        var iso = Path.Combine(e.Root, "w.iso"); File.WriteAllText(iso, "x"); c.SetString("source.isoPath", iso);
        var r = e.P.Test(c, e.Root).First(x => x.Id == "iso");
        Assert.Equal(PrereqStatus.Fail, r.Status); Assert.Contains("nur unter Windows", r.Detail);
    }

    [Fact]
    public void SmokeTestVoraussetzungHyperVRequiredWarnOderFail()
    {
        using var e = new Env(); var c = e.Cfg();
        Assert.DoesNotContain(e.P.Test(c, e.Root, true), x => x.Id == "smoke");
        e.HyperV.Host = new HyperVHostStatus(false, new[] { "kein Windows-Host", "keine Administratorrechte" });
        var w = e.P.Test(c, e.Root, true, smokeTestRequested: true).First(x => x.Id == "smoke");
        Assert.Equal(PrereqStatus.Warn, w.Status);
        Assert.Equal("Nicht möglich: kein Windows-Host; keine Administratorrechte - der Test wird übersprungen.", w.Detail);
        c.SetBool("smokeTest.enabled", true); c.SetBool("smokeTest.required", true);
        var f = e.P.Test(c, e.Root, true).First(x => x.Id == "smoke");
        Assert.Equal(PrereqStatus.Fail, f.Status); Assert.EndsWith("(smokeTest.required ist aktiv).", f.Detail);
        e.HyperV.Host = new HyperVHostStatus(true, Array.Empty<string>());
        Assert.Equal("Hyper-V verfügbar.", e.P.Test(c, e.Root, true).First(x => x.Id == "smoke").Detail);
    }
}

public class SmokeTestTests
{
    static SmokeCheck P(string n = "a") => new(n, "PASS", "");
    static SmokeCheck F(string n = "b") => new(n, "FAIL", "x");

    [Fact]
    public void UrteilNurWennAllePassUndMindestensEineExistiert()
    {
        Assert.Equal("Nicht ausgeführt", SmokeTester.GetVerdict(Array.Empty<SmokeCheck>()));
        Assert.Equal("Nicht ausgeführt", SmokeTester.GetVerdict(null));
        Assert.Equal("Bestanden", SmokeTester.GetVerdict(new[] { P(), P() }));
        Assert.Equal("Durchgefallen", SmokeTester.GetVerdict(new[] { P(), F() }));
        Assert.Equal("Durchgefallen", SmokeTester.GetVerdict(new[] { new SmokeCheck("s", "SKIP") }));
    }

    [Fact]
    public void ExitcodeDreiBeiDurchgefallenUndNichtAusgefuehrtPlusRequired()
    {
        Assert.Equal(0, SmokeTester.GetExitCode("Bestanden", true));
        Assert.Equal(3, SmokeTester.GetExitCode("Durchgefallen", false));
        Assert.Equal(3, SmokeTester.GetExitCode("Nicht ausgeführt", true));
        Assert.Equal(0, SmokeTester.GetExitCode("Nicht ausgeführt", false));
        Assert.Equal(3, SmokeTester.GetExitCode("", true));
        Assert.Equal(0, SmokeTester.GetExitCode("", false));
    }

    [Fact]
    public void TestIsoRuntimeJsonUndManifestAendernNurBestaetigungUndPasswortquelle()
    {
        var orig = """{"safety":{"confirmationMode":"type-serial-suffix"},"account":{"name":"X","passwordSource":"random-at-install"},"languages":{"base":"de-DE"},"disk":{"efiMb":260}}""";
        var mod = JsonNode.Parse(SmokeTester.ToSmokeRuntimeJson(orig))!;
        Assert.Equal("type-word", (string?)mod["safety"]!["confirmationMode"]);
        Assert.Equal("prompt-at-install", (string?)mod["account"]!["passwordSource"]);
        Assert.Equal("X", (string?)mod["account"]!["name"]); Assert.Equal("de-DE", (string?)mod["languages"]!["base"]); Assert.Equal(260, (int?)mod["disk"]!["efiMb"]);
        Assert.Null(mod["domainJoin"]);
        var mf = JsonNode.Parse(SmokeTester.ToSmokeManifest("""{"wrapper":{"confirmationMode":"type-serial-suffix","passwordSource":"random-at-install","accountName":"X"},"iso":{"file":"a.iso"}}"""))!;
        Assert.Equal("type-word", (string?)mf["wrapper"]!["confirmationMode"]); Assert.Equal("X", (string?)mf["wrapper"]!["accountName"]);
        Assert.True((bool?)mf["smokeTestIso"]);
        Assert.Null(mf["wrapper"]!["domainJoin"]);
    }

    [Fact]
    public void TestIsoDomaenenJoinWirdAbgeschaltetUndMachtDieProduktivIsoUntestbar()
    {
        var c = ConfigStore.Defaults(); c.SetBool("phase2.enabled", true); c.SetString("phase2.mode", "domain"); c.SetString("phase2.domain.name", "corp.example.com");
        var rt = new JsonObject { ["safety"] = new JsonObject { ["confirmationMode"] = "type-serial-suffix" }, ["domainJoin"] = Phase2.GetDomainJoinRuntime(c) };
        Assert.True((bool?)rt["domainJoin"]!["enabled"]);
        Assert.False((bool?)JsonNode.Parse(SmokeTester.ToSmokeRuntimeJson(rt.ToJsonString()))!["domainJoin"]!["enabled"]);
        var mf = JsonNode.Parse(SmokeTester.ToSmokeManifest("""{"wrapper":{"confirmationMode":"a","passwordSource":"b","domainJoin":true}}"""))!;
        Assert.False((bool?)mf["wrapper"]!["domainJoin"]);
        c.SetString("safety.confirmationMode", "type-word"); c.SetString("account.passwordSource", "prompt-at-install");
        Assert.False(SmokeTester.IsEligible(c));   // mit Join nicht direkt testbar
    }

    [Fact]
    public void TestIsoEignungDerProduktivIso()
    {
        var c = ConfigStore.Defaults();
        Assert.False(SmokeTester.IsEligible(c));
        c.SetString("safety.confirmationMode", "type-word"); c.SetString("account.passwordSource", "prompt-at-install");
        Assert.True(SmokeTester.IsEligible(c));
    }

    [Fact]
    public void MedienbaumSpiegelHardlinksAusserBootWimDieEchtKopiertWird()
    {
        var d = ServicingFixtures.TempDir("lnk-");
        try
        {
            var src = Path.Combine(d, "media"); Directory.CreateDirectory(Path.Combine(src, "sources")); Directory.CreateDirectory(Path.Combine(src, "boot"));
            File.WriteAllText(Path.Combine(src, "sources", "boot.wim"), "ORIGINAL"); File.WriteAllText(Path.Combine(src, "sources", "install.wim"), "INSTALL"); File.WriteAllText(Path.Combine(src, "boot", "bcd"), "BCD");
            var dst = Path.Combine(d, "copy");
            var t = new SmokeTester(new BuildLog(), new ServicingFixtures.Harness().Dism, null!, new FakeHyperV());
            var linked = t.CopyMediaTreeLinked(src, dst, new[] { "sources/boot.wim" });
            Assert.Equal("INSTALL", File.ReadAllText(Path.Combine(dst, "sources", "install.wim")));
            Assert.Equal("BCD", File.ReadAllText(Path.Combine(dst, "boot", "bcd")));
            Assert.DoesNotContain(@"sources\boot.wim", linked);
            Assert.Contains(@"sources\install.wim", linked);   // Hardlinks klappen im Temp-Verzeichnis
            File.WriteAllText(Path.Combine(dst, "sources", "boot.wim"), "GEÄNDERT");
            Assert.Equal("ORIGINAL", File.ReadAllText(Path.Combine(src, "sources", "boot.wim")));
        }
        finally { BuildFixtures.Rm(d); }
    }

    sealed class NoLinker : IHardLinker { public bool TryCreate(string l, string e) => false; }

    [Fact]
    public void MedienbaumSpiegelKopiertWennHardlinkNichtMoeglich()
    {
        var d = ServicingFixtures.TempDir("lnk2-");
        try
        {
            var src = Path.Combine(d, "m"); Directory.CreateDirectory(src); File.WriteAllText(Path.Combine(src, "a.txt"), "A");
            var t = new SmokeTester(new BuildLog(), new ServicingFixtures.Harness().Dism, null!, new FakeHyperV(), new NoLinker());
            Assert.Empty(t.CopyMediaTreeLinked(src, Path.Combine(d, "c")));
            Assert.Equal("A", File.ReadAllText(Path.Combine(d, "c", "a.txt")));
        }
        finally { BuildFixtures.Rm(d); }
    }

    [Fact]
    public void AuswertungDerImageEinstellungenSollIstVergleich()
    {
        var exp = JsonNode.Parse("""{"registry":[{"key":"HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\DataCollection","name":"AllowTelemetry","value":1,"source":"telemetry.level"},{"key":"HKLM:\\SOFTWARE\\X","name":"Y","value":0,"source":"privacy.z"}],"powerSchemeGuid":"381b4222-f694-41f0-9685-ff5bb260df2e","startMenuFiles":["LayoutModification.json"],"bitlockerPrepare":true}""")!;
        var dc = @"HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection";
        var act = new SmokeActualState(new[] { new SmokeRegistryValue(dc, "AllowTelemetry", true, 1), new SmokeRegistryValue(@"HKLM:\SOFTWARE\X", "Y", false, null) },
            "8C5E7FDA-E8BF-4A96-9A85-A6E23A8C635C", Array.Empty<string>(), false);
        var r = SmokeTester.GetSettingsChecks(exp, act);
        Assert.Equal(5, r.Count);
        Assert.Single(r, x => x.Result == "PASS");
        Assert.Equal("Wert fehlt", r.First(x => x.Check!.Contains("privacy.z")).Detail);
        Assert.Equal("Einstellung telemetry.level: Policies\\Microsoft\\Windows\\DataCollection\\AllowTelemetry", r[0].Check);
        Assert.Equal("FAIL", r.First(x => x.Check == "Energieschema aktiv").Result);
        var act2 = new SmokeActualState(new[] { new SmokeRegistryValue(dc, "AllowTelemetry", true, "1"), new SmokeRegistryValue(@"HKLM:\SOFTWARE\X", "Y", true, 0) },
            "381B4222-F694-41F0-9685-FF5BB260DF2E", new[] { "LayoutModification.json" }, true);
        Assert.Equal("Bestanden", SmokeTester.GetVerdict(SmokeTester.GetSettingsChecks(exp, act2)));
        var wrong = SmokeTester.GetSettingsChecks(exp, act2 with { Registry = new[] { new SmokeRegistryValue(dc, "AllowTelemetry", true, 3), act2.Registry[1] } });
        Assert.Equal("erwartet '1', ist '3'", wrong[0].Detail);
    }

    [Fact]
    public void AuswertungPostsetupStatusProgrammeEnergieFehlendeDatei()
    {
        var st = JsonNode.Parse("""{"finished":"2026-01-01T00:00:00","software":[{"name":"Beispiel-Agent","status":"installed","exitCode":0}],"power":{"planned":2,"ok":2,"failed":0}}""")!;
        var exp = JsonNode.Parse("""{"powerCommands":2}""");
        var r = SmokeTester.GetPostSetupStatusChecks(st, new[] { "Beispiel-Agent" }, exp);
        Assert.Equal("Bestanden", SmokeTester.GetVerdict(r));
        var st2 = JsonNode.Parse("""{"finished":"x","software":[{"name":"Beispiel-Agent","status":"failed","exitCode":1}],"power":{"planned":2,"ok":1,"failed":1}}""")!;
        var r2 = SmokeTester.GetPostSetupStatusChecks(st2, new[] { "Beispiel-Agent" }, exp);
        Assert.Equal(2, r2.Count(x => x.Result == "FAIL"));
        Assert.Equal("failed, Exit 1", r2.First(x => x.Check!.StartsWith("Programm")).Detail);
        var r3 = SmokeTester.GetPostSetupStatusChecks(null);
        Assert.Single(r3); Assert.Equal("FAIL", r3[0].Result);
        // Fund 2: leere/Null-Softwareliste erzeugt keinen Scheincheck
        var empty = JsonNode.Parse("""{"finished":"x","software":[],"power":null}""")!;
        foreach (var sw in new IEnumerable<string?>?[] { null, Array.Empty<string?>(), new string?[] { null } })
        {
            var r4 = SmokeTester.GetPostSetupStatusChecks(empty, sw);
            Assert.Single(r4); Assert.Equal("Bestanden", SmokeTester.GetVerdict(r4));
        }
    }

    // ---- Orchestrierung ----

    sealed class Env : IDisposable
    {
        public string Wd = ServicingFixtures.TempDir("sm-");
        public FakeHyperV HyperV = new();
        public ServicingFixtures.Harness H = new();
        public SmokeTester T;
        public WinImagerConfig Cfg = ConfigStore.Defaults();
        public Env(bool eligible = true)
        {
            if (eligible) { Cfg.SetString("safety.confirmationMode", "type-word"); Cfg.SetString("account.passwordSource", "prompt-at-install"); }
            T = new SmokeTester(H.Log, H.Dism, BuildFixtures.Builder(H), HyperV);
        }
        public SmokeResult Run(int build = 0, string? media = null) => T.Run(Cfg, Path.Combine(Wd, "x.iso"), media ?? Path.Combine(Wd, "media"), null, Wd, Wd, build);
        public void Dispose() => BuildFixtures.Rm(Wd);
    }

    static HyperVRunResult Write(HyperVTestRequest q, string json, int exit, params string[] output) { File.WriteAllText(q.ResultPath, json); return new HyperVRunResult(exit, output); }

    [Fact]
    public void OhneHyperVNichtAusgefuehrtMitGrundMitErgebnisdateiUrteilFehlerWerfenNicht()
    {
        using var e = new Env();
        e.HyperV.Host = new HyperVHostStatus(false, new[] { "kein Windows-Host" });
        var r = e.Run();
        Assert.Equal("Nicht ausgeführt", r.Verdict); Assert.Equal("Hyper-V-Test nicht möglich: kein Windows-Host", r.Reason);
        Assert.Empty(e.HyperV.Requests);

        e.HyperV.Host = new HyperVHostStatus(true, Array.Empty<string>());
        e.HyperV.OnRun = q => Write(q, """[{"Check":"a","Result":"PASS","Detail":""},{"Check":"b","Result":"FAIL","Detail":"x"}]""", 1);
        var r2 = e.Run(26200);
        Assert.Equal("Durchgefallen", r2.Verdict); Assert.Equal(2, r2.Checks.Count); Assert.False(r2.TestIsoDerived);
        var q = e.HyperV.Requests[0];
        Assert.Equal(26200, q.ExpectedBuild); Assert.Equal(Path.Combine(e.Wd, "x.iso"), q.IsoPath);
        Assert.Equal(Path.Combine(e.Wd, "tests", "Test-HyperV.ps1"), q.ScriptPath);
        Assert.Equal(8, q.MemoryGB); Assert.Equal(100, q.DiskGB); Assert.Equal(4, q.CpuCount); Assert.Equal(120, q.InstallTimeoutMin);

        e.HyperV.OnRun = _ => new HyperVRunResult(1, new[] { "Hyper-V nicht verfügbar" });
        var r3 = e.Run();
        Assert.Equal("Nicht ausgeführt", r3.Verdict); Assert.Contains("kein Ergebnis", r3.Reason); Assert.Contains("Hyper-V nicht verfügbar", r3.Reason);

        e.HyperV.OnRun = _ => throw new InvalidOperationException("Absturz");
        Assert.Contains("Absturz", e.Run().Reason);
    }

    [Fact]
    public void ProduktivKonfigurationOhneMedienbaumKannKeineTestIsoAbleiten()
    {
        using var e = new Env(eligible: false);
        var r = e.Run();
        Assert.Equal("Nicht ausgeführt", r.Verdict); Assert.Contains("Medienbaum", r.Reason);
    }

    [Fact]
    public void ExitEinsMitNurPassIstNieBestandenLeereErgebnisdateiIstNichtAusgefuehrt()
    {
        using var e = new Env();
        e.HyperV.OnRun = q => Write(q, """[{"Check":"Installation abgeschlossen","Result":"PASS","Detail":""}]""", 1);
        var r = e.Run();
        Assert.Equal("Durchgefallen", r.Verdict); Assert.Contains("unvollständig", r.Reason);

        e.HyperV.OnRun = q => Write(q, "[]", 1, "Hyper-V-Modul fehlt");
        var r2 = e.Run();
        Assert.Equal("Nicht ausgeführt", r2.Verdict); Assert.Matches("keine Prüfungen.*Hyper-V-Modul fehlt", r2.Reason);

        e.HyperV.OnRun = q => Write(q, """[{"Check":"a","Result":"PASS","Detail":""}]""", 0);
        Assert.Equal("Bestanden", e.Run().Verdict);
        e.HyperV.OnRun = q => Write(q, """{"Check":"a","Result":"PASS"}""", 0);   // einzelnes Objekt wird toleriert
        Assert.Equal("Bestanden", e.Run().Verdict);
    }

    [Fact]
    public void GeheimnisseAusDerAusgabeLandenGeschwaerztImGrund()
    {
        using var e = new Env();
        e.HyperV.OnRun = _ => new HyperVRunResult(1, new[] { "Fehler password=Geheim123 bei Anmeldung" });
        var r = e.Run();
        Assert.DoesNotContain("Geheim123", r.Reason); Assert.Contains("password=***", r.Reason);
    }

    [Fact]
    public void ErgebnisJsonFuerDenBuild()
    {
        var j = SmokeTester.ToJson(new SmokeResult { Verdict = "Bestanden", Seconds = 5, Checks = { new SmokeCheck("a", "PASS", "") } });
        Assert.Equal("Bestanden", (string?)j["verdict"]); Assert.Equal("a", (string?)j["checks"]![0]!["check"]); Assert.Equal(5, (int?)j["seconds"]);
    }

    [Fact]
    public void HyperVArgumenteEntsprechenDemPowerShellAufruf()
    {
        var a = PowerShellHyperV.BuildArguments(new HyperVTestRequest(@"C:\p r\tests\Test-HyperV.ps1", @"C:\o\x.iso", @"C:\w\r.json", 8, 100, 4, 120, "Extern", 26200, true));
        Assert.Equal(new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", @"""C:\p r\tests\Test-HyperV.ps1""", "-IsoPath", @"C:\o\x.iso", "-ResultPath", @"C:\w\r.json",
            "-MemoryGB", "8", "-DiskGB", "100", "-CpuCount", "4", "-InstallTimeoutMin", "120", "-SwitchName", "Extern", "-ExpectedBuild", "26200", "-KeepVm" }, a);
        var b = PowerShellHyperV.BuildArguments(new HyperVTestRequest("s.ps1", "i.iso", "r.json", 1, 2, 3, 4));
        Assert.DoesNotContain("-SwitchName", b); Assert.DoesNotContain("-ExpectedBuild", b); Assert.DoesNotContain("-KeepVm", b);
    }

    [Fact]
    public void PowerShellHyperVUnterLinuxKeinWindowsHost()
    {
        if (OperatingSystem.IsWindows()) return;
        var h = new ServicingFixtures.Harness();
        var s = new PowerShellHyperV(new ProcessRunner(h.Log), new FakeHost()).CheckHost();
        Assert.False(s.Available); Assert.Equal(new[] { "kein Windows-Host" }, s.Reasons);
    }

    // ---- Test-ISO ableiten (DISM und oscdimg als Attrappen, nur Linux/macOS) ----

    [Fact]
    public void TestIsoWirdAusKopierterBootWimAbgeleitetProduktivDateiBleibtUnberuehrt()
    {
        if (OperatingSystem.IsWindows()) return;
        using var e = new Env(eligible: false);
        var media = Path.Combine(e.Wd, "media"); Directory.CreateDirectory(Path.Combine(media, "sources"));
        var prodBoot = Path.Combine(media, "sources", "boot.wim"); File.WriteAllText(prodBoot, "BOOT");
        File.WriteAllText(Path.Combine(media, "sources", "install.wim"), "INSTALL");
        var prodIso = Path.Combine(e.Wd, "x.iso"); File.WriteAllText(prodIso, "iso");
        File.WriteAllText(Path.Combine(e.Wd, "x.manifest.json"), """{"wrapper":{"confirmationMode":"type-serial-suffix","passwordSource":"random-at-install"},"iso":{"file":"x.iso"}}""");
        var runtime = """{"safety":{"confirmationMode":"type-serial-suffix"},"account":{"passwordSource":"random-at-install"}}""";
        string? committedRuntime = null; string? mountDir = null; string? bootAtMount = null;
        e.H.Responder = line =>
        {
            var m = System.Text.RegularExpressions.Regex.Match(line, @"/MountDir:(\S+)");
            if (line.Contains("/Mount-Image")) { mountDir = m.Groups[1].Value; bootAtMount = Path.GetDirectoryName(mountDir)!; Directory.CreateDirectory(Path.Combine(mountDir, "WinImager")); File.WriteAllText(Path.Combine(mountDir, "WinImager", "runtime.json"), runtime); }
            if (line.Contains("/Unmount-Image") && line.Contains("/Commit")) committedRuntime = File.ReadAllText(Path.Combine(mountDir!, "WinImager", "runtime.json"));
            return new ProcResult(0, Array.Empty<string>());
        };
        var tools = new AdkTools(e.Wd, "dism.exe", Path.Combine(e.Wd, "oscdimg"), Path.Combine(e.Wd, "etfs"), Path.Combine(e.Wd, "efi"), e.Wd);
        File.WriteAllText(tools.Oscdimg, "#!/bin/sh\nfor a; do last=\"$a\"; done\n: > \"$last\"\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tools.Oscdimg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(tools.Etfsboot, "x"); File.WriteAllText(tools.EfisysNP, "x");
        e.HyperV.OnRun = q =>
        {
            Assert.EndsWith("WinImager_SMOKETEST.iso", q.IsoPath); Assert.True(File.Exists(q.IsoPath));
            Assert.Contains("\"smokeTestIso\": true", File.ReadAllText(Path.ChangeExtension(q.IsoPath, ".manifest.json")));
            return Write(q, """[{"Check":"a","Result":"PASS","Detail":""}]""", 0);
        };
        var r = e.T.Run(e.Cfg, prodIso, media, tools, e.Wd, e.Wd);
        Assert.Equal("Bestanden", r.Verdict); Assert.True(r.TestIsoDerived);
        Assert.Contains("type-word", committedRuntime); Assert.Contains("prompt-at-install", committedRuntime);
        Assert.Equal("BOOT", File.ReadAllText(prodBoot));                       // Produktiv-boot.wim unveraendert
        Assert.Equal("iso", File.ReadAllText(prodIso));
        Assert.False(Directory.Exists(Path.Combine(e.Wd, "smoke")));            // aufgeraeumt
        Assert.Empty(e.H.Dism.TrackedMounts);
    }

    [Fact]
    public void FehlendeRuntimeJsonVerwirftDenMountUndMeldetNichtAusgefuehrt()
    {
        if (OperatingSystem.IsWindows()) return;
        using var e = new Env(eligible: false);
        var media = Path.Combine(e.Wd, "media"); Directory.CreateDirectory(Path.Combine(media, "sources")); File.WriteAllText(Path.Combine(media, "sources", "boot.wim"), "B");
        var calls = new List<string>(); e.H.Responder = l => { calls.Add(l); return new ProcResult(0, Array.Empty<string>()); };
        var tools = new AdkTools(e.Wd, "dism.exe", "o", "e", "f", e.Wd);
        var r = e.T.Run(e.Cfg, Path.Combine(e.Wd, "x.iso"), media, tools, e.Wd, e.Wd);
        Assert.Equal("Nicht ausgeführt", r.Verdict); Assert.Contains("runtime.json fehlt", r.Reason);
        Assert.Contains(calls, c => c.Contains("/Unmount-Image") && c.Contains("/Discard"));
        Assert.False(Directory.Exists(Path.Combine(e.Wd, "smoke")));
    }
}
