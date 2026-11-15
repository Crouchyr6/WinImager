using System.Text.Json.Nodes;
using WinImager.Core;
using WinImager.Core.Drivers;

namespace WinImager.Tests;

/// <summary>Öffentliche Core-Adapter für die GUI: CabToolsExtractor, WmiDeviceInfoSource/WmiHardwareIdSource (mit Fake-Leser), DriverManager.CreateDefault(config, baseDir, log).</summary>
public class DriverAdapterTests
{
    static string RealCab => ServicingFixtures.File("dell-driverpackcatalog-real.cab");

    // ---------- CabToolsExtractor ----------

    [Fact]
    public async Task CabToolsExtractor_entpackt_echte_CAB_komplett_und_einzeln()
    {
        var dest = ServicingFixtures.TempDir("cabx-");
        try
        {
            ICabExtractor x = new CabToolsExtractor();
            var one = await x.ExtractAsync(RealCab, Path.Combine(dest, "a"), "DriverPackCatalog.xml", default);
            Assert.Single(one);
            Assert.True(File.Exists(one[0]) && new FileInfo(one[0]).Length > 0);
            Assert.Equal("DriverPackCatalog.xml", Path.GetFileName(one[0]));
            var all = await x.ExtractAsync(RealCab, Path.Combine(dest, "b"), null, default);
            Assert.NotEmpty(all);
            Assert.Empty(await x.ExtractAsync(RealCab, Path.Combine(dest, "c"), "gibtsnicht.xml", default));
        }
        finally { try { Directory.Delete(dest, true); } catch { } }
    }

    [Fact]
    public async Task CabToolsExtractor_Fehlerfaelle()
    {
        var dest = ServicingFixtures.TempDir("cabx-");
        try
        {
            var x = new CabToolsExtractor();
            await Assert.ThrowsAsync<FileNotFoundException>(() => x.ExtractAsync(Path.Combine(dest, "fehlt.cab"), Path.Combine(dest, "o"), null, default));
            var notCab = Path.Combine(dest, "x.cab"); File.WriteAllText(notCab, "keine cab");
            await Assert.ThrowsAsync<InvalidDataException>(() => x.ExtractAsync(notCab, Path.Combine(dest, "o2"), null, default));
            using var cts = new CancellationTokenSource(); cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => x.ExtractAsync(RealCab, Path.Combine(dest, "o3"), null, cts.Token));
            await Assert.ThrowsAsync<ArgumentException>(() => x.ExtractAsync("", dest, null, default));
        }
        finally { try { Directory.Delete(dest, true); } catch { } }
    }

    // ---------- WmiDeviceInfoSource ----------

    static Func<string, string, string?> Reader(Dictionary<string, string> values)
        => (cls, prop) => values.TryGetValue(cls + "." + prop, out var v) ? v : null;

    [Fact]
    public void Wmi_Dell_liest_alle_Felder_und_nutzt_SKU_als_SystemId()
    {
        var d = new WmiDeviceInfoSource(Reader(new()
        {
            ["Win32_ComputerSystem.Manufacturer"] = " Dell Inc. ", ["Win32_ComputerSystem.Model"] = "Latitude 5350", ["Win32_ComputerSystem.SystemSKUNumber"] = "0CB5",
            ["Win32_ComputerSystem.SystemFamily"] = "Latitude", ["Win32_BIOS.SerialNumber"] = "ABC1234", ["Win32_BaseBoard.Product"] = "0XYZ",
            ["Win32_ComputerSystemProduct.Name"] = "Latitude 5350", ["Win32_ComputerSystemProduct.Version"] = "",
        })).Read();
        Assert.Equal("Dell Inc.", d.Manufacturer);
        Assert.Equal("Latitude 5350", d.Model);
        Assert.Equal("0CB5", d.Sku); Assert.Equal("0CB5", d.SystemId);
        Assert.Equal("Latitude", d.Family); Assert.Equal("ABC1234", d.Serial); Assert.Equal("0XYZ", d.BoardProduct);
    }

    [Theory]
    [InlineData("HP", "", "8A82", "HP EliteBook", "8A82")]            // HP: Baseboard-Product
    [InlineData("LENOVO", "LENOVO_MT_21CB_BU_Think_FM_X1", "LNVNB161216", "21CBCTO1WW", "21CB")]   // Lenovo: Machine-Type
    [InlineData("Microsoft Corporation", "Surface_Laptop_5_1950", "", "Surface Laptop 5", "Surface_Laptop_5_1950")]
    public void Wmi_SystemId_je_Hersteller(string maker, string sku, string board, string productName, string expected)
    {
        var d = new WmiDeviceInfoSource(Reader(new()
        {
            ["Win32_ComputerSystem.Manufacturer"] = maker, ["Win32_ComputerSystem.Model"] = "M", ["Win32_ComputerSystem.SystemSKUNumber"] = sku,
            ["Win32_BaseBoard.Product"] = board, ["Win32_ComputerSystemProduct.Name"] = productName,
        })).Read();
        Assert.Equal(expected, d.SystemId);
    }

    [Fact]
    public void Wmi_Platzhalter_und_fehlende_Werte_werden_leer_nie_null()
    {
        var d = new WmiDeviceInfoSource(Reader(new()
        {
            ["Win32_ComputerSystem.Manufacturer"] = "System manufacturer", ["Win32_ComputerSystem.Model"] = "To Be Filled By O.E.M.",
            ["Win32_BIOS.SerialNumber"] = "Default string",
        })).Read();
        Assert.Equal("", d.Manufacturer); Assert.Equal("", d.Model); Assert.Equal("", d.Serial);
        Assert.Equal("", d.Sku); Assert.Equal("", d.SystemId); Assert.Equal("", d.Family); Assert.Equal("", d.ProductName);
    }

    [Fact]
    public void Wmi_Einzelner_Abfragefehler_ergibt_leeren_Wert_Plattformfehler_bleibt()
    {
        var d = new WmiDeviceInfoSource((c, p) => p == "Model" ? throw new InvalidOperationException("WMI kaputt") : "x").Read();
        Assert.Equal("", d.Model); Assert.Equal("x", d.Manufacturer);
        Assert.Throws<PlatformNotSupportedException>(() => new WmiDeviceInfoSource((_, _) => throw new PlatformNotSupportedException()).Read());
    }

    [Fact]
    public void Wmi_Standardleser_unter_Linux_wirft_verstaendlich()
    {
        if (OperatingSystem.IsWindows()) return;   // unter Windows ist echtes WMI verfuegbar (nur dort pruefbar)
        var ex = Assert.Throws<PlatformNotSupportedException>(() => new WmiDeviceInfoSource().Read());
        Assert.Contains("Windows", ex.Message);
        Assert.Throws<PlatformNotSupportedException>(() => new WmiHardwareIdSource().GetMissingDriverHardwareIds());
    }

    [Fact]
    public void Wmi_Geraet_waehlt_ueber_Manager_den_passenden_Provider()
    {
        using var env = new DriverEnv();
        var info = new WmiDeviceInfoSource(Reader(new() { ["Win32_ComputerSystem.Manufacturer"] = "Dell Inc.", ["Win32_ComputerSystem.Model"] = "Latitude 5350" })).Read();
        var mgr = DriverManager.CreateDefault(env.Services(new FakeCab("x.xml", "<a/>"), info));
        Assert.Equal("Dell", mgr.SelectProvider(info.Manufacturer)!.Vendor);
    }

    // ---------- WmiHardwareIdSource ----------

    [Fact]
    public void HardwareIds_je_Geraet_spezifischste_ID_ohne_Duplikate_und_Leere()
    {
        var src = new WmiHardwareIdSource(() => new[]
        {
            new[] { @"PCI\VEN_8086&DEV_51F0&SUBSYS_1", @"PCI\VEN_8086&DEV_51F0" },
            new[] { @"PCI\VEN_8086&DEV_51F0&SUBSYS_1" },
            new[] { "", "  " },
            new string[0],
            new[] { "", @"USB\VID_1&PID_2" },
        });
        Assert.Equal(new[] { @"PCI\VEN_8086&DEV_51F0&SUBSYS_1", @"USB\VID_1&PID_2" }, src.GetMissingDriverHardwareIds());
        Assert.Empty(new WmiHardwareIdSource(() => Array.Empty<string[]>()).GetMissingDriverHardwareIds());
    }

    // ---------- DriverManager.CreateDefault(config, baseDir, log) ----------

    [Fact]
    public void CreateDefault_Config_Vendors_und_Root()
    {
        var baseDir = ServicingFixtures.TempDir("cd-");
        try
        {
            var cfg = ConfigDefaults.Create();
            cfg.SetStrings("drivers.vendors", new[] { "Dell", "Lenovo" });
            var mgr = DriverManager.CreateDefault(cfg, baseDir, new BuildLog());
            Assert.NotNull(mgr.ProviderByVendor("Dell"));
            Assert.NotNull(mgr.ProviderByVendor("Lenovo"));
            Assert.Null(mgr.ProviderByVendor("HP"));
            Assert.Null(mgr.ProviderByVendor("Catalog"));
            Assert.Contains(mgr.Providers, p => p is ManualFolderProvider);
            Assert.Null(mgr.SelectProvider("Hewlett-Packard"));
            Assert.Equal("Dell", mgr.SelectProvider("Dell Inc.")!.Vendor);
            var st = mgr.Status(new[] { new DriverModelConfig("M", new[] { "M" }, "M") });
            Assert.Equal(Path.Combine(baseDir, "input", "drivers", "M"), st[0].Path);   // drivers.root relativ zu baseDir
        }
        finally { try { Directory.Delete(baseDir, true); } catch { } }
    }

    [Fact]
    public void CreateDefault_Catalog_nur_wenn_aktiviert()
    {
        var cfg = ConfigDefaults.Create();
        Assert.NotNull(DriverManager.CreateDefault(cfg, Path.GetTempPath(), new BuildLog()).ProviderByVendor("Catalog"));
        cfg.SetStrings("drivers.vendors", new[] { "HP" });
        Assert.Null(DriverManager.CreateDefault(cfg, Path.GetTempPath(), new BuildLog()).ProviderByVendor("Catalog"));
    }

    [Fact]
    public async Task CreateDefault_nutzt_Katalog_URL_aus_Config_echten_CabToolsExtractor_und_uebergebenen_HttpClient()
    {
        var baseDir = ServicingFixtures.TempDir("cd-");
        try
        {
            var http = new StubHandler();
            http.Routes["https://downloads.dell.com/custom/Catalog.cab"] = File.ReadAllBytes(RealCab);
            var cfg = ConfigDefaults.Create();
            cfg.SetString("drivers.vendorCatalogUrls.dell", "https://downloads.dell.com/custom/Catalog.cab");
            using var client = new HttpClient(http);
            var mgr = DriverManager.CreateDefault(cfg, baseDir, new BuildLog(), client);
            var hits = await mgr.ProviderByVendor("Dell")!.SearchAsync("", "Windows11", default);
            Assert.NotEmpty(hits);
            Assert.All(hits, h => Assert.Equal("Dell", h.Vendor));
            Assert.Contains("GET https://downloads.dell.com/custom/Catalog.cab", http.Requests);
        }
        finally { try { Directory.Delete(baseDir, true); } catch { } }
    }

    [Fact]
    public async Task ImportThisDevice_ohne_Windows_Geraeteerkennung_meldet_Fehler_statt_Absturz()
    {
        if (OperatingSystem.IsWindows()) return;
        var baseDir = ServicingFixtures.TempDir("cd-");
        try
        {
            var mgr = DriverManager.CreateDefault(ConfigDefaults.Create(), baseDir, new BuildLog());
            await Assert.ThrowsAsync<PlatformNotSupportedException>(() => mgr.ImportThisDeviceAsync(default));
        }
        finally { try { Directory.Delete(baseDir, true); } catch { } }
    }

    [Fact]
    public void Surface_Tabelle_wird_neben_die_Assembly_kopiert_und_ist_parsebar()
    {
        var p = Path.Combine(AppContext.BaseDirectory, "Drivers", "surface-packs.json");
        Assert.True(File.Exists(p), "Drivers/surface-packs.json muss ins Ausgabeverzeichnis kopiert werden (WinImager.Core.csproj).");
        Assert.NotNull(SurfacePackTable.Load(p));
    }

    [Fact]
    public void Minimale_GUI_Config_ohne_Defaults_ergibt_nur_Manual_wenn_keine_Quelle_aktiv()
    {
        // So baut CoreDriverService seine Config (leeres JSON-Objekt, Pfade werden angelegt); eine leere Liste hiesse im Core "alle aktiv".
        var cfg = new WinImagerConfig(new JsonObject());
        cfg.SetString("drivers.root", Path.Combine(Path.GetTempPath(), "drv-root"));
        cfg.SetStrings("drivers.vendors", new[] { "Manual" });
        cfg.SetString("drivers.vendorCatalogUrls.hp", "https://hpia.hpcloud.hp.com/x.cab");
        var o = DriverOptions.FromConfig(cfg, Path.GetTempPath());
        Assert.Equal(new[] { "Manual" }, o.EnabledVendors);
        Assert.False(o.IsVendorEnabled("Dell"));
        Assert.Equal("https://hpia.hpcloud.hp.com/x.cab", o.HpCatalogUrl);
        Assert.Equal("Windows11", o.OsCode);
    }
}
