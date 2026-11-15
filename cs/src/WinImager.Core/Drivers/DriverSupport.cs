using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WinImager.Core.Drivers;

/// <summary>Geräteinformationen (Adapter: WMI auf Windows, Fake in Tests). Nicht verfügbare Werte sind leer, nie null.</summary>
public interface IDeviceInfo
{
    string Manufacturer { get; }    // Win32_ComputerSystem.Manufacturer
    string Model { get; }           // Win32_ComputerSystem.Model
    string Sku { get; }             // Win32_ComputerSystem.SystemSKUNumber (Dell: System-ID, Surface: SKU-Name)
    string SystemId { get; }        // beste herstellerspezifische ID, falls der Adapter eine ermitteln kann (sonst leer)
    string Serial { get; }          // Win32_BIOS.SerialNumber
    string BoardProduct { get; }    // Win32_BaseBoard.Product (HP: Plattform-/SysID, z. B. 8A82)
    string ProductName { get; }     // Win32_ComputerSystemProduct.Name (Lenovo: Machine-Type + Modellnummer, z. B. 21CBCTO1WW)
    string ProductVersion { get; }  // Win32_ComputerSystemProduct.Version (Lenovo: Anzeigename, z. B. ThinkPad X1 Carbon Gen 10)
    string Family => "";            // Win32_ComputerSystem.SystemFamily (z. B. "Surface Laptop"); optional
}

public sealed record DeviceInfo(string Manufacturer, string Model, string Sku = "", string SystemId = "", string Serial = "",
    string BoardProduct = "", string ProductName = "", string ProductVersion = "", string Family = "") : IDeviceInfo;

public interface IDeviceInfoSource { IDeviceInfo Read(); }

/// <summary>Hardware-IDs von Geräten ohne Treiber (Adapter: Win32_PnPEntity mit ConfigManagerErrorCode 28). Nur für den optionalen Katalog-Fallback.</summary>
public interface IHardwareIdSource { IReadOnlyList<string> GetMissingDriverHardwareIds(); }

/// <summary>Startet externe Programme (Selbstentpacker, msiexec). Hinter Interface, damit Tests ohne Windows laufen.</summary>
public interface IProgramRunner { void Run(string file, IEnumerable<string> args, int[] allowedExitCodes, string activity); }

public sealed class ProcessProgramRunner : IProgramRunner
{
    readonly ProcessRunner _runner;
    public ProcessProgramRunner(ProcessRunner runner) { _runner = runner; }
    public void Run(string file, IEnumerable<string> args, int[] allowedExitCodes, string activity)
        => _runner.Run(file, args, allowedExitCodes, activity, noLogOutput: true);
}

/// <summary>Verzeichnisse und Standardwerte der Treiberverwaltung. <see cref="FromConfig"/> liest ausschließlich über WinImagerConfig.</summary>
public sealed class DriverOptions
{
    public string DriversRoot { get; set; } = "";
    public string CacheDir => Path.Combine(DriversRoot, "_catalog");
    public string DownloadDir => Path.Combine(DriversRoot, "_downloads");
    public int CacheHours { get; set; } = 24;
    public string OsCode { get; set; } = "Windows11";   // Windows11 | Windows10
    // Katalog-URLs: aus drivers.vendorCatalogUrls.* überschreibbar. Standardwerte siehe Bericht (HP/Lenovo/Surface ungeprüft).
    public string DellCatalogUrl { get; set; } = "https://downloads.dell.com/catalog/DriverPackCatalog.cab";
    public string HpCatalogUrl { get; set; } = "https://hpia.hpcloud.hp.com/downloads/driverpackcatalog/HPClientDriverPackCatalog.cab";
    public string LenovoCatalogUrl { get; set; } = "https://download.lenovo.com/cdrt/td/catalogv2.xml";
    public string SurfacePacksPath { get; set; } = "";   // optionale Datei; leer = eingebaute (leere) Tabelle
    public string UpdateCatalogBaseUrl { get; set; } = "https://www.catalog.update.microsoft.com";
    public IReadOnlyList<string> EnabledVendors { get; set; } = new[] { "Dell", "HP", "Lenovo", "Microsoft", "Manual" };
    public string OnNoMatch { get; set; } = "prompt";
    public bool EssentialOnly { get; set; } = true;
    public IReadOnlyList<string> EssentialClasses { get; set; } = new[] { "SCSIAdapter", "HDC", "Net", "System" };

    public static DriverOptions FromConfig(WinImagerConfig c, string baseDir)
    {
        string Url(string key, string def) { var v = c.Str("drivers.vendorCatalogUrls." + key); return v.Length > 0 ? v : def; }
        var d = new DriverOptions();
        var root = c.Str("drivers.root", "input/drivers");
        d.DriversRoot = Path.IsPathRooted(root) ? root : Path.GetFullPath(Path.Combine(baseDir, root));
        d.CacheHours = c.Int("drivers.dell.cacheHours", 24);
        var os = c.Str("drivers.dell.osCode", "Windows11");
        d.OsCode = os.Length > 0 ? os : "Windows11";
        d.DellCatalogUrl = Url("dell", d.DellCatalogUrl);
        d.HpCatalogUrl = Url("hp", d.HpCatalogUrl);
        d.LenovoCatalogUrl = Url("lenovo", d.LenovoCatalogUrl);
        d.UpdateCatalogBaseUrl = Url("updateCatalog", d.UpdateCatalogBaseUrl);
        var sp = Url("surfacePacks", "");
        d.SurfacePacksPath = sp.Length == 0 || Path.IsPathRooted(sp) ? sp : Path.GetFullPath(Path.Combine(baseDir, sp));
        var vendors = c.Strings("drivers.vendors");
        if (vendors.Length > 0) d.EnabledVendors = vendors;
        else if (c.Has("drivers.vendors")) d.EnabledVendors = new[] { "Manual" };   // Liste vorhanden, aber leer: alle Katalogquellen aus
        d.OnNoMatch = c.Str("drivers.onNoMatch", "prompt");
        d.EssentialOnly = c.Bool("drivers.essentialOnly", true);
        var cls = c.Strings("drivers.essentialClasses");
        if (cls.Length > 0) d.EssentialClasses = cls;
        return d;
    }

    public bool IsVendorEnabled(string vendor) => EnabledVendors.Any(v => VendorNames.Same(v, vendor));
}

/// <summary>Gemeinsame Dienste, die jeder Provider bekommt (alles injizierbar).</summary>
public sealed record DriverServices(HttpClient Http, ICabExtractor Cab, IProgramRunner Runner, BuildLog Log, DriverOptions Options,
    IDeviceInfoSource? Device = null, IHardwareIdSource? HardwareIds = null);

public static class VendorNames
{
    /// <summary>Normalisiert Aliase: Surface -> Microsoft, Hewlett-Packard -> HP, Catalog/UpdateCatalog -> Catalog.</summary>
    public static string Normalize(string v)
    {
        var t = (v ?? "").Trim().ToLowerInvariant();
        if (t.Contains("dell") || t.Contains("alienware")) return "Dell";
        if (t == "hp" || t.Contains("hewlett") || t.StartsWith("hp ") || t.Contains("hp inc")) return "HP";
        if (t.Contains("lenovo")) return "Lenovo";
        if (t.Contains("microsoft") || t.Contains("surface")) return "Microsoft";
        if (t.StartsWith("manual")) return "Manual";
        if (t.Contains("catalog")) return "Catalog";
        return (v ?? "").Trim();
    }
    public static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
}

public static class ModelIds
{
    static readonly Regex Bad = new("[^A-Za-z0-9._]+");
    static readonly Regex Valid = new("^[A-Za-z0-9._-]+$");

    /// <summary>"Latitude 5550" -> "Latitude-5550" (dateisystemsicher, passt zu drivers.models[].id).</summary>
    public static string FromName(string modelName)
    {
        var id = Bad.Replace((modelName ?? "").Trim(), "-").Trim('-');
        if (id.Length == 0 || id.Trim('.').Length == 0) throw new ArgumentException($"Modellname ergibt keine gültige ID: '{modelName}'");
        return id;
    }
    public static void Validate(string id)
    {
        if (!Valid.IsMatch(id ?? "") || id!.Trim('.').Length == 0) throw new ArgumentException($"Ungültige Modell-ID: {id}");
    }
}

public static class DriverIo
{
    public static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>Prüft SHA-256 (64 Hex) oder MD5 (32 Hex); leerer Wert = keine Prüfung möglich = ok.</summary>
    public static bool HashMatches(string file, string expected)
    {
        expected = (expected ?? "").Trim();
        if (expected.Length == 0) return true;
        using var fs = File.OpenRead(file);
        var actual = expected.Length == 32 ? Convert.ToHexString(MD5.HashData(fs)) : Convert.ToHexString(SHA256.HashData(fs));
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
    }

    public static void EnsureAllowedUrl(string url, string hostRegex)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException($"Nur HTTPS-Downloads erlaubt: '{url}' - Abbruch.");
        if (!Regex.IsMatch(u.Host, hostRegex, RegexOptions.IgnoreCase))
            throw new InvalidOperationException($"Unerwarteter Download-Host '{u.Host}' - Abbruch.");
    }

    public static string FileNameFromUrl(string url)
    {
        var n = Path.GetFileName(Uri.UnescapeDataString(new Uri(url).AbsolutePath));
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        return n.Length == 0 || n.Trim('.').Length == 0 ? "download.bin" : n;
    }

    /// <summary>Download mit Host-Allowlist, .part-Datei und Prüfsumme; vorhandene passende Datei wird wiederverwendet.</summary>
    public static async Task<string> DownloadAsync(DriverServices s, string url, string folder, string hostRegex, string expectedHash, CancellationToken ct, string? fileName = null)
    {
        EnsureAllowedUrl(url, hostRegex);
        Directory.CreateDirectory(folder);
        var name = fileName ?? FileNameFromUrl(url);
        var dest = Path.Combine(folder, name);
        if (File.Exists(dest) && HashMatches(dest, expectedHash)) { s.Log.Info($"Treiberpaket bereits geladen (Prüfsumme ok): {name}"); return dest; }
        s.Log.Info($"Lade Treiberpaket {name} ...");
        var tmp = dest + ".part";
        const int maxAttempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            try { await DownloadOnceAsync(s, url, tmp, ct).ConfigureAwait(false); break; }
            catch (Exception ex) when (attempt < maxAttempts && !ct.IsCancellationRequested && (ex is HttpRequestException || ex is IOException || ex is TaskCanceledException))
            {
                s.Log.Warn($"Download unterbrochen ({ex.GetBaseException().Message}) - Versuch {attempt}/{maxAttempts}, setze fort ...");
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct).ConfigureAwait(false);
            }
        }
        if (!HashMatches(tmp, expectedHash)) { TryDelete(tmp); throw new InvalidDataException($"Prüfsumme von {name} stimmt nicht mit dem Katalog überein - Datei verworfen."); }
        File.Move(tmp, dest, true);
        return dest;
    }

    /// <summary>Ein Download-Versuch; setzt eine vorhandene .part-Datei per Range-Anfrage fort (sonst von vorn).</summary>
    static async Task DownloadOnceAsync(DriverServices s, string url, string tmp, CancellationToken ct)
    {
        long have = File.Exists(tmp) ? new FileInfo(tmp).Length : 0;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
        using var resp = await s.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var resume = have > 0 && resp.StatusCode == System.Net.HttpStatusCode.PartialContent;
        if (have > 0 && resp.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable) { TryDelete(tmp); throw new IOException("Fortsetzen nicht möglich, starte neu."); }
        resp.EnsureSuccessStatusCode();
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(tmp, resume ? FileMode.Append : FileMode.Create, FileAccess.Write);
        await src.CopyToAsync(dst, ct).ConfigureAwait(false);
    }

    public static void TryDelete(string path) { try { File.Delete(path); } catch { } }
    public static void TryDeleteDir(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { } }

    public static int CountInf(string dir) => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.inf", SearchOption.AllDirectories).Count() : 0;

    public static void CopyDirectory(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var d in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, d)));
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)) File.Copy(f, Path.Combine(dst, Path.GetRelativePath(src, f)), true);
    }

    public static XDocument LoadXml(string path)
    {
        using var r = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(r);
    }
    public static XDocument ParseXml(string xml)
    {
        using var r = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(r);
    }

    /// <summary>Eine echte CAB beginnt mit "MSCF" (sonst z. B. Fehler-/Anmeldeseite von Proxy/Firewall).</summary>
    public static bool IsCab(byte[] data) => data.Length >= 4 && data[0] == 'M' && data[1] == 'S' && data[2] == 'C' && data[3] == 'F';
}

/// <summary>Lädt (mit Cache und Offline-Rückfall) einen Herstellerkatalog, optional aus einer CAB.</summary>
public static class CatalogFetcher
{
    public static async Task<XDocument> GetAsync(DriverServices s, string url, string cacheName, bool isCab, string innerName, string hostRegex, CancellationToken ct)
    {
        var dir = s.Options.CacheDir;
        Directory.CreateDirectory(dir);
        var xmlPath = Path.Combine(dir, cacheName + ".xml");
        var fresh = File.Exists(xmlPath) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(xmlPath)).TotalHours < s.Options.CacheHours;
        if (!fresh)
        {
            try
            {
                DriverIo.EnsureAllowedUrl(url, hostRegex);
                s.Log.Info($"Lade Katalog {cacheName} ...");
                var data = await s.Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
                var tmpXml = xmlPath + ".new";
                if (isCab) await ExtractCatalogAsync(s, data, dir, cacheName, innerName, tmpXml, ct).ConfigureAwait(false);
                else await File.WriteAllBytesAsync(tmpXml, data, ct).ConfigureAwait(false);
                DriverIo.LoadXml(tmpXml);   // wirft, wenn kein gültiges XML
                File.Move(tmpXml, xmlPath, true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (File.Exists(xmlPath)) s.Log.Warn($"Katalog {cacheName} nicht erreichbar/lesbar, verwende Cache: {ex.Message}");
                else throw new InvalidOperationException($"Katalog {cacheName} nicht erreichbar und kein Cache vorhanden: {ex.Message}", ex);
            }
        }
        return DriverIo.LoadXml(xmlPath);
    }

    static async Task ExtractCatalogAsync(DriverServices s, byte[] data, string dir, string cacheName, string innerName, string targetXml, CancellationToken ct)
    {
        s.Log.Info($"Katalog {cacheName} heruntergeladen: {data.Length} Bytes");
        if (!DriverIo.IsCab(data))
        {
            var head = System.Text.RegularExpressions.Regex.Replace(System.Text.Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 200)), @"\s+", " ").Trim();
            throw new InvalidDataException($"Der Download ist keine CAB-Datei (vermutlich Proxy/Firewall oder Fehlerseite). Anfang der Antwort: {head}");
        }
        var cab = Path.Combine(dir, cacheName + ".cab");
        await File.WriteAllBytesAsync(cab, data, ct).ConfigureAwait(false);
        var tmp = Path.Combine(dir, "_x_" + cacheName);
        DriverIo.TryDeleteDir(tmp);
        Directory.CreateDirectory(tmp);
        try
        {
            await s.Cab.ExtractAsync(cab, tmp, innerName, ct).ConfigureAwait(false);
            var found = Directory.EnumerateFiles(tmp, "*", SearchOption.AllDirectories).FirstOrDefault(f => string.Equals(Path.GetFileName(f), innerName, StringComparison.OrdinalIgnoreCase));
            if (found == null)
            {
                s.Log.Warn($"{innerName} nicht in der CAB, entpacke alles und nehme die erste XML.");
                await s.Cab.ExtractAsync(cab, tmp, null, ct).ConfigureAwait(false);
                found = Directory.EnumerateFiles(tmp, "*.xml", SearchOption.AllDirectories).FirstOrDefault();
            }
            if (found == null) throw new InvalidDataException("Keine XML-Datei in der Katalog-CAB gefunden.");
            File.Copy(found, targetXml, true);
        }
        finally { DriverIo.TryDeleteDir(tmp); }
    }
}

/// <summary>Wie ein selbstentpackendes Installationsprogramm (EXE) aufgerufen wird, um nur zu entpacken.</summary>
public sealed record ExeExtractStyle(Func<string, string[]> Args, int[] AllowedExitCodes)
{
    /// <summary>Dell-Konvention: /s /e="Ziel" (aus Dell.ps1; im ersten Windows-Lauf bestätigen).</summary>
    public static readonly ExeExtractStyle Dell = new(d => new[] { "/s", $"/e=\"{d}\"" }, new[] { 0, 2 });
    /// <summary>HP SoftPaq: -pdf -f "Ziel" -s -e (UNGEPRÜFT).</summary>
    public static readonly ExeExtractStyle HpSoftPaq = new(d => new[] { "-pdf", "-f", $"\"{d}\"", "-s", "-e" }, new[] { 0 });
    /// <summary>Lenovo (Inno Setup): /VERYSILENT /DIR="Ziel" /EXTRACT="YES" (UNGEPRÜFT).</summary>
    public static readonly ExeExtractStyle Lenovo = new(d => new[] { "/VERYSILENT", $"/DIR=\"{d}\"", "/EXTRACT=\"YES\"" }, new[] { 0 });
}

/// <summary>Entpackt CAB/ZIP/MSI/EXE nach Zielordner und prüft, dass INF-Dateien entstanden sind.</summary>
public static class PackExtractor
{
    public static async Task<int> ExtractAsync(DriverServices s, string file, string destination, ExeExtractStyle exeStyle, CancellationToken ct, bool requireInf = true, bool cleanDestination = true)
    {
        if (cleanDestination) DriverIo.TryDeleteDir(destination);
        Directory.CreateDirectory(destination);
        var ext = Path.GetExtension(file).ToLowerInvariant();
        switch (ext)
        {
            case ".cab": await s.Cab.ExtractAsync(file, destination, null, ct).ConfigureAwait(false); break;
            case ".zip": ZipFile.ExtractToDirectory(file, destination, true); break;
            case ".msi": s.Runner.Run("msiexec.exe", new[] { "/a", ProcessRunner.Quote(file), "/qn", $"TARGETDIR={ProcessRunner.Quote(destination)}" }, new[] { 0, 3010 }, "Treiberpaket entpacken (MSI)"); break;
            case ".exe": s.Runner.Run(file, exeStyle.Args(destination), exeStyle.AllowedExitCodes, "Treiberpaket entpacken (EXE)"); break;
            default: throw new NotSupportedException($"Nicht unterstütztes Paketformat '{ext}' ({Path.GetFileName(file)}). Paket manuell entpacken und den Ordner importieren.");
        }
        var n = DriverIo.CountInf(destination);
        if (requireInf && n == 0) throw new InvalidDataException($"Nach dem Entpacken von {Path.GetFileName(file)} wurden keine .inf-Dateien gefunden. Paket manuell entpacken und den Ordner importieren.");
        return n;
    }
}

/// <summary>manifest.json je Modellordner (wie in PowerShell, erweitert um vendor).</summary>
public static class DriverManifest
{
    public static JsonObject? Read(string dir)
    {
        var p = Path.Combine(dir, "manifest.json");
        if (!File.Exists(p)) return null;
        try { return JsonNode.Parse(File.ReadAllText(p)) as JsonObject; } catch { return null; }
    }
    public static void Write(string dir, JsonObject data)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), data.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new System.Text.UTF8Encoding(true));
    }
    /// <summary>Ist das lokal importierte Paket noch das neueste? (Quelle, Version und Prüfsumme gleich)</summary>
    public static bool IsCurrent(JsonObject? m, DriverPackInfo p)
    {
        if (m == null) return false;
        string S(string k) => m[k]?.ToString() ?? "";
        return VendorNames.Same(S("source"), p.Vendor) && S("version") == p.Version && string.Equals(S("sha256"), p.Sha256OrHash, StringComparison.OrdinalIgnoreCase);
    }
}
