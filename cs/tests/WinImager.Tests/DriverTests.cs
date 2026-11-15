using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using WinImager.Core;
using WinImager.Core.Drivers;

namespace WinImager.Tests;

// ---------- Test-Doubles ----------

sealed class StubHandler : HttpMessageHandler
{
    public readonly Dictionary<string, byte[]> Routes = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Requests = new();
    public bool Offline;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.ToString();
        Requests.Add(request.Method + " " + url);
        if (Offline) throw new HttpRequestException("offline");
        var hit = Routes.FirstOrDefault(r => url.StartsWith(r.Key, StringComparison.OrdinalIgnoreCase));
        if (hit.Key == null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(hit.Value) });
    }
}

sealed class FakeCab : ICabExtractor
{
    readonly string _fileName; readonly string _content;
    public FakeCab(string fileName, string content) { _fileName = fileName; _content = content; }
    public Task<IReadOnlyList<string>> ExtractAsync(string cabPath, string destinationFolder, string? onlyFileName, CancellationToken ct)
    {
        Directory.CreateDirectory(destinationFolder);
        var p = Path.Combine(destinationFolder, _fileName);
        File.WriteAllText(p, _content);
        return Task.FromResult<IReadOnlyList<string>>(new[] { p });
    }
}

sealed class FakeRunner : IProgramRunner
{
    public readonly List<(string File, string[] Args)> Calls = new();
    public void Run(string file, IEnumerable<string> args, int[] allowedExitCodes, string activity)
    {
        var a = args.ToArray();
        Calls.Add((file, a));
        // Selbstentpacker simulieren: Zielordner aus /DIR="x", /e="x", -f "x" oder TARGETDIR=x lesen und eine INF anlegen
        var m = Regex.Match(string.Join(" ", a), "(?:/DIR=|/e=|-f |TARGETDIR=)\"?([^\"]+)\"?");
        if (m.Success) { Directory.CreateDirectory(Path.Combine(m.Groups[1].Value, "net")); File.WriteAllText(Path.Combine(m.Groups[1].Value, "net", "lan.inf"), "[Version]\r\nClass=Net\r\n"); }
    }
}

sealed class FakeDevices : IDeviceInfoSource { public IDeviceInfo Info; public FakeDevices(IDeviceInfo i) { Info = i; } public IDeviceInfo Read() => Info; }
sealed class FakeHwIds : IHardwareIdSource { public IReadOnlyList<string> Ids = Array.Empty<string>(); public IReadOnlyList<string> GetMissingDriverHardwareIds() => Ids; }

sealed class DriverEnv : IDisposable
{
    public string Root = Path.Combine(Path.GetTempPath(), "winimager-drv-" + Guid.NewGuid().ToString("N"));
    public StubHandler Http = new();
    public FakeRunner Runner = new();
    public FakeHwIds HwIds = new();
    public BuildLog Log = new() { Level = LogLevel.Debug };
    public DriverOptions Options = new();
    public DriverEnv() { Directory.CreateDirectory(Root); Options.DriversRoot = Path.Combine(Root, "drivers"); }
    public DriverServices Services(ICabExtractor? cab = null, IDeviceInfo? dev = null)
        => new(new HttpClient(Http), cab ?? new FakeCab("x.xml", "<a/>"), Runner, Log, Options, dev == null ? null : new FakeDevices(dev), HwIds);
    public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
    public static byte[] FakeCabBytes => Encoding.ASCII.GetBytes("MSCF\0\0\0\0fake");
}

public class DriverTests
{
    static string Fixture(string name)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "tests", "fixtures", name))) d = d.Parent;
        return d == null ? throw new FileNotFoundException("Fixture nicht gefunden: " + name) : Path.Combine(d.FullName, "tests", "fixtures", name);
    }

    const string HpXml = """
        <NewDataSet><HPClientDriverPackCatalog>
          <ProductOSDriverPackList>
            <ProductOSDriverPack><SystemId>8A82</SystemId><SystemName>HP EliteBook 840 G8</SystemName><OSId>1</OSId><OSName>Windows 11 64-bit, 22H2</OSName><SoftPaqId>sp140001</SoftPaqId></ProductOSDriverPack>
            <ProductOSDriverPack><SystemId>8A82</SystemId><SystemName>HP EliteBook 840 G8</SystemName><OSId>2</OSId><OSName>Windows 11 64-bit, 23H2</OSName><SoftPaqId>sp140002</SoftPaqId></ProductOSDriverPack>
            <ProductOSDriverPack><SystemId>8A82</SystemId><SystemName>HP EliteBook 840 G8</SystemName><OSId>3</OSId><OSName>Windows 10 64-bit, 22H2</OSName><SoftPaqId>sp130001</SoftPaqId></ProductOSDriverPack>
            <ProductOSDriverPack><SystemId>8B00, 8B01</SystemId><SystemName>HP ProBook 450 G9</SystemName><OSId>3</OSId><OSName>Windows 10 64-bit, 21H2</OSName><SoftPaqId>sp130002</SoftPaqId></ProductOSDriverPack>
          </ProductOSDriverPackList>
          <SoftPaqList>
            <SoftPaq><Id>SP140001</Id><Name>EliteBook 840 G8 Driver Pack</Name><Version>1.0.1</Version><Url>https://ftp.hp.com/pub/softpaq/sp140001-140500/sp140001.exe</Url><MD5>AAAA</MD5><SHA256>BBBB</SHA256><Size>1000</Size><DateReleased>2023-01-01</DateReleased></SoftPaq>
            <SoftPaq><Id>sp140002</Id><Name>EliteBook 840 G8 Driver Pack</Name><Version>1.0.2</Version><Url>https://ftp.hp.com/pub/softpaq/sp140001-140500/sp140002.exe</Url><MD5>CCCC</MD5><SHA256>DDDD</SHA256><Size>2000</Size><DateReleased>2023-10-01</DateReleased></SoftPaq>
            <SoftPaq><Id>sp130001</Id><Name>EliteBook 840 G8 Win10</Name><Version>0.9</Version><Url>https://ftp.hp.com/pub/softpaq/sp130001-130500/sp130001.exe</Url><MD5>EEEE</MD5><SHA256></SHA256><Size>10</Size><DateReleased>2022-01-01</DateReleased></SoftPaq>
            <SoftPaq><Id>sp130002</Id><Name>ProBook 450 G9 Win10</Name><Version>0.5</Version><Url>https://ftp.hp.com/pub/softpaq/sp130001-130500/sp130002.exe</Url><MD5>FFFF</MD5><SHA256></SHA256><Size>10</Size><DateReleased>2022-01-01</DateReleased></SoftPaq>
          </SoftPaqList>
        </HPClientDriverPackCatalog></NewDataSet>
        """;

    const string LenovoXml = """
        <ModelList>
          <Model name="ThinkPad X1 Carbon Gen 10"><Types><Type>21CB</Type><Type>21cc</Type></Types>
            <SCCM os="win10" version="21H2" date="2022-05-01">https://download.lenovo.com/pccbbs/mobiles/n3xxx_w10.exe</SCCM>
            <SCCM os="win11" version="22H2" date="2022-12-01">https://download.lenovo.com/pccbbs/mobiles/n3xxx_w11_old.exe</SCCM>
            <SCCM os="win11" version="23H2" date="2023-10-10">https://download.lenovo.com/pccbbs/mobiles/n3xxx_w11.exe</SCCM>
          </Model>
          <Model name="ThinkPad L14"><Types><Type>20U1</Type></Types>
            <SCCM os="win10" version="21H2" date="2022-05-01">https://download.lenovo.com/pccbbs/mobiles/l14_w10.exe</SCCM>
          </Model>
        </ModelList>
        """;

    // ---------- Dell ----------

    [Fact]
    public void Dell_ParstEchtenKatalogausschnitt()
    {
        var packs = DellProvider.ParseCatalog(DriverIo.LoadXml(Fixture("dell-catalog-sample.xml")));
        Assert.Equal(6, packs.Count);
        var p = packs.First(x => x.Models.Any(m => m.SystemId == "0CB5"));
        Assert.Matches(@"^https://downloads\.dell\.com/FOLDER\d+M/1/Latitude-5350-.*\.exe$", p.Url);
        Assert.Equal("exe", p.Format);
        Assert.Equal(64, p.Sha256.Length);
        Assert.Contains("Windows11|x64", p.Os, StringComparer.OrdinalIgnoreCase);
        var spaces = packs.First(x => x.FileName.StartsWith("7070 ULTRA"));
        Assert.Contains("%20", spaces.Url);   // Leerzeichen im Pfad werden maskiert
    }

    [Fact]
    public void Dell_FindetNeuestesPaketFallbackUndKeinTreffer()
    {
        var packs = DellProvider.ParseCatalog(DriverIo.LoadXml(Fixture("dell-catalog-sample.xml")));
        Assert.Contains("Latitude-5350", DellProvider.FindPack(packs, "0CB5", null)!.Pack.FileName);
        Assert.Equal("exe", DellProvider.FindPack(packs, null, "Latitude 5350")!.Pack.Format);
        var fb = DellProvider.FindPack(packs, "04B4", null)!;   // nur Windows 10 im Katalog
        Assert.True(fb.Fallback); Assert.Equal("Windows10", fb.OsUsed);
        Assert.Null(DellProvider.FindPack(packs, "FFFF", null));

        DellCatalogEntry Mk(string v, string d, string os = "Windows11|x64") => new("x" + v, "https://downloads.dell.com/x", "cab", 1, "", "", DateTime.Parse(d), v, "R" + v, "win", new[] { os }, new[] { new DellModelRef("M", "0001") });
        Assert.Equal("A02", DellProvider.FindPack(new[] { Mk("A01", "2025-01-01"), Mk("A02", "2025-06-01") }, "0001", null)!.Pack.DellVersion);
        Assert.Null(DellProvider.FindPack(new[] { Mk("A01", "2025-01-01", "Windows11|ARM64") }, "0001", null));
    }

    [Fact]
    public void Dell_WinPEUndModellliste()
    {
        var packs = DellProvider.ParseCatalog(DriverIo.LoadXml(Fixture("dell-catalog-sample.xml")));
        Assert.Matches("^WinPE11", DellProvider.FindWinPEPack(packs)!.FileName);
        Assert.Contains(DellProvider.ModelList(packs), r => r.Name == "Latitude 5350");
        Assert.NotEmpty(DellProvider.ModelList(packs, "0CB7"));
    }

    [Fact]
    public void Dell_AktualitaetspruefungMitManifest()
    {
        var pk = new DriverPackInfo("Dell", "0CB5", "Latitude 5350", "A12", "https://downloads.dell.com/a.cab", "ABC", "cab", "Windows11");
        var m = new System.Text.Json.Nodes.JsonObject { ["source"] = "dell", ["version"] = "A12", ["sha256"] = "abc" };
        Assert.True(DriverManifest.IsCurrent(m, pk));
        m["version"] = "A11"; Assert.False(DriverManifest.IsCurrent(m, pk));
        m["version"] = "A12"; m["source"] = "manual"; Assert.False(DriverManifest.IsCurrent(m, pk));
        Assert.False(DriverManifest.IsCurrent(null, pk));
    }

    [Fact]
    public async Task Dell_KatalogUeberHttpCabUndSuche()
    {
        using var env = new DriverEnv();
        env.Http.Routes[env.Options.DellCatalogUrl] = File.ReadAllBytes(Fixture("dell-driverpackcatalog-real.cab"));
        Assert.True(DriverIo.IsCab(env.Http.Routes[env.Options.DellCatalogUrl]));   // echte CAB beginnt mit MSCF
        var xml = File.ReadAllText(Fixture("dell-catalog-sample.xml"));
        var dell = new DellProvider(env.Services(new FakeCab("DriverPackCatalog.xml", xml)));
        var hits = await dell.SearchAsync("5350", "Windows11", default);
        Assert.Contains(hits, h => h.ModelName == "Latitude 5350" && h.Vendor == "Dell" && h.ModelId == "0CB5");
        await dell.SearchAsync("5350", "Windows11", default);
        Assert.Single(env.Http.Requests);   // Katalog nur einmal geladen
        // frischer Cache: neuer Provider lädt nicht erneut
        env.Http.Offline = true;
        var again = new DellProvider(env.Services(new FakeCab("DriverPackCatalog.xml", "<kaputt/>")));
        Assert.NotEmpty(await again.SearchAsync("5350", "Windows11", default));
    }

    [Fact]
    public async Task Dell_KeineCabAntwortOhneCacheWirdAbgelehnt()
    {
        using var env = new DriverEnv();
        env.Http.Routes[env.Options.DellCatalogUrl] = Encoding.UTF8.GetBytes("<html>Proxy Anmeldung</html>");
        var dell = new DellProvider(env.Services());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => dell.SearchAsync("", "Windows11", default));
        Assert.Contains("keine CAB", ex.Message);
    }

    [Fact]
    public async Task Dell_DownloadNurVonDellHostsUndMitPruefsumme()
    {
        using var env = new DriverEnv();
        var dell = new DellProvider(env.Services());
        var evil = new DriverPackInfo("Dell", "1", "X", "A00", "https://evil.example.com/a.cab", "", "cab", "Windows11");
        await Assert.ThrowsAsync<InvalidOperationException>(() => dell.DownloadAndExtractAsync(evil, Path.Combine(env.Root, "o"), default));
        var http = new DriverPackInfo("Dell", "1", "X", "A00", "http://downloads.dell.com/a.cab", "", "cab", "Windows11");
        await Assert.ThrowsAsync<InvalidOperationException>(() => dell.DownloadAndExtractAsync(http, Path.Combine(env.Root, "o"), default));
        env.Http.Routes["https://downloads.dell.com/x/a.cab"] = Encoding.ASCII.GetBytes("MSCFdaten");
        var bad = new DriverPackInfo("Dell", "1", "X", "A00", "https://downloads.dell.com/x/a.cab", new string('0', 64), "cab", "Windows11");
        await Assert.ThrowsAsync<InvalidDataException>(() => dell.DownloadAndExtractAsync(bad, Path.Combine(env.Root, "o"), default));
        Assert.Empty(Directory.GetFiles(env.Options.DownloadDir));   // verworfene Datei und .part bleiben nicht liegen
    }

    [Fact]
    public void ModellIdUndValidierung()
    {
        Assert.Equal("Latitude-5550", ModelIds.FromName("Latitude 5550"));
        Assert.Equal("HP-EliteBook-840-G8", ModelIds.FromName(" HP EliteBook 840 G8 "));
        Assert.Throws<ArgumentException>(() => ModelIds.FromName("   "));
        Assert.Throws<ArgumentException>(() => ModelIds.Validate("ungültig id!"));
        Assert.Throws<ArgumentException>(() => ModelIds.Validate(".."));
    }

    // ---------- HP ----------

    [Fact]
    public void Hp_ParstUndWaehltNeuestesPaket()
    {
        var cat = HpProvider.ParseCatalog(DriverIo.ParseXml(HpXml));
        Assert.Equal(5, cat.Mappings.Count);   // "8B00, 8B01" wird aufgeteilt
        var m = HpProvider.FindPack(cat, "8a82")!;
        Assert.Equal("sp140002", m.Pack.Id);   // 23H2 vor 22H2
        Assert.False(m.Fallback);
        Assert.Equal("Windows11", m.OsUsed);
        var fb = HpProvider.FindPack(cat, "8B01")!;   // nur Windows 10
        Assert.True(fb.Fallback); Assert.Equal("sp130002", fb.Pack.Id);
        Assert.Null(HpProvider.FindPack(cat, "FFFF"));
        Assert.Null(HpProvider.FindPack(cat, ""));
        var info = HpProvider.ToInfo(m);
        Assert.Equal(("HP", "8A82", "exe", "DDDD"), (info.Vendor, info.ModelId, info.Format, info.Sha256OrHash));
        Assert.Equal(3, HpProvider.Search(cat, "").Count);   // 8A82, 8B00, 8B01
        Assert.Equal(2, HpProvider.Search(cat, "ProBook").Count);   // zwei SysIDs, ein Paket
    }

    [Fact]
    public async Task Hp_ResolveUeberBaseBoardProduct()
    {
        using var env = new DriverEnv();
        env.Http.Routes[env.Options.HpCatalogUrl] = DriverEnv.FakeCabBytes;
        var dev = new DeviceInfo("HP", "HP EliteBook 840 G8 Notebook PC", BoardProduct: "8A82");
        var hp = new HpProvider(env.Services(new FakeCab("HPClientDriverPackCatalog.xml", HpXml), dev));
        var p = await hp.ResolveForThisDeviceAsync("Windows11", default);
        Assert.Equal("HP EliteBook 840 G8", p!.ModelName);
        Assert.Equal("1.0.2", p.Version);
        Assert.True(hp.Matches("Hewlett-Packard"));
        Assert.True(hp.Matches("HP"));
        Assert.False(hp.Matches("Dell Inc."));
    }

    // ---------- Lenovo ----------

    [Fact]
    public void Lenovo_ParstUndWaehltNachMachineType()
    {
        var models = LenovoProvider.ParseCatalog(DriverIo.ParseXml(LenovoXml));
        Assert.Equal(2, models.Count);
        Assert.Equal("21CB", LenovoProvider.MachineType("21CBCTO1WW"));
        Assert.Equal("", LenovoProvider.MachineType("ab"));
        var m = LenovoProvider.FindPack(models, "21CC", null)!;   // Typ in Kleinschreibung im Katalog
        Assert.Equal("23H2", m.Pack.Version); Assert.Equal("Windows11", m.OsUsed); Assert.False(m.Fallback);
        var byName = LenovoProvider.FindPack(models, null, "thinkpad l14")!;
        Assert.True(byName.Fallback); Assert.Equal("Windows10", byName.OsUsed);
        Assert.Null(LenovoProvider.FindPack(models, "ZZZZ", null));
        Assert.Equal(2, LenovoProvider.Search(models, "").Count);
        Assert.Single(LenovoProvider.Search(models, "20U1"));
    }

    [Fact]
    public async Task Lenovo_ResolveUeberProductNameUndAnzeigename()
    {
        using var env = new DriverEnv();
        env.Http.Routes[env.Options.LenovoCatalogUrl] = Encoding.UTF8.GetBytes(LenovoXml);
        var dev = new DeviceInfo("LENOVO", "21CBCTO1WW", ProductName: "21CBCTO1WW", ProductVersion: "ThinkPad X1 Carbon Gen 10");
        var lenovo = new LenovoProvider(env.Services(dev: dev));
        var p = await lenovo.ResolveForThisDeviceAsync("Windows11", default);
        Assert.Equal(("21CB", "ThinkPad X1 Carbon Gen 10", "23H2", ""), (p!.ModelId, p.ModelName, p.Version, p.Sha256OrHash));
        Assert.True(lenovo.Matches("LENOVO"));
        // offline mit Cache: der Provider nutzt den Cache
        env.Http.Offline = true; env.Options.CacheHours = 0;
        var again = new LenovoProvider(env.Services(dev: dev));
        Assert.NotNull(await again.ResolveForThisDeviceAsync("Windows11", default));
    }

    // ---------- Surface ----------

    const string SurfaceJson = """
        { "packs": [
          { "model": "Surface Laptop", "match": ["Surface Laptop"], "url": "https://download.microsoft.com/download/a/SurfaceLaptop_Win11.msi", "format": "msi", "os": "Windows11", "version": "1" },
          { "model": "Surface Laptop 4", "match": ["Surface Laptop 4"], "skus": ["Surface_Laptop_4_1950"], "url": "https://download.microsoft.com/download/b/SurfaceLaptop4_Win11.msi", "os": "Windows11", "version": "2" },
          { "model": "Surface Pro 9", "match": ["Surface Pro 9"], "url": "", "os": "Windows11" }
        ] }
        """;

    [Fact]
    public void Surface_TabelleLaengstesMusterGewinntLeereUrlsEntfallen()
    {
        var t = SurfacePackTable.Parse(SurfaceJson);
        Assert.Equal(2, t.Count);   // Eintrag ohne URL wird ignoriert
        Assert.Equal("msi", t[1].Format);   // aus URL abgeleitet
        Assert.Equal("Surface Laptop 4", SurfaceProvider.Find(t, "Surface Laptop 4", "")!.Model);
        Assert.Equal("Surface Laptop 4", SurfaceProvider.Find(t, "Irgendwas", "Surface_Laptop_4_1950:1951")!.Model);
        Assert.Equal("Surface Laptop", SurfaceProvider.Find(t, "Surface Laptop 3", "")!.Model);
        Assert.Null(SurfaceProvider.Find(t, "Surface Go", ""));
        Assert.Empty(SurfacePackTable.Load(null));   // eingebaute Tabelle ist leer
    }

    [Fact]
    public async Task Surface_ProviderUndShippedJson()
    {
        using var env = new DriverEnv();
        var dev = new DeviceInfo("Microsoft Corporation", "Surface Laptop 4", Sku: "Surface_Laptop_4_1950");
        var s = new SurfaceProvider(env.Services(dev: dev), SurfacePackTable.Parse(SurfaceJson));
        var p = await s.ResolveForThisDeviceAsync("Windows11", default);
        Assert.Equal("2", p!.Version); Assert.Equal("Microsoft", p.Vendor);
        Assert.True(s.Matches("Microsoft Corporation"));
        Assert.Single(await s.SearchAsync("Laptop 4", "Windows11", default));
        // die mitgelieferte surface-packs.json muss gültig sein und darf keine erfundenen URLs enthalten
        var shipped = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "WinImager.Core", "Drivers", "surface-packs.json");
        if (File.Exists(shipped)) Assert.Empty(SurfacePackTable.Parse(File.ReadAllText(shipped)));
        // leere Tabelle: kein Treffer
        var empty = new SurfaceProvider(env.Services(dev: dev), Array.Empty<SurfacePackEntry>());
        Assert.Null(await empty.ResolveForThisDeviceAsync("Windows11", default));
    }

    // ---------- Manual ----------

    [Fact]
    public async Task Manual_OrdnerUndZipImportierenOhneInfAbgelehnt()
    {
        using var env = new DriverEnv();
        var man = new ManualFolderProvider(env.Services());
        Assert.False(man.Matches("Dell Inc."));
        var src = Path.Combine(env.Root, "src"); Directory.CreateDirectory(Path.Combine(src, "sub"));
        File.WriteAllText(Path.Combine(src, "sub", "a.inf"), "[Version]\nClass=Net\n");
        File.WriteAllText(Path.Combine(src, "sub", "a.sys"), "x");
        var pack = (await man.SearchAsync(src, "Windows11", default)).Single();
        Assert.Equal("folder", pack.Format);
        var dest = Path.Combine(env.Root, "dest");
        await man.DownloadAndExtractAsync(pack, dest, default);
        Assert.True(File.Exists(Path.Combine(dest, "sub", "a.inf")));

        var zip = Path.Combine(env.Root, "pack.zip");
        ZipFile.CreateFromDirectory(src, zip);
        var zpack = (await man.SearchAsync(zip, "Windows11", default)).Single();
        Assert.Equal("zip", zpack.Format); Assert.Equal(64, zpack.Sha256OrHash.Length);
        var dest2 = Path.Combine(env.Root, "dest2");
        await man.DownloadAndExtractAsync(zpack, dest2, default);
        Assert.True(File.Exists(Path.Combine(dest2, "sub", "a.inf")));

        var empty = Path.Combine(env.Root, "leer"); Directory.CreateDirectory(empty); File.WriteAllText(Path.Combine(empty, "x.txt"), "x");
        await Assert.ThrowsAsync<InvalidDataException>(() => man.SearchAsync(empty, "Windows11", default));
        await Assert.ThrowsAsync<FileNotFoundException>(() => man.SearchAsync(Path.Combine(env.Root, "gibtsnicht"), "Windows11", default));
    }

    // ---------- Update Catalog (optional) ----------

    const string CatalogDriverHtml = """
        <table><tr id="b9a50e37-4f50-4f50-bc24-9e7b1e1d4b70_R0"><td></td><td><a>Intel - Net - 22.200.0.5</a></td><td>Windows 11 Client, version 24H2 and later, Servicing Drivers</td><td>Drivers (Networking)</td><td>9/1/2026</td><td>22.200.0.5</td><td>12 MB</td><td></td></tr>
        <tr id="aaaaaaaa-0000-4000-8000-000000000001_R1"><td></td><td><a>Intel - Net - 22.100.0.1</a></td><td>Windows 10 and later drivers</td><td>Drivers (Networking)</td><td>1/1/2025</td><td>22.100.0.1</td><td>12 MB</td><td></td></tr>
        <tr id="aaaaaaaa-0000-4000-8000-000000000002_R2"><td></td><td><a>2026-10 Cumulative Update</a></td><td>Windows 11</td><td>Security Updates</td><td>10/13/2026</td><td>n/a</td><td>3200 MB</td><td></td></tr></table>
        """;

    [Fact]
    public async Task Katalog_HardwareIdSucheDownloadUndFallbackMarkierung()
    {
        var rows = CatalogHardwareIdProvider.ParseSearchHtml(CatalogDriverHtml);
        Assert.Equal(3, rows.Count);
        Assert.Equal("22.200.0.5", CatalogHardwareIdProvider.SelectDriver(rows)!.Version);   // Updates sind keine Treiber
        Assert.Equal("22.100.0.1", CatalogHardwareIdProvider.SelectDriver(rows.Where(r => r.Version == "22.100.0.1"))!.Version);
        Assert.Single(CatalogHardwareIdProvider.ParseDownloadHtml("downloadInformation[0].files[0].url = 'https://catalog.sf.dl.delivery.mp.microsoft.com/x/net.cab';"));

        using var env = new DriverEnv();
        env.Http.Routes["https://www.catalog.update.microsoft.com/Search.aspx"] = Encoding.UTF8.GetBytes(CatalogDriverHtml);
        env.Http.Routes["https://www.catalog.update.microsoft.com/DownloadDialog.aspx"] = Encoding.UTF8.GetBytes("downloadInformation[0].files[0].url = 'https://catalog.sf.dl.delivery.mp.microsoft.com/x/net.cab';");
        env.Http.Routes["https://catalog.sf.dl.delivery.mp.microsoft.com/x/net.cab"] = DriverEnv.FakeCabBytes;
        var cat = new CatalogHardwareIdProvider(env.Services(new FakeCabWithInf()));
        Assert.IsAssignableFrom<IFallbackDriverProvider>(cat);
        Assert.Null(await cat.ResolveForThisDeviceAsync("Windows11", default));   // arbeitet nur je Hardware-ID
        var packs = await cat.FindForHardwareIdsAsync(new[] { "PCI\\VEN_8086&DEV_15F3", "pci\\ven_8086&dev_15f3", "PCI\\VEN_8086&DEV_0001" }, "Windows11", default);
        Assert.Single(packs);   // gleiche Update-ID wird dedupliziert
        var dest = Path.Combine(env.Root, "cat");
        await cat.DownloadAndExtractAsync(packs[0], dest, default);
        Assert.NotEmpty(Directory.GetFiles(dest, "*.inf", SearchOption.AllDirectories));
        await Assert.ThrowsAsync<ArgumentException>(() => cat.DownloadAndExtractAsync(packs[0] with { DownloadUrl = "http://x" }, dest, default));
    }

    sealed class FakeCabWithInf : ICabExtractor
    {
        public Task<IReadOnlyList<string>> ExtractAsync(string cabPath, string destinationFolder, string? onlyFileName, CancellationToken ct)
        {
            Directory.CreateDirectory(destinationFolder);
            var p = Path.Combine(destinationFolder, "net.inf"); File.WriteAllText(p, "[Version]\nClass=Net\n");
            return Task.FromResult<IReadOnlyList<string>>(new[] { p });
        }
    }

    // ---------- Manager ----------

    static DriverManager Manager(DriverEnv env, IDeviceInfo? dev, params string[] vendors)
    {
        if (vendors.Length > 0) env.Options.EnabledVendors = vendors;
        return DriverManager.CreateDefault(env.Services(new FakeCab("x.xml", "<a/>"), dev));
    }

    [Theory]
    [InlineData("Dell Inc.", "Dell")]
    [InlineData("HP", "HP")]
    [InlineData("Hewlett-Packard", "HP")]
    [InlineData("LENOVO", "Lenovo")]
    [InlineData("Microsoft Corporation", "Microsoft")]
    public void Manager_WaehltProviderNachHersteller(string manufacturer, string expected)
    {
        using var env = new DriverEnv();
        Assert.Equal(expected, Manager(env, null).SelectProvider(manufacturer)!.Vendor);
    }

    [Fact]
    public void Manager_UnbekannterHerstellerFallbackNurWennAktiviert()
    {
        using var env = new DriverEnv();
        Assert.Null(Manager(env, null).SelectProvider("ASUSTeK COMPUTER INC."));   // Standard: Catalog nicht aktiv
        using var env2 = new DriverEnv();
        Assert.Equal("Catalog", Manager(env2, null, "Dell", "Catalog").SelectProvider("ASUSTeK COMPUTER INC.")!.Vendor);
        Assert.Equal("Dell", Manager(env2, null, "Dell", "Catalog").SelectProvider("Dell Inc.")!.Vendor);   // spezifisch vor Fallback
        using var env3 = new DriverEnv();
        Assert.Null(Manager(env3, null, "HP").SelectProvider("Dell Inc."));   // deaktivierter Hersteller
        Assert.Null(Manager(env3, null).SelectProvider("Manual"));   // Manual wird nie automatisch gewählt
    }

    [Fact]
    public void Manager_ModellerkennungLaengstesMusterVendorFilter()
    {
        var models = new[]
        {
            new DriverModelConfig("L55", new[] { "Latitude 55" }, "L55"),
            new DriverModelConfig("L5550", new[] { "Latitude 5550", "0C98" }, "L5550"),
            new DriverModelConfig("P5", new[] { "Precision 5" }, "P5"),
            new DriverModelConfig("HP840", new[] { "EliteBook 840" }, "HP840", "HP"),
        };
        Assert.Equal("L5550", DriverManager.FindModel("Latitude 5550", "", models)!.Id);
        Assert.Equal("L5550", DriverManager.FindModel("Dell Foo", "0C98", models)!.Id);
        Assert.Null(DriverManager.FindModel("Virtual Machine", "", models));
        Assert.Equal("HP840", DriverManager.FindModel("HP EliteBook 840 G8", "", models, "HP")!.Id);
        Assert.Null(DriverManager.FindModel("HP EliteBook 840 G8", "", models, "Dell Inc."));   // Modell gehört zu HP
    }

    [Fact]
    public void Manager_LiestModelleUndOptionenAusWinImagerConfig()
    {
        var cfg = WinImagerConfig.Parse("""
            { "drivers": { "root": "input/drivers", "onNoMatch": "continue", "essentialOnly": false, "essentialClasses": ["Net"],
              "vendors": ["Dell", "HP"], "vendorCatalogUrls": { "hp": "https://example.hp.com/c.cab" },
              "models": [ { "id": "A", "match": ["Latitude 5350"], "path": "A", "dellSystemId": "0CB5" },
                          { "id": "B", "match": ["EliteBook"], "path": "B", "vendor": "HP", "systemId": "8A82", "scope": "all" } ] } }
            """);
        var models = DriverManager.ReadModels(cfg);
        Assert.Equal(("0CB5", ""), (models[0].SystemId, models[0].Vendor));   // altes Feld dellSystemId wird gelesen
        Assert.Equal(("HP", "8A82", "all"), (models[1].Vendor, models[1].SystemId, models[1].Scope));
        var o = DriverOptions.FromConfig(cfg, "/base");
        Assert.Equal("https://example.hp.com/c.cab", o.HpCatalogUrl);
        Assert.Equal("https://download.lenovo.com/cdrt/td/catalogv2.xml", o.LenovoCatalogUrl);   // Standardwert
        Assert.True(o.IsVendorEnabled("HP")); Assert.False(o.IsVendorEnabled("Lenovo"));
        Assert.False(o.EssentialOnly); Assert.Equal(new[] { "Net" }, o.EssentialClasses);
        Assert.Equal(NoMatchMode.Continue, DriverManager.ParseNoMatch(o.OnNoMatch));
        Assert.Equal(NoMatchMode.Prompt, DriverManager.ParseNoMatch(null));
        Assert.Throws<ArgumentException>(() => DriverManager.ParseNoMatch("quatsch"));
        Assert.Equal("B", models[1].ToJson()["id"]!.ToString());
        Assert.Equal("HP", models[1].ToJson()["vendor"]!.ToString());
    }

    [Fact]
    public void Manager_OnNoMatchPromptContinueAbort()
    {
        using var env = new DriverEnv();
        var m = Manager(env, null);
        Assert.False(m.ResolveNoMatch(NoMatchMode.Continue, "X"));
        Assert.Throws<InvalidOperationException>(() => m.ResolveNoMatch(NoMatchMode.Abort, "X"));
        Assert.False(m.ResolveNoMatch(NoMatchMode.Prompt, "X", _ => true));
        Assert.Throws<OperationCanceledException>(() => m.ResolveNoMatch(NoMatchMode.Prompt, "X", _ => false));
        Assert.Throws<InvalidOperationException>(() => m.ResolveNoMatch(NoMatchMode.Prompt, "X"));   // ohne Rückfrage sicher abbrechen
    }

    [Fact]
    public async Task Manager_ImportThisDeviceLenovoEndToEndUndUpdate()
    {
        using var env = new DriverEnv();
        env.Http.Routes[env.Options.LenovoCatalogUrl] = Encoding.UTF8.GetBytes(LenovoXml);
        env.Http.Routes["https://download.lenovo.com/pccbbs/mobiles/n3xxx_w11.exe"] = new byte[] { 1, 2, 3 };
        var dev = new DeviceInfo("LENOVO", "21CBCTO1WW", ProductName: "21CBCTO1WW", ProductVersion: "ThinkPad X1 Carbon Gen 10");
        var mgr = Manager(env, dev);
        var model = await mgr.ImportThisDeviceAsync(default);
        Assert.Equal(("ThinkPad-X1-Carbon-Gen-10", "Lenovo", "21CB"), (model!.Id, model.Vendor, model.SystemId));
        Assert.Contains("21CB", model.Match);
        Assert.True(File.Exists(Path.Combine(env.Options.DriversRoot, model.Id, "pack", "net", "lan.inf")));
        Assert.True(File.Exists(Path.Combine(env.Options.DriversRoot, model.Id, "manifest.json")));
        Assert.Contains(env.Runner.Calls, c => c.File.EndsWith("n3xxx_w11.exe") && c.Args.Any(a => a.StartsWith("/DIR=")));

        var r1 = await mgr.UpdateAsync(new[] { model }, false, default);
        Assert.Equal(new[] { model.Id }, r1.Current);   // gleiche Version -> aktuell
        Directory.Delete(Path.Combine(env.Options.DriversRoot, model.Id, "pack"), true);
        var r2 = await mgr.UpdateAsync(new[] { model }, false, default);
        Assert.Equal(new[] { model.Id }, r2.Updated);   // Paket fehlt -> neu geladen
        // Kein Treffer -> null (onNoMatch greift im Aufrufer)
        env.Http.Routes[env.Options.LenovoCatalogUrl] = Encoding.UTF8.GetBytes("<ModelList/>");
        env.Options.CacheHours = 0;
        var mgr2 = Manager(new DriverEnv { Options = env.Options, Http = env.Http, Runner = env.Runner }, dev);
        Assert.Null(await mgr2.ImportThisDeviceAsync(default));
    }

    [Fact]
    public async Task Manager_UpdateOhneKatalogUndOhnePaketBrichtAbMitPaketWarnt()
    {
        using var env = new DriverEnv();
        env.Http.Offline = true;
        var mgr = Manager(env, null);
        var m = new DriverModelConfig("L", new[] { "Latitude 5350" }, "L", "Dell", "0CB5");
        await Assert.ThrowsAsync<InvalidOperationException>(() => mgr.UpdateAsync(new[] { m }, false, default));
        Directory.CreateDirectory(Path.Combine(env.Options.DriversRoot, "L", "pack"));
        var r = await mgr.UpdateAsync(new[] { m }, false, default);
        Assert.Equal(new[] { "L" }, r.Failed);   // vorhandenes Paket wird weiterverwendet
    }

    static string MkInf(string dir, string name, string cls, bool guid = false, bool utf16 = false)
    {
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name);
        var text = guid ? $"[Version]\r\nSignature=\"$Windows NT$\"\r\nClassGuid={{{cls}}} ; Kommentar\r\n" : $"; x\r\n[Version]\r\nClass={cls}\r\n";
        File.WriteAllText(p, text, utf16 ? Encoding.Unicode : new UTF8Encoding(false));
        return p;
    }

    [Fact]
    public void EssentialFilter_KlassenGuidUtf16UndUnterordner()
    {
        using var env = new DriverEnv();
        var pack = Path.Combine(env.Root, "pack");
        MkInf(Path.Combine(pack, "storage"), "iaStor.inf", "SCSIAdapter");
        MkInf(Path.Combine(pack, "storage", "sub"), "sub.inf", "HDC");           // Unterordner entfällt
        MkInf(Path.Combine(pack, "lan"), "lan.inf", "net", utf16: true);          // Groß-/Kleinschreibung + UTF-16
        MkInf(Path.Combine(pack, "chipset"), "chip.inf", "4D36E97D-E325-11CE-BFC1-08002BE10318", guid: true);   // nur GUID -> System
        MkInf(Path.Combine(pack, "gpu"), "gpu.inf", "Display");
        MkInf(Path.Combine(pack, "audio"), "snd.inf", "MEDIA");
        var s = DriverManager.SelectEssentialDirs(pack, new[] { "SCSIAdapter", "HDC", "Net", "System" });
        Assert.Equal(6, s.TotalInf); Assert.Equal(4, s.SelectedInf);
        Assert.Equal(3, s.Dirs.Count);   // storage (inkl. sub), lan, chipset
        Assert.DoesNotContain(s.Dirs, d => d.EndsWith("sub"));
        Assert.Equal(1, DriverManager.SelectEssentialDirs(pack, new[] { "display" }).SelectedInf);
        Assert.Empty(DriverManager.SelectEssentialDirs(pack, new[] { "Gibts" }).Dirs);
        Assert.Equal("net", DriverManager.GetInfClass(Path.Combine(pack, "lan", "lan.inf")));
    }

    [Fact]
    public void Medium_EssentialOnlyScopeUndRueckfallAufGanzesPaket()
    {
        using var env = new DriverEnv();
        var mgr = Manager(env, null);
        var pack = Path.Combine(env.Options.DriversRoot, "M1", "pack");
        MkInf(Path.Combine(pack, "lan"), "lan.inf", "Net"); File.WriteAllText(Path.Combine(pack, "lan", "lan.sys"), "x");
        MkInf(Path.Combine(pack, "gpu"), "gpu.inf", "Display");
        var m1 = new DriverModelConfig("M1", new[] { "M1" }, "M1");
        var media = Path.Combine(env.Root, "media");
        mgr.CopyToMedia(new[] { m1 }, media, true, new[] { "Net" });
        var t = Path.Combine(media, "WinImager", "Drivers", "M1");
        Assert.True(File.Exists(Path.Combine(t, "lan", "lan.inf")));
        Assert.True(File.Exists(Path.Combine(t, "lan", "lan.sys")));
        Assert.False(Directory.Exists(Path.Combine(t, "gpu")));

        var media2 = Path.Combine(env.Root, "media2");
        mgr.CopyToMedia(new[] { m1 }, media2, true, new[] { "Gibts.Nicht" });   // nichts gefunden -> ganzes Paket
        Assert.True(File.Exists(Path.Combine(media2, "WinImager", "Drivers", "M1", "pack", "gpu", "gpu.inf")));

        var media3 = Path.Combine(env.Root, "media3");
        mgr.CopyToMedia(new[] { m1 with { Scope = "all" } }, media3, true, new[] { "Net" });   // scope all schlägt Filter
        Assert.True(File.Exists(Path.Combine(media3, "WinImager", "Drivers", "M1", "pack", "gpu", "gpu.inf")));
        var m2 = m1 with { Scope = "essential" };
        var media4 = Path.Combine(env.Root, "media4");
        mgr.CopyToMedia(new[] { m2 }, media4, false, new[] { "Net" });   // scope essential schlägt globales false
        Assert.False(Directory.Exists(Path.Combine(media4, "WinImager", "Drivers", "M1", "gpu")));
        Assert.Throws<DirectoryNotFoundException>(() => mgr.CopyToMedia(new[] { new DriverModelConfig("X", new[] { "X" }, "X") }, media4));
        var st = mgr.Status(new[] { m1, new DriverModelConfig("X", Array.Empty<string>(), "X") });
        Assert.True(st[0].Exists); Assert.Equal(2, st[0].InfCount); Assert.False(st[1].Exists);
    }

    [Fact]
    public async Task Manager_ManualImportUndHardwareIdFallbackBenoetigtAktivierung()
    {
        using var env = new DriverEnv();
        var src = Path.Combine(env.Root, "eigen"); MkInf(src, "a.inf", "Net");
        var mgr = Manager(env, null);
        var model = await mgr.ImportManualAsync(src, "Eigen-1", new[] { "Eigen" }, default);
        Assert.Equal(("Eigen-1", "Manual"), (model.Id, model.Vendor));
        Assert.True(File.Exists(Path.Combine(env.Options.DriversRoot, "Eigen-1", "pack", "a.inf")));
        await Assert.ThrowsAsync<ArgumentException>(() => mgr.ImportManualAsync(src, "ungültig!", new[] { "x" }, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => mgr.ImportByHardwareIdsAsync("Fallback", new[] { "x" }, default));   // Catalog nicht aktiviert
        // Manual-Modelle werden beim Update übersprungen
        var r = await mgr.UpdateAsync(new[] { model }, false, default);
        Assert.Empty(r.Updated.Concat(r.Current).Concat(r.Failed));
    }
}
