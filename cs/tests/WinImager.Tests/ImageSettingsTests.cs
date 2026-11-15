using System.Text.Json.Nodes;
using System.Xml.Linq;
using WinImager.Core;

namespace WinImager.Tests;

public class ImageSettingsTests
{
    const string DefaultJson = @"{
      ""features"": { ""enable"": [], ""disable"": [], ""removePayload"": false, ""failOnUnknown"": true },
      ""capabilities"": { ""remove"": [], ""add"": [] },
      ""drivers"": { ""onNoMatch"": ""prompt"" },
      ""disk"": { ""minDiskGb"": 60 },
      ""settings"": {
        ""privacy"": { ""disableAdvertisingId"": false, ""disableTailoredExperiences"": false, ""disableActivityHistory"": false, ""disableLocation"": false, ""disableWebSearch"": false,
                     ""disableConsumerContent"": false, ""disableCopilot"": false, ""disableRecall"": false, ""disableWidgets"": false, ""disableOneDriveSync"": false },
        ""telemetry"": { ""level"": ""unchanged"", ""disableFeedbackNotifications"": false },
        ""edge"": { ""enabled"": false, ""homepage"": """", ""newTabPage"": """", ""startupMode"": ""unchanged"", ""showHomeButton"": false, ""hideFirstRun"": false },
        ""defaultApps"": { ""associationsFile"": """", ""associations"": [] },
        ""startMenu"": { ""layoutFile"": """", ""taskbarLayoutFile"": """" },
        ""bitlocker"": { ""prepare"": false, ""encryptionMethod"": ""XtsAes256"", ""preventAutoDeviceEncryption"": false },
        ""power"": { ""enabled"": false, ""scheme"": ""unchanged"", ""monitorTimeoutMin"": -1, ""sleepTimeoutMin"": -1, ""hibernate"": ""unchanged"", ""fastStartup"": ""unchanged"", ""lidCloseAction"": ""unchanged"" },
        ""registry"": []
      }
    }";

    static WinImagerConfig NewCfg() => WinImagerConfig.Parse(DefaultJson);
    static JsonArray Registry(params (string hive, string path, string name, string type, string value)[] e)
    {
        var a = new JsonArray();
        foreach (var x in e) a.Add(new JsonObject { ["hive"] = x.hive, ["path"] = x.path, ["name"] = x.name, ["type"] = x.type, ["value"] = x.value });
        return a;
    }

    [Fact]
    public void StandardwerteAendernNichts()
    {
        var c = NewCfg();
        Assert.Empty(ImageSettings.GetRegistryPlan(c));
        Assert.Empty(ImageSettings.GetPowerCommandPlan(c));
        Assert.Empty(ImageSettings.Validate(c));
    }

    [Theory]
    [InlineData("security", 0)] [InlineData("basic", 1)] [InlineData("enhanced", 2)] [InlineData("full", 3)]
    public void TelemetrieStufenWerdenAufAllowTelemetryAbgebildet(string level, int expected)
    {
        var c = NewCfg(); c.SetString("settings.telemetry.level", level);
        var e = Assert.Single(ImageSettings.GetRegistryPlan(c));
        Assert.Equal("AllowTelemetry", e.Name); Assert.Equal((long)expected, e.Value); Assert.Equal("SOFTWARE", e.Hive);
        Assert.Equal(@"Policies\Microsoft\Windows\DataCollection", e.Path);
    }

    [Fact]
    public void DatenschutzSchalterErzeugenErwarteteRichtlinien()
    {
        var c = NewCfg();
        c.SetBool("settings.privacy.disableAdvertisingId", true); c.SetBool("settings.privacy.disableActivityHistory", true); c.SetBool("settings.privacy.disableTailoredExperiences", true);
        var e = ImageSettings.GetRegistryPlan(c);
        Assert.Equal(1L, e.Single(x => x.Name == "DisabledByGroupPolicy").Value);
        var act = e.Where(x => x.Source == "privacy.disableActivityHistory").ToList();
        Assert.Equal(3, act.Count);
        Assert.Equal(new object?[] { 0L }, act.Select(x => x.Value).Distinct().ToArray());
        Assert.Equal("DEFAULT", e.Single(x => x.Name == "DisableTailoredExperiencesWithDiagnosticData").Hive);
        c.SetBool("settings.privacy.disableConsumerContent", true);
        Assert.True(ImageSettings.GetRegistryPlan(c).Count(x => x.Source == "privacy.disableConsumerContent" && x.Hive == "DEFAULT") > 8);
    }

    [Fact]
    public void WidgetsUndOneDriveJeEineRichtlinie()
    {
        var c = NewCfg(); c.SetBool("settings.privacy.disableWidgets", true); c.SetBool("settings.privacy.disableOneDriveSync", true);
        var e = ImageSettings.GetRegistryPlan(c);
        Assert.Equal(2, e.Count);
        Assert.Equal(0L, e.Single(x => x.Name == "AllowNewsAndInterests").Value);
        Assert.Equal(@"Policies\Microsoft\Dsh", e.Single(x => x.Name == "AllowNewsAndInterests").Path);
        Assert.Equal(1L, e.Single(x => x.Name == "DisableFileSyncNGSC").Value);
    }

    [Fact]
    public void EdgeNurBeiAktiviertemAbschnitt()
    {
        var c = NewCfg();
        c.SetString("settings.edge.homepage", "https://intranet.example.com"); c.SetString("settings.edge.startupMode", "homepage");
        Assert.Empty(ImageSettings.GetRegistryPlan(c));   // enabled = false
        c.SetBool("settings.edge.enabled", true); c.SetBool("settings.edge.hideFirstRun", true);
        var e = ImageSettings.GetRegistryPlan(c);
        Assert.Equal("https://intranet.example.com", e.Single(x => x.Name == "HomepageLocation").Value);
        Assert.Equal(4L, e.Single(x => x.Name == "RestoreOnStartup").Value);
        Assert.Equal("1", e.Single(x => x.Path.EndsWith("RestoreOnStartupURLs")).Name);
        Assert.Equal(1L, e.Single(x => x.Name == "HideFirstRunExperience").Value);
        c.SetString("settings.edge.startupMode", "newtab");
        Assert.Equal(5L, ImageSettings.GetRegistryPlan(c).Single(x => x.Name == "RestoreOnStartup").Value);
        c.SetString("settings.edge.startupMode", "restore");
        Assert.Equal(1L, ImageSettings.GetRegistryPlan(c).Single(x => x.Name == "RestoreOnStartup").Value);
    }

    [Fact]
    public void BitLockerVorbereitungNurRichtlinien()
    {
        var c = NewCfg(); c.SetBool("settings.bitlocker.prepare", true);
        var e = ImageSettings.GetRegistryPlan(c);
        Assert.Equal(3, e.Count(x => x.Name.StartsWith("EncryptionMethodWithXts")));
        Assert.Equal(new object?[] { 7L }, e.Where(x => x.Name.StartsWith("EncryptionMethodWithXts")).Select(x => x.Value).Distinct().ToArray());
        Assert.DoesNotContain(e, x => x.Name == "PreventDeviceEncryption");
        c.SetString("settings.bitlocker.encryptionMethod", "XtsAes128"); c.SetBool("settings.bitlocker.preventAutoDeviceEncryption", true);
        var e2 = ImageSettings.GetRegistryPlan(c);
        Assert.Equal(new object?[] { 6L }, e2.Where(x => x.Name.StartsWith("EncryptionMethodWithXts")).Select(x => x.Value).Distinct().ToArray());
        var p = e2.Single(x => x.Name == "PreventDeviceEncryption");
        Assert.Equal("SYSTEM", p.Hive);
        Assert.Equal(@"HKLM:\SYSTEM\CurrentControlSet\Control\BitLocker", p.OnlineKey);
        // Es wird nie verschluesselt: keine BitLocker-Verschluesselungsaufrufe im Quelltext
        var src = File.ReadAllText(Path.Combine(ServicingFixtures.Dir, "..", "..", "cs", "src", "WinImager.Core", "Servicing", "ImageSettings.cs"));
        Assert.DoesNotMatch("(?i)Enable-BitLocker|manage-bde|RecoveryPassword", src);
    }

    [Fact]
    public void EigeneRegistryWerteHklmNurSoftwareSystemHkcuIstDefaultBenutzer()
    {
        var c = NewCfg();
        c.Set("settings.registry", Registry(("HKLM", @"SOFTWARE\WinImager\Test", "A", "DWord", "5"), ("HKLM", @"SYSTEM\CurrentControlSet\Services\X", "B", "String", "x"), ("HKCU", @"Software\WinImager", "C", "String", "y")));
        Assert.Empty(ImageSettings.Validate(c));
        var e = ImageSettings.GetRegistryPlan(c);
        Assert.Equal(3, e.Count);
        Assert.IsType<long>(e[0].Value); Assert.Equal("SOFTWARE", e[0].Hive); Assert.Equal(@"WinImager\Test", e[0].Path);
        Assert.Equal("SYSTEM", e[1].Hive); Assert.Equal(@"ControlSet001\Services\X", e[1].Path);
        Assert.Equal("DEFAULT", e[2].Hive);
        Assert.Null(ImageSettings.ConvertToRegistryTarget("HKLM", @"SAM\SAM\Domains"));
        Assert.Null(ImageSettings.ConvertToRegistryTarget("HKEY_USERS", "x"));
        Assert.Null(ImageSettings.ConvertToRegistryTarget("HKCU", "\\"));
    }

    [Fact]
    public void ValidierungMeldetUnzulaessigeWerte()
    {
        var c = NewCfg();
        c.SetString("settings.telemetry.level", "alles");
        c.SetString("settings.edge.homepage", "javascript:alert(1)"); c.SetString("settings.edge.startupMode", "homepage"); c.SetBool("settings.edge.enabled", true);
        c.SetString("settings.defaultApps.associationsFile", "a.xml"); c.SetStrings("settings.defaultApps.associations", new[] { ".pdf|X" });
        c.SetInt("settings.power.monitorTimeoutMin", 99999);
        c.Set("settings.registry", Registry(("HKLM", @"SAM\X", "", "Binary", "x"), ("HKLM", @"SOFTWARE\X", "N", "DWord", "abc")));
        c.SetBool("settings.bitlocker.prepare", true); c.SetStrings("features.disable", new[] { "BitLocker" });
        var m = string.Join("\n", ImageSettings.Validate(c));
        Assert.Contains("settings.telemetry.level", m); Assert.Contains("http(s)-Adresse", m);
        Assert.Contains("entweder associationsFile ODER", m); Assert.Contains("monitorTimeoutMin", m);
        Assert.Contains("nicht erlaubt", m); Assert.Contains("name fehlt", m); Assert.Contains("type muss", m); Assert.Contains("Ganzzahl", m);
        Assert.Contains("bitlocker.prepare", m);
        ((JsonObject)c.Root["settings"]!["privacy"]!)["nichtVorhanden"] = true;
        Assert.Contains("Unbekannter Schlüssel 'settings.privacy.nichtVorhanden'", string.Join("\n", ImageSettings.Validate(c)));
    }

    [Fact]
    public void ValidierungStrukturfehlerUndGeheimnisUndSchalterTyp()
    {
        var c = NewCfg();
        c.SetString("settings.privacy.disableWidgets", "ja");
        c.Set("settings.registry", Registry(("HKLM", @"SOFTWARE\X", "ApiKey", "String", "v")));
        var m = string.Join("\n", ImageSettings.Validate(c));
        Assert.Contains("settings.privacy.disableWidgets muss true oder false sein (ist 'ja')", m);
        Assert.Contains("wirkt wie ein Geheimnis", m);
        var c2 = NewCfg(); c2.Set("settings.edge", JsonValue.Create("x")); ((JsonObject)c2.Root["settings"]!).Remove("power");
        var m2 = string.Join("\n", ImageSettings.Validate(c2));
        Assert.Contains("settings.edge muss ein Objekt sein.", m2); Assert.Contains("settings.power fehlt.", m2);
        Assert.Contains("settings muss ein Objekt sein.", ImageSettings.Validate(WinImagerConfig.Parse(@"{ ""settings"": 5 }")));
        Assert.Empty(ImageSettings.Validate(WinImagerConfig.Parse("{}")));
    }

    [Fact]
    public void ValidierungSmokeTestAbhaengigkeiten()
    {
        var c = NewCfg();
        c.Set("smokeTest", new JsonObject { ["enabled"] = true, ["required"] = true, ["diskGB"] = 40 });
        c.SetString("drivers.onNoMatch", "abort");
        var m = string.Join("\n", ImageSettings.Validate(c));
        Assert.Contains("onNoMatch 'abort'", m); Assert.Contains("smokeTest.diskGB (40) ist kleiner als disk.minDiskGb (60)", m);
        var c2 = NewCfg(); c2.Set("smokeTest", new JsonObject { ["enabled"] = false, ["required"] = true });
        Assert.Contains("smokeTest.required braucht smokeTest.enabled", string.Join("\n", ImageSettings.Validate(c2)));
    }

    [Fact]
    public void EnergiePowercfgBefehleUndSchnellstartAlsRegistryWert()
    {
        var c = NewCfg();
        c.SetBool("settings.power.enabled", true); c.SetString("settings.power.scheme", "highPerformance");
        c.SetInt("settings.power.monitorTimeoutMin", 15); c.SetInt("settings.power.sleepTimeoutMin", 0);
        c.SetString("settings.power.hibernate", "off"); c.SetString("settings.power.lidCloseAction", "sleep"); c.SetString("settings.power.fastStartup", "off");
        var cmd = ImageSettings.GetPowerCommandPlan(c).Select(a => string.Join(' ', a)).ToList();
        Assert.Equal("/setactive SCHEME_MIN", cmd[0]);
        Assert.Contains("/change monitor-timeout-ac 15", cmd); Assert.Contains("/change standby-timeout-dc 0", cmd);
        Assert.Contains("/hibernate off", cmd); Assert.Contains("/setacvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION 1", cmd);
        Assert.Equal("/setactive SCHEME_CURRENT", cmd[^1]);
        var e = Assert.Single(ImageSettings.GetRegistryPlan(c));
        Assert.Equal("HiberbootEnabled", e.Name); Assert.Equal(0L, e.Value);
        c.SetBool("settings.power.enabled", false);
        Assert.Empty(ImageSettings.GetPowerCommandPlan(c));
    }

    [Fact]
    public void StandardAppsXmlMaskiertUngueltigeZeilenAbgelehnt()
    {
        var x = XDocument.Parse(ImageSettings.NewDefaultAppAssociationsXml(new[] { ".pdf|AcroExch.Document.DC|Adobe Acrobat", "mailto|Outlook.URL.mailto.15|Outlook", "kaputt" }));
        var assocs = x.Root!.Elements("Association").ToList();
        Assert.Equal(2, assocs.Count);
        Assert.Equal(".pdf", assocs[0].Attribute("Identifier")!.Value);
        Assert.True(ImageSettings.TestAssociationLine(".pdf|AcroExch.Document.DC|Adobe Acrobat"));
        Assert.False(ImageSettings.TestAssociationLine(".pdf|X|Name \"evil\" <x>"));
        Assert.False(ImageSettings.TestAssociationLine("pdf"));
        Assert.False(ImageSettings.TestAssociationLine("../x|Prog|N"));
        Assert.Contains("ApplicationName=\"X\"", ImageSettings.NewDefaultAppAssociationsXml(new[] { ".a|X" }));
        Assert.Contains("A &amp; B", ImageSettings.NewDefaultAppAssociationsXml(new[] { ".a|X|A & B" }).Replace("\"", ""));
    }

    [Fact]
    public void VerifikationsdatenFuersManifest()
    {
        var c = NewCfg();
        c.SetString("settings.telemetry.level", "basic"); c.SetBool("settings.privacy.disableTailoredExperiences", true);
        c.SetBool("settings.power.enabled", true); c.SetString("settings.power.scheme", "balanced"); c.SetString("settings.startMenu.layoutFile", "x.json");
        c.Set("settings.registry", Registry(("HKLM", @"SOFTWARE\Geheim", "N", "String", "wert")));
        var v = ImageSettings.GetVerification(c);
        Assert.Single(v["registry"]!.AsArray());
        Assert.Equal(@"HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection", (string)v["registry"]![0]!["key"]!);
        Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", (string)v["powerSchemeGuid"]!);
        Assert.Equal(new[] { "LayoutModification.json" }, v["startMenuFiles"]!.AsArray().Select(n => (string)n!));
        Assert.DoesNotContain("Geheim", v.ToJsonString());
    }

    [Fact]
    public void ZusammenfassungOhneWerte()
    {
        var c = NewCfg();
        c.SetBool("settings.power.enabled", true); c.SetString("settings.power.scheme", "balanced");
        c.Set("settings.registry", Registry(("HKLM", @"SOFTWARE\Geheim", "N", "String", "wertGeheim")));
        c.SetBool("settings.bitlocker.prepare", true);
        var s = ImageSettings.GetSummary(c);
        Assert.Equal(4, (int)s["registryEntries"]!);   // 3 BitLocker + 1 eigener Wert
        Assert.Equal(1, (int)s["powerCommands"]!);
        Assert.Equal("XtsAes256", (string)s["bitlocker"]!["method"]!);
        Assert.DoesNotContain("wertGeheim", s.ToJsonString());
        Assert.False((bool)s["defaultApps"]!);
    }

    [Fact]
    public void RegistryWertKonvertierungDwordVorzeichen()
    {
        Assert.Equal(-1, ImageSettings.ConvertToRegistryValue("DWord", 4294967295L).Value);
        Assert.Equal(5, ImageSettings.ConvertToRegistryValue("dword", "5").Value);
        Assert.Equal(7L, ImageSettings.ConvertToRegistryValue("QWord", 7L).Value);
        Assert.Equal("a", ImageSettings.ConvertToRegistryValue("String", "a").Value);
        Assert.Equal("ExpandString", ImageSettings.ConvertToRegistryValue("ExpandString", "%x%").Kind);
    }
}

public class ImageSettingsApplyTests : IDisposable
{
    sealed class FakeHives : IHiveOps
    {
        public List<string> Log = new();
        public HashSet<string> Loaded = new();
        public bool FailSet;
        public void LoadHive(string file, string name) { Log.Add("load " + name); Loaded.Add(name); }
        public void UnloadHive(string name) { Log.Add("unload " + name); Loaded.Remove(name); }
        public bool IsHiveLoaded(string name) => Loaded.Contains(name);
        public void SetValue(string hiveName, string path, string name, string kind, object? value)
        {
            if (FailSet) throw new InvalidOperationException("Schreibfehler");
            Log.Add($"set {hiveName} {name}");
        }
    }

    readonly string _mnt = ServicingFixtures.TempDir("mnt-");
    readonly string _rt = ServicingFixtures.TempDir("rt-");
    public void Dispose() { Directory.Delete(_mnt, true); Directory.Delete(_rt, true); }

    static RegistryPlanEntry E(string hive, string name) => new(hive, "a", name, "DWord", 1L, "t", "");

    [Fact]
    public void LaedtJedenHiveEinmalSchreibtAlleWerteEntlaedtUmgekehrt()
    {
        var h = new ServicingFixtures.Harness(); var hv = new FakeHives();
        var n = new ImageSettingsApplier(h.Log, h.Dism, hv).InvokeRegistryPlan(_mnt, new[] { E("SOFTWARE", "n1"), E("DEFAULT", "n2"), E("SOFTWARE", "n3") });
        Assert.Equal(3, n);
        Assert.Equal(2, hv.Log.Count(x => x.StartsWith("load")));
        Assert.Equal("load TLR_SOFTWARE", hv.Log[0]); Assert.Equal("load TLR_DEFAULT", hv.Log[1]);
        Assert.Equal("unload TLR_DEFAULT", hv.Log[^2]); Assert.Equal("unload TLR_SOFTWARE", hv.Log[^1]);
    }

    [Fact]
    public void EntlaedtHivesAuchWennSchreibenFehlschlaegt()
    {
        var h = new ServicingFixtures.Harness(); var hv = new FakeHives { FailSet = true };
        var ex = Assert.Throws<InvalidOperationException>(() => new ImageSettingsApplier(h.Log, h.Dism, hv).InvokeRegistryPlan(_mnt, new[] { E("SYSTEM", "n") }));
        Assert.Contains("Schreibfehler", ex.Message);
        Assert.Equal(new[] { "load TLR_SYSTEM", "unload TLR_SYSTEM" }, hv.Log);
    }

    [Fact]
    public void VerwaisteHivesWerdenVorDemSchreibenEntladen()
    {
        var h = new ServicingFixtures.Harness(); var hv = new FakeHives(); hv.Loaded.Add("TLR_SYSTEM");
        new ImageSettingsApplier(h.Log, h.Dism, hv).InvokeRegistryPlan(_mnt, new[] { E("SOFTWARE", "n") });
        Assert.Equal("unload TLR_SYSTEM", hv.Log[0]);
    }

    [Fact]
    public void LeererPlanTutNichts()
    {
        var h = new ServicingFixtures.Harness(); var hv = new FakeHives();
        Assert.Equal(0, new ImageSettingsApplier(h.Log, h.Dism, hv).InvokeRegistryPlan(_mnt, Array.Empty<RegistryPlanEntry>()));
        Assert.Empty(hv.Log);
    }

    [Fact]
    public void InstallRegistryDismImportStandardAppsUndLayoutDateien()
    {
        var lay = Path.Combine(_rt, "layout.json"); File.WriteAllText(lay, "{\"pinnedList\":[]}");
        var h = new ServicingFixtures.Harness(); var hv = new FakeHives();
        var c = WinImagerConfig.Parse(@"{ ""settings"": { ""telemetry"": { ""level"": ""basic"" }, ""defaultApps"": { ""associations"": [ "".pdf|AcroExch.Document.DC|Adobe Acrobat"" ] }, ""startMenu"": { ""layoutFile"": """ + lay.Replace("\\", "\\\\") + @""" } } }");
        var r = new ImageSettingsApplier(h.Log, h.Dism, hv).Install(_mnt, c, _rt, _rt);
        Assert.Equal(1, r.RegistryEntries); Assert.True(r.DefaultApps);
        Assert.Equal(new[] { "LayoutModification.json" }, r.StartMenu);
        Assert.True(File.Exists(Path.Combine(_mnt, "Users", "Default", "AppData", "Local", "Microsoft", "Windows", "Shell", "LayoutModification.json")));
        Assert.True(File.Exists(Path.Combine(_rt, "defaultapps.xml")));
        var line = Assert.Single(h.Calls);
        Assert.Contains("/Import-DefaultAppAssociations:", line); Assert.Contains("/Image:", line);
        Assert.Equal(new[] { "load TLR_SOFTWARE", "set SOFTWARE AllowTelemetry", "unload TLR_SOFTWARE" }, hv.Log);
    }

    [Fact]
    public void FehlendeLayoutOderStandardAppsDateiBrichtAb()
    {
        var h = new ServicingFixtures.Harness(); var hv = new FakeHives();
        var ap = new ImageSettingsApplier(h.Log, h.Dism, hv);
        var c1 = WinImagerConfig.Parse(@"{ ""settings"": { ""startMenu"": { ""layoutFile"": ""gibtsnicht.json"" } } }");
        Assert.Contains("Layout-Datei fehlt", Assert.Throws<FileNotFoundException>(() => ap.Install(_mnt, c1, _rt, _rt)).Message);
        var c2 = WinImagerConfig.Parse(@"{ ""settings"": { ""defaultApps"": { ""associationsFile"": ""gibtsnicht.xml"" } } }");
        var ex = Assert.Throws<FileNotFoundException>(() => ap.Install(_mnt, c2, _rt, _rt));
        Assert.Contains("Standard-Apps", ex.Message); Assert.Contains("fehlt", ex.Message);
    }

    [Fact]
    public void WerteStehenNichtImLog()
    {
        var log = new BuildLog(); var lines = new List<string>(); log.Level = LogLevel.Debug; log.LineWritten += (_, l) => lines.Add(l);
        var h = new ServicingFixtures.Harness(); var hv = new FakeHives();
        var c = WinImagerConfig.Parse(@"{ ""settings"": { ""registry"": [ { ""hive"": ""HKLM"", ""path"": ""SOFTWARE\\WinImager"", ""name"": ""N"", ""type"": ""String"", ""value"": ""wertGeheim"" } ] } }");
        new ImageSettingsApplier(log, h.Dism, hv).Install(_mnt, c, _rt, _rt);
        Assert.NotEmpty(lines);
        Assert.DoesNotContain(lines, l => l.Contains("wertGeheim"));
    }
}
