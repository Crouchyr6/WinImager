using System.Net;
using System.Net.Http.Headers;

namespace WinImager.Core;

/// <summary>Download großer Dateien in eine .part-Datei mit Wiederholung und Fortsetzen (HTTP Range).
/// Verbindungsabbrüche ("response ended prematurely") kommen bei Downloads mit mehreren GB regelmäßig vor.</summary>
public static class ResumableDownload
{
    public const int DefaultAttempts = 5;

    /// <summary>Lädt <paramref name="url"/> nach <paramref name="partFile"/>; eine vorhandene .part-Datei wird fortgesetzt.
    /// attemptTimeout gilt je Versuch (null = ohne Limit); Abbruch über <paramref name="ct"/> wird nicht wiederholt.</summary>
    public static async Task DownloadAsync(HttpClient http, string url, string partFile, Action<string> warn, CancellationToken ct,
        int maxAttempts = DefaultAttempts, TimeSpan? attemptTimeout = null, Func<int, TimeSpan>? delay = null)
    {
        delay ??= attempt => TimeSpan.FromSeconds(2 * attempt);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (attemptTimeout.HasValue) cts.CancelAfter(attemptTimeout.Value);
                await DownloadOnceAsync(http, url, partFile, cts.Token).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && !ct.IsCancellationRequested && IsTransient(ex))
            {
                warn($"Download unterbrochen ({ex.GetBaseException().Message}) - Versuch {attempt}/{maxAttempts}, setze fort ...");
                await Task.Delay(delay(attempt), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Netzwerkfehler, Abbrüche und 5xx/408/429 werden wiederholt; andere HTTP-Fehler (404, 403 ...) nicht.</summary>
    public static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException h when h.StatusCode is { } c => (int)c >= 500 || c == HttpStatusCode.RequestTimeout || c == HttpStatusCode.TooManyRequests,
        HttpRequestException => true,
        IOException => true,
        OperationCanceledException => true,   // Zeitlimit je Versuch (Benutzerabbruch schließt der Aufrufer über ct.IsCancellationRequested aus)
        _ => false
    };

    static async Task DownloadOnceAsync(HttpClient http, string url, string partFile, CancellationToken ct)
    {
        long have = File.Exists(partFile) ? new FileInfo(partFile).Length : 0;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (have > 0 && resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            if (resp.Content.Headers.ContentRange?.Length == have) return;   // .part ist bereits vollständig ("bytes */N" mit N = vorhandene Länge)
            TryDelete(partFile);
            throw new IOException("Fortsetzen nicht möglich, starte neu.");
        }
        resp.EnsureSuccessStatusCode();
        var resume = have > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
        if (resume && resp.Content.Headers.ContentRange?.From != have)
        {
            TryDelete(partFile);   // Server liefert einen anderen Bereich als angefragt: nicht anhängen, sondern neu laden
            throw new IOException("Server lieferte einen unerwarteten Bereich, starte neu.");
        }
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(partFile, resume ? FileMode.Append : FileMode.Create, FileAccess.Write);
        await src.CopyToAsync(dst, ct).ConfigureAwait(false);
    }

    static void TryDelete(string path) { try { File.Delete(path); } catch { /* nächster Versuch überschreibt */ } }
}
