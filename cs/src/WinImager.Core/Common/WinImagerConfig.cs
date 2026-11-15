using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinImager.Core;

/// <summary>Konfiguration als JSON-Baum (wie in PowerShell: Pfade "a.b.c"). Schema siehe config/config.schema.json.</summary>
public sealed class WinImagerConfig
{
    public JsonObject Root { get; }
    public WinImagerConfig(JsonObject root) { Root = root; }

    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static WinImagerConfig Parse(string json) => new(JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject());
    public string ToJson() => Root.ToJsonString(Pretty);

    JsonNode? Node(string path)
    {
        JsonNode? cur = Root;
        foreach (var seg in path.Split('.'))
        {
            if (cur is JsonObject o && o.TryGetPropertyValue(seg, out var n)) cur = n; else return null;
        }
        return cur;
    }

    public bool Has(string path) => Node(path) is not null;
    public string Str(string path, string def = "") => Node(path) is JsonValue v ? (v.TryGetValue<string>(out var s) ? s ?? def : v.ToString()) : def;
    public bool Bool(string path, bool def = false) => Node(path) is JsonValue v && v.TryGetValue<bool>(out var b) ? b : def;
    public int Int(string path, int def = 0) => Node(path) is JsonValue v && v.TryGetValue<int>(out var i) ? i : def;
    public string[] Strings(string path) => Node(path) is JsonArray a ? a.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToArray() : Array.Empty<string>();
    public JsonObject? Obj(string path) => Node(path) as JsonObject;
    public JsonArray Arr(string path) => Node(path) as JsonArray ?? new JsonArray();

    public void Set(string path, JsonNode? value)
    {
        var segs = path.Split('.');
        var cur = Root;
        for (int i = 0; i < segs.Length - 1; i++)
        {
            if (cur[segs[i]] is not JsonObject next) { next = new JsonObject(); cur[segs[i]] = next; }
            cur = next;
        }
        cur[segs[^1]] = value;
    }
    public void SetString(string path, string v) => Set(path, JsonValue.Create(v));
    public void SetBool(string path, bool v) => Set(path, JsonValue.Create(v));
    public void SetInt(string path, int v) => Set(path, JsonValue.Create(v));
    public void SetStrings(string path, IEnumerable<string> v) => Set(path, new JsonArray(v.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()));
}
