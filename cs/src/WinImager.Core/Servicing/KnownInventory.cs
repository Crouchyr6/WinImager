using System.Text.Json.Nodes;

namespace WinImager.Core;

/// <summary>Mitgelieferte Inventare je Windows-Build, Edition und Sprache (Servicing/KnownInventory/*.json, eingebettet).
/// Neue Windows-Version: Inventar einmal aus der ISO lesen, die Datei aus %LOCALAPPDATA%\WinImager\inventory\cache
/// hierher kopieren und "build", "editionId" und "language" ergänzen.</summary>
public static class KnownInventory
{
    /// <summary>Alle mitgelieferten Inventare, neuester Build zuerst. Jeder Aufruf liefert eigene Objekte.</summary>
    public static IReadOnlyList<JsonObject> All()
    {
        var assembly = typeof(KnownInventory).Assembly;
        var list = new List<JsonObject>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.Contains(".KnownInventory.") && n.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            if (JsonNode.Parse(reader.ReadToEnd()) is JsonObject o) list.Add(o);
        }
        return list.OrderByDescending(o => (int?)o["build"] ?? 0).ToList();
    }

    public static JsonObject? Find(int build, string editionId, IEnumerable<string> languages)
    {
        var langs = languages.ToList();
        return All().FirstOrDefault(o => (int?)o["build"] == build
            && string.Equals((string?)o["editionId"], editionId, StringComparison.OrdinalIgnoreCase)
            && langs.Contains((string?)o["language"] ?? "", StringComparer.OrdinalIgnoreCase));
    }
}
