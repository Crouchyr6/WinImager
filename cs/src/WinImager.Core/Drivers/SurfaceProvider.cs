using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinImager.Core.Drivers;

public sealed record SurfacePackEntry(string Model, string[] Match, string[] Skus, string Version, string Url, string Sha256, string Format, string Os);

/// <summary>Tabelle Modell -> Treiber-MSI (Format siehe Drivers/surface-packs.json).</summary>
public static class SurfacePackTable
{
    /// <summary>Eingebaute Standardtabelle: bewusst leer, es werden keine URLs erfunden.</summary>
    public const string BuiltInJson = "{\"schemaVersion\":1,\"packs\":[]}";

    public static IReadOnlyList<SurfacePackEntry> Parse(string json)
    {
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        var list = new List<SurfacePackEntry>();
        foreach (var n in (root?["packs"] as JsonArray) ?? new JsonArray())
        {
            if (n is not JsonObject o) continue;
            string S(string k) => o[k]?.ToString()?.Trim() ?? "";
            string[] A(string k) => (o[k] as JsonArray)?.Select(x => x?.ToString()?.Trim() ?? "").Where(x => x.Length > 0).ToArray() ?? Array.Empty<string>();
            var url = S("url");
            if (url.Length == 0) continue;
            var fmt = S("format").ToLowerInvariant();
            if (fmt.Length == 0) fmt = Path.GetExtension(new Uri(url).AbsolutePath).TrimStart('.').ToLowerInvariant();
            var model = S("model");
            var match = A("match"); if (match.Length == 0 && model.Length > 0) match = new[] { model };
            list.Add(new SurfacePackEntry(model, match, A("skus"), S("version"), url, S("sha256"), fmt, S("os").Length > 0 ? S("os") : "Windows11"));
        }
        return list;
    }

    public static IReadOnlyList<SurfacePackEntry> Load(string? path)
        => Parse(!string.IsNullOrEmpty(path) && File.Exists(path) ? File.ReadAllText(path) : BuiltInJson);
}

/// <summary>
/// Microsoft Surface. Es gibt keinen stabilen maschinenlesbaren Katalog der Surface-Treiber-MSIs (Download Center verlangt
/// je Modell einen eigenen Link). Deshalb pflegbare Tabelle (Drivers/surface-packs.json, Pfad: drivers.vendorCatalogUrls.surfacePacks).
/// </summary>
public sealed class SurfaceProvider : IDriverProvider
{
    public const string AllowedHosts = @"(^|\.)microsoft\.com$";
    readonly DriverServices _s;
    readonly Lazy<IReadOnlyList<SurfacePackEntry>> _table;

    public SurfaceProvider(DriverServices services, IReadOnlyList<SurfacePackEntry>? table = null)
    {
        _s = services;
        _table = new Lazy<IReadOnlyList<SurfacePackEntry>>(() => table ?? SurfacePackTable.Load(services.Options.SurfacePacksPath));
    }
    public string Vendor => "Microsoft";
    public bool Matches(string manufacturer) => VendorNames.Normalize(manufacturer) == "Microsoft";

    static bool OsOk(SurfacePackEntry e, string osCode) => e.Os.Equals(osCode, StringComparison.OrdinalIgnoreCase);

    public static SurfacePackEntry? Find(IEnumerable<SurfacePackEntry> table, string? model, string? sku, string osCode = "Windows11")
    {
        var hits = table.Where(e =>
            (!string.IsNullOrEmpty(model) && e.Match.Any(m => model!.Contains(m, StringComparison.OrdinalIgnoreCase))) ||
            (!string.IsNullOrEmpty(sku) && e.Skus.Any(k => sku!.Contains(k, StringComparison.OrdinalIgnoreCase)))).ToList();
        // längstes Muster zuerst ("Surface Laptop 4" schlägt "Surface Laptop"), dann passendes Betriebssystem
        int Len(SurfacePackEntry e) => e.Match.Concat(e.Skus).Where(m => (model?.Contains(m, StringComparison.OrdinalIgnoreCase) ?? false) || (sku?.Contains(m, StringComparison.OrdinalIgnoreCase) ?? false)).Select(m => m.Length).DefaultIfEmpty(0).Max();
        return hits.OrderByDescending(e => OsOk(e, osCode)).ThenByDescending(Len).FirstOrDefault();
    }

    static DriverPackInfo ToInfo(SurfacePackEntry e, string modelId) => new("Microsoft", modelId, e.Model, e.Version, e.Url, e.Sha256, e.Format, e.Os);

    public Task<IReadOnlyList<DriverPackInfo>> SearchAsync(string query, string osCode, CancellationToken ct)
    {
        query ??= "";
        IReadOnlyList<DriverPackInfo> r = _table.Value
            .Where(e => query.Length == 0 || e.Model.Contains(query, StringComparison.OrdinalIgnoreCase) || e.Match.Any(m => m.Contains(query, StringComparison.OrdinalIgnoreCase)) || e.Skus.Any(k => k.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(e => OsOk(e, osCode)).ThenBy(e => e.Model, StringComparer.OrdinalIgnoreCase)
            .Select(e => ToInfo(e, e.Skus.FirstOrDefault() ?? e.Model)).ToList();
        return Task.FromResult(r);
    }

    public Task<DriverPackInfo?> ResolveForThisDeviceAsync(string osCode, CancellationToken ct)
    {
        var dev = _s.Device?.Read();
        if (dev == null || !Matches(dev.Manufacturer)) return Task.FromResult<DriverPackInfo?>(null);
        var e = Find(_table.Value, dev.Model, dev.Sku, osCode);
        if (e == null) { _s.Log.Warn($"Surface-Tabelle enthält kein Paket für '{dev.Model}' / '{dev.Sku}' (surface-packs.json pflegen)."); return Task.FromResult<DriverPackInfo?>(null); }
        return Task.FromResult<DriverPackInfo?>(ToInfo(e, dev.Sku.Length > 0 ? dev.Sku : e.Model));
    }

    public async Task<string> DownloadAndExtractAsync(DriverPackInfo pack, string destinationFolder, CancellationToken ct)
    {
        var file = await DriverIo.DownloadAsync(_s, pack.DownloadUrl, _s.Options.DownloadDir, AllowedHosts, pack.Sha256OrHash, ct).ConfigureAwait(false);
        var n = await PackExtractor.ExtractAsync(_s, file, destinationFolder, ExeExtractStyle.Dell, ct).ConfigureAwait(false);   // MSI per msiexec /a, ZIP/CAB direkt
        _s.Log.Info($"Surface-Treiberpaket entpackt: {Path.GetFileName(file)} ({n} INF)");
        return destinationFolder;
    }
}
