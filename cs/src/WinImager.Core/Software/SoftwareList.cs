using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WinImager.Core;

/// <summary>Ein Eintrag fuer payload.json: nur Namen/Optionen, keine Inhalte.</summary>
public sealed record SoftwarePayloadEntry(int Order, string Name, string Folder, string Installer, string Type, string Args,
    int[] SuccessCodes, string DetectService, int TimeoutMin, bool DeleteStagingAfterInstall)
{
    public JsonObject ToJson() => new()
    {
        ["order"] = Order, ["name"] = Name, ["folder"] = Folder, ["installer"] = Installer, ["type"] = Type, ["args"] = Args,
        ["successCodes"] = new JsonArray(SuccessCodes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
        ["detectService"] = DetectService, ["timeoutMin"] = TimeoutMin, ["deleteStagingAfterInstall"] = DeleteStagingAfterInstall,
    };
}

/// <summary>Vorinstallierte Programme (Port von src/lib/Software.ps1). Rein/testbar; es werden nur Pfade/Namen gehandhabt,
/// nie der Inhalt von Installern oder Konfigurationsdateien.</summary>
public static class SoftwareList
{
    public static readonly string[] Types = { "exe", "msi", "ps1", "cmd" };
    public const string SecretArgsPattern = "(password|passwd|pwd|secret|token|api[-_]?key|license[-_]?key|key=|server|credential|auth)";
    public static readonly int[] DefaultSuccessCodes = { 0, 3010, 1641 };

    static string LeafName(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var parts = Regex.Split(path, @"[\\/]");
        return parts[^1];
    }

    /// <summary>exe|msi|ps1|cmd anhand der Dateiendung; sonst null.</summary>
    public static string? GetTypeFromPath(string? path)
    {
        var leaf = LeafName(path ?? "").ToLowerInvariant();
        if (Regex.IsMatch(leaf, @"\.exe$")) return "exe";
        if (Regex.IsMatch(leaf, @"\.msi$")) return "msi";
        if (Regex.IsMatch(leaf, @"\.ps1$")) return "ps1";
        if (Regex.IsMatch(leaf, @"\.(cmd|bat)$")) return "cmd";
        return null;
    }

    /// <summary>Stabiler, dateisystemsicherer Ordnername je Eintrag: "01_Agent_Client".</summary>
    public static string ToFolderName(int index, string name) =>
        $"{index + 1:00}_{Regex.Replace(name ?? "", "[^A-Za-z0-9._-]+", "_").Trim('_')}";

    /// <summary>Liefert deutsche Fehlermeldungen (leer = gueltig).</summary>
    public static List<string> Validate(IEnumerable<JsonNode?> items)
    {
        var e = new List<string>();
        var names = new HashSet<string>();
        int i = 0;
        foreach (var it in items)
        {
            i++;
            var label = $"software.items[{i}]";
            var n = Jx.Str(Jx.Get(it, "name"));
            if (!Jx.Match(n, "^[A-Za-z0-9][A-Za-z0-9 ._-]{0,40}$")) { e.Add($"{label}.name ungültig (1-41 Zeichen: Buchstaben, Ziffern, Leerzeichen . _ -): '{n}'."); continue; }
            if (!names.Add(n.ToLowerInvariant())) e.Add($"{label}.name '{n}' doppelt.");
            label = $"software '{n}'";
            if (!Jx.Truthy(Jx.Get(it, "installer"))) { e.Add($"{label}: installer fehlt."); continue; }
            var ext = GetTypeFromPath(Jx.Str(Jx.Get(it, "installer")));
            if (ext is null) e.Add($"{label}: Installer muss .exe, .msi, .ps1, .cmd oder .bat sein.");
            var type = Jx.Str(Jx.Get(it, "type"));
            if (!Jx.InList(Types, type)) e.Add($"{label}.type muss einer von [{string.Join(", ", Types)}] sein.");
            else if (ext is not null && !ext.Equals(type, StringComparison.OrdinalIgnoreCase)) e.Add($"{label}: type '{type}' passt nicht zur Dateiendung ({ext}).");
            if (Jx.Match(Jx.Str(Jx.Get(it, "args")), SecretArgsPattern)) e.Add($"{label}.args darf keine Zugangs-/Serverdaten enthalten; diese gehören in eine mitgelieferte Konfigdatei (files).");
            foreach (var c in Jx.Each(Jx.Get(it, "successCodes"))) if (!Jx.TryInt(Jx.Str(c), out _)) e.Add($"{label}.successCodes: '{Jx.Str(c)}' ist keine Zahl.");
            if (!Jx.TryInt(Jx.Str(Jx.Get(it, "timeoutMin")), out var t) || t < 1 || t > 240) e.Add($"{label}.timeoutMin muss 1-240 sein.");
            if (Jx.Truthy(Jx.Get(it, "detectService")) && !Jx.Match(Jx.Str(Jx.Get(it, "detectService")), "^[A-Za-z0-9 ._-]{1,80}$")) e.Add($"{label}.detectService ungültig.");
        }
        return e;
    }

    /// <summary>Eintraege fuer payload.json: nur aktivierte Eintraege, in Listenreihenfolge, mit stabilen Ordnernamen.</summary>
    public static List<SoftwarePayloadEntry> NewPayload(IEnumerable<JsonNode?> items)
    {
        var outList = new List<SoftwarePayloadEntry>();
        int idx = 0;
        foreach (var it in items)
        {
            if (!Jx.Truthy(Jx.Get(it, "enabled"))) continue;
            var codes = Jx.Get(it, "successCodes") is JsonArray a
                ? a.Select(c => int.Parse(Jx.Str(c), System.Globalization.CultureInfo.InvariantCulture)).ToArray()
                : Array.Empty<int>();
            if (codes.Length == 0) codes = (int[])DefaultSuccessCodes.Clone();
            var name = Jx.Str(Jx.Get(it, "name"));
            Jx.TryInt(Jx.Str(Jx.Get(it, "timeoutMin")), out var timeout);
            outList.Add(new SoftwarePayloadEntry(idx + 1, name, ToFolderName(idx, name), LeafName(Jx.Str(Jx.Get(it, "installer"))),
                Jx.Str(Jx.Get(it, "type")), Jx.Str(Jx.Get(it, "args")), codes, Jx.Str(Jx.Get(it, "detectService")), timeout,
                Jx.Truthy(Jx.Get(it, "deleteStagingAfterInstall"))));
            idx++;
        }
        return outList;
    }

    /// <summary>Migration alter Konfigurationen (schemaVersion 1, Abschnitt "agent") in die allgemeine Software-Liste (veraendert und liefert user).</summary>
    public static JsonObject ConvertLegacyAgentConfig(JsonObject user)
    {
        if (user.ContainsKey("agent") && !user.ContainsKey("software") && user["agent"] is JsonObject t
            && (t.ContainsKey("enabled") || t.ContainsKey("installer")))
        {
            var files = new JsonArray();
            if (Jx.Truthy(t["configFile"])) files.Add(Jx.Str(t["configFile"]));
            var item = new JsonObject
            {
                ["name"] = "Beispiel-Agent",
                ["enabled"] = t.ContainsKey("enabled") ? Jx.Truthy(t["enabled"]) : true,
                ["installer"] = Jx.Truthy(t["installer"]) ? Jx.Str(t["installer"]) : "input/agent/SetupClient.exe",
                ["files"] = files,
                ["args"] = t.ContainsKey("installArgs") ? Jx.Str(t["installArgs"]) : "/S",
                ["type"] = "exe",
                ["successCodes"] = new JsonArray(0, 3010, 1641),
                ["detectService"] = "Beispiel-Agent",
                ["timeoutMin"] = 15,
                ["deleteStagingAfterInstall"] = t.ContainsKey("deleteStagingAfterInstall") ? Jx.Truthy(t["deleteStagingAfterInstall"]) : true,
            };
            user["software"] = new JsonObject { ["items"] = new JsonArray(item) };
        }
        user.Remove("agent");
        if (user.ContainsKey("schemaVersion") && Jx.Str(user["schemaVersion"]) == "1") user["schemaVersion"] = 2;
        return user;
    }
}
