using System.Text.Json.Nodes;
using System.Xml;
using WinImager.Core;

namespace WinImager.Tests;

/// <summary>Editionen und Produktschlüssel, Sprache der Setup-Oberfläche, Rückfallweg der Nachinstallation und Aufräumen nach hartem Abbruch.</summary>
public class EditionAndRecoveryTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "winimager-er-" + Guid.NewGuid().ToString("N"));
    public EditionAndRecoveryTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    static WimImageInfo Img(string editionId, string name = "Windows 11 X") => new(1, name, "", "10.0.26100.1", 26100, 0, editionId, new[] { "de-DE" });

    // ---------- Editionen ----------

    [Theory]
    [InlineData("generic-pro", "generic")]
    [InlineData(" Generic ", "generic")]
    [InlineData("none", "none")]
    [InlineData(null, "")]
    public void Schluesselmodus_alterName_wird_generic(string? mode, string expected) => Assert.Equal(expected, WindowsEditions.NormalizeKeyMode(mode));

    [Fact]
    public void Alle_hinterlegten_Schluessel_haben_das_richtige_Format_und_sind_eindeutig()
    {
        foreach (var e in WindowsEditions.Supported) Assert.True(WindowsEditions.IsProductKeyFormat(e.GenericKey), e.EditionId);
        Assert.Equal(WindowsEditions.Supported.Count, WindowsEditions.Supported.Select(e => e.GenericKey).Distinct().Count());
        Assert.Equal(WindowsEditions.Supported.Count, WindowsEditions.Supported.Select(e => e.EditionId.ToLowerInvariant()).Distinct().Count());
    }

    [Theory]
    [InlineData("Professional", "generic", "VK7JG-NPHTM-C97JM-9MPGT-3V66T")]
    [InlineData("professional", "generic-pro", "VK7JG-NPHTM-C97JM-9MPGT-3V66T")]
    [InlineData("Enterprise", "generic", "NPPR9-FWDCX-D2C8J-H872K-2YT43")]
    [InlineData("Education", "generic", "NW6C2-QMPVW-D7KKK-3GKT6-VCFB2")]
    [InlineData("ProfessionalWorkstation", "generic", "NRG8B-VKK3Q-CXVCJ-9G2XF-6Q84J")]
    [InlineData("Enterprise", "none", "")]
    [InlineData("Core", "none", "")]
    public void Schluessel_passend_zur_Edition(string editionId, string mode, string key) => Assert.Equal(key, WindowsEditions.ResolveKey(editionId, mode));

    [Fact]
    public void Edition_ohne_hinterlegten_Schluessel_bricht_mit_verstaendlicher_Meldung_ab()
    {
        Assert.False(WindowsEditions.Check("Core", "generic", out var why));
        Assert.Contains("productKey.mode = none", why);
        Assert.Contains("Windows 11 Enterprise", why);
        Assert.Throws<InvalidOperationException>(() => WindowsEditions.ResolveKey("Core", "generic"));
        Assert.False(WindowsEditions.Check("Professional", "irgendwas", out _));
        Assert.False(WindowsEditions.Check("", "generic", out _));
        Assert.False(WindowsEditions.Check("Pro<x>", "none", out _));
    }

    [Fact]
    public void EiCfg_je_Edition_und_Modus()
    {
        // Pro unverändert wie vorher (Retail bzw. OEM)
        Assert.Equal("[EditionID]\r\nProfessional\r\n[Channel]\r\nRetail\r\n[VL]\r\n0\r\n", IsoBuilder.NewEiCfgContent("Professional", "generic"));
        Assert.Equal(IsoBuilder.NewEiCfgContent("generic-pro"), IsoBuilder.NewEiCfgContent("Professional", "generic"));
        Assert.Equal("[EditionID]\r\nProfessional\r\n[Channel]\r\nOEM\r\n[VL]\r\n0\r\n", IsoBuilder.NewEiCfgContent("Professional", "none"));
        // Volumenlizenz-Editionen: Volume, VL 1
        Assert.Equal("[EditionID]\r\nEnterprise\r\n[Channel]\r\nVolume\r\n[VL]\r\n1\r\n", IsoBuilder.NewEiCfgContent("enterprise", "generic"));
        Assert.Equal("[EditionID]\r\nEducation\r\n[Channel]\r\nVolume\r\n[VL]\r\n1\r\n", IsoBuilder.NewEiCfgContent("Education", "none"));
        // Unbekannte Edition nur ohne Schlüssel
        Assert.Equal("[EditionID]\r\nCore\r\n[Channel]\r\nOEM\r\n[VL]\r\n0\r\n", IsoBuilder.NewEiCfgContent("Core", "none"));
        Assert.Throws<ArgumentException>(() => IsoBuilder.NewEiCfgContent("Core", "generic"));
    }

    [Fact]
    public void EditionID_aus_Image_sonst_aus_dem_Namen_sonst_Pro()
    {
        Assert.Equal("Enterprise", WindowsEditions.ResolveEditionId(Img("Enterprise"), "Windows 11 Pro"));
        Assert.Equal("Education", WindowsEditions.ResolveEditionId(null, "windows 11 education"));
        Assert.Equal("Professional", WindowsEditions.ResolveEditionId(Img(""), "Unbekannt"));
    }

    [Theory]
    [InlineData("Windows 11 Pro", "Win11Pro")]
    [InlineData("Windows 11 Enterprise", "Win11Enterprise")]
    [InlineData("Windows 11 Pro for Workstations", "Win11ProForWorkstations")]
    [InlineData("", "Windows")]
    [InlineData("Windows 11 Pro\\..\\x", "Win11ProX")]
    public void Dateiname_der_ISO(string name, string tag) => Assert.Equal(tag, WindowsEditions.FileTag(name));

    [Fact]
    public void Konfiguration_mit_altem_Modus_wird_beim_Laden_umgestellt_und_bleibt_gueltig()
    {
        var p = Path.Combine(_tmp, "alt.json");
        File.WriteAllText(p, """{ "productKey": { "mode": "generic-pro" } }""");
        var c = ConfigStore.Load(p);
        Assert.Equal("generic", c.Str("productKey.mode"));
        Assert.Equal("generic", ConfigDefaults.Create().Str("productKey.mode"));
        Assert.DoesNotContain(ConfigValidator.Validate(c), e => e.Contains("productKey"));
        c.SetString("productKey.mode", "generic-pro");
        Assert.DoesNotContain(ConfigValidator.Validate(c), e => e.Contains("productKey"));
        c.SetString("productKey.mode", "retail");
        Assert.Contains(ConfigValidator.Validate(c), e => e.Contains("productKey"));
    }

    [Fact]
    public void Schema_und_Pruefung_kennen_dieselben_Schluesselmodi()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(TestSupport.RepoRoot, "config", "config.schema.json")))!;
        var modes = schema["properties"]!["productKey"]!["properties"]!["mode"]!["enum"]!.AsArray().Select(x => (string)x!).OrderBy(x => x);
        Assert.Equal(WindowsEditions.AllowedModes.OrderBy(x => x), modes);
    }

    // ---------- Laufzeitkonfiguration und Unattend ----------

    [Fact]
    public void Laufzeit_enthaelt_Schluessel_der_Edition_und_Setup_Sprache()
    {
        var c = ConfigDefaults.Create(); c.SetString("source.edition", "Windows 11 Enterprise"); c.SetString("languages.base", "de-DE");
        var rt = BootWim.NewRuntimeConfig(c, Img("Enterprise", "Windows 11 Enterprise"), "en-US");
        Assert.Equal("generic", (string)rt["productKey"]!["mode"]!);
        Assert.Equal("NPPR9-FWDCX-D2C8J-H872K-2YT43", (string)rt["productKey"]!["key"]!);
        Assert.Equal("Enterprise", (string)rt["edition"]!["id"]!);
        Assert.Equal("Windows 11 Enterprise", (string)rt["edition"]!["name"]!);
        Assert.Equal("en-US", (string)rt["languages"]!["setupUi"]!);
        Assert.Equal("de-DE", (string)rt["languages"]!["base"]!);

        c.SetString("productKey.mode", "none");
        Assert.Equal("", (string)BootWim.NewRuntimeConfig(c, Img("Enterprise"))["productKey"]!["key"]!);
        Assert.Equal("de-DE", (string)BootWim.NewRuntimeConfig(c, Img("Enterprise"))["languages"]!["setupUi"]!);   // ohne Angabe: Basissprache
        c.SetString("productKey.mode", "generic");
        Assert.Throws<InvalidOperationException>(() => BootWim.NewRuntimeConfig(c, Img("Core")));
    }

    static (XmlDocument Doc, XmlNamespaceManager Ns) Render(WinImagerConfig runtime)
    {
        var xml = UnattendBuilder.Render(runtime, 1, 512000, "Geheim-123!", templateXml: File.ReadAllText(Path.Combine(TestSupport.RepoRoot, "src", "templates", "unattend.template.xml")));
        var d = new XmlDocument(); d.LoadXml(xml);
        var ns = new XmlNamespaceManager(d.NameTable); ns.AddNamespace("u", "urn:schemas-microsoft-com:unattend");
        return (d, ns);
    }

    [Fact]
    public void Unattend_Enterprise_mit_englischer_bootwim()
    {
        var c = ConfigDefaults.Create(); c.SetString("languages.base", "de-DE");
        var (d, ns) = Render(new WinImagerConfig(BootWim.NewRuntimeConfig(c, Img("Enterprise"), "en-US")));
        const string pe = "//u:settings[@pass='windowsPE']/u:component[@name='Microsoft-Windows-International-Core-WinPE']";
        Assert.Equal("en-US", d.SelectSingleNode(pe + "/u:SetupUILanguage/u:UILanguage", ns)!.InnerText);
        Assert.Equal("de-DE", d.SelectSingleNode(pe + "/u:UILanguage", ns)!.InnerText);   // Windows selbst in der Basissprache
        Assert.Equal("NPPR9-FWDCX-D2C8J-H872K-2YT43", d.SelectSingleNode("//u:UserData/u:ProductKey/u:Key", ns)!.InnerText);
    }

    [Fact]
    public void Unattend_alte_Laufzeitkonfiguration_bleibt_kompatibel()
    {
        // Medien früherer Versionen: mode generic-pro ohne key und ohne setupUi
        var rt = new WinImagerConfig(BootWim.NewRuntimeConfig(ConfigDefaults.Create()));
        rt.Root["productKey"] = new JsonObject { ["mode"] = "generic-pro" };
        ((JsonObject)rt.Root["languages"]!).Remove("setupUi");
        var (d, ns) = Render(rt);
        Assert.Equal(WindowsEditions.GenericProKey, d.SelectSingleNode("//u:UserData/u:ProductKey/u:Key", ns)!.InnerText);
        Assert.Equal(rt.Str("languages.base"), d.SelectSingleNode("//u:SetupUILanguage/u:UILanguage", ns)!.InnerText);
        rt.Root["productKey"] = new JsonObject { ["mode"] = "none" };
        Assert.Null(Render(rt).Doc.SelectSingleNode("//u:ProductKey", ns));
        rt.Root["productKey"] = new JsonObject { ["mode"] = "generic", ["key"] = "kein-schluessel" };
        Assert.Throws<InvalidOperationException>(() => Render(rt));
    }

    [Fact]
    public void Unattend_startet_Nachinstallation_bei_der_ersten_Anmeldung_als_Rueckfallweg()
    {
        var (d, ns) = Render(new WinImagerConfig(BootWim.NewRuntimeConfig(ConfigDefaults.Create())));
        var cmds = d.SelectNodes("//u:settings[@pass='oobeSystem']/u:component[@name='Microsoft-Windows-Shell-Setup']/u:FirstLogonCommands/u:SynchronousCommand", ns)!;
        var cmd = Assert.Single(cmds.Cast<XmlNode>());
        var line = cmd.SelectSingleNode("u:CommandLine", ns)!.InnerText;
        Assert.Contains(@"%SystemRoot%\Setup\Scripts\Invoke-WinImagerPostSetup.ps1", line);
        Assert.EndsWith("-Trigger FirstLogon", line);
        Assert.Equal("add", cmd.Attributes!["action", "http://schemas.microsoft.com/WMIConfig/2002/State"]!.Value);
        // Das Skript liegt dort, wo Payload es ablegt
        Assert.Contains("Invoke-WinImagerPostSetup.ps1", Payload.ScriptFiles);
        Assert.Contains("-Trigger SetupComplete", File.ReadAllText(Path.Combine(TestSupport.RepoRoot, "src", "payload", "SetupComplete.cmd")));
    }

    // ---------- boot.wim: Sprachen ----------

    [Fact]
    public void Setup_Sprache_aus_der_bootwim()
    {
        Assert.Equal(("de-DE", false), BootWim.ChooseSetupUiLanguage("de-DE", new[] { "de-DE" }));
        Assert.Equal(("de-DE", false), BootWim.ChooseSetupUiLanguage("de-DE", new[] { "en-US", "DE-de" }));
        Assert.Equal(("en-US", true), BootWim.ChooseSetupUiLanguage("de-DE", new[] { "en-US" }));
        Assert.Equal(("de-DE", false), BootWim.ChooseSetupUiLanguage("de-DE", Array.Empty<string>()));
    }

    [Fact]
    public void WinPE_Komponenten_in_jeder_Sprache_der_bootwim()
    {
        var oc = Path.Combine(_tmp, "oc");
        foreach (var l in new[] { "en-us", "de-de" }) Directory.CreateDirectory(Path.Combine(oc, l));
        foreach (var c in BootWim.OcOrder)
        {
            File.WriteAllText(Path.Combine(oc, c + ".cab"), "");
            File.WriteAllText(Path.Combine(oc, "en-us", $"{c}_en-us.cab"), "");
        }
        var p = BootWim.GetOcPlan(oc, new[] { "en-US" });
        Assert.Empty(p.Missing);
        Assert.Equal(BootWim.OcOrder.Length * 2, p.Plan.Count);
        Assert.Equal("WinPE-WMI (en-us)", p.Plan[1].Label);
        var both = BootWim.GetOcPlan(oc, new[] { "en-US", "de-DE", "en-us" });
        Assert.Equal(BootWim.OcOrder.Length, both.Missing.Count);   // de-de fehlt je Komponente, en-us nur einmal geplant
    }

    [Fact]
    public void BootWim_Update_nutzt_die_Sprachen_der_bootwim_und_legt_sie_in_runtime_json_ab()
    {
        var log = new BuildLog();
        var msgs = new List<string>(); log.LineWritten += (_, m) => msgs.Add(m);
        var oc = Path.Combine(_tmp, "oc2");
        Directory.CreateDirectory(Path.Combine(oc, "en-us"));
        foreach (var c in BootWim.OcOrder) { File.WriteAllText(Path.Combine(oc, c + ".cab"), ""); File.WriteAllText(Path.Combine(oc, "en-us", $"{c}_en-us.cab"), ""); }
        var calls = new List<string>();
        var dism = new DismTool(log, new ProcessRunner(log), new AdkTools("r", "d", "o", "e", "f", oc))
        {
            Executor = (a, _, _, _) =>
            {
                var j = string.Join(' ', a); calls.Add(j);
                var lines = j.Contains("/Get-WimInfo") ? new[] { "Index : 2", "Name : Microsoft Windows Setup (amd64)", "Languages :", "        en-US (Default)" } : Array.Empty<string>();
                return new ProcResult(0, lines);
            },
        };
        var mount = Path.Combine(_tmp, "mnt");
        var c2 = ConfigDefaults.Create(); c2.SetString("languages.base", "de-DE"); c2.SetString("drivers.winpeStoragePack", "");
        var root = Path.Combine(_tmp, "root");
        foreach (var f in new[] { @"src/winpe/Start-WinImagerSetup.ps1", @"src/winpe/Start-WinImager.cmd", @"src/lib/Unattend.ps1", @"src/lib/WinPE.ps1", @"src/templates/unattend.template.xml" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, f))!);
            File.WriteAllText(Path.Combine(root, f), "");
        }
        new BootWim(log, dism, new NoServicing()).Update(Path.Combine(_tmp, "boot.wim"), mount, c2, dism.Tools!, root, image: Img("Enterprise", "Windows 11 Enterprise"));
        Assert.Contains(calls, x => x.Contains("WinPE-WMI_en-us.cab"));
        Assert.DoesNotContain(calls, x => x.Contains("_de-de.cab"));
        var rt = JsonNode.Parse(File.ReadAllText(Path.Combine(mount, "WinImager", "runtime.json")))!;
        Assert.Equal("en-US", (string)rt["languages"]!["setupUi"]!);
        Assert.Equal("NPPR9-FWDCX-D2C8J-H872K-2YT43", (string)rt["productKey"]!["key"]!);
        Assert.Contains("Setup-Oberfläche erscheint in en-US", string.Join('\n', msgs));
    }

    sealed class NoServicing : IServicing
    {
        public void InstallLanguages(string mountDir, string? lpRoot, LanguageSettings settings) { }
        public void SetFeatures(string mountDir, IReadOnlyCollection<string> enable, IReadOnlyCollection<string> disable, string source, bool removePayload, bool failOnUnknown) { }
        public void UpdateCapabilities(string mountDir, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, string source) { }
        public int RemoveApps(string mountDir, IReadOnlyCollection<string> patterns) => 0;
        public Version? InstallUpdates(string mountDir, IEnumerable<UpdateItem> items, bool resetBase, IReadOnlyCollection<string>? onlyKinds) => null;
        public ImageSettingsResult InstallImageSettings(string mountDir, WinImagerConfig config, string root, string workDir) => throw new NotSupportedException();
        public void ClearOfflineHives() { }
    }

    // ---------- Aufräumen nach hartem Abbruch ----------

    [Fact]
    public void Eingehaengte_Images_werden_aus_der_DISM_Ausgabe_gelesen()
    {
        var lines = new[]
        {
            "Deployment Image Servicing and Management tool", "Mounted images:", "",
            @"Mount Dir : C:\WinImager\work\mount", @"Image File : C:\WinImager\work\install.wim", "Image Index : 1", "Mounted Read/Write : Yes", "Status : Ok", "",
            @"Mount Dir : D:\Fremd\mount", @"Image File : D:\Fremd\x.wim", "Status : Needs Remount", "",
            @"Mount Dir : C:\WinImager\work\mount", "The operation completed successfully.",
        };
        Assert.Equal(new[] { @"C:\WinImager\work\mount", @"D:\Fremd\mount" }, DismTool.ParseMountedDirs(lines));
        Assert.Empty(DismTool.ParseMountedDirs(new[] { "No mounted images found." }));
    }

    [Theory]
    [InlineData(@"C:\WinImager\work\mount", @"C:\WinImager\work", true)]
    [InlineData(@"c:\winimager\WORK\smoke\mount_boot\", @"C:\WinImager\work\", true)]
    [InlineData(@"C:\WinImager\work", @"C:\WinImager\work", true)]
    [InlineData(@"C:\WinImager\work2\mount", @"C:\WinImager\work", false)]
    [InlineData(@"D:\mount", @"C:\WinImager\work", false)]
    [InlineData(@"C:\x", "", false)]
    public void Nur_Mounts_im_Arbeitsverzeichnis(string path, string root, bool under) => Assert.Equal(under, DismTool.IsUnder(path, root));

    [Fact]
    public void RecoverMounts_haengt_nur_eigene_Reste_aus_und_meldet_Fehlschlaege()
    {
        var log = new BuildLog();
        var calls = new List<string>();
        var work = @"C:\W\work";
        var dism = new DismTool(log, new ProcessRunner(log), new AdkTools("r", "d", "o", "e", "f", "w"))
        {
            Executor = (a, _, _, _) =>
            {
                var j = string.Join(' ', a); calls.Add(j);
                if (j.Contains("/Get-MountedWimInfo")) return new ProcResult(0, new[] { @"Mount Dir : C:\W\work\mount", @"Mount Dir : C:\W\work\mount_boot", @"Mount Dir : D:\Anderes\mnt" });
                if (j.Contains("/Unmount-Image") && j.Contains("mount_boot")) throw new InvalidOperationException("Zugriff verweigert");
                return new ProcResult(0, Array.Empty<string>());
            },
        };
        var left = dism.RecoverMounts(work);
        Assert.Equal(new[] { @"C:\W\work\mount_boot" }, left);
        Assert.Contains(calls, x => x.Contains("/Unmount-Image") && x.Contains(@"C:\W\work\mount") && x.Contains("/Discard") && !x.Contains("mount_boot"));
        Assert.DoesNotContain(calls, x => x.Contains("/Unmount-Image") && x.Contains("Anderes"));
        Assert.Equal("/Cleanup-Wim", calls.Last(c => c.Contains("/Cleanup-Wim")).Split(' ').First(s => s.StartsWith("/Cleanup")));
    }

    [Fact]
    public void Liste_eingehaengter_ISOs_wird_nach_Abbruch_abgearbeitet()
    {
        var log = new BuildLog();
        var runner = new ProcessRunner(log);
        var state = Path.Combine(_tmp, "work", "mounted-isos.json");
        Assert.Empty(ImageTools.ReadMountState(state));
        Directory.CreateDirectory(Path.GetDirectoryName(state)!);
        File.WriteAllText(state, "kein json");
        Assert.Empty(ImageTools.ReadMountState(state));
        File.WriteAllText(state, """["C:\\ISO\\win.iso","C:\\ISO\\lp.iso"]""");
        Assert.Equal(new[] { @"C:\ISO\win.iso", @"C:\ISO\lp.iso" }, ImageTools.ReadMountState(state));
        var t = new ImageTools(log, runner, new DismTool(log, runner)) { MountStateFile = state };
        Assert.Equal(2, t.RecoverIsoMounts());   // Aushängen scheitert hier (kein Windows) und wird nur gewarnt
        Assert.False(File.Exists(state));
        Assert.Equal(0, t.RecoverIsoMounts());
        Assert.Equal(0, new ImageTools(log, runner, new DismTool(log, runner)).RecoverIsoMounts());   // ohne Liste nichts zu tun
    }
}
