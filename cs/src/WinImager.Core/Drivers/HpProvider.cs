using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace WinImager.Core.Drivers;

public sealed record HpMapping(string SystemId, string SystemName, string OsName, string SoftPaqId);
public sealed record HpSoftPaq(string Id, string Name, string Version, string Url, string Md5, string Sha256, DateTime Date, long Size);
public sealed record HpCatalog(IReadOnlyList<HpMapping> Mappings, IReadOnlyDictionary<string, HpSoftPaq> SoftPaqs);
public sealed record HpMatch(HpMapping Mapping, HpSoftPaq Pack, string OsUsed, bool Fallback);

/// <summary>
/// HP Client Management Driver Pack Catalog (HPClientDriverPackCatalog.cab, ProductOSDriverPackList + SoftPaqList).
/// UNGEPRÜFT: Elementnamen aus dem Gedächtnis (HP Image Assistant / CMSL); der Parser arbeitet deshalb tolerant über lokale Elementnamen
/// (SystemId, SystemName, OSName, SoftPaqId / Id, Name, Version, Url, MD5, SHA256, Size, DateReleased).
/// </summary>
public sealed class HpProvider : IDriverProvider
{
    public const string AllowedHosts = @"(^|\.)hp\.com$|(^|\.)hpcloud\.hp\.com$";
    readonly DriverServices _s;
    Task<HpCatalog>? _catalog;

    public HpProvider(DriverServices services) { _s = services; }
    public string Vendor => "HP";
    public bool Matches(string manufacturer) => VendorNames.Normalize(manufacturer) == "HP";

    static string Child(XElement e, string name) => e.Elements().FirstOrDefault(c => string.Equals(c.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";

    public static HpCatalog ParseCatalog(XDocument xml)
    {
        var maps = new List<HpMapping>();
        foreach (var e in xml.Descendants().Where(x => x.Name.LocalName == "ProductOSDriverPack"))
        {
            var sp = Child(e, "SoftPaqId");
            if (sp.Length == 0) continue;
            foreach (var sid in Regex.Split(Child(e, "SystemId"), @"[,;\s]+").Where(x => x.Length > 0))
                maps.Add(new HpMapping(sid.ToUpperInvariant(), Child(e, "SystemName"), Child(e, "OSName"), sp.ToLowerInvariant()));
        }
        var paqs = new Dictionary<string, HpSoftPaq>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in xml.Descendants().Where(x => x.Name.LocalName == "SoftPaq"))
        {
            var id = Child(e, "Id");
            var url = Child(e, "Url");
            if (id.Length == 0 || url.Length == 0) continue;
            var dt = Child(e, "DateReleased"); if (dt.Length == 0) dt = Child(e, "Date");
            DateTime.TryParse(dt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
            long.TryParse(Child(e, "Size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
            paqs[id] = new HpSoftPaq(id.ToLowerInvariant(), Child(e, "Name"), Child(e, "Version"), url, Child(e, "MD5"), Child(e, "SHA256"), date, size);
        }
        return new HpCatalog(maps, new Dictionary<string, HpSoftPaq>(paqs, StringComparer.OrdinalIgnoreCase));
    }

    static int OsRelease(string osName)
    {
        // "Windows 11 64-bit, 24H2" -> 2402 (höher = neuer)
        var m = Regex.Match(osName, @"(\d{2})H([12])", RegexOptions.IgnoreCase);
        return m.Success ? int.Parse(m.Groups[1].Value) * 10 + int.Parse(m.Groups[2].Value) : 0;
    }
    static bool OsIs(string osName, string family) => osName.Contains(family, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(osName, @"(?i)arm|32-bit|x86");

    /// <summary>Neuestes Paket zur SysID (4-stellig hex, Win32_BaseBoard.Product) für das gewünschte Windows; Fallback auf Windows 10.</summary>
    public static HpMatch? FindPack(HpCatalog cat, string? sysId, string osCode = "Windows11")
    {
        if (string.IsNullOrWhiteSpace(sysId)) return null;
        var fams = osCode == "Windows11" ? new[] { "Windows 11", "Windows 10" } : new[] { "Windows 10" };
        foreach (var fam in fams)
        {
            var best = cat.Mappings.Where(m => string.Equals(m.SystemId, sysId.Trim(), StringComparison.OrdinalIgnoreCase) && OsIs(m.OsName, fam) && cat.SoftPaqs.ContainsKey(m.SoftPaqId))
                .Select(m => (Map: m, Pack: cat.SoftPaqs[m.SoftPaqId]))
                .OrderByDescending(x => OsRelease(x.Map.OsName)).ThenByDescending(x => x.Pack.Date).ThenByDescending(x => x.Pack.Version, StringComparer.Ordinal)
                .Select(x => new { x.Map, x.Pack }).FirstOrDefault();
            if (best != null) return new HpMatch(best.Map, best.Pack, fam.Replace(" ", ""), fam != (osCode == "Windows11" ? "Windows 11" : "Windows 10"));
        }
        return null;
    }

    public static IReadOnlyList<HpMatch> Search(HpCatalog cat, string query, string osCode = "Windows11")
    {
        var ids = cat.Mappings.Where(m => query.Length == 0 || m.SystemName.Contains(query, StringComparison.OrdinalIgnoreCase) || m.SystemId.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(m => m.SystemId).Distinct(StringComparer.OrdinalIgnoreCase);
        return ids.Select(i => FindPack(cat, i, osCode)).Where(x => x != null).Cast<HpMatch>()
            .OrderBy(x => x.Mapping.SystemName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static DriverPackInfo ToInfo(HpMatch m)
    {
        var fmt = Path.GetExtension(new Uri(m.Pack.Url).AbsolutePath).TrimStart('.').ToLowerInvariant();
        return new("HP", m.Mapping.SystemId, m.Mapping.SystemName, m.Pack.Version, m.Pack.Url, m.Pack.Sha256.Length > 0 ? m.Pack.Sha256 : m.Pack.Md5, fmt.Length > 0 ? fmt : "exe", m.OsUsed);
    }

    public Task<HpCatalog> GetCatalogAsync(CancellationToken ct) => _catalog ??= LoadAsync(ct);
    async Task<HpCatalog> LoadAsync(CancellationToken ct)
    {
        try { return ParseCatalog(await CatalogFetcher.GetAsync(_s, _s.Options.HpCatalogUrl, "HPClientDriverPackCatalog", true, "HPClientDriverPackCatalog.xml", AllowedHosts, ct).ConfigureAwait(false)); }
        catch { _catalog = null; throw; }
    }

    public async Task<IReadOnlyList<DriverPackInfo>> SearchAsync(string query, string osCode, CancellationToken ct)
        => Search(await GetCatalogAsync(ct).ConfigureAwait(false), query ?? "", osCode).Select(ToInfo).ToList();

    public async Task<DriverPackInfo?> ResolveForThisDeviceAsync(string osCode, CancellationToken ct)
    {
        var dev = _s.Device?.Read();
        if (dev == null || !Matches(dev.Manufacturer)) return null;
        var sysId = dev.BoardProduct.Length > 0 ? dev.BoardProduct : dev.SystemId;
        if (sysId.Length == 0) throw new InvalidOperationException("HP-Plattform-ID (Win32_BaseBoard.Product) konnte nicht gelesen werden.");
        var m = FindPack(await GetCatalogAsync(ct).ConfigureAwait(false), sysId, osCode);
        if (m == null) return null;
        if (m.Fallback) _s.Log.Warn($"[{dev.Model}] Kein Windows-11-Paket, verwende {m.OsUsed}-Paket.");
        return ToInfo(m);
    }

    public async Task<string> DownloadAndExtractAsync(DriverPackInfo pack, string destinationFolder, CancellationToken ct)
    {
        var file = await DriverIo.DownloadAsync(_s, pack.DownloadUrl, _s.Options.DownloadDir, AllowedHosts, pack.Sha256OrHash, ct).ConfigureAwait(false);
        var n = await PackExtractor.ExtractAsync(_s, file, destinationFolder, ExeExtractStyle.HpSoftPaq, ct).ConfigureAwait(false);
        _s.Log.Info($"HP-Treiberpaket entpackt: {Path.GetFileName(file)} ({n} INF)");
        return destinationFolder;
    }
}
