using System.Globalization;
using System.Text.RegularExpressions;

namespace WinImager.Core.Drivers;

public sealed record CatalogSearchRow(string UpdateId, string Title, string Products, string Classification, DateTime? LastUpdated, string Version);

/// <summary>Marker: Provider wird vom DriverManager nur benutzt, wenn kein herstellerspezifischer Provider passt.</summary>
public interface IFallbackDriverProvider : IDriverProvider { }

/// <summary>
/// OPTIONAL (nur aktiv, wenn "Catalog" in drivers.vendors steht): Fallback für unbekannte Hersteller. Sucht Treiber per Hardware-ID im
/// Microsoft Update Catalog (Search.aspx / DownloadDialog.aspx, gleiche Technik wie Catalog.ps1). Ergebnis ist nur "best effort":
/// je Hardware-ID wird der neueste passende Treiber gewählt, kein gepflegtes Modellpaket. Der Katalog hat keine offizielle API (Scraping, UNGEPRÜFT gegen live).
/// </summary>
public sealed class CatalogHardwareIdProvider : IFallbackDriverProvider
{
    public const string AllowedHosts = @"\.(microsoft\.com|windowsupdate\.com|delivery\.mp\.microsoft\.com)$";
    const string Prefix = "catalog:";
    readonly DriverServices _s;

    public CatalogHardwareIdProvider(DriverServices services) { _s = services; }
    public string Vendor => "Catalog";
    public bool Matches(string manufacturer) => !string.IsNullOrWhiteSpace(manufacturer);   // Fallback: nimmt jeden Hersteller

    // ---------- reine Parser (testbar) ----------

    public static IReadOnlyList<CatalogSearchRow> ParseSearchHtml(string html)
    {
        var rows = new List<CatalogSearchRow>();
        foreach (Match row in Regex.Matches(html, @"(?is)<tr[^>]*\sid=""(?<id>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})_R\d+""[^>]*>(?<row>.*?)</tr>"))
        {
            var cells = Regex.Matches(row.Groups["row"].Value, @"(?is)<td[^>]*>(?<c>.*?)</td>").Select(m =>
                Regex.Replace(System.Net.WebUtility.HtmlDecode(Regex.Replace(m.Groups["c"].Value, "<[^>]+>", " ")), @"\s+", " ").Trim()).ToList();
            if (cells.Count < 6) continue;
            // Spalten: [Checkbox] Titel | Produkte | Klassifizierung | Zuletzt aktualisiert | Version | Größe | Download
            var off = cells.Count >= 7 && cells[0].Length == 0 ? 1 : 0;
            DateTime? date = DateTime.TryParse(cells[off + 3], CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var d) ? d : null;
            rows.Add(new CatalogSearchRow(row.Groups["id"].Value, cells[off], cells[off + 1], cells[off + 2], date, cells.Count > off + 4 ? cells[off + 4] : ""));
        }
        return rows;
    }

    public static IReadOnlyList<string> ParseDownloadHtml(string html)
        => Regex.Matches(html, @"(?i)downloadInformation\[\d+\]\.files\[\d+\]\.url\s*=\s*'(?<u>https://[^']+)'").Select(m => m.Groups["u"].Value).ToList();

    /// <summary>Neuester x64-Treiber (Klassifizierung "Drivers"), bevorzugt für das gewünschte Windows.</summary>
    public static CatalogSearchRow? SelectDriver(IEnumerable<CatalogSearchRow> rows, string osCode = "Windows11")
    {
        var c = rows.Where(r => r.Classification.Contains("Driver", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(r.Title + " " + r.Products, "(?i)arm64")).ToList();
        var fam = osCode == "Windows11" ? "Windows 11" : "Windows 10";
        var pref = c.Where(r => r.Products.Contains(fam, StringComparison.OrdinalIgnoreCase) || r.Products.Contains("Windows 10 and later", StringComparison.OrdinalIgnoreCase)).ToList();
        return (pref.Count > 0 ? pref : c).OrderByDescending(r => r.LastUpdated ?? DateTime.MinValue).FirstOrDefault();
    }

    // ---------- Provider ----------

    HttpRequestMessage Req(HttpMethod m, string url) { var r = new HttpRequestMessage(m, url); r.Headers.TryAddWithoutValidation("Accept-Language", "en-US"); return r; }

    /// <summary>query = eine Hardware-ID (z. B. PCI\VEN_8086&amp;DEV_15F3). Liefert höchstens ein Paket.</summary>
    public async Task<IReadOnlyList<DriverPackInfo>> SearchAsync(string query, string osCode, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<DriverPackInfo>();
        var url = $"{_s.Options.UpdateCatalogBaseUrl.TrimEnd('/')}/Search.aspx?q=" + Uri.EscapeDataString(query);
        DriverIo.EnsureAllowedUrl(url, AllowedHosts);
        _s.Log.Info($"Katalogsuche (Hardware-ID): {query}");
        using var resp = await _s.Http.SendAsync(Req(HttpMethod.Get, url), ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var pick = SelectDriver(ParseSearchHtml(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)), osCode);
        if (pick == null) return Array.Empty<DriverPackInfo>();
        return new[] { new DriverPackInfo("Catalog", query, pick.Title, pick.Version, Prefix + pick.UpdateId, "", "cab", osCode) };
    }

    /// <summary>Sucht je Hardware-ID und entfernt doppelte Treiber (gleiche Update-ID).</summary>
    public async Task<IReadOnlyList<DriverPackInfo>> FindForHardwareIdsAsync(IEnumerable<string> hardwareIds, string osCode, CancellationToken ct)
    {
        var result = new List<DriverPackInfo>();
        foreach (var id in hardwareIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var p in await SearchAsync(id, osCode, ct).ConfigureAwait(false))
                if (!result.Any(r => r.DownloadUrl == p.DownloadUrl)) result.Add(p);
        }
        return result;
    }

    /// <summary>Der Fallback arbeitet je Hardware-ID, nicht je Gerät: hier immer null. Siehe <see cref="FindForHardwareIdsAsync"/> und DriverManager.ImportByHardwareIdsAsync.</summary>
    public Task<DriverPackInfo?> ResolveForThisDeviceAsync(string osCode, CancellationToken ct) => Task.FromResult<DriverPackInfo?>(null);

    public async Task<string> DownloadAndExtractAsync(DriverPackInfo pack, string destinationFolder, CancellationToken ct)
    {
        if (!pack.DownloadUrl.StartsWith(Prefix, StringComparison.Ordinal)) throw new ArgumentException("Kein Katalog-Eintrag (erwartet 'catalog:<UpdateId>').");
        var uid = pack.DownloadUrl[Prefix.Length..];
        if (!Regex.IsMatch(uid, "^[0-9a-fA-F-]{36}$")) throw new ArgumentException("Ungültige Update-ID.");
        var body = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("updateIDs", $"[{{\"size\":0,\"languages\":\"\",\"uidInfo\":\"{uid}\",\"updateID\":\"{uid}\"}}]") });
        var url = $"{_s.Options.UpdateCatalogBaseUrl.TrimEnd('/')}/DownloadDialog.aspx";
        DriverIo.EnsureAllowedUrl(url, AllowedHosts);
        using var resp = await _s.Http.PostAsync(url, body, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var urls = ParseDownloadHtml(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (urls.Count == 0) throw new InvalidOperationException("Der Update-Katalog lieferte keine Download-URL.");
        Directory.CreateDirectory(destinationFolder);
        var total = 0;
        foreach (var u in urls)
        {
            var file = await DriverIo.DownloadAsync(_s, u, _s.Options.DownloadDir, AllowedHosts, "", ct).ConfigureAwait(false);
            var sub = Path.Combine(destinationFolder, Path.GetFileNameWithoutExtension(file));
            total += await PackExtractor.ExtractAsync(_s, file, sub, ExeExtractStyle.Dell, ct, requireInf: false).ConfigureAwait(false);
        }
        if (total == 0) throw new InvalidDataException("Aus dem Update-Katalog-Paket wurden keine .inf-Dateien entpackt.");
        return destinationFolder;
    }
}
