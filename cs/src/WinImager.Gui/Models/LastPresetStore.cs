using System.Text.Json;

namespace WinImager.Gui.Models;

/// <summary>Merkt sich das zuletzt benutzte Preset, damit die GUI beim nächsten Start dieselben Einstellungen lädt.</summary>
public static class LastPresetStore
{
    public static string Read(string stateFile)
    {
        try
        {
            if (!File.Exists(stateFile)) return "";
            using var doc = JsonDocument.Parse(File.ReadAllText(stateFile));
            var p = doc.RootElement.TryGetProperty("lastPreset", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            return p.Length > 0 && File.Exists(p) ? p : "";
        }
        catch { return ""; }
    }

    public static void Write(string stateFile, string presetPath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
            File.WriteAllText(stateFile, JsonSerializer.Serialize(new { lastPreset = presetPath }));
        }
        catch { /* Komfortfunktion: Fehler dürfen den Start nicht stören */ }
    }
}
