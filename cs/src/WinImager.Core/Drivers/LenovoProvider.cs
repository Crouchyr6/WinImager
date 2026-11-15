using System.Globalization;
using System.Xml.Linq;

namespace WinImager.Core.Drivers;

public sealed record LenovoPack(string Os, string Version, DateTime Date, string Url);
public sealed record LenovoModel(string Name, IReadOnlyList<string> Types, IReadOnlyList<LenovoPack> Packs);
public sealed record LenovoMatch(LenovoModel Model, LenovoPack Pack, string OsUsed, bool Fallback);

/// <summary>
/// Lenovo: catalogv2.xml (Lenovo Client Deployment: Model/Types/SCCM-Pakete). UNGEPRÜFT: Struktur aus dem Gedächtnis
/// (&lt;Model name&gt;&lt;Types&gt;&lt;Type&gt;21CB&lt;/Type&gt;&lt;/Types&gt;&lt;SCCM os="win11" version date&gt;URL&lt;/SCCM&gt;&lt;/Model&gt;).
/// Der Katalog enthält keine Prüfsummen (Sha256OrHash leer). Der Machine-Type sind die ersten 4 Zeichen von
/// Win32_ComputerSystem.Model / Win32_ComputerSystemProduct.Name; der Anzeigename steht in Win32_ComputerSystemProduct.Version.
/// </summary>
public sealed class LenovoProvider : IDriverProvider
{
    public const string AllowedHosts = @"(^|\.)lenovo\.com$";
    readonly DriverServices _s;
    Task<IReadOnlyList<LenovoModel>>? _catalog;

    public LenovoProvider(DriverServices services) { _s = services; }
    public string Vendor => "Lenovo";
    public bool Matches(string manufacturer) => VendorNames.Normalize(manufacturer) == "Lenovo";

    public static IReadOnlyList<LenovoModel> ParseCatalog(XDocument xml)
    {
        var list = new List<LenovoModel>();
        foreach (var m in xml.Descendants().Where(x => x.Name.LocalName == "Model"))
        {
            var name = ((string?)m.Attribute("name") ?? "").Trim();
            var types = m.Descendants().Where(x => x.Name.LocalName == "Type").Select(t => t.Value.Trim().ToUpperInvariant()).Where(t => t.Length > 0).ToList();
            var packs = new List<LenovoPack>();
            foreach (var p in m.Elements().Where(x => x.Name.LocalName == "SCCM"))
            {
                var url = p.Value.Trim();
                if (url.Length == 0) continue;
                DateTime.TryParse((string?)p.Attribute("date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d);
                packs.Add(new LenovoPack(((string?)p.Attribute("os") ?? "").ToLowerInvariant(), (string?)p.Attribute("version") ?? "", d, url));
            }
            if (name.Length > 0 || types.Count > 0) list.Add(new LenovoModel(name, types, packs));
        }
        return list;
    }

    /// <summary>Machine-Type = erste 4 Zeichen (z. B. "21CBCTO1WW" -> "21CB").</summary>
    public static string MachineType(string? modelOrProductName)
    {
        var t = (modelOrProductName ?? "").Trim();
        return t.Length >= 4 ? t[..4].ToUpperInvariant() : "";
    }

    static string[] OsOrder(string osCode) => osCode == "Windows11" ? new[] { "win11", "win10" } : new[] { "win10" };

    static LenovoMatch? Pick(LenovoModel m, string osCode)
    {
        foreach (var os in OsOrder(osCode))
        {
            var p = m.Packs.Where(x => x.Os == os).OrderByDescending(x => x.Date).ThenByDescending(x => x.Version, StringComparer.Ordinal).FirstOrDefault();
            if (p != null) return new LenovoMatch(m, p, os == "win11" ? "Windows11" : "Windows10", os != OsOrder(osCode)[0]);
        }
        return null;
    }

    public static LenovoMatch? FindPack(IEnumerable<LenovoModel> models, string? machineType, string? name, string osCode = "Windows11")
    {
        foreach (var m in models)
        {
            var hit = (!string.IsNullOrEmpty(machineType) && m.Types.Contains(machineType!, StringComparer.OrdinalIgnoreCase)) ||
                      (!string.IsNullOrEmpty(name) && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            if (!hit) continue;
            var pick = Pick(m, osCode);
            if (pick != null) return pick;
        }
        return null;
    }

    public static IReadOnlyList<LenovoMatch> Search(IEnumerable<LenovoModel> models, string query, string osCode = "Windows11")
        => models.Where(m => query.Length == 0 || m.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || m.Types.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Select(m => Pick(m, osCode)).Where(x => x != null).Cast<LenovoMatch>().OrderBy(x => x.Model.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public static DriverPackInfo ToInfo(LenovoMatch m, string? machineType = null)
    {
        var fmt = Path.GetExtension(new Uri(m.Pack.Url).AbsolutePath).TrimStart('.').ToLowerInvariant();
        return new("Lenovo", machineType ?? m.Model.Types.FirstOrDefault() ?? "", m.Model.Name, m.Pack.Version, m.Pack.Url, "", fmt.Length > 0 ? fmt : "exe", m.OsUsed);
    }

    public Task<IReadOnlyList<LenovoModel>> GetCatalogAsync(CancellationToken ct) => _catalog ??= LoadAsync(ct);
    async Task<IReadOnlyList<LenovoModel>> LoadAsync(CancellationToken ct)
    {
        try { return ParseCatalog(await CatalogFetcher.GetAsync(_s, _s.Options.LenovoCatalogUrl, "LenovoCatalogV2", false, "", AllowedHosts, ct).ConfigureAwait(false)); }
        catch { _catalog = null; throw; }
    }

    public async Task<IReadOnlyList<DriverPackInfo>> SearchAsync(string query, string osCode, CancellationToken ct)
        => Search(await GetCatalogAsync(ct).ConfigureAwait(false), query ?? "", osCode).Select(m => ToInfo(m)).ToList();

    public async Task<DriverPackInfo?> ResolveForThisDeviceAsync(string osCode, CancellationToken ct)
    {
        var dev = _s.Device?.Read();
        if (dev == null || !Matches(dev.Manufacturer)) return null;
        var mt = MachineType(dev.Model.Length > 0 ? dev.Model : dev.ProductName);
        if (mt.Length == 0) mt = MachineType(dev.ProductName);
        var m = FindPack(await GetCatalogAsync(ct).ConfigureAwait(false), mt, dev.ProductVersion, osCode);
        if (m == null) return null;
        if (m.Fallback) _s.Log.Warn($"[{dev.ProductVersion}] Kein Windows-11-Paket, verwende {m.OsUsed}-Paket.");
        return ToInfo(m, mt);
    }

    public async Task<string> DownloadAndExtractAsync(DriverPackInfo pack, string destinationFolder, CancellationToken ct)
    {
        var file = await DriverIo.DownloadAsync(_s, pack.DownloadUrl, _s.Options.DownloadDir, AllowedHosts, pack.Sha256OrHash, ct).ConfigureAwait(false);
        var n = await PackExtractor.ExtractAsync(_s, file, destinationFolder, ExeExtractStyle.Lenovo, ct).ConfigureAwait(false);
        _s.Log.Info($"Lenovo-Treiberpaket entpackt: {Path.GetFileName(file)} ({n} INF)");
        return destinationFolder;
    }
}
