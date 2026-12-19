using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace WinImager.Gui.Models;

/// <summary>Neuere Version auf GitHub (nur echte Releases, keine Vorabversionen).</summary>
public sealed record UpdateOffer(Version Version, string Tag, string PageUrl, string? SetupUrl, string? SetupSha256);

/// <summary>
/// Prüft beim Start, ob auf GitHub eine neuere Version liegt. Es wird nichts automatisch installiert:
/// der Nutzer bestätigt, der Installer wird geladen, gegen die SHA-256 aus der GitHub-API geprüft und erst dann gestartet.
/// </summary>
public static class UpdateCheck
{
    /// <summary>Repository der Veröffentlichung (bei Umzug hier anpassen).</summary>
    public const string Repository = "Crouchyr6/WinImager";
    public const string SetupAssetName = "WinImager-Setup.exe";
    public static string LatestApiUrl => $"https://api.github.com/repos/{Repository}/releases/latest";

    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var s = tag.Trim().TrimStart('v', 'V');
        var cut = s.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0) s = s[..cut];
        return Version.TryParse(s, out var v) ? Normalize(v) : null;
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>Wertet die Antwort von /releases/latest aus; null, wenn nicht neuer oder unbrauchbar.</summary>
    public static UpdateOffer? Parse(string json, Version current)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
            if (r.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
            var tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var v = ParseVersion(tag);
            if (v == null || v <= Normalize(current)) return null;
            var page = r.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
            string? url = null, sha = null;
            if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var a in assets.EnumerateArray())
                {
                    if (!string.Equals(a.TryGetProperty("name", out var n) ? n.GetString() : null, SetupAssetName, StringComparison.OrdinalIgnoreCase)) continue;
                    url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    var dig = a.TryGetProperty("digest", out var g) ? g.GetString() : null;
                    if (dig != null && dig.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = dig[7..].ToLowerInvariant();
                }
            if (url != null && !url.StartsWith("https://github.com/" + Repository + "/releases/download/", StringComparison.OrdinalIgnoreCase)) url = null;
            return new UpdateOffer(v, tag!, page, url, sha);
        }
        catch { return null; }
    }

    public static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("WinImager-UpdateCheck");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static async Task<UpdateOffer?> CheckAsync(HttpClient http, Version current, CancellationToken ct)
    {
        using var resp = await http.GetAsync(LatestApiUrl, ct).ConfigureAwait(false);
        // Ohne Antwort ist unbekannt, ob die Version aktuell ist: als Fehler melden statt "aktuell" (beim Start wird er ignoriert).
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) throw new InvalidOperationException("Auf GitHub ist noch kein reguläres Release veröffentlicht (Vorabversionen zählen nicht).");
        resp.EnsureSuccessStatusCode();
        return Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), current);
    }

    /// <summary>Lädt den Installer und prüft die SHA-256. Ohne Prüfsumme in der API wird abgebrochen.</summary>
    public static async Task<string> DownloadSetupAsync(HttpClient http, UpdateOffer offer, string folder, CancellationToken ct)
    {
        if (offer.SetupUrl == null) throw new InvalidOperationException("Das Release enthält keinen Installer.");
        if (string.IsNullOrEmpty(offer.SetupSha256)) throw new InvalidOperationException("GitHub liefert für den Installer keine Prüfsumme - aus Sicherheitsgründen nicht automatisch installiert. Bitte über die Release-Seite laden.");
        Directory.CreateDirectory(folder);
        var dest = Path.Combine(folder, $"WinImager-Setup-{offer.Version}.exe");
        using (var resp = await http.GetAsync(offer.SetupUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(dest);
            await src.CopyToAsync(dst, ct).ConfigureAwait(false);
        }
        if (!HashMatches(dest, offer.SetupSha256)) { try { File.Delete(dest); } catch { } throw new InvalidDataException("Prüfsumme des Installers stimmt nicht - Datei verworfen."); }
        return dest;
    }

    public static bool HashMatches(string file, string sha256Hex)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s)).Equals(sha256Hex, StringComparison.OrdinalIgnoreCase);
    }
}
