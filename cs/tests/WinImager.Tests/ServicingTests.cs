using System.Security.Cryptography;
using WinImager.Core;

namespace WinImager.Tests;

internal static class ServicingFixtures
{
    public static string Dir
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "tests", "fixtures"))) d = d.Parent;
            if (d == null) throw new DirectoryNotFoundException("tests/fixtures nicht gefunden");
            return Path.Combine(d.FullName, "tests", "fixtures");
        }
    }
    public static string File(string name) => Path.Combine(Dir, name);

    public static string TempDir(string prefix)
    {
        var p = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(p);
        return p;
    }

    public sealed class Harness
    {
        public BuildLog Log = new();
        public List<string> Calls = new();
        public List<int[]> Allowed = new();
        public Func<string, ProcResult>? Responder;
        public DismTool Dism;
        public Harness()
        {
            Dism = new DismTool(Log, new ProcessRunner(Log), new AdkTools("adk", "dism.exe", "", "", "", ""))
            {
                Executor = (args, activity, allowed, noLog) =>
                {
                    var line = string.Join(' ', args);
                    Calls.Add(line); Allowed.Add(allowed);
                    return Responder?.Invoke(line) ?? new ProcResult(0, Array.Empty<string>());
                }
            };
        }
    }
}

public class DismParserTests
{
    [Fact]
    public void ParstWimInfoUndFindetProExaktNichtProN()
    {
        var lines = new[] { "Index : 1", "Name : Windows 11 Home", "Size : 18,000,000,000 bytes", "Version : 10.0.26200",
            "", "Index : 5", "Name : Windows 11 Pro", "Description : Windows 11 Pro", "Size : 20,123,456,789 bytes", "Version : 10.0.26200",
            "", "Index : 6", "Name : Windows 11 Pro N", "Version : 10.0.26200" };
        var imgs = DismTool.ParseWimInfo(lines);
        Assert.Equal(3, imgs.Count);
        var pro = ImageTools.FindEditionIndex(imgs, "Windows 11 Pro");
        Assert.Equal(5, pro.Index);
        Assert.Equal(26200, pro.Build);
        Assert.Equal(20123456789L, pro.Size);
        var ex = Assert.Throws<InvalidOperationException>(() => ImageTools.FindEditionIndex(imgs, "Windows 11 Enterprise"));
        Assert.Contains("nicht im Image", ex.Message);
        Assert.Contains("[5] Windows 11 Pro", ex.Message);
    }

    [Fact]
    public void LiestBasisspracheUndPaketversion()
    {
        Assert.Equal("de-DE", DismTool.ParseIntl(new[] { "Default system UI language : de-DE", "x" }));
        Assert.Equal(new Version("10.0.26200.1"), DismTool.ParsePackageInfo(new[] { "Package Identity : Microsoft-Windows-Client-Language-Pack~31bf3856ad364e35~amd64~de-DE~10.0.26200.1" }));
        Assert.Null(DismTool.ParseIntl(new[] { "nix" }));
    }

    [Fact]
    public void PaketBuildMatch()
    {
        Assert.False(LanguageTools.TestPackageBuildMatch(new Version("10.0.26100.1"), 26200));
        Assert.True(LanguageTools.TestPackageBuildMatch(new Version("10.0.26200.1"), 26200));
        Assert.False(LanguageTools.TestPackageBuildMatch(null, 26200));
    }

    [Fact]
    public void MumVersionAusAssemblyIdentity()
    {
        var mum = "<?xml version=\"1.0\"?><assembly><assemblyIdentity name=\"Package_for_X\" version=\"10.0.26200.9711\" language=\"neutral\"/></assembly>";
        Assert.Equal(new Version("10.0.26200.9711"), LanguageTools.ConvertFromMumVersion(mum));
        Assert.Null(LanguageTools.ConvertFromMumVersion("<x/>"));
    }

    [Fact]
    public void WimInfoSammeltEditionUndSprachen()
    {
        var d = DismTool.ParseWimInfo(new[] { "Deployment Image Servicing and Management tool", "Version: 10.0.26100.1", "", "Index : 5", "Name : Windows 11 Pro", "Size : 1 bytes",
            "Version : 10.0.26200", "Edition : Professional", "Languages :", "        de-DE (Default)" });
        Assert.Single(d);
        Assert.Equal("Professional", d[0].Edition);
        Assert.Equal(new[] { "de-DE" }, d[0].Languages);
    }
}

public class UpdatesTests
{
    [Fact]
    public void ReihenfolgeSsuLcuCheckpointNetSafeOsOther()
    {
        var items = new[]
        {
            new UpdateItem(@"x\windows11.0-kb5127648-x64.msu", "LCU"), new UpdateItem(@"x\ndp-kb5127690.msu", "NET"),
            new UpdateItem(@"x\windows11.0-kb5043080-x64.msu", "LCU"), new UpdateItem(@"x\other.msu", "Other"), new UpdateItem(@"x\ssu-kb5000001.msu", "SSU"),
        };
        var o = UpdateInstaller.GetUpdateOrder(items).Select(i => ServicingUtil_Leaf(i.Path)).ToList();
        Assert.Contains("ssu", o[0]);
        Assert.Contains("kb5043080", o[1]);
        Assert.Contains("kb5127648", o[2]);
        Assert.Contains("ndp", o[3]);
        Assert.Equal("other.msu", o[4]);
    }
    static string ServicingUtil_Leaf(string p) => p.Split('\\', '/')[^1];

    [Fact]
    public void FindetHoechsteRollupFixVersion()
    {
        var lines = new[] { "Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.1.1.0", "State : Installed", "",
            "Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~26200.9711.1.9", "State : Installed", "",
            "Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~26200.9999.1.0", "State : Superseded" };
        Assert.Equal(new Version("26200.9711.1.9"), DismTool.GetRollupFixVersion(DismTool.ParsePackages(lines)));
    }

    [Fact]
    public void TestLcuEffective()
    {
        Assert.True(UpdateInstaller.TestLcuEffective(new("26200.6584.1.5"), new("26200.9711.1.9"), new("26200.9711")));
        Assert.False(UpdateInstaller.TestLcuEffective(new("26200.6584.1.5"), new("26200.6584.1.5"), new("26200.9711")));
        Assert.False(UpdateInstaller.TestLcuEffective(new("26200.6584.1.5"), new("26200.6584.1.5"), null));
        Assert.False(UpdateInstaller.TestLcuEffective(null, null, null));
        Assert.True(UpdateInstaller.TestLcuEffective(null, new("1.2.3.4"), null));
    }

    [Fact]
    public void AddPackageTolerateNotApplicableLaeuftOhneUeberlauf()
    {
        var h = new ServicingFixtures.Harness { Responder = _ => new ProcResult(-2146498530, Array.Empty<string>()) };
        var r = h.Dism.AddPackage(@"C:\m", @"C:\u\a.msu", tolerateNotApplicable: true);
        Assert.Equal(-2146498530, r.ExitCode);
        Assert.Equal(new[] { 0, 3010, -2146498530 }, h.Allowed[0]);
        Assert.Equal(0x800F081E, unchecked((uint)-2146498530));
    }

    [Fact]
    public void AddPackageOhneToleranzErlaubtNur0Und3010()
    {
        var h = new ServicingFixtures.Harness();
        h.Dism.AddPackage(@"C:\m", @"C:\u\a.msu");
        Assert.Equal(new[] { 0, 3010 }, h.Allowed[0]);
        Assert.Contains("/English", h.Calls[0]);
        Assert.Contains("/Add-Package /PackagePath:", h.Calls[0]);
    }

    static ServicingFixtures.Harness LcuHarness(string before, string after, int addExit = 0)
    {
        int n = 0;
        var h = new ServicingFixtures.Harness();
        h.Responder = line =>
        {
            if (line.Contains("/Get-Packages"))
            {
                n++;
                var v = n == 1 ? before : after;
                return new ProcResult(0, new[] { $"Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~{v}", "State : Installed" });
            }
            return new ProcResult(line.Contains("/Add-Package") ? addExit : 0, Array.Empty<string>());
        };
        return h;
    }

    [Fact]
    public void InstallUpdatesLcuWirksamGibtNeueVersionZurueck()
    {
        var h = LcuHarness("26200.6584.1.5", "26200.9711.1.9");
        var inst = new UpdateInstaller(h.Log, h.Dism);
        var v = inst.Install(@"C:\m", new[] { new UpdateItem(@"C:\u\windows11.0-kb5127648-x64.msu", "LCU", ExpectedVersion: "26200.9711") });
        Assert.Equal(new Version("26200.9711.1.9"), v);
        Assert.Contains(h.Calls, c => c.Contains("/Cleanup-Image /StartComponentCleanup /ResetBase"));
    }

    [Fact]
    public void InstallUpdatesNichtAnwendbaresLcuBrichtAb()
    {
        var h = LcuHarness("26200.6584.1.5", "26200.6584.1.5", -2146498530);
        var inst = new UpdateInstaller(h.Log, h.Dism);
        var ex = Assert.Throws<InvalidOperationException>(() => inst.Install(@"C:\m", new[] { new UpdateItem(@"C:\u\windows11.0-kb5127648-x64.msu", "LCU", ExpectedVersion: "26200.9711") }));
        Assert.Contains("nicht wirksam", ex.Message);
    }

    [Fact]
    public void InstallUpdatesPaketversion26100BeiBuild26300Wirksam()
    {
        var h = LcuHarness("26100.9711.1.30", "26100.9974.1.23");
        var inst = new UpdateInstaller(h.Log, h.Dism);
        var v = inst.Install(@"C:\m", new[] { new UpdateItem(@"C:\u\windows11.0-kb5132061-x64.msu", "LCU", ExpectedVersion: "26300.9974") });
        Assert.Equal(new Version("26100.9974.1.23"), v);
    }

    [Fact]
    public void InstallUpdatesOhneEintraegeWarntUndGibtNullZurueck()
    {
        var h = new ServicingFixtures.Harness();
        Assert.Null(new UpdateInstaller(h.Log, h.Dism).Install(@"C:\m", Array.Empty<UpdateItem>()));
        Assert.Empty(h.Calls);
    }

    [Fact]
    public void InstallUpdatesOnlyKindsUndSkipCleanup()
    {
        var h = LcuHarness("26200.1.1.1", "26200.1.1.1");
        var inst = new UpdateInstaller(h.Log, h.Dism);
        inst.Install(@"C:\m", new[] { new UpdateItem(@"x\ndp-kb5127690.msu", "NET"), new UpdateItem(@"x\other.msu", "Other") }, onlyKinds: new[] { "NET" }, skipCleanup: true);
        Assert.Single(h.Calls, c => c.Contains("/Add-Package"));
        Assert.DoesNotContain(h.Calls, c => c.Contains("/Cleanup-Image"));
    }
}

public class DismImageToolsTests
{
    [Fact]
    public void WimImageDetailLiestBuildAusDetailabfrage()
    {
        var h = new ServicingFixtures.Harness
        {
            Responder = _ => new ProcResult(0, new[] { "Deployment Image Servicing and Management tool", "Version: 10.0.26100.1", "", @"Details for image : D:\sources\install.wim", "",
                "Index : 5", "Name : Windows 11 Pro", "Description : Windows 11 Pro", "Size : 20,123,456,789 bytes", "WIM Bootable : No", "Architecture : x64",
                "Version : 10.0.26200", "ServicePack Build : 6584", "Edition : Professional", "Languages :", "        de-DE (Default)" })
        };
        var tools = new ImageTools(h.Log, new ProcessRunner(h.Log), h.Dism);
        var d = tools.GetWimImageDetail(@"D:\sources\install.wim", 5);
        Assert.Equal(26200, d.Build);
        Assert.Equal("Professional", d.Edition);
        Assert.Contains("/Index:5", h.Calls[0]);
    }

    [Fact]
    public void WimImageDetailBrichtAbOhneVersion()
    {
        var h = new ServicingFixtures.Harness { Responder = _ => new ProcResult(0, new[] { "Index : 5", "Name : Windows 11 Pro", "Size : 1 bytes" }) };
        var tools = new ImageTools(h.Log, new ProcessRunner(h.Log), h.Dism);
        var ex = Assert.Throws<InvalidOperationException>(() => tools.GetWimImageDetail("x.wim", 5));
        Assert.Contains("nicht ermittelbar", ex.Message);
    }

    [Fact]
    public void ExportUndRobocopyArgumente()
    {
        var h = new ServicingFixtures.Harness();
        var tools = new ImageTools(h.Log, new ProcessRunner(h.Log), h.Dism);
        tools.ExportEditionImage(@"C:\s\install.wim", 5, @"C:\d d\pro.wim");
        Assert.Contains("/Export-Image /SourceImageFile:C:\\s\\install.wim /SourceIndex:5 /DestinationImageFile:\"C:\\d d\\pro.wim\" /Compress:max /CheckIntegrity", h.Calls[0]);
        // Wegwerf-WIM fürs Inventar: schnell und ohne Prüfung
        tools.ExportEditionImage(@"C:\s\install.esd", 5, @"C:\t\inv.wim", temporary: true);
        Assert.Contains("/Compress:fast", h.Calls[1]);
        Assert.DoesNotContain("/CheckIntegrity", h.Calls[1]);
        Assert.Equal(@"""C:\a b""", ImageTools.BuildRobocopyArgs(@"C:\a b\", @"D:\x\")[0]);
        Assert.Equal(@"D:\x", ImageTools.BuildRobocopyArgs(@"C:\a b\", @"D:\x\")[1]);
        Assert.Contains("install.esd", ImageTools.BuildRobocopyArgs("a", "b"));
    }

    [Fact]
    public void QuotingPfadMitLeerzeichenUndEndBackslash() => Assert.Equal("\"C:\\a b\\\\\"", ProcessRunner.Quote(@"C:\a b\"));

    [Fact]
    public void MountWimVerfolgtMountsUndVerweigertNichtLeeresVerzeichnis()
    {
        var h = new ServicingFixtures.Harness();
        var dir = ServicingFixtures.TempDir("mnt-");
        try
        {
            h.Dism.MountWim("x.wim", 5, dir, readOnly: true);
            Assert.Contains("/Mount-Image /ImageFile:x.wim /Index:5 /MountDir:" + dir + " /ReadOnly", h.Calls[0]);
            Assert.Equal(new[] { dir }, h.Dism.TrackedMounts);
            File.WriteAllText(Path.Combine(dir, "f.txt"), "x");
            var ex = Assert.Throws<InvalidOperationException>(() => h.Dism.MountWim("x.wim", 5, dir));
            Assert.Contains("Mount-Verzeichnis ist nicht leer", ex.Message);
            bool cleared = false;
            var opt = ServicingFixtures.TempDir("mnt-");
            h.Dism.MountWim("x.wim", 5, opt, readOnly: true, optimize: true);
            Assert.Contains("/ReadOnly /Optimize", h.Calls[^1]);
            h.Dism.DismountAll(() => cleared = true);
            Assert.True(cleared);
            Assert.Empty(h.Dism.TrackedMounts);
            Assert.Contains(h.Calls, c => c.Contains("/Unmount-Image") && c.Contains("/Discard"));
            Assert.Contains(h.Calls, c => c.Contains("/Cleanup-Wim"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void DismOhneToolsBrichtAb()
    {
        var log = new BuildLog();
        var d = new DismTool(log, new ProcessRunner(log));
        var ex = Assert.Throws<InvalidOperationException>(() => d.Invoke(new[] { "/Get-Intl" }));
        Assert.Contains("nicht initialisiert", ex.Message);
    }

    [Fact]
    public void FindAdkSuchtInAngegebenemWurzelordner()
    {
        var root = ServicingFixtures.TempDir("adk-");
        try
        {
            Assert.Null(DismTool.FindAdk(root));
            var dism = Path.Combine(root, "Deployment Tools", "amd64", "DISM", "dism.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(dism)!);
            File.WriteAllText(dism, "x");
            var t = DismTool.FindAdk(root);
            Assert.NotNull(t);
            Assert.Equal(dism, t!.Dism);
            Assert.EndsWith("efisys_noprompt.bin", t.EfisysNP);
        }
        finally { Directory.Delete(root, true); }
    }
}

public class LanguageTests
{
    static void Touch(string dir, params string[] names) { foreach (var n in names) File.WriteAllText(Path.Combine(dir, n), ""); }

    [Fact]
    public void PlanOrdnetLpVorFodBasisZuerstMeldetFehlendes()
    {
        var d = ServicingFixtures.TempDir("lp-");
        try
        {
            Touch(d, "Microsoft-Windows-Client-Language-Pack_x64_de-de.cab", "Microsoft-Windows-LanguageFeatures-Basic-de-de-Package~31bf3856ad364e35~amd64~~.cab",
                "Microsoft-Windows-Client-Language-Pack_x64_en-us.cab", "Microsoft-Windows-LanguageFeatures-Basic-en-us-Package~31bf3856ad364e35~amd64~~.cab");
            var p = LanguageTools.GetLanguagePackPlan(d, new[] { "de-DE", "en-US" }, new[] { "Basic", "OCR" });
            Assert.Empty(p.Missing);
            Assert.Equal("LanguagePack", p.Plan[0].Kind); Assert.Equal("de-DE", p.Plan[0].Language);
            Assert.Equal("FoD:Basic", p.Plan[1].Kind);
            Assert.Equal(2, p.Warnings.Count);   // OCR fehlt fuer beide Sprachen
            var q = LanguageTools.GetLanguagePackPlan(Path.Combine(d, "leer"), new[] { "xx-XX" });
            Assert.Single(q.Missing);
            Assert.Contains("Microsoft-Windows-Client-Language-Pack_x64_xx-xx.cab", q.Missing[0]);
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public void SprachreihenfolgeBasisLpBasisFodDannZusatzspracheDanachSetAllIntl()
    {
        var d = ServicingFixtures.TempDir("lp2-");
        try
        {
            Touch(d, "Microsoft-Windows-Client-Language-Pack_x64_de-de.cab", "Microsoft-Windows-LanguageFeatures-Basic-de-de-Package~31bf3856ad364e35~amd64~~.cab", "Microsoft-Windows-Client-Language-Pack_x64_en-us.cab");
            var h = new ServicingFixtures.Harness { Responder = l => l.Contains("/Get-Intl") ? new ProcResult(0, new[] { "Default system UI language : de-DE" }) : new ProcResult(0, Array.Empty<string>()) };
            var lang = new LanguageSettings("de-DE", new[] { "en-US" }, new[] { "Basic" }, "0407:00000407", "W. Europe Standard Time");
            new LanguageTools(h.Log, h.Dism).InstallLanguages(@"C:\m", d, lang);
            var adds = h.Calls.Where(c => c.Contains("/Add-Package")).ToList();
            Assert.Equal(3, adds.Count);
            Assert.Contains("Client-Language-Pack_x64_de-de", adds[0]);
            Assert.Contains("LanguageFeatures-Basic-de-de", adds[1]);
            Assert.Contains("Client-Language-Pack_x64_en-us", adds[2]);
            Assert.Contains("/Set-AllIntl:de-DE", h.Calls[^3]);
            Assert.Contains("/Set-InputLocale:0407:00000407", h.Calls[^2]);
            Assert.Contains("/Set-TimeZone:\"W. Europe Standard Time\"", h.Calls[^1]);
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public void FehlendeLanguagePackBrichtAb()
    {
        var d = ServicingFixtures.TempDir("lp3-");
        try
        {
            var h = new ServicingFixtures.Harness();
            var lang = new LanguageSettings("de-DE", Array.Empty<string>(), Array.Empty<string>(), "0407:00000407", "UTC");
            var ex = Assert.Throws<InvalidOperationException>(() => new LanguageTools(h.Log, h.Dism).InstallLanguages(@"C:\m", d, lang));
            Assert.Contains("Pflichtpakete fehlen", ex.Message);
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public void SprachkatalogEindeutigGueltigesTastaturformat()
    {
        var cat = LanguageTools.GetLanguageCatalog();
        Assert.True(cat.Count > 25);
        Assert.Equal(cat.Count, cat.Select(c => c.Tag).Distinct().Count());
        foreach (var c in cat)
        {
            Assert.Matches("^[a-z]{2,3}(-[A-Za-z0-9]+)+$", c.Tag);
            Assert.Matches("^[0-9A-F]{4}:[0-9A-F]{8}$", c.Keyboard);
        }
        Assert.Equal("0407:00000407", cat.First(c => c.Tag == "de-DE").Keyboard);
    }

    [Fact]
    public void NormalisiertSprachTags()
    {
        Assert.Equal("de-DE", LanguageTools.ConvertToLanguageTag("de-de"));
        Assert.Equal("sr-Latn-RS", LanguageTools.ConvertToLanguageTag("sr-latn-rs"));
        Assert.Equal("zh-CN", LanguageTools.ConvertToLanguageTag("zh-CN"));
    }

    [Fact]
    public void LiestSprachpaketeUndFodsAusDateinamen()
    {
        var names = new[] { "Microsoft-Windows-Client-Language-Pack_x64_de-de.cab", "Microsoft-Windows-Client-Language-Pack_x64_en-us.cab", "Microsoft-Windows-Client-Language-Pack_arm64_fr-fr.cab",
            "Microsoft-Windows-LanguageFeatures-Basic-de-de-Package~31bf3856ad364e35~amd64~~.cab", "Microsoft-Windows-LanguageFeatures-OCR-de-de-Package~31bf3856ad364e35~amd64~~.cab",
            "Microsoft-Windows-LanguageFeatures-Basic-fr-fr-Package~31bf3856ad364e35~arm64~~.cab", "irgendwas.cab" };
        var r = LanguageTools.GetLanguageSourceFiles(names);
        Assert.Equal(new[] { "de-DE", "en-US" }, r.Languages);
        Assert.Equal(new[] { "Basic", "OCR" }, r.Fods["de-DE"]);
        Assert.False(r.Fods.ContainsKey("fr-FR"));
        Assert.Equal(new[] { "fr-FR" }, LanguageTools.GetLanguageSourceFiles(names, "arm64").Languages);
        Assert.Empty(LanguageTools.GetLanguageSourceFiles(Array.Empty<string>()).Languages);
    }

    [Fact]
    public void GetLanguageSourceLiestEinenOrdner()
    {
        var d = ServicingFixtures.TempDir("lang-");
        try
        {
            var sub = Path.Combine(d, "LanguagesAndOptionalFeatures"); Directory.CreateDirectory(sub);
            Touch(sub, "Microsoft-Windows-Client-Language-Pack_x64_it-it.cab");
            var h = new ServicingFixtures.Harness();
            var lt = new LanguageTools(h.Log, h.Dism);
            Assert.Equal(new[] { "it-IT" }, lt.GetLanguageSource(d).Languages);
            var ex = Assert.Throws<FileNotFoundException>(() => lt.GetLanguageSource(Path.Combine(d, "gibtsnicht")));
            Assert.Contains("Nicht gefunden", ex.Message);
            var f = Path.Combine(d, "x.txt"); File.WriteAllText(f, "x");
            Assert.Contains("Weder Ordner noch ISO-Datei", Assert.Throws<InvalidOperationException>(() => lt.GetLanguageSource(f)).Message);
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public void AuswahllisteOhneUndMitQuelle()
    {
        Assert.True(LanguageTools.GetLanguageChoices().Count > 25);
        var l = LanguageTools.GetLanguageChoices(new[] { "de-DE", "xx-YY" });
        Assert.Equal(2, l.Count);
        Assert.Equal("Deutsch (Deutschland)   [de-DE]", l[0].Text);
        Assert.Equal("xx-YY", l[1].Name);
        Assert.True(l[0].InSource);
        Assert.Single(LanguageTools.GetLanguageChoices(include: new[] { "qq-QQ" }), c => c.Tag == "qq-QQ");
    }

    [Fact]
    public void ZeitzonenEnthaltenImmerWEuropeMitKlartext()
    {
        var z = LanguageTools.GetTimeZoneChoices();
        Assert.Contains("W. Europe Standard Time", z.First(x => x.Id == "W. Europe Standard Time").Text);
    }

    [Fact]
    public void StandardFods() => Assert.Equal(5, LanguageTools.GetStandardFodNames().Length);
}

public class CustomizeTests
{
    static readonly string[] AppxOut =
    {
        "Deployment Image Servicing and Management tool", "Version: 10.0.26100.1", "", "Image Version: 10.0.26200.1", "", "Packages listing:", "",
        "DisplayName : Microsoft.BingNews", "Version : 4.55.62231.0", "Architecture : neutral", "ResourceId : ~", "PackageName : Microsoft.BingNews_4.55.62231.0_neutral_~_8wekyb3d8bbwe", "Regions : None", "",
        "DisplayName : Microsoft.WindowsStore", "Version : 22407.1.0.0", "PackageName : Microsoft.WindowsStore_22407.1.0.0_neutral_~_8wekyb3d8bbwe", "",
        "DisplayName : Microsoft.HEIFImageExtension", "PackageName : Microsoft.HEIFImageExtension_1.0.0.0_x64__8wekyb3d8bbwe", "",
        "DisplayName : Clipchamp.Clipchamp", "PackageName : Clipchamp.Clipchamp_3.0.0.0_neutral__yxz26nhyzhsrt"
    };

    [Fact]
    public void ParstProvisionedAppx()
    {
        var a = ImageCustomizer.ParseAppx(AppxOut);
        Assert.Equal(4, a.Count);
        Assert.Equal("Microsoft.BingNews", a[0].DisplayName);
        Assert.Matches("^Microsoft.BingNews_4", a[0].PackageName);
    }

    [Fact]
    public void AuswahlExaktWildcardSchutzGewinntMusterOhneTrefferGemeldet()
    {
        var a = ImageCustomizer.ParseAppx(AppxOut);
        var r = ImageCustomizer.SelectAppsToRemove(a, new[] { "Microsoft.BingNews", "Clipchamp.*", "Microsoft.WindowsStore", "Microsoft.*Extension*", "Gibt.Es.Nicht" });
        Assert.Equal(new[] { "Microsoft.BingNews", "Clipchamp.Clipchamp" }, r.Remove.Select(x => x.DisplayName));
        Assert.Contains("Microsoft.WindowsStore", r.Skipped.Select(s => s.App.DisplayName));
        Assert.Contains("Microsoft.HEIFImageExtension", r.Skipped.Select(s => s.App.DisplayName));
        Assert.Equal(new[] { "Gibt.Es.Nicht" }, r.Unmatched);
    }

    [Fact]
    public void KeinPraefixMatchingOhnePlatzhalter()
    {
        Assert.False(ImageCustomizer.TestNamePatternMatch("Microsoft.BingNewsX", "Microsoft.BingNews"));
        Assert.True(ImageCustomizer.TestNamePatternMatch("microsoft.bingnews", "Microsoft.BingNews"));
        Assert.True(ImageCustomizer.TestNamePatternMatch("Microsoft.BingNews", "Microsoft.B?ngNews"));
        Assert.False(ImageCustomizer.TestNamePatternMatch("x", ""));
    }

    [Fact]
    public void KeinKandidatUndKeineTypischeAuswahlEnthaeltGeschuetztesPaket()
    {
        foreach (var p in ImageCustomizer.GetAppCandidates().Select(c => c.Pattern).Concat(ImageCustomizer.GetRecommendedAppPatterns()))
            Assert.False(ImageCustomizer.TestAppProtected(p), p);
    }

    [Fact]
    public void AuswahlUndChecklisteSplitJoin()
    {
        var cur = ImageCustomizer.GetAppCandidates().Select(c => c.Pattern).ToList();
        var s = ImageCustomizer.SplitAppSelection(new[] { "Microsoft.BingNews", "Eigene.App" }, cur);
        Assert.Equal(new[] { "Microsoft.BingNews" }, s.Checked); Assert.Equal(new[] { "Eigene.App" }, s.Extra);
        Assert.Equal(new[] { "Microsoft.BingNews", "Eigene.App" }, ImageCustomizer.JoinAppSelection(s.Checked, s.Extra));
    }

    [Fact]
    public void ParstFeaturesUndCapabilities()
    {
        var f = ImageCustomizer.ParseFeatures(new[] { "Feature Name : NetFx3", "State : Disabled", "", "Feature Name : SMB1Protocol", "State : Enabled" });
        Assert.Equal(2, f.Count); Assert.Equal("Enabled", f[1].State);
        var c = ImageCustomizer.ParseCapabilities(new[] { "Capability Identity : Microsoft.Windows.Notepad.System~~~~0.0.1.0", "State : Installed", "", "Capability Identity : OpenSSH.Client~~~~0.0.1.0", "State : Not Present" });
        Assert.Equal("Microsoft.Windows.Notepad.System", c[0].Name);
        Assert.Single(ImageCustomizer.SelectCapabilityMatches(c, new[] { "Microsoft.Windows.Notepad.System" }, new[] { "Installed" }));
        Assert.Empty(ImageCustomizer.SelectCapabilityMatches(c, new[] { "OpenSSH.*" }, new[] { "Installed" }));
        Assert.Single(ImageCustomizer.SelectCapabilityMatches(c, new[] { "OpenSSH.Client~~~~0.0.1.0" }, new[] { "Not Present" }));
    }

    [Fact]
    public void FeatureListenKonflikt() => Assert.Equal(new[] { "NetFx3" }, ImageCustomizer.TestFeatureLists(new[] { "NetFx3", "A" }, new[] { "netfx3" }));

    [Fact]
    public void SetFeaturesUnbekanntBrichtAbReihenfolgeDisableDannEnableNetFx3MitQuelle()
    {
        var h = new ServicingFixtures.Harness
        {
            Responder = l => l.Contains("/Get-Features") ? new ProcResult(0, new[] { "Feature Name : NetFx3", "State : Disabled", "", "Feature Name : SMB1Protocol", "State : Enabled" }) : new ProcResult(0, Array.Empty<string>())
        };
        var c = new ImageCustomizer(h.Log, h.Dism);
        var src = Path.GetTempPath();
        var ex = Assert.Throws<InvalidOperationException>(() => c.SetFeatures(@"C:\m", new[] { "Gibts.Nicht" }));
        Assert.Contains("Unbekannte Features", ex.Message);
        h.Calls.Clear();
        c.SetFeatures(@"C:\m", new[] { "NetFx3" }, new[] { "SMB1Protocol" }, src);
        var cmds = h.Calls.Where(x => !x.Contains("/Get-Features")).ToList();
        Assert.Contains("/Disable-Feature /FeatureName:SMB1Protocol", cmds[0]);
        Assert.Matches(@"/Enable-Feature /FeatureName:NetFx3 /All /Source:.*/LimitAccess", cmds[1]);
    }

    [Fact]
    public void SetFeaturesUnbekanntNurWarnungWennNichtFailOnUnknown()
    {
        var h = new ServicingFixtures.Harness { Responder = l => l.Contains("/Get-Features") ? new ProcResult(0, new[] { "Feature Name : A", "State : Disabled" }) : new ProcResult(0, Array.Empty<string>()) };
        new ImageCustomizer(h.Log, h.Dism).SetFeatures(@"C:\m", new[] { "A", "B" }, failOnUnknown: false, removePayload: true);
        Assert.Single(h.Calls, x => x.Contains("/Enable-Feature"));
    }

    [Fact]
    public void RemoveAppsEntferntNurPassendeUngeschuetzte()
    {
        var h = new ServicingFixtures.Harness
        {
            Responder = l => l.Contains("/Get-ProvisionedAppxPackages")
                ? new ProcResult(0, new[] { "DisplayName : Microsoft.BingNews", "PackageName : Microsoft.BingNews_1_neutral_~_x", "DisplayName : Microsoft.WindowsStore", "PackageName : Microsoft.WindowsStore_1_neutral_~_x" })
                : new ProcResult(0, Array.Empty<string>())
        };
        var n = new ImageCustomizer(h.Log, h.Dism).RemoveApps(@"C:\m", new[] { "Microsoft.BingNews", "Microsoft.WindowsStore" });
        Assert.Equal(1, n);
        var removed = h.Calls.Where(c => c.Contains("/Remove-ProvisionedAppxPackage")).ToList();
        Assert.Single(removed);
        Assert.Contains("/Remove-ProvisionedAppxPackage /PackageName:Microsoft.BingNews_1_neutral_~_x", removed[0]);
    }

    [Fact]
    public void UpdateCapabilitiesEntferntInstalliertesUndFuegtFehlendesHinzu()
    {
        var h = new ServicingFixtures.Harness
        {
            Responder = l => l.Contains("/Get-Capabilities")
                ? new ProcResult(0, new[] { "Capability Identity : Microsoft.Windows.Notepad.System~~~~0.0.1.0", "State : Installed", "Capability Identity : OpenSSH.Client~~~~0.0.1.0", "State : Not Present" })
                : new ProcResult(0, Array.Empty<string>())
        };
        new ImageCustomizer(h.Log, h.Dism).UpdateCapabilities(@"C:\m", new[] { "Microsoft.Windows.Notepad.System" }, new[] { "OpenSSH.*" }, @"D:\fod");
        Assert.Contains(h.Calls, c => c.Contains("/Remove-Capability /CapabilityName:Microsoft.Windows.Notepad.System~~~~0.0.1.0"));
        Assert.Contains(h.Calls, c => c.Contains("/Add-Capability /CapabilityName:OpenSSH.Client~~~~0.0.1.0 /Source:D:\\fod /LimitAccess"));
    }

    [Fact]
    public void InventarEnthaeltAppsFeaturesCapabilitiesMitSchutzkennzeichen()
    {
        var h = new ServicingFixtures.Harness
        {
            Responder = l =>
                l.Contains("/Get-ProvisionedAppxPackages") ? new ProcResult(0, new[] { "DisplayName : Microsoft.WindowsStore", "PackageName : a_1" }) :
                l.Contains("/Get-Features") ? new ProcResult(0, new[] { "Feature Name : NetFx3", "State : Disabled" }) :
                new ProcResult(0, new[] { "Capability Identity : OpenSSH.Client~~~~0.0.1.0", "State : Not Present" })
        };
        var inv = new ImageCustomizer(h.Log, h.Dism).GetImageInventory(@"C:\m");
        Assert.True((bool)inv["apps"]![0]!["protected"]!);
        Assert.Equal("NetFx3", (string)inv["features"]![0]!["name"]!);
        Assert.Equal("OpenSSH.Client", (string)inv["capabilities"]![0]!["name"]!);
        Assert.NotNull(inv["created"]);
    }
}

public class CabToolsTests
{
    static string RealCab => ServicingFixtures.File("dell-driverpackcatalog-real.cab");

    [Fact]
    public void EigenerCabLeserEntpacktEchteSignierteDellCabBytegenau()
    {
        var dest = ServicingFixtures.TempDir("cab-");
        try
        {
            var w = CabTools.Expand(RealCab, dest, "DriverPackCatalog.xml");
            Assert.Single(w);
            Assert.Equal(3423970L, new FileInfo(w[0]).Length);
            Assert.Equal("581CA5DBD1D4BE25DFEB4D6D0C1F7301D7FD8853A9751C24B0A66EB773D277C0", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(w[0]))));
            Assert.Empty(CabTools.Expand(RealCab, Path.Combine(dest, "x"), "gibtsnicht.xml"));
            Assert.Single(CabTools.Expand(RealCab, Path.Combine(dest, "y"), "drIVERpackcatalog.XML"));   // Groß-/Kleinschreibung egal
        }
        finally { Directory.Delete(dest, true); }
    }

    [Fact]
    public void BeschaedigteOderAbgeschnitteneCabErgibtFehlerStattAbsturz()
    {
        var dest = ServicingFixtures.TempDir("cab2-");
        try
        {
            var src = File.ReadAllBytes(RealCab);
            var cut = Path.Combine(dest, "cut.cab"); File.WriteAllBytes(cut, src[..50001]);
            var bad = (byte[])src.Clone(); for (int i = 60000; i < 60400; i++) bad[i] = (byte)((bad[i] + 77) % 256);
            var flip = Path.Combine(dest, "flip.cab"); File.WriteAllBytes(flip, bad);
            Assert.ThrowsAny<Exception>(() => CabTools.Expand(cut, Path.Combine(dest, "o1")));
            Assert.ThrowsAny<Exception>(() => CabTools.Expand(flip, Path.Combine(dest, "o2")));
        }
        finally { Directory.Delete(dest, true); }
    }

    [Fact]
    public void KeineCabDateiWirdErkannt()
    {
        var dest = ServicingFixtures.TempDir("cab3-");
        try
        {
            var f = Path.Combine(dest, "x.cab"); File.WriteAllText(f, "<html>Zugriff verweigert, das ist keine CAB-Datei bei weitem nicht</html>");
            var ex = Assert.Throws<InvalidDataException>(() => CabTools.Expand(f, Path.Combine(dest, "o")));
            Assert.Contains("MSCF", ex.Message);
        }
        finally { Directory.Delete(dest, true); }
    }

    [Fact]
    public void MaxBytesLimitWirdGeprueft()
    {
        var dest = ServicingFixtures.TempDir("cab4-");
        try { Assert.Throws<InvalidDataException>(() => CabTools.Expand(RealCab, dest, "", 1000)); }
        finally { Directory.Delete(dest, true); }
    }
}
