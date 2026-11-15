using System.Text.Json.Nodes;
using WinImager.Core;

namespace WinImager.Tests;

public class ConfigTests
{
    static string Errors(WinImagerConfig c) => string.Join(" ", ConfigValidator.Validate(c));

    [Fact]
    public void Defaults_sind_gueltig() => Assert.Empty(ConfigValidator.Validate(ConfigDefaults.Create()));

    [Fact]
    public void Beispielkonfiguration_im_Repo_ist_gueltig()
    {
        var c = ConfigStore.Load(Path.Combine(TestSupport.RepoRoot, "config", "build.config.example.json"));
        Assert.Empty(ConfigValidator.Validate(c));
    }

    [Fact]
    public void Nutzerwerte_ueberschreiben_Defaults_Rest_bleibt()
    {
        var tmp = TestSupport.TempFile();
        File.WriteAllText(tmp, "{ \"languages\": { \"base\": \"de-DE\", \"additional\": [\"en-US\",\"fr-FR\"] }, \"iso\": { \"label\": \"X_1\" } }");
        var c = ConfigStore.Load(tmp);
        File.Delete(tmp);
        Assert.Equal(2, c.Arr("languages.additional").Count);
        Assert.Equal("X_1", c.Str("iso.label"));
        Assert.Equal("auto", c.Str("iso.splitWim"));
        Assert.Equal("WinImagerSetup", c.Str("account.name"));
    }

    [Fact]
    public void Domaenen_Join_und_ISO_Erkennung_sind_standardmaessig_aus()
    {
        var c = ConfigDefaults.Create();
        Assert.False(c.Bool("phase2.enabled"));
        Assert.False(c.Bool("source.autoDetect"));
        Assert.Empty(c.Strings("source.autoDetectFolders"));
    }

    [Fact]
    public void Domaenen_Join_aktiviert_verlangt_mode_domain_und_gueltige_Domaene()
    {
        var c = ConfigDefaults.Create(); c.SetBool("phase2.enabled", true);
        Assert.Contains("phase2.mode ist none", Errors(c));
        c.SetString("phase2.mode", "domain");
        Assert.Contains("phase2.domain.name", Errors(c));
        c.SetString("phase2.domain.name", "corp.example.com");
        Assert.Empty(ConfigValidator.Validate(c));
        c.SetString("phase2.domain.ou", "OU=Clients,DC=corp,DC=example,DC=com");
        Assert.Empty(ConfigValidator.Validate(c));
        c.SetString("phase2.domain.ou", "Clients");
        Assert.Contains("phase2.domain.ou", Errors(c));
    }

    [Fact]
    public void Domaenen_Join_Entra_wird_abgelehnt_ausgeschaltet_bleibt_alles_gueltig()
    {
        var c = ConfigDefaults.Create(); c.SetBool("phase2.enabled", true); c.SetString("phase2.mode", "entra");
        Assert.Contains("Entra", Errors(c));
        c.SetBool("phase2.enabled", false); c.SetString("phase2.mode", "domain"); c.SetString("phase2.domain.name", "kaputt");
        Assert.Empty(ConfigValidator.Validate(c));   // ausgeschaltet: Domaene wird nicht geprueft
    }

    [Fact]
    public void Domaenen_Join_Zugangsdaten_Schluessel_in_phase2_domain_werden_abgelehnt()
    {
        var c = ConfigDefaults.Create(); c.SetString("phase2.domain.password", "x");
        Assert.Contains("phase2.domain.password", Errors(c));
    }

    [Fact]
    public void Domaenen_Join_Praefix_und_Namensmodus_werden_geprueft()
    {
        var c = ConfigDefaults.Create(); c.SetString("phase2.domain.computerNamePrefix", "zu-langer-prefix!"); c.SetString("phase2.domain.computerNameMode", "zufall");
        var e = Errors(c);
        Assert.Contains("computerNamePrefix", e); Assert.Contains("computerNameMode", e);
    }

    [Fact]
    public void Domaenen_und_OU_Pruefung()
    {
        foreach (var ok in new[] { "corp.example.com", "a-b.example.org", "ad.corp.local" }) Assert.True(ConfigValidator.IsDomainName(ok), ok);
        foreach (var bad in new[] { "", "corp", "corp..com", "-a.example.com", "a.b", "corp.example.com/x" }) Assert.False(ConfigValidator.IsDomainName(bad), bad);
        Assert.True(ConfigValidator.IsDistinguishedName("OU=Clients,OU=Berlin,DC=corp,DC=example,DC=com"));
        Assert.True(ConfigValidator.IsDistinguishedName("CN=Computers,DC=corp,DC=local"));
        foreach (var bad in new[] { "", "Clients", "OU=,DC=x", "OU=a,,DC=x" }) Assert.False(ConfigValidator.IsDistinguishedName(bad), bad);
    }

    [Fact]
    public void Domaenen_Join_enabled_muss_ein_Boolean_sein()
    {
        var c = ConfigDefaults.Create(); c.SetString("phase2.enabled", "false");
        Assert.Contains("phase2.enabled muss", Errors(c));
    }

    [Fact]
    public void ISO_Erkennung_autoDetect_muss_ein_Boolean_sein()
    {
        var c = ConfigDefaults.Create(); c.SetString("source.autoDetect", "ja");
        Assert.Contains("source.autoDetect", Errors(c));
    }

    [Fact]
    public void Lehnt_reservierte_Kontonamen_und_Passwortquelle_build_time_ab()
    {
        var c = ConfigDefaults.Create(); c.SetString("account.name", "Administrator"); c.SetString("account.passwordSource", "build-time");
        var e = Errors(c);
        Assert.Contains("reserviert", e); Assert.Contains("passwordSource", e);
    }

    [Fact]
    public void Erkennt_doppelte_Modell_IDs_und_fehlende_Muster()
    {
        var c = ConfigDefaults.Create();
        c.Set("drivers.models", new JsonArray(
            new JsonObject { ["id"] = "A", ["match"] = new JsonArray("x"), ["path"] = "A" },
            new JsonObject { ["id"] = "a", ["match"] = new JsonArray(), ["path"] = "B" }));
        var e = Errors(c);
        Assert.Contains("doppelt", e); Assert.Contains("match", e);
    }

    [Fact]
    public void Meldet_unbekannte_Schluessel_und_Abschnitte()
    {
        var c = ConfigDefaults.Create(); c.SetInt("source.foo", 1);
        Assert.Contains("source.foo", Errors(c));
        c.SetInt("gibtsnicht", 1);
        Assert.Contains("Unbekannter Abschnitt 'gibtsnicht'.", Errors(c));
    }

    [Fact]
    public void Meldungstexte_sind_identisch_zum_Original()
    {
        var c = ConfigDefaults.Create();
        c.SetInt("schemaVersion", 3); c.SetInt("source.minFreeGb", 0); c.SetString("languages.base", "xx");
        var e = ConfigValidator.Validate(c);
        Assert.Contains("schemaVersion muss 2 sein.", e);
        Assert.Contains("source.minFreeGb muss eine Zahl zwischen 1 und 5000 sein (ist '0').", e);
        Assert.Contains("languages.base ungültig (z. B. de-DE): 'xx'.", e);
        c = ConfigDefaults.Create(); c.SetString("drivers.onNoMatch", "x");
        Assert.Contains("drivers.onNoMatch muss einer von [prompt, continue, abort] sein (ist 'x').", ConfigValidator.Validate(c));
    }

    [Fact]
    public void Speichern_und_Laden_ergibt_dieselbe_Konfiguration_Roundtrip()
    {
        var c = ConfigDefaults.Create();
        c.Set("drivers.models", new JsonArray(new JsonObject { ["id"] = "M1", ["match"] = new JsonArray("Model 1", "Model 1b"), ["path"] = "M1" }));
        var dir = Path.Combine(Path.GetTempPath(), "winimager-rt-" + Guid.NewGuid());
        var tmp = Path.Combine(dir, "sub", "rt.json");   // Verzeichnis wird angelegt
        ConfigStore.Save(c, tmp);
        var back = ConfigStore.Load(tmp);
        Directory.Delete(dir, true);
        Assert.Single(back.Arr("drivers.models"));
        Assert.Equal(2, back.Arr("drivers.models")[0]!["match"]!.AsArray().Count);
        Assert.Empty(back.Strings("languages.additional"));
    }

    [Fact]
    public void Fehlende_Datei_und_DefaultsOnly_liefern_Defaults()
    {
        var c = ConfigStore.Load(TestSupport.TempFile());
        Assert.Equal("WinImagerSetup", c.Str("account.name"));
        var d = ConfigStore.Load(Path.Combine(TestSupport.RepoRoot, "config", "build.config.example.json"), defaultsOnly: true);
        Assert.Empty(d.Arr("drivers.models"));
    }

    [Fact]
    public void Resolve_Pfad_relativ_zur_Projektwurzel()
    {
        var root = Path.Combine(Path.GetTempPath(), "root-x");
        Assert.Equal(Path.GetFullPath(Path.Combine(root, "input", "iso")), ConfigStore.ResolvePath("input/iso", root));
        var abs = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "abs"));
        Assert.Equal(abs, ConfigStore.ResolvePath(abs, root));
        Assert.Equal("", ConfigStore.ResolvePath("", root));
    }

    // ---- neu: drivers.vendors / models[].vendor ----

    [Fact]
    public void Treiber_Hersteller_Standard_alle_aktiv_und_gueltig()
    {
        var c = ConfigDefaults.Create();
        Assert.Equal(new[] { "Dell", "HP", "Lenovo", "Microsoft", "Catalog" }, c.Strings("drivers.vendors"));
        Assert.Empty(ConfigValidator.Validate(c));
        var ex = ConfigStore.Load(Path.Combine(TestSupport.RepoRoot, "config", "build.config.example.json"));
        Assert.Equal(5, ex.Strings("drivers.vendors").Length);   // per Merge aus den Defaults
    }

    [Fact]
    public void Treiber_Hersteller_unbekannter_Anbieter_wird_abgelehnt_Teilmenge_ist_ok()
    {
        var c = ConfigDefaults.Create(); c.SetStrings("drivers.vendors", new[] { "Dell", "hp" });
        Assert.Empty(ConfigValidator.Validate(c));
        c.SetStrings("drivers.vendors", new[] { "Dell", "Acme" });
        Assert.Contains("drivers.vendors muss einer von [Dell, HP, Lenovo, Microsoft, Catalog] sein (ist 'Acme').", ConfigValidator.Validate(c));
        c.SetString("drivers.vendors", "Dell");
        Assert.Contains("drivers.vendors muss eine Liste sein.", ConfigValidator.Validate(c));
    }

    [Fact]
    public void Modell_vendor_wird_geprueft()
    {
        JsonObject Model(string v) => new() { ["id"] = "M", ["match"] = new JsonArray("x"), ["path"] = "M", ["vendor"] = v };
        var c = ConfigDefaults.Create();
        foreach (var ok in new[] { "", "Dell", "HP", "Lenovo", "Microsoft", "Catalog" })
        {
            c.Set("drivers.models", new JsonArray(Model(ok)));
            Assert.Empty(ConfigValidator.Validate(c));
        }
        c.Set("drivers.models", new JsonArray(Model("Acme")));
        Assert.Contains("drivers.models: 'M' vendor muss leer oder einer von", Errors(c));
    }

    [Fact]
    public void Schema_kennt_vendors_und_Modell_vendor()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(TestSupport.RepoRoot, "config", "config.schema.json")))!;
        var drivers = schema["properties"]!["drivers"]!["properties"]!;
        Assert.NotNull(drivers["vendors"]);
        Assert.NotNull(drivers["models"]!["items"]!["properties"]!["vendor"]);
    }

    // ---- neu: vendorCatalogUrls, neutrales Beispielprogramm ----

    [Fact]
    public void Beispielkonfiguration_zeigt_Hersteller_Katalogquellen_und_Modell_vendor_ohne_Firmenbezug()
    {
        var path = Path.Combine(TestSupport.RepoRoot, "config", "build.config.example.json");
        var raw = ConfigStore.Load(path);
        Assert.Empty(ConfigValidator.Validate(raw));
        var user = WinImagerConfig.Parse(File.ReadAllText(path));   // Rohdatei, nicht per Merge aus den Defaults
        Assert.Equal(5, user.Strings("drivers.vendors").Length);
        Assert.NotNull(user.Obj("drivers.vendorCatalogUrls"));
        Assert.Equal("Dell", ((JsonObject)user.Arr("drivers.models")[0]!)["vendor"]!.ToString());
        Assert.Equal("Beispiel-Agent", ((JsonObject)user.Arr("software.items")[0]!)["name"]!.ToString());
        foreach (var term in new[] { "tani" + "um", "tela" + "ir" }) Assert.DoesNotContain(term, File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Katalogquellen_muessen_leer_oder_HTTPS_sein_unbekannte_Schluessel_werden_abgelehnt()
    {
        var c = ConfigDefaults.Create();
        Assert.Empty(ConfigValidator.Validate(c));
        c.SetString("drivers.vendorCatalogUrls.dell", "https://downloads.dell.com/catalog/DriverPackCatalog.cab");
        c.SetString("drivers.vendorCatalogUrls.surfacePacks", @"C:\daten\surface-packs.json");
        Assert.Empty(ConfigValidator.Validate(c));
        c.SetString("drivers.vendorCatalogUrls.hp", "http://example.com/c.cab");
        Assert.Contains("drivers.vendorCatalogUrls.hp muss leer oder eine HTTPS-Adresse sein", Errors(c));
        c.SetString("drivers.vendorCatalogUrls.hp", "");
        c.SetString("drivers.vendorCatalogUrls.acme", "https://x");
        Assert.Contains("Unbekannter Schlüssel 'drivers.vendorCatalogUrls.acme'", Errors(c));
    }

    [Fact]
    public void Schema_kennt_vendorCatalogUrls_wie_der_Validator()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(TestSupport.RepoRoot, "config", "config.schema.json")))!;
        var urls = schema["properties"]!["drivers"]!["properties"]!["vendorCatalogUrls"]!["properties"]!.AsObject().Select(kv => kv.Key).ToArray();
        Assert.Equal(new[] { "dell", "hp", "lenovo", "updateCatalog", "surfacePacks" }.OrderBy(x => x), urls.OrderBy(x => x));
        Assert.Equal(urls.OrderBy(x => x), ConfigDefaults.Create().Obj("drivers.vendorCatalogUrls")!.Select(kv => kv.Key).OrderBy(x => x));
    }
}

public class NotAConfigTests
{
    [Fact]
    public void Schema_Datei_wird_als_solche_erkannt_und_nicht_als_Abschnittsliste_gemeldet()
    {
        var schema = System.Text.Json.Nodes.JsonNode.Parse("{\"$schema\":\"x\",\"title\":\"t\",\"type\":\"object\",\"properties\":{}}")!.AsObject();
        var errors = WinImager.Core.ConfigValidator.Validate(schema);
        Assert.Single(errors);
        Assert.Contains("Schema-Datei", errors[0]);
    }

    [Fact]
    public void Echte_Konfiguration_und_leere_Datei_sind_keine_Fehlerfaelle_dieser_Pruefung()
    {
        Assert.Null(WinImager.Core.ConfigValidator.NotAConfigReason(WinImager.Core.ConfigDefaults.CreateJson()));
        Assert.Null(WinImager.Core.ConfigValidator.NotAConfigReason(new System.Text.Json.Nodes.JsonObject()));
    }
}
