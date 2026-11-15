using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace WinImager.Core;

/// <summary>Zeile der Ergebnistabelle der Update-Catalog-Suche.</summary>
public sealed record CatalogUpdate(string UpdateId, string Title, string Products, string Classification, DateTime? LastUpdated, string? Kb);

/// <summary>Ein Schritt des Abfrageplans (aus updates.catalog.*).</summary>
public sealed record CatalogQueryStep(string Kind, string Query, string TitleRegex);

/// <summary>
/// Download von Updates aus dem Microsoft Update Catalog.
/// Der Katalog hat keine offizielle API; die Seitenstruktur kann sich ändern.
/// </summary>
public sealed class CatalogClient : IDisposable
{
    public const string CatalogBase = "https://www.catalog.update.microsoft.com";
    static readonly Regex AllowedHosts = new(@"\.(microsoft\.com|windowsupdate\.com|delivery\.mp\.microsoft\.com)$", RegexOptions.IgnoreCase);

    readonly BuildLog _log;
    readonly HttpClient _http;

    /// <param name="handler">Optional (Tests): eigener HttpMessageHandler.</param>
    public CatalogClient(BuildLog log, HttpMessageHandler? handler = null)
    {
        _log = log;
        _http = handler != null ? new HttpClient(handler, disposeHandler: false) : new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All });
        _http.Timeout = Timeout.InfiniteTimeSpan;   // Zeitlimits je Aufruf (60 s Suche, 3600 s Download)
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WinImagerBuilder");
    }

    public void Dispose() => _http.Dispose();

    // ---------- Parser (rein, testbar) ----------

    static readonly Regex RowRx = new(@"<tr[^>]*\sid=""(?<id>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})_R\d+""[^>]*>(?<row>.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    static readonly Regex CellRx = new(@"<td[^>]*>(?<c>.*?)</td>", RegexOptions.IgnoreCase | RegexOptions.Singleline);

    static string CleanCell(string html)
    {
        var t = Regex.Replace(html, "<[^>]+>", " ");
        t = Regex.Replace(t, "&nbsp;", " ", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, "&amp;", "&", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+", " ");
        return t.Trim();
    }

    /// <summary>Parst die Ergebnistabelle der Search.aspx in Objekte.</summary>
    public static List<CatalogUpdate> ParseSearchHtml(string html)
    {
        var results = new List<CatalogUpdate>();
        foreach (Match row in RowRx.Matches(html))
        {
            var cells = CellRx.Matches(row.Groups["row"].Value).Select(m => CleanCell(m.Groups["c"].Value)).ToList();
            if (cells.Count < 6) continue;
            // Spalten: [Checkbox] Titel | Produkte | Klassifizierung | Zuletzt aktualisiert | Version | Groesse | Download
            int off = cells.Count >= 7 && cells[0].Length == 0 ? 1 : 0;
            DateTime? date = DateTime.TryParse(cells[off + 3], CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var d) ? d : null;
            string? kb = null;
            var m2 = Regex.Match(cells[off], @"\((KB\d+)\)", RegexOptions.IgnoreCase);
            if (m2.Success) kb = m2.Groups[1].Value;
            results.Add(new CatalogUpdate(row.Groups["id"].Value, cells[off], cells[off + 1], cells[off + 2], date, kb));
        }
        return results;
    }

    /// <summary>Zieht die Download-URLs aus DownloadDialog.aspx.</summary>
    public static List<string> ParseDownloadHtml(string html)
        => Regex.Matches(html, @"downloadInformation\[\d+\]\.files\[\d+\]\.url\s*=\s*'(?<u>https://[^']+)'", RegexOptions.IgnoreCase).Select(m => m.Groups["u"].Value).ToList();

    /// <summary>Wählt aus Suchergebnissen das neueste passende Update (null, wenn keins passt).</summary>
    public static CatalogUpdate? SelectUpdate(IEnumerable<CatalogUpdate> results, string architecture = "x64", bool allowPreview = false, string titleRegex = "")
    {
        // Windows-Titel: "for x64-based Systems"; .NET-Titel: "for x64 (KB...)"
        var archRx = new Regex(architecture == "x64" ? @"\bx64\b" : @"\barm64\b", RegexOptions.IgnoreCase);
        var preview = new Regex("preview|vorschau", RegexOptions.IgnoreCase);
        var server = new Regex(@"\bserver\b", RegexOptions.IgnoreCase);
        var dyn = new Regex("dynamic update", RegexOptions.IgnoreCase);
        var tr = titleRegex.Length > 0 ? new Regex(titleRegex, RegexOptions.IgnoreCase) : null;
        var cand = results.Where(r =>
            archRx.IsMatch(r.Title) &&
            (allowPreview || !preview.IsMatch(r.Title)) &&
            !server.IsMatch(r.Title) &&
            (tr != null || !dyn.IsMatch(r.Title)) &&
            !string.IsNullOrEmpty(r.Kb) &&
            (tr == null || tr.IsMatch(r.Title)));
        return cand.OrderByDescending(r => r.LastUpdated ?? DateTime.MinValue)
                   .ThenByDescending(r => long.TryParse(Regex.Replace(r.Kb ?? "", @"\D", ""), out var n) ? n : 0)
                   .FirstOrDefault();
    }

    /// <summary>Baut die Suchanfragen aus der Konfiguration (updates.catalog.*).</summary>
    public static List<CatalogQueryStep> GetQueryPlan(WinImagerConfig cfg, string prefix = "updates.catalog")
    {
        var ver = cfg.Str(prefix + ".osVersion");
        var arch = cfg.Str(prefix + ".architecture");
        var archLabel = arch == "x64" ? "x64-based Systems" : "ARM64-based Systems";
        var plan = new List<CatalogQueryStep>();
        if (cfg.Bool(prefix + ".includeLcu"))
            plan.Add(new CatalogQueryStep("LCU", $"Cumulative Update for Windows 11 Version {ver} for {archLabel}", @"^\d{4}-\d{2} Cumulative Update for Windows 11"));
        if (cfg.Bool(prefix + ".includeNet"))
            plan.Add(new CatalogQueryStep("NET", $"Cumulative Update for .NET Framework Windows 11 {ver} {arch}", @"\.NET Framework.*Windows 11"));
        if (cfg.Bool(prefix + ".includeSafeOs"))
            plan.Add(new CatalogQueryStep("SafeOS", $"Safe OS Dynamic Update Windows 11 {ver} {arch}", "Safe OS Dynamic Update for Windows 11"));
        foreach (var n in cfg.Arr(prefix + ".extraQueries"))
        {
            if (n is not System.Text.Json.Nodes.JsonObject q) continue;
            string S(string k) => q.TryGetPropertyValue(k, out var v) && v != null ? (v is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v.ToString()) : "";
            plan.Add(new CatalogQueryStep(S("kind"), S("query"), S("titleRegex")));
        }
        return plan;
    }

    // ---------- Netzwerk ----------

    static CancellationTokenSource Timed(CancellationToken ct, TimeSpan t)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(t);
        return cts;
    }

    public async Task<List<CatalogUpdate>> FindUpdatesAsync(string query, CancellationToken ct = default)
    {
        var uri = $"{CatalogBase}/Search.aspx?q=" + Uri.EscapeDataString(query);
        _log.Info($"Katalogsuche: {query}");
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.TryAddWithoutValidation("Accept-Language", "en-US");
        using var cts = Timed(ct, TimeSpan.FromSeconds(60));
        using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return ParseSearchHtml(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
    }

    public async Task<List<string>> GetDownloadUrlsAsync(string updateId, CancellationToken ct = default)
    {
        var json = "[{\"size\":0,\"languages\":\"\",\"uidInfo\":\"" + updateId + "\",\"updateID\":\"" + updateId + "\"}]";
        using var body = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("updateIDs", json) });
        using var cts = Timed(ct, TimeSpan.FromSeconds(60));
        using var resp = await _http.PostAsync($"{CatalogBase}/DownloadDialog.aspx", body, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var urls = ParseDownloadHtml(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
        foreach (var u in urls)
        {
            var h = new Uri(u).Host;
            if (!AllowedHosts.IsMatch(h)) throw new InvalidOperationException($"Unerwarteter Download-Host '{h}' - Abbruch.");
        }
        return urls;
    }

    /// <summary>Katalogdateien tragen ihre SHA-1-Prüfsumme im Namen (…_&lt;40 Hex-Zeichen&gt;.msu). Ohne solchen Namen: true (nichts zu prüfen).</summary>
    public static bool Sha1FromFileNameMatches(string file, string? fileName = null)
    {
        var m = Regex.Match(fileName ?? Path.GetFileName(file), @"_([0-9a-fA-F]{40})\.(msu|cab|exe|psf|wim)$", RegexOptions.IgnoreCase);
        if (!m.Success) return true;
        using var fs = File.OpenRead(file);
        return string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(fs)), m.Groups[1].Value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Lädt alle Dateien eines Katalogeintrags nach folder (vorhandene Dateien werden wiederverwendet).</summary>
    public async Task<List<string>> SaveUpdateAsync(string updateId, string folder, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var saved = new List<string>();
        foreach (var u in await GetDownloadUrlsAsync(updateId, ct).ConfigureAwait(false))
        {
            var name = Path.GetFileName(new Uri(u).AbsolutePath);
            if (string.IsNullOrEmpty(name) || name == "." || name == "..") throw new InvalidOperationException($"Ungültiger Dateiname in Download-URL: {u}");
            var dest = Path.Combine(folder, name);
            if (File.Exists(dest) && Sha1FromFileNameMatches(dest)) _log.Info($"Bereits vorhanden, wiederverwendet: {name}");
            else
            {
                if (File.Exists(dest)) { _log.Warn($"Vorhandene Datei {name} ist beschädigt (Prüfsumme) - lade neu."); File.Delete(dest); }
                _log.Info($"Lade herunter: {name}");
                var tmp = dest + ".part";
                await ResumableDownload.DownloadAsync(_http, u, tmp, _log.Warn, ct, attemptTimeout: TimeSpan.FromSeconds(3600)).ConfigureAwait(false);
                if (!Sha1FromFileNameMatches(tmp, name))
                {
                    File.Delete(tmp);
                    throw new InvalidDataException($"Prüfsumme von {name} stimmt nicht - Datei verworfen. Build bitte erneut starten.");
                }
                File.Move(tmp, dest, true);
            }
            saved.Add(dest);
        }
        return saved;
    }

    /// <summary>Führt den Plan aus, lädt die neuesten Updates und liefert Einträge für UpdateInstaller.Install.</summary>
    public async Task<List<UpdateItem>> GetUpdatesAsync(WinImagerConfig cfg, string folder, CancellationToken ct = default, string prefix = "updates.catalog")
    {
        var items = new List<UpdateItem>();
        var arch = cfg.Str(prefix + ".architecture");
        foreach (var step in GetQueryPlan(cfg, prefix))
        {
            var res = await FindUpdatesAsync(step.Query, ct).ConfigureAwait(false);
            var pick = SelectUpdate(res, arch, cfg.Bool(prefix + ".allowPreview"), step.TitleRegex);
            if (pick == null)
            {
                _log.Warn($"Kein passendes Update im Katalog für '{step.Query}'. Bitte manuell ablegen.");
                continue;
            }
            _log.Info($"Gewählt [{step.Kind}]: {pick.Title} ({pick.Kb}, {(pick.LastUpdated.HasValue ? pick.LastUpdated.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "")})");
            foreach (var f in await SaveUpdateAsync(pick.UpdateId, folder, ct).ConfigureAwait(false))
            {
                if (!Regex.IsMatch(f, @"\.(msu|cab)$", RegexOptions.IgnoreCase)) continue;
                string? exp = null;
                var m = Regex.Match(pick.Title, @"\((\d{5})\.(\d+)\)");
                if (m.Success && step.Kind == "LCU" && Regex.IsMatch(f, Regex.Escape((pick.Kb ?? "").ToLowerInvariant()), RegexOptions.IgnoreCase))
                    exp = $"{m.Groups[1].Value}.{m.Groups[2].Value}";
                items.Add(new UpdateItem(f, step.Kind, 0, pick.Kb, pick.Title, exp));
            }
        }
        return items;
    }
}
