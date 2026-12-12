using System.Text;
using System.Text.Json.Nodes;

namespace WinImager.Core;

/// <summary>Laden (Merge ueber Defaults), Speichern und Pfad-Aufloesung der Konfiguration
///.</summary>
public static class ConfigStore
{
    /// <summary>Projektwurzel fuer relative Pfade; null = automatisch ermitteln (von der Programmdatei nach oben, sonst Arbeitsverzeichnis).</summary>
    public static string? ProjectRoot { get; set; }

    public static WinImagerConfig Defaults() => ConfigDefaults.Create();

    /// <summary>Nutzerwerte ueberschreiben Defaults; Arrays werden komplett ersetzt, Objekte rekursiv zusammengefuehrt.</summary>
    public static JsonObject Merge(JsonObject defaults, JsonObject user)
    {
        var result = new JsonObject();
        foreach (var kv in defaults) result[kv.Key] = kv.Value?.DeepClone();
        foreach (var kv in user)
        {
            if (result[kv.Key] is JsonObject r && kv.Value is JsonObject u) result[kv.Key] = Merge(r, u);
            else result[kv.Key] = kv.Value?.DeepClone();
        }
        return result;
    }

    /// <summary>Laedt die Konfiguration; fehlende Datei oder defaultsOnly liefert die Defaults. Alte Konfigurationen (schemaVersion 1, Abschnitt agent) werden migriert.</summary>
    public static WinImagerConfig Load(string path, bool defaultsOnly = false)
    {
        var defaults = ConfigDefaults.CreateJson();
        if (defaultsOnly || !File.Exists(path)) return new WinImagerConfig(defaults);
        var raw = File.ReadAllText(path, Encoding.UTF8);
        var user = WinImagerConfig.Parse(raw).Root;
        SoftwareList.ConvertLegacyAgentConfig(user);
        ConvertLegacyKeyMode(user);
        return new WinImagerConfig(Merge(defaults, user));
    }

    /// <summary>productKey.mode "generic-pro" (frueherer Name) -> "generic"; gilt jetzt fuer jede unterstuetzte Edition, fuer Pro unveraendert.</summary>
    public static void ConvertLegacyKeyMode(JsonObject user)
    {
        if (user["productKey"] is JsonObject pk && pk["mode"] is JsonValue v && v.TryGetValue<string>(out var m)
            && string.Equals(m.Trim(), WindowsEditions.ModeGenericLegacy, StringComparison.OrdinalIgnoreCase))
            pk["mode"] = WindowsEditions.ModeGeneric;
    }

    public static void Save(WinImagerConfig config, string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, config.ToJson(), new UTF8Encoding(false));
    }

    /// <summary>Relative Pfade beziehen sich auf die Projektwurzel (leer bleibt leer).</summary>
    public static string ResolvePath(string? path, string? root = null)
    {
        if (string.IsNullOrEmpty(path)) return path ?? "";
        if (Path.IsPathRooted(path)) return path;
        root = string.IsNullOrEmpty(root) ? (ProjectRoot ?? FindProjectRoot()) : root;
        return Path.GetFullPath(Path.Combine(root, path));
    }

    static string FindProjectRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "config", "build.config.example.json"))) return d.FullName;
        }
        return Directory.GetCurrentDirectory();
    }
}
