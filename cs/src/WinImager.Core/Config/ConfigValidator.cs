using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WinImager.Core;

/// <summary>Zugriffs-Hilfen auf den JSON-Baum mit PowerShell-Semantik (fehlend = null/leer, -match/-contains ohne Gross-/Kleinschreibung).</summary>
internal static class Jx
{
    public static readonly RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static JsonNode? Get(JsonNode? n, string key) => n is JsonObject o && o.TryGetPropertyValue(key, out var v) ? v : null;
    public static JsonNode? Node(JsonNode? root, string path)
    {
        var cur = root;
        foreach (var seg in path.Split('.')) { cur = Get(cur, seg); if (cur is null) return null; }
        return cur;
    }
    /// <summary>Wie Str(Node(..)); umgeht, dass WinImagerConfig.Str per Code gesetzte Strings (nicht aus JSON geparst) nicht liest.</summary>
    public static string Str(WinImagerConfig c, string path) => Str(Node(c.Root, path));
    public static bool Has(JsonNode? n, string key) => n is JsonObject o && o.ContainsKey(key);

    /// <summary>[string]$x wie in PowerShell: null = "", Boolean = "True"/"False".</summary>
    public static string Str(JsonNode? n)
    {
        if (n is null) return "";
        if (n is JsonValue v)
        {
            switch (v.GetValueKind())
            {
                case JsonValueKind.String: return v.GetValue<string>();
                case JsonValueKind.True: return "True";
                case JsonValueKind.False: return "False";
                case JsonValueKind.Null: return "";
                default: return v.ToString();
            }
        }
        return n.ToJsonString();
    }

    public static bool IsBool(JsonNode? n) => n is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False;

    /// <summary>PowerShell-Wahrheitswert.</summary>
    public static bool Truthy(JsonNode? n)
    {
        if (n is null) return false;
        if (n is JsonArray a) return a.Count > 0;
        if (n is JsonObject) return true;
        var v = (JsonValue)n;
        switch (v.GetValueKind())
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: case JsonValueKind.Null: return false;
            case JsonValueKind.String: return v.GetValue<string>().Length > 0;
            case JsonValueKind.Number: return double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d != 0 : true;
            default: return true;
        }
    }

    /// <summary>@($x): null ergibt ein Element null, Array seine Elemente, sonst das Einzelelement.</summary>
    public static List<JsonNode?> Each(JsonNode? n)
    {
        if (n is JsonArray a) return a.ToList();
        return new List<JsonNode?> { n };
    }

    public static bool TryInt(string s, out int n) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
    public static bool TryLong(string s, out long n) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
    public static bool Match(string s, string rx) => Regex.IsMatch(s, rx, Rx);
    public static bool InList(IEnumerable<string> list, string val) => list.Contains(val, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Validierung der Konfiguration (Port von Test-WinImagerConfig, Test-DomainName, Test-DistinguishedName und Test-ImageSettings).
/// Liefert deutsche Fehlermeldungen (leer = gueltig), identisch zum PowerShell-Original.</summary>
public static class ConfigValidator
{
    public static readonly string[] ReservedAccountNames = { "administrator", "administrators", "guest", "defaultaccount", "system", "wdagutilityaccount", "krbtgt", "admin", "root" };

    static readonly string[] TelemetryLevels = { "security", "basic", "enhanced", "full" };
    static readonly string[] PowerSchemes = { "balanced", "highPerformance", "powerSaver" };
    static readonly string[] LidActions = { "nothing", "sleep", "hibernate", "shutdown" };
    static readonly string[] RegistryKinds = { "DWord", "QWord", "String", "ExpandString" };
    const string RegistrySecretPattern = @"(passw|passwd|pwd|secret|token|credential|api[-_]?key|private[-_]?key|license[-_]?key|connectionstring)";

    /// <summary>DNS-Name einer Domaene (mind. zwei Labels, z. B. corp.example.com).</summary>
    public static bool IsDomainName(string? name) => Jx.Match(name ?? "", @"^(?=.{3,253}$)([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}$");

    /// <summary>Distinguished Name aus OU=/CN=/DC=-Teilen (Komma in Werten mit \ maskiert).</summary>
    public static bool IsDistinguishedName(string? name) => Jx.Match(name ?? "", @"^(?i:(OU|CN|DC))=(?:[^,\\]|\\.)+(?:,(?i:(OU|CN|DC))=(?:[^,\\]|\\.)+)*$");

    public static IReadOnlyList<string> Validate(WinImagerConfig config) => Validate(config.Root);

    /// <summary>Null, wenn die Datei wie eine Build-Konfiguration aussieht; sonst ein verständlicher Grund (z. B. wenn die Schema-Datei config.schema.json geladen wurde).</summary>
    public static string? NotAConfigReason(JsonObject cfg)
    {
        var defaults = ConfigDefaults.CreateJson();
        if (cfg.Count == 0 || cfg.Any(kv => defaults.ContainsKey(kv.Key))) return null;
        if (cfg.ContainsKey("$schema") || cfg.ContainsKey("properties") || cfg.ContainsKey("additionalProperties"))
            return "Diese Datei ist die Schema-Datei (config.schema.json), keine Konfiguration. Bitte eine Konfigurationsdatei wählen, z. B. build.config.json.";
        return "Diese Datei enthält keinen bekannten Konfigurationsabschnitt und ist keine Build-Konfiguration.";
    }

    public static IReadOnlyList<string> Validate(JsonObject cfg)
    {
        var e = new List<string>();
        if (NotAConfigReason(cfg) is { } notConfig) { e.Add(notConfig); return e; }
        var defaults = ConfigDefaults.CreateJson();
        JsonNode? N(string p) => Jx.Node(cfg, p);
        string S(string p) => Jx.Str(N(p));

        foreach (var (k, v) in cfg)
        {
            if (!defaults.ContainsKey(k)) e.Add($"Unbekannter Abschnitt '{k}'.");
            else if (defaults[k] is JsonObject dk && v is JsonObject uv)
            {
                foreach (var k2 in uv) if (!dk.ContainsKey(k2.Key)) e.Add($"Unbekannter Schlüssel '{k}.{k2.Key}'.");
            }
        }

        void AssertIn(string path, string val, IEnumerable<string> allowed)
        {
            var list = allowed.ToList();
            if (!Jx.InList(list, val)) e.Add($"{path} muss einer von [{string.Join(", ", list)}] sein (ist '{val}').");
        }
        void AssertRange(string path, string val, int min, int max)
        {
            if (!Jx.TryInt(val, out var n) || n < min || n > max) e.Add($"{path} muss eine Zahl zwischen {min} und {max} sein (ist '{val}').");
        }
        void AssertMatch(string path, string val, string rx, string hint)
        {
            if (!Jx.Match(val, rx)) e.Add($"{path} ungültig ({hint}): '{val}'.");
        }

        if (S("schemaVersion") != "2") e.Add("schemaVersion muss 2 sein.");

        // Pfade / Quelle
        if (!Jx.Truthy(N("source.isoPath"))) e.Add("source.isoPath fehlt.");
        if (!Jx.IsBool(N("source.autoDetect"))) e.Add($"source.autoDetect muss true oder false sein (ist '{S("source.autoDetect")}').");
        foreach (var f in Jx.Each(N("source.autoDetectFolders"))) if (Jx.Str(f).Trim().Length == 0) e.Add("source.autoDetectFolders: leerer Eintrag.");
        if (!Jx.Truthy(N("source.edition"))) e.Add("source.edition fehlt.");
        AssertRange("source.minFreeGb", S("source.minFreeGb"), 1, 5000);

        // Sprachen
        const string langRx = "^[a-z]{2,3}-[A-Z]{2}$";
        AssertMatch("languages.base", S("languages.base"), langRx, "z. B. de-DE");
        foreach (var l in Jx.Each(N("languages.additional"))) AssertMatch("languages.additional", Jx.Str(l), langRx, "z. B. en-US");
        if (Jx.Each(N("languages.additional")).Any(x => string.Equals(Jx.Str(x), S("languages.base"), StringComparison.OrdinalIgnoreCase))) e.Add("languages.additional darf die Basissprache nicht enthalten.");
        AssertMatch("languages.inputLocale", S("languages.inputLocale"), "^[0-9A-Fa-f]{4}:[0-9A-Fa-f]{8}$", "z. B. 0407:00000407");
        if (!Jx.Truthy(N("languages.timeZone"))) e.Add("languages.timeZone fehlt.");
        if (!Jx.Truthy(N("languages.lpFodIsoPath"))) e.Add("languages.lpFodIsoPath fehlt.");

        // Updates
        var kinds = new[] { "SSU", "LCU", "NET", "SafeOS", "Other" };
        foreach (var it in Jx.Each(N("updates.items")))
        {
            if (!Jx.Truthy(Jx.Get(it, "file"))) e.Add("updates.items: Eintrag ohne file.");
            if (Jx.Truthy(Jx.Get(it, "kind"))) AssertIn("updates.items.kind", Jx.Str(Jx.Get(it, "kind")), kinds);
            else e.Add($"updates.items: Eintrag '{Jx.Str(Jx.Get(it, "file"))}' ohne kind.");
        }
        AssertMatch("updates.catalog.osVersion", S("updates.catalog.osVersion"), "^[0-9]{2}H[12]$", "z. B. 25H2");
        AssertIn("updates.catalog.architecture", S("updates.catalog.architecture"), new[] { "x64", "arm64" });
        foreach (var q in Jx.Each(N("updates.catalog.extraQueries")))
        {
            if (!Jx.Truthy(Jx.Get(q, "query"))) e.Add("updates.catalog.extraQueries: Eintrag ohne query.");
            if (Jx.Truthy(Jx.Get(q, "kind"))) AssertIn("updates.catalog.extraQueries.kind", Jx.Str(Jx.Get(q, "kind")), kinds); else e.Add("updates.catalog.extraQueries: Eintrag ohne kind.");
        }

        // Treiber
        AssertIn("drivers.onNoMatch", S("drivers.onNoMatch"), new[] { "prompt", "continue", "abort" });
        if (Jx.Truthy(N("drivers.essentialOnly")) && Jx.Each(N("drivers.essentialClasses")).Count == 0) e.Add("drivers.essentialClasses darf nicht leer sein, wenn essentialOnly aktiv ist.");
        foreach (var cl in Jx.Each(N("drivers.essentialClasses"))) if (!Jx.Match(Jx.Str(cl), "^[A-Za-z0-9_-]{2,40}$")) e.Add($"drivers.essentialClasses: '{Jx.Str(cl)}' ist keine gültige INF-Klasse.");
        AssertIn("drivers.dell.osCode", S("drivers.dell.osCode"), new[] { "Windows11", "Windows10" });
        AssertRange("drivers.dell.cacheHours", S("drivers.dell.cacheHours"), 1, 720);
        // Hersteller-Provider (neu): drivers.vendors muss eine Liste bekannter Hersteller sein
        var vendorsNode = N("drivers.vendors");
        if (vendorsNode is not null && vendorsNode is not JsonArray) e.Add("drivers.vendors muss eine Liste sein.");
        else if (vendorsNode is JsonArray va)
            foreach (var vn in va) AssertIn("drivers.vendors", Jx.Str(vn), ConfigDefaults.DriverVendors);
        // Katalogquellen (neu): nur bekannte Schluessel; Adressen leer oder HTTPS (surfacePacks ist ein Dateipfad)
        if (N("drivers.vendorCatalogUrls") is JsonObject urls)
            foreach (var (uk, uv) in urls)
            {
                var val = Jx.Str(uv).Trim();
                if (uk == "surfacePacks") continue;
                if (!new[] { "dell", "hp", "lenovo", "updateCatalog" }.Contains(uk)) e.Add($"Unbekannter Schlüssel 'drivers.vendorCatalogUrls.{uk}'.");
                else if (val.Length > 0 && !(Uri.TryCreate(val, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)) e.Add($"drivers.vendorCatalogUrls.{uk} muss leer oder eine HTTPS-Adresse sein (ist '{val}').");
            }
        else if (N("drivers.vendorCatalogUrls") is not null) e.Add("drivers.vendorCatalogUrls muss ein Objekt sein.");
        var ids = new HashSet<string>();
        foreach (var m in Jx.Each(N("drivers.models")))
        {
            var id = Jx.Str(Jx.Get(m, "id"));
            if (!Jx.Match(id, "^[A-Za-z0-9._-]+$")) e.Add($"drivers.models: id '{id}' ungültig (nur Buchstaben, Ziffern, . _ -).");
            else if (ids.Contains(id.ToLowerInvariant())) e.Add($"drivers.models: id '{id}' doppelt.");
            else ids.Add(id.ToLowerInvariant());
            var match = Jx.Get(m, "match");
            if (!Jx.Truthy(match) || Jx.Each(match).Count == 0) e.Add($"drivers.models: '{id}' braucht mindestens ein match-Muster.");
            if (!Jx.Truthy(Jx.Get(m, "path"))) e.Add($"drivers.models: '{id}' ohne path.");
            if (Jx.Has(m, "scope") && !Jx.InList(new[] { "", "all", "essential" }, Jx.Str(Jx.Get(m, "scope")))) e.Add($"drivers.models: '{id}' scope muss leer, 'all' oder 'essential' sein.");
            if (Jx.Has(m, "dellSystemId") && Jx.Truthy(Jx.Get(m, "dellSystemId")) && !Jx.Match(Jx.Str(Jx.Get(m, "dellSystemId")), "^[0-9A-Fa-f]{4}$")) e.Add($"drivers.models: '{id}' dellSystemId muss 4 Hex-Zeichen haben (z. B. 0CB5).");
            if (Jx.Has(m, "vendor") && Jx.Truthy(Jx.Get(m, "vendor")) && !Jx.InList(ConfigDefaults.ModelVendors, Jx.Str(Jx.Get(m, "vendor")))) e.Add($"drivers.models: '{id}' vendor muss leer oder einer von [{string.Join(", ", ConfigDefaults.ModelVendors)}] sein (ist '{Jx.Str(Jx.Get(m, "vendor"))}').");
        }

        // Vorinstallierte Programme (nur Pfade/Argumente, keine Inhalte)
        foreach (var m in SoftwareList.Validate(Jx.Each(N("software.items")))) e.Add(m);

        // Windows-Apps, Features, Capabilities
        foreach (var p in Jx.Each(N("apps.remove"))) if (Jx.Str(p).Trim().Length == 0) e.Add("apps.remove enthält einen leeren Eintrag.");
        foreach (var d in FeatureConflicts(N("features.enable"), N("features.disable"))) e.Add($"features: '{d}' steht in enable und disable.");
        foreach (var d in FeatureConflicts(N("capabilities.add"), N("capabilities.remove"))) e.Add($"capabilities: '{d}' steht in add und remove.");

        // Konto
        AssertMatch("account.name", S("account.name"), "^[A-Za-z0-9_-]{1,20}$", "1-20 Zeichen A-Z a-z 0-9 _ -");
        if (ReservedAccountNames.Contains(S("account.name").ToLowerInvariant())) e.Add($"account.name '{S("account.name")}' ist reserviert.");
        AssertIn("account.passwordSource", S("account.passwordSource"), new[] { "random-at-install", "prompt-at-install" });
        AssertRange("account.autoLogonCount", S("account.autoLogonCount"), 1, 99);
        AssertIn("account.cleanup.mode", S("account.cleanup.mode"), new[] { "task-on-join", "manual-script", "none" });
        AssertIn("account.cleanup.action", S("account.cleanup.action"), new[] { "remove", "disable" });
        AssertIn("productKey.mode", S("productKey.mode"), new[] { "none", "generic-pro" });

        // Datentraeger / Sicherheit
        AssertIn("disk.target", S("disk.target"), new[] { "auto-internal" });
        AssertIn("disk.layout", S("disk.layout"), new[] { "gpt-uefi" });
        AssertRange("disk.efiMb", S("disk.efiMb"), 100, 1024);
        AssertRange("disk.recoveryMb", S("disk.recoveryMb"), 500, 4096);
        AssertRange("disk.minDiskGb", S("disk.minDiskGb"), 32, 4096);
        if (Jx.Has(N("safety"), "confirmWipe")) e.Add("safety.confirmWipe wird nicht mehr unterstützt: die Sicherheitsabfrage vor dem Löschen ist immer aktiv. Schlüssel entfernen.");
        AssertIn("safety.confirmationMode", S("safety.confirmationMode"), new[] { "type-serial-suffix", "type-word" });

        // Weitere Image-Einstellungen und Smoke-Test
        foreach (var m in ValidateImageSettings(cfg)) e.Add(m);
        AssertRange("smokeTest.memoryGB", S("smokeTest.memoryGB"), 2, 256);
        AssertRange("smokeTest.diskGB", S("smokeTest.diskGB"), 64, 4096);
        AssertRange("smokeTest.cpuCount", S("smokeTest.cpuCount"), 1, 64);
        AssertRange("smokeTest.installTimeoutMin", S("smokeTest.installTimeoutMin"), 20, 600);
        if (Jx.Truthy(N("smokeTest.switchName")) && !Jx.Match(S("smokeTest.switchName"), @"^[\w .-]{1,64}$")) e.Add("smokeTest.switchName enthält unzulässige Zeichen.");

        // ISO
        AssertMatch("iso.label", S("iso.label"), "^[A-Za-z0-9_]{1,32}$", "1-32 Zeichen A-Z a-z 0-9 _");
        AssertIn("iso.splitWim", S("iso.splitWim"), new[] { "auto", "always", "never" });
        AssertRange("iso.splitSizeMb", S("iso.splitSizeMb"), 1000, 4000);
        AssertIn("iso.fileSystem", S("iso.fileSystem"), new[] { "UDF" });

        // Phase 2: Domaenen-Join (manuell ein-/ausschaltbar)
        if (!Jx.IsBool(N("phase2.enabled"))) e.Add($"phase2.enabled muss true oder false sein (ist '{S("phase2.enabled")}').");
        AssertIn("phase2.mode", S("phase2.mode"), new[] { "none", "domain", "entra" });
        var dom = N("phase2.domain");
        if (dom is not JsonObject) e.Add("phase2.domain muss ein Objekt sein.");
        if (dom is JsonObject domObj)
        {
            var known = ((JsonObject)defaults["phase2"]!["domain"]!);
            foreach (var kv in domObj)
                if (!known.ContainsKey(kv.Key)) e.Add($"Unbekannter Schlüssel 'phase2.domain.{kv.Key}' (Zugangsdaten gehören nicht in die Konfiguration; sie werden in der WinPE abgefragt).");
        }
        AssertIn("phase2.domain.computerNameMode", S("phase2.domain.computerNameMode"), new[] { "windows", "serial" });
        if (Jx.Truthy(N("phase2.domain.computerNamePrefix"))) AssertMatch("phase2.domain.computerNamePrefix", S("phase2.domain.computerNamePrefix"), "^[A-Za-z0-9-]{1,10}$", "max. 10 Zeichen: Buchstaben, Ziffern, -");
        if (Jx.Truthy(N("phase2.enabled")))
        {
            switch (S("phase2.mode").ToLowerInvariant())
            {
                case "domain":
                    if (!IsDomainName(S("phase2.domain.name"))) e.Add($"phase2.domain.name ungültig (DNS-Name wie corp.example.com erwartet): '{S("phase2.domain.name")}'.");
                    if (Jx.Truthy(N("phase2.domain.ou")) && !IsDistinguishedName(S("phase2.domain.ou"))) e.Add($"phase2.domain.ou ungültig (Distinguished Name wie OU=Clients,DC=corp,DC=example,DC=com erwartet): '{S("phase2.domain.ou")}'.");
                    break;
                case "entra":
                    e.Add("phase2.mode=entra: Entra-Join ist per Unattend nicht möglich und nicht umgesetzt. Bitte domain wählen oder phase2.enabled ausschalten.");
                    break;
                default:
                    e.Add("phase2.enabled ist gesetzt, aber phase2.mode ist none. Bitte phase2.mode=domain wählen oder phase2.enabled ausschalten.");
                    break;
            }
        }

        AssertIn("logging.level", S("logging.level"), new[] { "Debug", "Info", "Warn", "Error" });
        AssertRange("logging.keepBuilds", S("logging.keepBuilds"), 1, 1000);

        return e;
    }

    /// <summary>Test-FeatureLists: Namen, die in beiden Listen stehen.</summary>
    static IEnumerable<string> FeatureConflicts(JsonNode? enable, JsonNode? disable)
    {
        var dis = Jx.Each(disable).Select(Jx.Str).ToList();
        return Jx.Each(enable).Select(Jx.Str).Where(x => dis.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    // ---------- Test-ImageSettings ----------

    static (string Hive, string Path)? RegistryTarget(string hive, string path)
    {
        var pt = path.Trim().Trim('\\');
        switch (hive.Trim().ToUpperInvariant())
        {
            case "HKLM":
            {
                var m = Regex.Match(pt, @"^SOFTWARE\\(.+)$", Jx.Rx);
                if (m.Success) return ("SOFTWARE", m.Groups[1].Value);
                m = Regex.Match(pt, @"^SYSTEM\\(?:CurrentControlSet|ControlSet001)\\(.+)$", Jx.Rx);
                if (m.Success) return ("SYSTEM", @"ControlSet001\" + m.Groups[1].Value);
                return null;
            }
            case "HKCU": return pt.Length > 0 ? ("DEFAULT", pt) : null;
            default: return null;
        }
    }

    static bool TestAssociationLine(string line)
    {
        var parts = line.Split('|').Select(x => x.Trim()).ToArray();
        if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0) return false;
        var app = parts.Length >= 3 ? parts[2] : "";
        return Jx.Match(parts[0], @"^(\.[A-Za-z0-9_+-]{1,20}|[A-Za-z][A-Za-z0-9+.-]{0,30})$") && Jx.Match(parts[1], @"^[A-Za-z0-9_.+!-]{1,120}$") && !Jx.Match(app, "[<>\"&]");
    }

    static List<string> ValidateImageSettings(JsonObject cfg)
    {
        var e = new List<string>();
        var s = Jx.Get(cfg, "settings");
        if (s is null) return e;
        if (s is not JsonObject so) { e.Add("settings muss ein Objekt sein."); return e; }
        var defaults = (JsonObject)ConfigDefaults.CreateJson()["settings"]!;
        bool structureOk = true;
        foreach (var (k, v) in so)
        {
            if (!defaults.ContainsKey(k)) continue;   // unbekannte Abschnitte meldet Validate
            if (k == "registry") continue;
            if (v is not JsonObject vo) { e.Add($"settings.{k} muss ein Objekt sein."); structureOk = false; continue; }
            var dk = (JsonObject)defaults[k]!;
            foreach (var k2 in vo) if (!dk.ContainsKey(k2.Key)) e.Add($"Unbekannter Schlüssel 'settings.{k}.{k2.Key}'.");
            foreach (var d2 in dk)
                if (Jx.IsBool(d2.Value) && vo.ContainsKey(d2.Key) && !Jx.IsBool(vo[d2.Key])) e.Add($"settings.{k}.{d2.Key} muss true oder false sein (ist '{Jx.Str(vo[d2.Key])}').");
        }
        foreach (var k in defaults) if (k.Key != "registry" && !so.ContainsKey(k.Key)) { structureOk = false; e.Add($"settings.{k.Key} fehlt."); }
        if (!structureOk) return e;

        string St(string p) => Jx.Str(Jx.Node(so, p));
        void In(string path, string val, IEnumerable<string> allowed)
        {
            var list = allowed.ToList();
            if (!Jx.InList(list, val)) e.Add($"{path} muss einer von [{string.Join(", ", list)}] sein (ist '{val}').");
        }
        In("settings.telemetry.level", St("telemetry.level"), new[] { "unchanged" }.Concat(TelemetryLevels));
        In("settings.edge.startupMode", St("edge.startupMode"), new[] { "unchanged", "homepage", "newtab", "restore" });
        foreach (var f in new[] { "homepage", "newTabPage" })
        {
            var v = St("edge." + f);
            if (v.Length > 0 && !Jx.Match(v, @"^https?://[^\s""<>?@#]+$")) e.Add($"settings.edge.{f} muss eine http(s)-Adresse ohne Leerzeichen sein, ohne Zugangsdaten oder Token (keine Zeichen ? @ #); ist '{v}'.");
        }
        if (Jx.Truthy(Jx.Node(so, "edge.enabled")) && St("edge.startupMode").Equals("homepage", StringComparison.OrdinalIgnoreCase) && !Jx.Truthy(Jx.Node(so, "edge.homepage"))) e.Add("settings.edge.startupMode 'homepage' braucht settings.edge.homepage.");
        var assoc = Jx.Each(Jx.Node(so, "defaultApps.associations"));
        if (Jx.Truthy(Jx.Node(so, "defaultApps.associationsFile")) && assoc.Count > 0) e.Add("settings.defaultApps: entweder associationsFile ODER associations angeben, nicht beides.");
        foreach (var l in assoc) if (!TestAssociationLine(Jx.Str(l))) e.Add($"settings.defaultApps.associations: '{Jx.Str(l)}' ungültig (erwartet: Endung|ProgId|Anzeigename, z. B. .pdf|AcroExch.Document.DC|Adobe Acrobat).");
        In("settings.bitlocker.encryptionMethod", St("bitlocker.encryptionMethod"), new[] { "XtsAes128", "XtsAes256" });
        In("settings.power.scheme", St("power.scheme"), new[] { "unchanged" }.Concat(PowerSchemes));
        In("settings.power.hibernate", St("power.hibernate"), new[] { "unchanged", "off" });
        In("settings.power.fastStartup", St("power.fastStartup"), new[] { "unchanged", "off" });
        In("settings.power.lidCloseAction", St("power.lidCloseAction"), new[] { "unchanged" }.Concat(LidActions));
        foreach (var f in new[] { "monitorTimeoutMin", "sleepTimeoutMin" })
            if (!Jx.TryInt(St("power." + f), out var n) || n < -1 || n > 1440) e.Add($"settings.power.{f} muss -1 (unverändert) oder 0..1440 Minuten sein (ist '{St("power." + f)}').");

        int i = 0;
        var regKeys = new[] { "hive", "path", "name", "type", "value" };
        foreach (var r in Jx.Each(Jx.Get(so, "registry")))
        {
            i++;
            if (r is null) continue;
            var tag = $"settings.registry (Eintrag {i})";
            if (r is not JsonObject ro) { e.Add($"{tag}: muss ein Objekt mit hive, path, name, type, value sein."); continue; }
            foreach (var kv in ro) if (!regKeys.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)) e.Add($"{tag}: unbekannter Schlüssel '{kv.Key}'.");
            foreach (var k in regKeys) if (!ro.ContainsKey(k)) e.Add($"{tag}: Schlüssel '{k}' fehlt.");
            if (RegistryTarget(Jx.Str(ro["hive"]), Jx.Str(ro["path"])) is null) e.Add($"{tag}: hive/path nicht erlaubt (HKLM nur SOFTWARE\\... oder SYSTEM\\CurrentControlSet\\...; HKCU = Default-Benutzer).");
            if (Jx.Str(ro["name"]).Trim().Length == 0) e.Add($"{tag}: name fehlt.");
            var type = Jx.Str(ro["type"]);
            if (!Jx.InList(RegistryKinds, type)) e.Add($"{tag}: type muss einer von [{string.Join(", ", RegistryKinds)}] sein.");
            else if (type.Equals("DWord", StringComparison.OrdinalIgnoreCase) || type.Equals("QWord", StringComparison.OrdinalIgnoreCase))
            {
                if (!Jx.TryLong(Jx.Str(ro["value"]).Trim(), out var n)) e.Add($"{tag}: value muss bei {type} eine Ganzzahl sein.");
                else if (type.Equals("DWord", StringComparison.OrdinalIgnoreCase) && (n < -2147483648L || n > 4294967295L)) e.Add($"{tag}: DWord-Wert ausserhalb des Bereichs.");
            }
            // keine Zugangsdaten/Geheimnisse in der Konfiguration (wie bei den Programm-Argumenten)
            if (Jx.Match($"{Jx.Str(ro["path"])} {Jx.Str(ro["name"])} {Jx.Str(ro["value"])}", RegistrySecretPattern)) e.Add($"{tag}: Pfad, Name oder Wert wirkt wie ein Geheimnis (Passwort/Token/Schlüssel) - Zugangsdaten gehören nicht in die Konfiguration.");
        }
        if (Jx.Truthy(Jx.Node(so, "bitlocker.prepare")))
        {
            foreach (var f in Jx.Each(Jx.Node(cfg, "features.disable")).Concat(Jx.Each(Jx.Node(cfg, "capabilities.remove"))))
                if (Jx.Match(Jx.Str(f), "bitlocker")) e.Add($"settings.bitlocker.prepare ist aktiv, aber '{Jx.Str(f)}' wird entfernt/deaktiviert.");
        }
        // Smoke-Test: Abhaengigkeiten, die sonst erst nach dem vollen Build (oder als Zeitlimit) auffallen
        var sm = Jx.Get(cfg, "smokeTest");
        if (sm is JsonObject)
        {
            if (Jx.Truthy(Jx.Get(sm, "required")) && !Jx.Truthy(Jx.Get(sm, "enabled"))) e.Add("smokeTest.required braucht smokeTest.enabled (sonst gibt es nie ein Urteil).");
            if (Jx.Truthy(Jx.Get(sm, "enabled")))
            {
                if (Jx.Str(Jx.Node(cfg, "drivers.onNoMatch")).Equals("abort", StringComparison.OrdinalIgnoreCase)) e.Add("smokeTest: drivers.onNoMatch 'abort' bricht in der Test-VM (kein Dell-Modell) ab - für den Smoke-Test 'prompt' oder 'continue' verwenden.");
                if (Jx.TryInt(Jx.Str(Jx.Get(sm, "diskGB")), out var d) && Jx.TryInt(Jx.Str(Jx.Node(cfg, "disk.minDiskGb")), out var m) && d < m) e.Add($"smokeTest.diskGB ({d}) ist kleiner als disk.minDiskGb ({m}): der Wrapper würde die Test-VM-Platte ablehnen.");
            }
        }
        return e;
    }
}
