using System.Globalization;
using System.Xml.Linq;

namespace WinImager.Core.Drivers;

public sealed record DellModelRef(string Name, string SystemId);

public sealed record DellCatalogEntry(string FileName, string Url, string Format, long Size, string Sha256, string Md5, DateTime Date,
    string DellVersion, string Release, string Type, IReadOnlyList<string> Os, IReadOnlyList<DellModelRef> Models);

public sealed record DellMatch(DellCatalogEntry Pack, string OsUsed, bool Fallback);

public sealed record DellModelRow(string Name, string SystemId, DellCatalogEntry Pack, string OsUsed);

/// <summary>Dell: DriverPackCatalog.cab (Dell Command | Deploy Driver Pack Catalog). Port von Dell.ps1.</summary>
public sealed class DellProvider : IDriverProvider
{
    public const string AllowedHosts = @"^(downloads|dl)\.dell\.com$";
    static readonly XNamespace Ns = "openmanage/cm/dm";
    readonly DriverServices _s;
    Task<IReadOnlyList<DellCatalogEntry>>? _catalog;

    public DellProvider(DriverServices services) { _s = services; }
    public string Vendor => "Dell";
    public bool Matches(string manufacturer) => VendorNames.Normalize(manufacturer) == "Dell";

    // ---------- reine Parser/Auswahl (testbar) ----------

    public static IReadOnlyList<DellCatalogEntry> ParseCatalog(XDocument xml)
    {
        var root = xml.Root!;
        var baseLoc = (string?)root.Attribute("baseLocation");
        if (string.IsNullOrWhiteSpace(baseLoc)) baseLoc = "downloads.dell.com";
        var list = new List<DellCatalogEntry>();
        foreach (var p in root.Elements(Ns + "DriverPackage"))
        {
            var path = (string?)p.Attribute("path");
            if (string.IsNullOrEmpty(path)) continue;
            var sha = p.Element(Ns + "Cryptography")?.Elements(Ns + "Hash").FirstOrDefault(h => (string?)h.Attribute("algorithm") == "SHA256")?.Value.Trim() ?? "";
            DateTime.TryParse((string?)p.Attribute("dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
            long.TryParse((string?)p.Attribute("size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
            var oss = p.Element(Ns + "SupportedOperatingSystems")?.Elements(Ns + "OperatingSystem").Select(o => $"{(string?)o.Attribute("osCode")}|{(string?)o.Attribute("osArch")}").ToList() ?? new();
            var models = p.Element(Ns + "SupportedSystems")?.Elements(Ns + "Brand").SelectMany(b => b.Elements(Ns + "Model"))
                .Select(m => new DellModelRef((string?)m.Attribute("name") ?? "", (string?)m.Attribute("systemID") ?? "")).ToList() ?? new();
            var segs = path.Split('/');
            list.Add(new DellCatalogEntry(segs[^1], $"https://{baseLoc}/" + string.Join("/", segs.Select(Uri.EscapeDataString)),
                ((string?)p.Attribute("format") ?? "").ToLowerInvariant(), size, sha, (string?)p.Attribute("hashMD5") ?? "", date,
                (string?)p.Attribute("dellVersion") ?? "", (string?)p.Attribute("releaseID") ?? "", (string?)p.Attribute("type") ?? "", oss, models));
        }
        return list;
    }

    static bool IsDriverFormat(DellCatalogEntry p) => p.Format is "cab" or "exe";
    static bool HasOs(DellCatalogEntry p, string os) => p.Os.Contains($"{os}|x64", StringComparer.OrdinalIgnoreCase);

    /// <summary>Neuestes Windows-Paket zu SystemID oder Modellname; Fallback auf Windows 10, wenn es kein Windows-11-Paket gibt.</summary>
    public static DellMatch? FindPack(IEnumerable<DellCatalogEntry> packs, string? systemId, string? model, string osCode = "Windows11")
    {
        var all = packs as IList<DellCatalogEntry> ?? packs.ToList();
        bool Hit(DellCatalogEntry p) =>
            (!string.IsNullOrEmpty(systemId) && p.Models.Any(m => string.Equals(m.SystemId, systemId, StringComparison.OrdinalIgnoreCase))) ||
            (!string.IsNullOrEmpty(model) && p.Models.Any(m => string.Equals(m.Name, model, StringComparison.OrdinalIgnoreCase)));
        var order = osCode == "Windows11" ? new[] { "Windows11", "Windows10" } : new[] { osCode };
        foreach (var os in order)
        {
            var best = all.Where(p => p.Type == "win" && IsDriverFormat(p) && HasOs(p, os) && Hit(p))
                .OrderByDescending(p => p.Date).ThenByDescending(p => p.DellVersion, StringComparer.Ordinal).FirstOrDefault();
            if (best != null) return new DellMatch(best, os, os != osCode);
        }
        return null;
    }

    /// <summary>Neuestes WinPE-Treiberpaket (z. B. WinPE11.0-Drivers: Speichertreiber für RAID/VMD in der boot.wim).</summary>
    public static DellCatalogEntry? FindWinPEPack(IEnumerable<DellCatalogEntry> packs, string peCode = "winpe11x")
        => packs.Where(p => p.Type == "winpe" && HasOs(p, peCode) && p.Format == "cab").OrderByDescending(p => p.Date).FirstOrDefault();

    /// <summary>Liste für die Modellsuche: je SystemID das neueste Paket.</summary>
    public static IReadOnlyList<DellModelRow> ModelList(IEnumerable<DellCatalogEntry> packs, string filter = "", string osCode = "Windows11")
    {
        var rows = new Dictionary<string, DellModelRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in packs.Where(p => p.Type == "win" && IsDriverFormat(p)))
        {
            var os = new[] { osCode, "Windows10" }.FirstOrDefault(o => HasOs(p, o));
            if (os == null) continue;
            foreach (var m in p.Models)
            {
                if (filter.Length > 0 && !m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) && !m.SystemId.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                if (!rows.TryGetValue(m.SystemId, out var cur) || (os == osCode && cur.OsUsed != osCode) || (os == cur.OsUsed && p.Date > cur.Pack.Date))
                    rows[m.SystemId] = new DellModelRow(m.Name, m.SystemId, p, os);
            }
        }
        return rows.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.SystemId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static DriverPackInfo ToInfo(DellCatalogEntry p, string modelId, string modelName, string osUsed)
        => new("Dell", modelId, modelName, p.DellVersion, p.Url, p.Sha256.Length > 0 ? p.Sha256 : p.Md5, p.Format, osUsed);

    // ---------- Provider ----------

    public Task<IReadOnlyList<DellCatalogEntry>> GetCatalogAsync(CancellationToken ct)
        => _catalog ??= LoadAsync(ct);

    async Task<IReadOnlyList<DellCatalogEntry>> LoadAsync(CancellationToken ct)
    {
        try { return ParseCatalog(await CatalogFetcher.GetAsync(_s, _s.Options.DellCatalogUrl, "DriverPackCatalog", true, "DriverPackCatalog.xml", AllowedHosts, ct).ConfigureAwait(false)); }
        catch { _catalog = null; throw; }
    }

    public async Task<IReadOnlyList<DriverPackInfo>> SearchAsync(string query, string osCode, CancellationToken ct)
    {
        var packs = await GetCatalogAsync(ct).ConfigureAwait(false);
        return ModelList(packs, query ?? "", osCode).Select(r => ToInfo(r.Pack, r.SystemId, r.Name, r.OsUsed)).ToList();
    }

    public async Task<DriverPackInfo?> ResolveForThisDeviceAsync(string osCode, CancellationToken ct)
    {
        var dev = _s.Device?.Read();
        if (dev == null || !Matches(dev.Manufacturer)) return null;
        var sysId = dev.Sku.Length > 0 ? dev.Sku : dev.SystemId;
        if (sysId.Length == 0) throw new InvalidOperationException("System-ID (SystemSKUNumber) konnte nicht gelesen werden.");
        var packs = await GetCatalogAsync(ct).ConfigureAwait(false);
        var f = FindPack(packs, sysId, dev.Model, osCode);
        if (f == null) return null;
        if (f.Fallback) _s.Log.Warn($"[{dev.Model}] Kein Windows-11-Paket, verwende {f.OsUsed}-Paket.");
        var name = f.Pack.Models.FirstOrDefault(m => string.Equals(m.SystemId, sysId, StringComparison.OrdinalIgnoreCase))?.Name ?? dev.Model;
        return ToInfo(f.Pack, sysId, name, f.OsUsed);
    }

    public async Task<string> DownloadAndExtractAsync(DriverPackInfo pack, string destinationFolder, CancellationToken ct)
    {
        var file = await DriverIo.DownloadAsync(_s, pack.DownloadUrl, _s.Options.DownloadDir, AllowedHosts, pack.Sha256OrHash, ct).ConfigureAwait(false);
        var n = await PackExtractor.ExtractAsync(_s, file, destinationFolder, ExeExtractStyle.Dell, ct).ConfigureAwait(false);
        _s.Log.Info($"Dell-Treiberpaket entpackt: {Path.GetFileName(file)} ({n} INF)");
        return destinationFolder;
    }

    /// <summary>Neuestes WinPE-Speichertreiberpaket (für boot.wim) oder null.</summary>
    public async Task<DriverPackInfo?> FindWinPEPackAsync(CancellationToken ct, string peCode = "winpe11x")
    {
        var p = FindWinPEPack(await GetCatalogAsync(ct).ConfigureAwait(false), peCode);
        return p == null ? null : ToInfo(p, "winpe", p.FileName, peCode);
    }
}
