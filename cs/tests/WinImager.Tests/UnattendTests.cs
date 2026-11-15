using System.Text;
using System.Text.Json.Nodes;
using System.Xml;
using WinImager.Core;

namespace WinImager.Tests;

public class UnattendTests
{
    static string TplPath => Path.Combine(TestSupport.RepoRoot, "src", "templates", "unattend.template.xml");

    /// <summary>Laufzeitkonfiguration für den WinPE-Wrapper (BootWim.NewRuntimeConfig) ohne Geheimnisse.</summary>
    static WinImagerConfig Runtime(WinImagerConfig c)
    {
        var r = new JsonObject
        {
            ["languages"] = new JsonObject { ["base"] = c.Str("languages.base"), ["inputLocale"] = c.Str("languages.inputLocale"), ["timeZone"] = c.Str("languages.timeZone") },
            ["oobe"] = c.Obj("oobe")!.DeepClone(),
            ["account"] = new JsonObject { ["name"] = c.Str("account.name"), ["passwordSource"] = c.Str("account.passwordSource"), ["autoLogonCount"] = c.Int("account.autoLogonCount") },
            ["productKey"] = c.Obj("productKey")!.DeepClone(),
            ["disk"] = c.Obj("disk")!.DeepClone(),
            ["safety"] = c.Obj("safety")!.DeepClone(),
            ["domainJoin"] = Phase2.GetDomainJoinRuntime(c),
        };
        return new WinImagerConfig(r);
    }

    static WinImagerConfig ExampleRuntime() => Runtime(ConfigStore.Load(Path.Combine(TestSupport.RepoRoot, "config", "build.config.example.json")));

    static WinImagerConfig JoinRuntime(bool enabled = true, string ou = "OU=Clients,DC=corp,DC=example,DC=com")
    {
        var c = ConfigDefaults.Create(); c.SetBool("phase2.enabled", enabled); c.SetString("phase2.mode", "domain");
        c.SetString("phase2.domain.name", "corp.example.com"); c.SetString("phase2.domain.ou", ou);
        return Runtime(c);
    }

    static string Tpl => File.ReadAllText(TplPath);
    static (XmlDocument Doc, XmlNamespaceManager Ns) Parse(string xml)
    {
        var d = new XmlDocument(); d.LoadXml(xml);
        var ns = new XmlNamespaceManager(d.NameTable); ns.AddNamespace("u", "urn:schemas-microsoft-com:unattend");
        return (d, ns);
    }

    [Fact]
    public void Passwort_wird_als_Base64_UTF16LE_pw_Suffix_verschleiert()
    {
        var b = UnattendBuilder.ToUnattendPassword("Abc123!x");
        Assert.Equal("Abc123!xPassword", Encoding.Unicode.GetString(Convert.FromBase64String(b)));
        Assert.Equal("xAdministratorPassword", Encoding.Unicode.GetString(Convert.FromBase64String(UnattendBuilder.ToUnattendPassword("x", "AdministratorPassword"))));
    }

    [Fact]
    public void Zufallspasswort_Laenge_Klassen_Eindeutigkeit()
    {
        var p1 = UnattendBuilder.NewRandomPassword(20); var p2 = UnattendBuilder.NewRandomPassword(20);
        Assert.Equal(20, p1.Length);
        Assert.True(UnattendBuilder.TestPasswordComplexity(p1));
        Assert.NotEqual(p1, p2);
        Assert.Throws<ArgumentOutOfRangeException>(() => UnattendBuilder.NewRandomPassword(8));
        Assert.False(UnattendBuilder.TestPasswordComplexity("kurz1A"));
        Assert.False(UnattendBuilder.TestPasswordComplexity("nurkleinbuchstaben"));
    }

    [Fact]
    public void Partitionsplan_Windows_Partition_ist_Platte_minus_Rest()
    {
        var p = UnattendBuilder.GetPartitionPlanMb(512000, 260, 1000);
        Assert.Equal(512000 - 260 - 16 - 1000 - 4, p.WindowsMb);
        Assert.Throws<InvalidOperationException>(() => UnattendBuilder.GetPartitionPlanMb(10000));
    }

    [Fact]
    public void Rendert_gueltiges_XML_mit_Zielplatte_Konto_und_Treiberpfad()
    {
        var xml = UnattendBuilder.Render(ExampleRuntime(), 2, 476940, "Abc123!xYz", @"E:\WinImager\Drivers\Latitude-XXXX", templateXml: Tpl);
        var (doc, ns) = Parse(xml);
        Assert.Equal("2", doc.SelectSingleNode("//u:Disk/u:DiskID", ns)!.InnerText);
        Assert.Equal("2", doc.SelectSingleNode("//u:InstallTo/u:DiskID", ns)!.InnerText);
        Assert.Equal("WinImagerSetup", doc.SelectSingleNode("//u:LocalAccount/u:Name", ns)!.InnerText);
        Assert.Equal(@"E:\WinImager\Drivers\Latitude-XXXX", doc.SelectSingleNode("//u:Path", ns)!.InnerText);
        Assert.Equal("true", doc.SelectSingleNode("//u:HideEULAPage", ns)!.InnerText);
        Assert.Matches("^[A-Z0-9]{5}(-[A-Z0-9]{5}){4}$", doc.SelectSingleNode("//u:ProductKey/u:Key", ns)!.InnerText);
        Assert.DoesNotContain("Abc123!xYz", xml);
    }

    [Fact]
    public void Laesst_ohne_Treiber_und_Key_die_Bloecke_leer_und_bleibt_gueltig()
    {
        var rt = ExampleRuntime(); rt.SetString("productKey.mode", "none");
        var xml = UnattendBuilder.Render(rt, 0, 300000, "Abc123!xYz", templateXml: Tpl);
        Assert.DoesNotContain("PnpCustomizationsNonWinPE", xml);
        Assert.DoesNotContain("<ProductKey>", xml);
    }

    [Fact]
    public void Bricht_bei_unaufgeloesten_Platzhaltern_ab()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => UnattendBuilder.ResolveTemplate("<a>{{FEHLT}}</a>", new Dictionary<string, string> { ["X"] = "1" }));
        Assert.Contains("FEHLT", ex.Message);
        Assert.StartsWith("Unaufgelöste Platzhalter in der Unattend: ", ex.Message);
    }

    [Fact]
    public void Escaped_XML_Sonderzeichen_in_Werten()
    {
        var x = UnattendBuilder.ResolveTemplate("<a>{{V}}</a>", new Dictionary<string, string> { ["V"] = "a<b&c" });
        Assert.Equal("a<b&c", Parse(x).Doc.DocumentElement!.InnerText);
    }

    [Fact]
    public void ISO_Wurzel_enthaelt_keine_autounattend_xml_Vorlage_unter_diesem_Namen()
        => Assert.False(File.Exists(Path.Combine(TestSupport.RepoRoot, "src", "templates", "autounattend.xml")));

    // ---- Domaenen-Join (Unattend) ----

    [Fact]
    public void Konto_Eingabe_user_DOMAIN_user_user_at_domain_leer()
    {
        var a = UnattendBuilder.ToJoinAccount("svc-join", "corp.example.com")!;
        Assert.Equal("svc-join", a.Username); Assert.Equal("corp.example.com", a.Domain);
        var b = UnattendBuilder.ToJoinAccount("CORP\\svc-join", "corp.example.com")!;
        Assert.Equal("svc-join", b.Username); Assert.Equal("CORP", b.Domain);
        var c = UnattendBuilder.ToJoinAccount("svc-join@other.example.com", "corp.example.com")!;
        Assert.Equal("svc-join", c.Username); Assert.Equal("other.example.com", c.Domain);
        Assert.Null(UnattendBuilder.ToJoinAccount("  ", "x.example.com"));
        Assert.Null(UnattendBuilder.ToJoinAccount("CORP\\", "x.example.com"));
        Assert.Null(UnattendBuilder.ToJoinAccount("@corp", "x.example.com"));
    }

    [Fact]
    public void Computername_Praefix_Seriennummer_max_15_Zeichen_keine_Platzhalter()
    {
        Assert.Equal("LT-5CG1234XYZ", UnattendBuilder.GetComputerNameFromSerial("5CG1234XYZ", "LT-"));
        Assert.Equal("ABC123", UnattendBuilder.GetComputerNameFromSerial("abc 123"));
        Assert.Equal("PC-IJKLMNOPQRST", UnattendBuilder.GetComputerNameFromSerial("ABCDEFGHIJKLMNOPQRST", "PC-"));
        Assert.Equal(15, UnattendBuilder.GetComputerNameFromSerial("ABCDEFGHIJKLMNOPQRST").Length);
        foreach (var bad in new[] { "", "To Be Filled By O.E.M.", "Default string", "None", "00000000", "1234567" })
            Assert.Equal("", UnattendBuilder.GetComputerNameFromSerial(bad));
        Assert.Equal("", UnattendBuilder.GetComputerNameFromSerial("ABC", "ABCDEFGHIJKLMNO"));
    }

    [Fact]
    public void Join_Block_gueltiges_XML_Sonderzeichen_werden_escaped_und_kommen_unveraendert_zurueck()
    {
        var xml = UnattendBuilder.Render(JoinRuntime(), 0, 300000, "Abc123!xYz", computerName: "LT-ABC1234", joinDomain: "CORP", joinUser: "svc<join>", joinPlainPassword: "P&ss\"w<o>rd", templateXml: Tpl);
        var (doc, ns) = Parse(xml);
        Assert.NotNull(doc.SelectSingleNode("//u:settings[@pass='specialize']/u:component[@name='Microsoft-Windows-UnattendedJoin']", ns));
        Assert.Equal("corp.example.com", doc.SelectSingleNode("//u:Identification/u:JoinDomain", ns)!.InnerText);
        Assert.Equal("OU=Clients,DC=corp,DC=example,DC=com", doc.SelectSingleNode("//u:Identification/u:MachineObjectOU", ns)!.InnerText);
        Assert.Equal("CORP", doc.SelectSingleNode("//u:Credentials/u:Domain", ns)!.InnerText);
        Assert.Equal("svc<join>", doc.SelectSingleNode("//u:Credentials/u:Username", ns)!.InnerText);
        Assert.Equal("P&ss\"w<o>rd", doc.SelectSingleNode("//u:Credentials/u:Password", ns)!.InnerText);
        Assert.Equal("LT-ABC1234", doc.SelectSingleNode("//u:settings[@pass='specialize']/u:component[@name='Microsoft-Windows-Shell-Setup']/u:ComputerName", ns)!.InnerText);
        Assert.Equal(".", doc.SelectSingleNode("//u:AutoLogon/u:Domain", ns)!.InnerText);
    }

    [Fact]
    public void Ohne_OU_kein_MachineObjectOU_Element()
    {
        var xml = UnattendBuilder.Render(JoinRuntime(ou: ""), 0, 300000, "Abc123!xYz", joinUser: "svc", joinPlainPassword: "Geheim1!", templateXml: Tpl);
        Assert.DoesNotContain("MachineObjectOU", xml);
    }

    [Fact]
    public void Kein_Join_ohne_Aktivierung_oder_ohne_Konto_Kennwort()
    {
        var off = UnattendBuilder.Render(JoinRuntime(false), 0, 300000, "Abc123!xYz", joinUser: "svc", joinPlainPassword: "Geheim1!", templateXml: Tpl);
        Assert.DoesNotContain("UnattendedJoin", off);
        foreach (var (u, p) in new[] { ("", "x"), ("svc", "") })
        {
            var x = UnattendBuilder.Render(JoinRuntime(), 0, 300000, "Abc123!xYz", joinUser: u, joinPlainPassword: p, templateXml: Tpl);
            Assert.DoesNotContain("UnattendedJoin", x);
            Assert.DoesNotContain("<Domain>", x);
        }
    }

    [Fact]
    public void Computername_Block_lehnt_ungueltige_Namen_ab()
    {
        Assert.Throws<ArgumentException>(() => UnattendBuilder.NewComputerNameBlock("zu-lang-zu-lang-zu"));
        Assert.Throws<ArgumentException>(() => UnattendBuilder.NewComputerNameBlock("a<b"));
        Assert.Equal("", UnattendBuilder.NewComputerNameBlock(""));
        Assert.Equal("<ComputerName>PC-1</ComputerName>", UnattendBuilder.NewComputerNameBlock("PC-1"));
    }

    // ---- Phase 2: nur Ziel in runtime.json, keine Geheimnisse ----

    [Fact]
    public void Phase2_Runtime_enthaelt_nur_Ziel_keine_Zugangsdaten()
    {
        var c = ConfigDefaults.Create(); c.SetBool("phase2.enabled", true); c.SetString("phase2.mode", "domain");
        c.SetString("phase2.domain.name", "corp.example.com"); c.SetString("phase2.domain.computerNameMode", "serial"); c.SetString("phase2.domain.computerNamePrefix", "LT-");
        var p = Phase2.GetContribution(c);
        Assert.True(p.Enabled);
        Assert.Equal(new[] { "JoinAccount", "JoinPassword" }, p.RuntimePrompts);
        Assert.Empty(p.UnattendSettings); Assert.Empty(p.SetupCompleteLines);
        Assert.Equal(new[] { "enabled", "name", "ou", "computerNameMode", "computerNamePrefix" }, p.Runtime.Select(kv => kv.Key).ToArray());
        Assert.True((bool)p.Runtime["enabled"]!);
        Assert.Equal("LT-", (string)p.Runtime["computerNamePrefix"]!);
        Assert.DoesNotMatch("(?i)passw|account|user|credential", p.Runtime.ToJsonString());
    }

    [Fact]
    public void Phase2_aus_oder_mode_none_ist_inaktiv_Entra_wirft()
    {
        var c = ConfigDefaults.Create();
        var off = Phase2.GetContribution(c);
        Assert.False(off.Enabled); Assert.Empty(off.RuntimePrompts); Assert.False((bool)off.Runtime["enabled"]!);
        c.SetString("phase2.mode", "domain");   // mode gesetzt, aber enabled aus: Runtime bleibt inaktiv
        Assert.False((bool)Phase2.GetDomainJoinRuntime(c)["enabled"]!);
        c.SetBool("phase2.enabled", true); c.SetString("phase2.mode", "entra");
        var ex = Assert.Throws<InvalidOperationException>(() => Phase2.GetContribution(c));
        Assert.Equal("Phase 2 mit mode 'entra' ist nicht umgesetzt (nur mode = domain).", ex.Message);
    }

    // ---- Vorlage: eingebettet und zur Laufzeit ----

    static string Norm(string s) => s.Replace("\r\n", "\n").TrimEnd('\n');

    [Fact]
    public void Eingebettete_Vorlage_entspricht_der_Datei_im_Repo()
        => Assert.Equal(Norm(File.ReadAllText(TplPath)), Norm(UnattendBuilder.EmbeddedTemplate));

    [Fact]
    public void LoadTemplate_bevorzugt_Laufzeitdatei_sonst_eingebettet()
    {
        Assert.Equal(Norm(File.ReadAllText(TplPath)), Norm(UnattendBuilder.LoadTemplate(TestSupport.RepoRoot)));
        Assert.Equal(UnattendBuilder.EmbeddedTemplate, UnattendBuilder.LoadTemplate(null));
        var dir = Path.Combine(Path.GetTempPath(), "tpl-" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(dir, "src", "templates"));
        File.WriteAllText(Path.Combine(dir, UnattendBuilder.TemplateRelativePath), "<x>{{A}}</x>");
        Assert.Equal("<x>{{A}}</x>", UnattendBuilder.LoadTemplate(dir));
        Assert.Equal(UnattendBuilder.EmbeddedTemplate, UnattendBuilder.LoadTemplate(Path.Combine(dir, "leer")));
        Directory.Delete(dir, true);
        // Rendern ganz ohne Datei (eingebettet) funktioniert
        var xml = UnattendBuilder.Render(ExampleRuntime(), 1, 300000, "Abc123!xYz");
        Assert.Equal("1", Parse(xml).Doc.SelectSingleNode("//u:Disk/u:DiskID", Parse(xml).Ns)!.InnerText);
    }
}
