using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinImager.Gui.Models;

/// <summary>Zwischenspeicher für das ISO-Inventar. Schlüssel je ISO-Datei (schnell, ohne Einhängen) und je Windows-Build (gilt auch für neu heruntergeladene ISOs).
/// Lese- und Schreibfehler sind nie ein Abbruchgrund: dann wird eben neu gelesen.</summary>
public static class InventoryCache
{
    public static string Key(string isoPath, long size, DateTime lastWriteUtc, string edition)
        => Hash(string.Join("|", isoPath.ToUpperInvariant(), size, lastWriteUtc.Ticks, edition));

    public static string BuildKey(int build, string editionId, IEnumerable<string> languages)
        => Hash(string.Join("|", "build", build, editionId.ToUpperInvariant(), string.Join(",", languages.Select(l => l.ToUpperInvariant()).OrderBy(l => l, StringComparer.Ordinal))));

    static string Hash(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static JsonObject? Load(string dir, string key)
    {
        try { return JsonNode.Parse(File.ReadAllText(Path.Combine(dir, key + ".json"))) as JsonObject; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static void Save(string dir, string key, JsonObject inventory)
    {
        // Ein komplett leeres Ergebnis deutet auf ein Leseproblem hin und wird nicht festgehalten.
        if (new[] { "apps", "features", "capabilities" }.All(k => inventory[k] is not JsonArray { Count: > 0 })) return;
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, key + ".json"), inventory.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
