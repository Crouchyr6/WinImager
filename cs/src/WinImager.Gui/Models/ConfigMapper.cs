using System.Text.Json;
using System.Text.Json.Nodes;
using WinImager.Core;

namespace WinImager.Gui.Models;

/// <summary>Uebersetzt zwischen Konfigurations-JSON (WinImagerConfig) und Eingabewerten der Oberflaeche
/// (Port von ConvertTo-GuiText / ConvertFrom-GuiText / ConvertTo-GridRows / ConvertFrom-GridRows).</summary>
public static class ConfigMapper
{
    public static JsonNode? GetNode(JsonObject root, string path)
    {
        JsonNode? cur = root;
        foreach (var seg in path.Split('.'))
        {
            if (cur is JsonObject o && o.TryGetPropertyValue(seg, out var n)) cur = n; else return null;
        }
        return cur;
    }

    public static string NodeText(JsonNode? n)
    {
        if (n is null) return "";
        if (n is JsonValue v)
        {
            return v.GetValueKind() switch
            {
                JsonValueKind.String => v.GetValue<string>(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Null => "",
                _ => v.ToJsonString(),
            };
        }
        return n.ToJsonString();
    }

    public static bool NodeBool(JsonNode? n) => n is JsonValue v && v.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.String => string.Equals(v.GetValue<string>(), "true", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    public static string[] NodeLines(JsonNode? n) => n switch
    {
        JsonArray a => a.Select(NodeText).Where(s => s.Length > 0).ToArray(),
        JsonValue => new[] { NodeText(n) }.Where(s => s.Length > 0).ToArray(),
        _ => Array.Empty<string>(),
    };

    public static string[] SplitLines(string text) =>
        text.Replace("\r", "").Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();

    // ---------- Felder ----------

    public static string ReadField(WinImagerConfig cfg, GuiField f)
    {
        var n = GetNode(cfg.Root, f.Path);
        return f.Type switch
        {
            FieldType.Bool => NodeBool(n) ? "true" : "false",
            FieldType.Lines => string.Join(Environment.NewLine, NodeLines(n)),
            _ => NodeText(n),
        };
    }

    public static void WriteField(WinImagerConfig cfg, GuiField f, string value)
    {
        switch (f.Type)
        {
            case FieldType.Bool: cfg.SetBool(f.Path, value == "true"); break;
            case FieldType.Int:
                var t = value.Trim();
                if (int.TryParse(t, out var i)) cfg.SetInt(f.Path, i); else cfg.SetString(f.Path, t); // ungueltig -> Text; Validierung meldet es
                break;
            case FieldType.Lines: cfg.SetStrings(f.Path, SplitLines(value)); break;
            default: cfg.SetString(f.Path, value.Trim()); break;
        }
    }

    // ---------- Tabellen ----------

    static string Str(JsonObject o, string key) => o.TryGetPropertyValue(key, out var n) ? NodeText(n) : "";

    public static List<GridRow> ReadGrid(WinImagerConfig cfg, GuiGrid grid)
    {
        var rows = new List<GridRow>();
        foreach (var node in cfg.Arr(grid.ConfigPath))
        {
            if (node is not JsonObject it) continue;
            var r = new GridRow { Original = (JsonObject)JsonNode.Parse(it.ToJsonString())! };
            switch (grid.Id)
            {
                case "drivers":
                    r["vendor"] = Str(it, "vendor"); r["id"] = Str(it, "id"); r["match"] = string.Join(", ", NodeLines(it["match"]));
                    r["path"] = Str(it, "path"); r["dellSystemId"] = Str(it, "dellSystemId"); r["scope"] = Str(it, "scope");
                    if (r["vendor"].Length == 0) r["vendor"] = r["dellSystemId"].Length > 0 ? "Dell" : "Manual";
                    break;
                case "registry":
                    foreach (var c in new[] { "hive", "path", "name", "type", "value" }) r[c] = Str(it, c);
                    break;
                case "software":
                    r["name"] = Str(it, "name"); r["enabled"] = it.ContainsKey("enabled") && !NodeBool(it["enabled"]) ? "false" : "true";
                    r["installer"] = Str(it, "installer"); r["files"] = string.Join("; ", NodeLines(it["files"]));
                    r["args"] = Str(it, "args"); r["type"] = Str(it, "type"); r["successCodes"] = string.Join(", ", NodeLines(it["successCodes"]));
                    r["detectService"] = Str(it, "detectService"); r["timeoutMin"] = Str(it, "timeoutMin");
                    r["deleteStaging"] = it.ContainsKey("deleteStagingAfterInstall") && !NodeBool(it["deleteStagingAfterInstall"]) ? "false" : "true";
                    break;
                default:
                    r["file"] = Str(it, "file"); r["kind"] = Str(it, "kind");
                    break;
            }
            rows.Add(r);
        }
        return rows;
    }

    static string[] Split(string s, char sep) => s.Split(sep).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();

    static JsonNode CodeOrText(string s) => int.TryParse(s, out var i) ? JsonValue.Create(i)! : JsonValue.Create(s)!;

    public static void WriteGrid(WinImagerConfig cfg, GuiGrid grid, IEnumerable<GridRow> rows)
    {
        var arr = new JsonArray();
        foreach (var r in rows)
        {
            var o = r.Original is null ? new JsonObject() : (JsonObject)JsonNode.Parse(r.Original.ToJsonString())!;
            switch (grid.Id)
            {
                case "drivers":
                    if (r.IsBlank("id", "path")) continue;
                    o["id"] = r["id"].Trim();
                    o["match"] = new JsonArray(Split(r["match"], ',').Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                    o["path"] = r["path"].Trim();
                    if (r["vendor"].Trim().Length > 0) o["vendor"] = r["vendor"].Trim(); else o.Remove("vendor");
                    if (r["dellSystemId"].Trim().Length > 0) o["dellSystemId"] = r["dellSystemId"].Trim().ToUpperInvariant(); else o.Remove("dellSystemId");
                    if (r["scope"].Trim().Length > 0) o["scope"] = r["scope"].Trim(); else o.Remove("scope");
                    break;
                case "registry":
                    if (r.IsBlank("path", "name")) continue;
                    o["hive"] = r["hive"].Trim().ToUpperInvariant(); o["path"] = r["path"].Trim(); o["name"] = r["name"].Trim();
                    o["type"] = r["type"].Trim(); o["value"] = r["value"];
                    break;
                case "software":
                    if (r.IsBlank("name", "installer")) continue;
                    var codes = Split(r["successCodes"], ',').Select(CodeOrText).ToList();
                    if (codes.Count == 0) codes = new List<JsonNode> { 0, 3010, 1641 };
                    var tm = r["timeoutMin"].Trim();
                    o["name"] = r["name"].Trim(); o["enabled"] = r["enabled"].Trim() != "false"; o["installer"] = r["installer"].Trim();
                    o["files"] = new JsonArray(Split(r["files"], ';').Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                    o["args"] = r["args"].Trim(); o["type"] = r["type"].Trim(); o["successCodes"] = new JsonArray(codes.ToArray());
                    o["detectService"] = r["detectService"].Trim();
                    o["timeoutMin"] = tm.Length == 0 ? 15 : CodeOrText(tm);
                    o["deleteStagingAfterInstall"] = r["deleteStaging"].Trim() != "false";
                    break;
                default:
                    if (r.IsBlank("file")) continue;
                    o["file"] = r["file"].Trim(); o["kind"] = r["kind"].Trim();
                    break;
            }
            arr.Add(o);
        }
        cfg.Set(grid.ConfigPath, arr);
    }

    public static WinImagerConfig Clone(WinImagerConfig cfg) => WinImagerConfig.Parse(cfg.ToJson());
}
