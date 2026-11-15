using System.Text.Json.Nodes;
using WinImager.Core;

namespace WinImager.Tests;

public class SoftwareTests
{
    static JsonObject Item(string name, bool enabled, string installer, string type, string args = "", int[]? codes = null, string detect = "", int timeout = 15) => new()
    {
        ["name"] = name, ["enabled"] = enabled, ["installer"] = installer, ["files"] = new JsonArray(), ["args"] = args, ["type"] = type,
        ["successCodes"] = new JsonArray((codes ?? new[] { 0 }).Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
        ["detectService"] = detect, ["timeoutMin"] = timeout, ["deleteStagingAfterInstall"] = true,
    };

    [Fact]
    public void Defaults_enthalten_Agent_als_ersten_gueltigen_Eintrag()
    {
        var c = ConfigDefaults.Create();
        var first = c.Arr("software.items")[0]!;
        Assert.Equal("Beispiel-Agent", (string)first["name"]!);
        Assert.Equal("Beispiel-Agent", (string)first["detectService"]!);
        Assert.Empty(ConfigValidator.Validate(c));
    }

    [Fact]
    public void Migration_alter_agent_Abschnitt_schemaVersion_1_wird_zu_software_items()
    {
        var tmp = TestSupport.TempFile();
        File.WriteAllText(tmp, "{ \"schemaVersion\": 1, \"agent\": { \"enabled\": true, \"installer\": \"x/SetupClient.exe\", \"configFile\": \"x/agent-init.dat\", \"installArgs\": \"/S /Q\", \"deleteStagingAfterInstall\": false } }");
        var c = ConfigStore.Load(tmp); File.Delete(tmp);
        Assert.Equal(2, c.Int("schemaVersion"));
        Assert.False(c.Has("agent"));
        var it = c.Arr("software.items")[0]!;
        Assert.Equal("x/SetupClient.exe", (string)it["installer"]!);
        Assert.Equal("/S /Q", (string)it["args"]!);
        Assert.Equal(new[] { "x/agent-init.dat" }, it["files"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.False((bool)it["deleteStagingAfterInstall"]!);
        Assert.Empty(ConfigValidator.Validate(c));
    }

    [Fact]
    public void Weitere_Programme_Validierung_Typ_Endung_doppelte_Namen_Pflichtfelder()
    {
        var c = ConfigDefaults.Create();
        c.Set("software.items", new JsonArray(
            Item("A", true, "a.msi", "exe"),
            Item("a", true, "b.exe", "exe"),
            Item("C", true, "", "exe", timeout: 999)));
        var e = string.Join(" | ", ConfigValidator.Validate(c));
        Assert.Contains("passt nicht zur Dateiendung", e);
        Assert.Contains("doppelt", e);
        Assert.Contains("installer fehlt", e);
        Assert.Contains("software 'A': type 'exe' passt nicht zur Dateiendung (msi).", e);
    }

    [Theory]
    [InlineData("/S /ServerAddress=example")]
    [InlineData("/S /Token=abc")]
    [InlineData("PASSWORD=x")]
    [InlineData("/Server=a")]
    [InlineData("LICENSEKEY=1")]
    public void Lehnt_Server_und_Zugangsdaten_in_Programm_Argumenten_ab(string bad)
    {
        var c = ConfigDefaults.Create();
        c.Arr("software.items")[0]!["args"] = bad;
        Assert.Contains("args", string.Join(" ", ConfigValidator.Validate(c)));
    }

    [Fact]
    public void Weitere_Meldungen_Name_Timeout_Erfolgscodes_Dienst()
    {
        var bad = SoftwareList.Validate(new JsonNode?[] { Item("-x", true, "a.exe", "exe") });
        Assert.Equal("software.items[1].name ungültig (1-41 Zeichen: Buchstaben, Ziffern, Leerzeichen . _ -): '-x'.", bad[0]);
        var it = Item("Ok", true, "a.exe", "exe", detect: "bad/svc");
        it["successCodes"] = new JsonArray(0, "abc");
        var e = SoftwareList.Validate(new JsonNode?[] { it });
        Assert.Contains("software 'Ok'.successCodes: 'abc' ist keine Zahl.", e);
        Assert.Contains("software 'Ok'.detectService ungültig.", e);
        var z = SoftwareList.Validate(new JsonNode?[] { Item("T", true, "a.exe", "zip") });
        Assert.Contains("software 'T'.type muss einer von [exe, msi, ps1, cmd] sein.", z);
        Assert.Contains("software 'T': Installer muss", string.Join("", SoftwareList.Validate(new JsonNode?[] { Item("T", true, "a.zip", "exe") })));
    }

    [Fact]
    public void Typ_aus_Dateiendung_und_Ordnername()
    {
        Assert.Equal("exe", SoftwareList.GetTypeFromPath(@"C:\x\Setup.EXE"));
        Assert.Equal("cmd", SoftwareList.GetTypeFromPath("a/b.bat"));
        Assert.Equal("ps1", SoftwareList.GetTypeFromPath("a.ps1"));
        Assert.Null(SoftwareList.GetTypeFromPath("a.zip"));
        Assert.Equal("01_Beispiel-Agent", SoftwareList.ToFolderName(0, "Beispiel-Agent"));
        Assert.Equal("03_a_b", SoftwareList.ToFolderName(2, " a&b "));
    }

    [Fact]
    public void Payload_nur_aktive_Eintraege_stabile_Reihenfolge_und_Ordnernamen()
    {
        var items = new JsonNode?[]
        {
            Item("Beispiel-Agent", true, @"a\SetupClient.exe", "exe", "/S", Array.Empty<int>(), "Beispiel-Agent"),
            Item("Aus", false, "x.exe", "exe"),
            Item("7-Zip", true, "b/7z.msi", "msi", timeout: 10),
        };
        var p = SoftwareList.NewPayload(items);
        Assert.Equal(2, p.Count);
        Assert.Equal("01_Beispiel-Agent", p[0].Folder);
        Assert.Equal("02_7-Zip", p[1].Folder);
        Assert.Equal(new[] { 0, 3010, 1641 }, p[0].SuccessCodes);   // Standard, wenn leer
        Assert.Equal("SetupClient.exe", p[0].Installer);
        Assert.Equal(1, p[0].Order); Assert.Equal(2, p[1].Order);
        Assert.Equal(10, p[1].TimeoutMin);
        var json = p[0].ToJson();
        Assert.Equal("Beispiel-Agent", (string)json["detectService"]!);
        Assert.DoesNotContain("files", json.ToJsonString());   // keine Dateiinhalte/-listen im Payload
    }
}
