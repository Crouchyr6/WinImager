using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WinImager.Core;

/// <summary>Ein Registry-Wert, der ins Image geschrieben wird. Hive: SOFTWARE | SYSTEM | DEFAULT (Default-Benutzer). Value: long oder string.</summary>
public sealed record RegistryPlanEntry(string Hive, string Path, string Name, string Kind, object? Value, string Source, string OnlineKey);

public sealed record RegistryTarget(string Hive, string Path);
public sealed record RegistryValueConversion(string Kind, object Value);
public sealed record AssociationEntry(string Identifier, string ProgId, string ApplicationName);
public sealed record ImageSettingsResult(int RegistryEntries, bool DefaultApps, IReadOnlyList<string> StartMenu);

/// <summary>Zugriff auf Offline-Registry-Hives (Naht für Tests; echte Umsetzung: <see cref="WindowsHiveOps"/>).</summary>
public interface IHiveOps
{
    void LoadHive(string file, string name);
    void UnloadHive(string name);
    bool IsHiveLoaded(string name);
    void SetValue(string hiveName, string path, string name, string kind, object? value);
}

/// <summary>reg.exe + Microsoft.Win32.Registry (nur Windows).</summary>
public sealed class WindowsHiveOps : IHiveOps
{
    readonly ProcessRunner _runner;
    public WindowsHiveOps(ProcessRunner runner) { _runner = runner; }

    public void LoadHive(string file, string name)
    {
        if (!File.Exists(file)) throw new FileNotFoundException($"Registry-Hive nicht gefunden: {file}");
        _runner.Run("reg.exe", new[] { "load", $"HKLM\\{name}", ProcessRunner.Quote(file) }, activity: $"Hive laden ({name})", noLogOutput: true);
    }

    /// <summary>Entladen scheitert, solange .NET noch Handles hält -> GC erzwingen und wiederholen.</summary>
    public void UnloadHive(string name)
    {
        var last = "";
        for (int i = 0; i < 10; i++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers();
            try { _runner.Run("reg.exe", new[] { "unload", $"HKLM\\{name}" }, activity: $"Hive entladen ({name})", noLogOutput: true); return; }
            catch (Exception ex) when (ex is not OperationCanceledException) { last = ex.Message; Thread.Sleep(1000); }
        }
        throw new InvalidOperationException($"Registry-Hive {name} konnte nicht entladen werden (das Image lässt sich sonst nicht speichern): {last}");
    }

    public bool IsHiveLoaded(string name)
        => _runner.Run("reg.exe", new[] { "query", $"HKLM\\{name}" }, new[] { 0, 1 }, $"Hive prüfen ({name})", noLogOutput: true).ExitCode == 0;

    public void SetValue(string hiveName, string path, string name, string kind, object? value)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Registry schreiben ist nur unter Windows möglich.");
        var key = $"HKEY_LOCAL_MACHINE\\WIM_{hiveName}\\{path}";
        var c = ImageSettings.ConvertToRegistryValue(kind, value);
        Microsoft.Win32.Registry.SetValue(key, name, c.Value, Enum.Parse<Microsoft.Win32.RegistryValueKind>(c.Kind));
    }
}

/// <summary>
/// Weitere Einstellungen im Image: Registry/Richtlinien (Datenschutz, Telemetrie, Edge), Standard-Apps, Startmenü-Layout,
/// BitLocker-Vorbereitung (nur Richtlinien, es wird NICHT verschlüsselt) und Energieeinstellungen (laufen beim ersten Start).
/// Der Plan (GetRegistryPlan, GetPowerCommandPlan) ist rein und testbar. Alle Standardwerte sind
/// "unverändert": ohne Konfiguration ändert dieses Modul nichts. Die Einstellungen stehen unter <c>settings.*</c> der WinImagerConfig.
/// Hinweis: Welche Richtlinie in welcher Windows-Edition wirkt, hängt von Edition/Build ab [pruefen: Microsoft Learn Policy-CSP].
/// Datenschutz-/Telemetrie-Einstellungen sollten vor dem Einsatz mit Datenschutz/Betriebsrat abgestimmt werden (keine Rechtsberatung).
/// </summary>
public static class ImageSettings
{
    public static readonly IReadOnlyDictionary<string, string> HiveFiles = new Dictionary<string, string>
    {
        ["SOFTWARE"] = @"Windows\System32\config\SOFTWARE", ["SYSTEM"] = @"Windows\System32\config\SYSTEM", ["DEFAULT"] = @"Users\Default\NTUSER.DAT"
    };
    static readonly (string Key, int Value)[] TelemetryLevels = { ("security", 0), ("basic", 1), ("enhanced", 2), ("full", 3) };
    static readonly (string Key, string Value)[] PowerSchemes = { ("balanced", "SCHEME_BALANCED"), ("highPerformance", "SCHEME_MIN"), ("powerSaver", "SCHEME_MAX") };
    static readonly (string Key, string Guid)[] PowerSchemeGuids =
    {
        ("balanced", "381b4222-f694-41f0-9685-ff5bb260df2e"), ("highPerformance", "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), ("powerSaver", "a1841308-3541-4fab-bc81-f71556f20b4a")
    };
    static readonly (string Key, int Value)[] LidActions = { ("nothing", 0), ("sleep", 1), ("hibernate", 2), ("shutdown", 3) };
    static readonly string[] RegistryKinds = { "DWord", "QWord", "String", "ExpandString" };
    static readonly Regex RegistrySecretPattern = new(@"(passw|passwd|pwd|secret|token|credential|api[-_]?key|private[-_]?key|license[-_]?key|connectionstring)", RegexOptions.IgnoreCase);

    static T? Lookup<T>((string Key, T Value)[] table, string key) where T : struct
    {
        foreach (var t in table) if (string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase)) return t.Value;
        return null;
    }
    static string? LookupS((string Key, string Value)[] table, string key)
    {
        foreach (var t in table) if (string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase)) return t.Value;
        return null;
    }

    // Schema der bekannten Abschnitte/Schlüssel (für die Validierung). true = Schalter (muss ein echtes Boolean sein).
    static readonly (string Section, (string Key, bool IsBool)[] Keys)[] Schema =
    {
        ("privacy", new[] { ("disableAdvertisingId", true), ("disableTailoredExperiences", true), ("disableActivityHistory", true), ("disableLocation", true), ("disableWebSearch", true),
            ("disableConsumerContent", true), ("disableCopilot", true), ("disableRecall", true), ("disableWidgets", true), ("disableOneDriveSync", true) }),
        ("telemetry", new[] { ("level", false), ("disableFeedbackNotifications", true) }),
        ("edge", new[] { ("enabled", true), ("homepage", false), ("newTabPage", false), ("startupMode", false), ("showHomeButton", true), ("hideFirstRun", true) }),
        ("defaultApps", new[] { ("associationsFile", false), ("associations", false) }),
        ("startMenu", new[] { ("layoutFile", false), ("taskbarLayoutFile", false) }),
        ("bitlocker", new[] { ("prepare", true), ("encryptionMethod", false), ("preventAutoDeviceEncryption", true) }),
        ("power", new[] { ("enabled", true), ("scheme", false), ("monitorTimeoutMin", false), ("sleepTimeoutMin", false), ("hibernate", false), ("fastStartup", false), ("lidCloseAction", false) }),
    };

    // ---------- Plan (rein) ----------

    static void Add(List<RegistryPlanEntry> plan, string hive, string path, string name, string kind, object? value, string source)
    {
        var online = "";
        if (hive == "SOFTWARE") online = @"HKLM:\SOFTWARE\" + path;
        else if (hive == "SYSTEM") online = @"HKLM:\SYSTEM\" + Regex.Replace(path, "^ControlSet001", "CurrentControlSet", RegexOptions.IgnoreCase);
        plan.Add(new RegistryPlanEntry(hive, path, name, kind, value, source, online));
    }

    /// <summary>Liste der Registry-Werte, die ins Image geschrieben werden (rein).</summary>
    public static List<RegistryPlanEntry> GetRegistryPlan(WinImagerConfig c)
    {
        var p = new List<RegistryPlanEntry>();
        bool Pr(string k) => c.Bool("settings.privacy." + k);
        const string pol = @"Policies\Microsoft\Windows";
        if (Pr("disableAdvertisingId")) Add(p, "SOFTWARE", $@"{pol}\AdvertisingInfo", "DisabledByGroupPolicy", "DWord", 1L, "privacy.disableAdvertisingId");
        if (Pr("disableTailoredExperiences")) Add(p, "DEFAULT", @"Software\Policies\Microsoft\Windows\CloudContent", "DisableTailoredExperiencesWithDiagnosticData", "DWord", 1L, "privacy.disableTailoredExperiences");
        if (Pr("disableActivityHistory"))
            foreach (var n in new[] { "EnableActivityFeed", "PublishUserActivities", "UploadUserActivities" }) Add(p, "SOFTWARE", $@"{pol}\System", n, "DWord", 0L, "privacy.disableActivityHistory");
        if (Pr("disableLocation")) Add(p, "SOFTWARE", $@"{pol}\LocationAndSensors", "DisableLocation", "DWord", 1L, "privacy.disableLocation");
        if (Pr("disableWebSearch"))
        {
            Add(p, "SOFTWARE", $@"{pol}\Windows Search", "DisableWebSearch", "DWord", 1L, "privacy.disableWebSearch");
            Add(p, "SOFTWARE", $@"{pol}\Windows Search", "ConnectedSearchUseWeb", "DWord", 0L, "privacy.disableWebSearch");
            Add(p, "DEFAULT", @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", "DWord", 1L, "privacy.disableWebSearch");
        }
        if (Pr("disableConsumerContent"))
        {
            Add(p, "SOFTWARE", $@"{pol}\CloudContent", "DisableWindowsConsumerFeatures", "DWord", 1L, "privacy.disableConsumerContent");
            Add(p, "SOFTWARE", $@"{pol}\CloudContent", "DisableCloudOptimizedContent", "DWord", 1L, "privacy.disableConsumerContent");
            const string cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
            foreach (var n in new[] { "ContentDeliveryAllowed", "OemPreInstalledAppsEnabled", "PreInstalledAppsEnabled", "SilentInstalledAppsEnabled", "SoftLandingEnabled", "SystemPaneSuggestionsEnabled",
                "SubscribedContent-338387Enabled", "SubscribedContent-338388Enabled", "SubscribedContent-338389Enabled", "SubscribedContent-353694Enabled", "SubscribedContent-353696Enabled", "SubscribedContent-353698Enabled" })
                Add(p, "DEFAULT", cdm, n, "DWord", 0L, "privacy.disableConsumerContent");
        }
        if (Pr("disableCopilot"))
        {
            Add(p, "SOFTWARE", $@"{pol}\WindowsCopilot", "TurnOffWindowsCopilot", "DWord", 1L, "privacy.disableCopilot");
            Add(p, "DEFAULT", @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", "DWord", 1L, "privacy.disableCopilot");
        }
        if (Pr("disableWidgets")) Add(p, "SOFTWARE", @"Policies\Microsoft\Dsh", "AllowNewsAndInterests", "DWord", 0L, "privacy.disableWidgets");
        if (Pr("disableOneDriveSync")) Add(p, "SOFTWARE", $@"{pol}\OneDrive", "DisableFileSyncNGSC", "DWord", 1L, "privacy.disableOneDriveSync");
        if (Pr("disableRecall")) Add(p, "SOFTWARE", $@"{pol}\WindowsAI", "DisableAIDataAnalysis", "DWord", 1L, "privacy.disableRecall");

        var level = c.Str("settings.telemetry.level");
        if (level.Length > 0 && !string.Equals(level, "unchanged", StringComparison.OrdinalIgnoreCase) && Lookup(TelemetryLevels, level) is int lv)
            Add(p, "SOFTWARE", $@"{pol}\DataCollection", "AllowTelemetry", "DWord", (long)lv, "telemetry.level");
        if (c.Bool("settings.telemetry.disableFeedbackNotifications")) Add(p, "SOFTWARE", $@"{pol}\DataCollection", "DoNotShowFeedbackNotifications", "DWord", 1L, "telemetry.disableFeedbackNotifications");

        if (c.Bool("settings.edge.enabled"))
        {
            const string ep = @"Policies\Microsoft\Edge";
            var homepage = c.Str("settings.edge.homepage");
            var newTab = c.Str("settings.edge.newTabPage");
            if (homepage.Length > 0)
            {
                Add(p, "SOFTWARE", ep, "HomepageLocation", "String", homepage, "edge.homepage");
                Add(p, "SOFTWARE", ep, "HomepageIsNewTabPage", "DWord", 0L, "edge.homepage");
            }
            if (newTab.Length > 0) Add(p, "SOFTWARE", ep, "NewTabPageLocation", "String", newTab, "edge.newTabPage");
            if (c.Bool("settings.edge.showHomeButton")) Add(p, "SOFTWARE", ep, "ShowHomeButton", "DWord", 1L, "edge.showHomeButton");
            if (c.Bool("settings.edge.hideFirstRun")) Add(p, "SOFTWARE", ep, "HideFirstRunExperience", "DWord", 1L, "edge.hideFirstRun");
            switch (c.Str("settings.edge.startupMode").ToLowerInvariant())
            {
                case "homepage":
                    if (homepage.Length > 0)
                    {
                        Add(p, "SOFTWARE", ep, "RestoreOnStartup", "DWord", 4L, "edge.startupMode");
                        Add(p, "SOFTWARE", $@"{ep}\RestoreOnStartupURLs", "1", "String", homepage, "edge.startupMode");
                    }
                    break;
                case "newtab": Add(p, "SOFTWARE", ep, "RestoreOnStartup", "DWord", 5L, "edge.startupMode"); break;
                case "restore": Add(p, "SOFTWARE", ep, "RestoreOnStartup", "DWord", 1L, "edge.startupMode"); break;
            }
        }

        if (c.Bool("settings.bitlocker.prepare"))
        {
            long m = string.Equals(c.Str("settings.bitlocker.encryptionMethod"), "XtsAes128", StringComparison.OrdinalIgnoreCase) ? 6 : 7;
            foreach (var n in new[] { "EncryptionMethodWithXtsOs", "EncryptionMethodWithXtsFdv", "EncryptionMethodWithXtsRdv" }) Add(p, "SOFTWARE", @"Policies\Microsoft\FVE", n, "DWord", m, "bitlocker.encryptionMethod");
            if (c.Bool("settings.bitlocker.preventAutoDeviceEncryption")) Add(p, "SYSTEM", @"ControlSet001\Control\BitLocker", "PreventDeviceEncryption", "DWord", 1L, "bitlocker.preventAutoDeviceEncryption");
        }

        if (c.Bool("settings.power.enabled") && string.Equals(c.Str("settings.power.fastStartup"), "off", StringComparison.OrdinalIgnoreCase))
            Add(p, "SYSTEM", @"ControlSet001\Control\Session Manager\Power", "HiberbootEnabled", "DWord", 0L, "power.fastStartup");

        foreach (var r in Elements(c.Root["settings"] is JsonObject so ? Get(so, "registry") : null))
        {
            if (r is not JsonObject ro) continue;   // PS: [string]$r.hive auf Nicht-Objekten liefert leere Werte -> ConvertTo-RegistryTarget ergibt $null
            var res = ConvertToRegistryTarget(Txt(Get(ro, "hive")), Txt(Get(ro, "path")));
            if (res == null) continue;
            var raw = Get(ro, "value");
            object? val = RawValue(raw);
            var type = Txt(Get(ro, "type"));
            if (string.Equals(type, "DWord", StringComparison.OrdinalIgnoreCase) || string.Equals(type, "QWord", StringComparison.OrdinalIgnoreCase))
                if (long.TryParse(Txt(raw).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) val = n;
            Add(p, res.Hive, res.Path, Txt(Get(ro, "name")), type, val, "registry");
        }
        return p;
    }

    /// <summary>"HKLM" + "SOFTWARE\..." bzw. "SYSTEM\CurrentControlSet\..." und "HKCU" (= Default-Benutzer) -> Hive + Pfad im Offline-Hive; sonst null.</summary>
    public static RegistryTarget? ConvertToRegistryTarget(string hive, string path)
    {
        var pt = (path ?? "").Trim().Trim('\\');
        switch ((hive ?? "").Trim().ToUpperInvariant())
        {
            case "HKLM":
            {
                var m = Regex.Match(pt, @"^SOFTWARE\\(.+)$", RegexOptions.IgnoreCase);
                if (m.Success) return new RegistryTarget("SOFTWARE", m.Groups[1].Value);
                m = Regex.Match(pt, @"^SYSTEM\\(?:CurrentControlSet|ControlSet001)\\(.+)$", RegexOptions.IgnoreCase);
                if (m.Success) return new RegistryTarget("SYSTEM", @"ControlSet001\" + m.Groups[1].Value);
                return null;
            }
            case "HKCU": return pt.Length > 0 ? new RegistryTarget("DEFAULT", pt) : null;
            default: return null;
        }
    }

    /// <summary>Wert + Art für Registry.SetValue (rein, testbar): DWord als vorzeichenbehafteter Int32 (0..4294967295 erlaubt).</summary>
    public static RegistryValueConversion ConvertToRegistryValue(string kind, object? value)
    {
        static long L(object? v) => v switch { null => 0, long l => l, int i => i, string s => long.Parse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture), _ => Convert.ToInt64(v, CultureInfo.InvariantCulture) };
        static string S(object? v) => v switch { null => "", string s => s, IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => v.ToString() ?? "" };
        if (string.Equals(kind, "DWord", StringComparison.OrdinalIgnoreCase)) { var n = L(value); if (n > int.MaxValue) n -= 4294967296L; return new("DWord", (int)n); }
        if (string.Equals(kind, "QWord", StringComparison.OrdinalIgnoreCase)) return new("QWord", L(value));
        if (string.Equals(kind, "ExpandString", StringComparison.OrdinalIgnoreCase)) return new("ExpandString", S(value));
        return new("String", S(value));
    }

    /// <summary>powercfg-Aufrufe (je Eintrag eine Argumentliste), die beim ersten Start als SYSTEM laufen (rein).</summary>
    public static List<string[]> GetPowerCommandPlan(WinImagerConfig c)
    {
        var cmds = new List<string[]>();
        if (!c.Bool("settings.power.enabled")) return cmds;
        var s = c.Str("settings.power.scheme");
        if (LookupS(PowerSchemes, s) is string sch) cmds.Add(new[] { "/setactive", sch });
        if (TryInt(c.Str("settings.power.monitorTimeoutMin"), out var mt) && mt >= 0) { cmds.Add(new[] { "/change", "monitor-timeout-ac", $"{mt}" }); cmds.Add(new[] { "/change", "monitor-timeout-dc", $"{mt}" }); }
        if (TryInt(c.Str("settings.power.sleepTimeoutMin"), out var st) && st >= 0) { cmds.Add(new[] { "/change", "standby-timeout-ac", $"{st}" }); cmds.Add(new[] { "/change", "standby-timeout-dc", $"{st}" }); }
        if (string.Equals(c.Str("settings.power.hibernate"), "off", StringComparison.OrdinalIgnoreCase)) cmds.Add(new[] { "/hibernate", "off" });
        if (Lookup(LidActions, c.Str("settings.power.lidCloseAction")) is int la)
        {
            var v = la.ToString(CultureInfo.InvariantCulture);
            cmds.Add(new[] { "/setacvalueindex", "SCHEME_CURRENT", "SUB_BUTTONS", "LIDACTION", v });
            cmds.Add(new[] { "/setdcvalueindex", "SCHEME_CURRENT", "SUB_BUTTONS", "LIDACTION", v });
            cmds.Add(new[] { "/setactive", "SCHEME_CURRENT" });
        }
        return cmds;
    }

    static bool TryInt(string s, out int n) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);

    // ---------- Standard-Apps ----------

    /// <summary>".pdf|AcroExch.Document.DC|Adobe Acrobat" -> Eintrag; ungültig -> null.</summary>
    public static AssociationEntry? ConvertFromAssociationLine(string? line)
    {
        var parts = (line ?? "").Split('|').Select(x => x.Trim()).ToArray();
        if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0) return null;
        return new AssociationEntry(parts[0], parts[1], parts.Length >= 3 ? parts[2] : "");
    }

    public static bool TestAssociationLine(string? line)
    {
        var a = ConvertFromAssociationLine(line);
        if (a == null) return false;
        return Regex.IsMatch(a.Identifier, @"^(\.[A-Za-z0-9_+-]{1,20}|[A-Za-z][A-Za-z0-9+.-]{0,30})$")
               && Regex.IsMatch(a.ProgId, @"^[A-Za-z0-9_.+!-]{1,120}$")
               && !Regex.IsMatch(a.ApplicationName, "[<>\"&]");
    }

    /// <summary>XML für DISM /Import-DefaultAppAssociations aus den Zeilen "Endung|ProgId|Anzeigename" (rein).</summary>
    public static string NewDefaultAppAssociationsXml(IEnumerable<string>? lines)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<DefaultAssociations>");
        foreach (var l in lines ?? Array.Empty<string>())
        {
            var a = ConvertFromAssociationLine(l);
            if (a == null) continue;
            static string X(string t) => System.Security.SecurityElement.Escape(t) ?? "";
            var appName = a.ApplicationName.Length > 0 ? a.ApplicationName : a.ProgId;   // DISM-Beispiele haben immer einen Anzeigenamen
            sb.AppendLine($"  <Association Identifier=\"{X(a.Identifier)}\" ProgId=\"{X(a.ProgId)}\" ApplicationName=\"{X(appName)}\" />");
        }
        sb.AppendLine("</DefaultAssociations>");
        return sb.ToString();
    }

    // ---------- JSON-Hilfen (Schlüssel ohne Beachtung der Groß-/Kleinschreibung wie in PowerShell) ----------

    static JsonNode? Get(JsonObject o, string key)
    {
        if (o.TryGetPropertyValue(key, out var n)) return n;
        foreach (var kv in o) if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        return null;
    }
    static bool Has(JsonObject o, string key) => o.ContainsKey(key) || o.Any(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));

    static string Txt(JsonNode? n)
    {
        if (n == null) return "";
        if (n is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)) return s;
            if (v.TryGetValue<bool>(out var b)) return b ? "True" : "False";
        }
        return n.ToJsonString();
    }

    static object? RawValue(JsonNode? n)
    {
        if (n == null) return null;
        if (n is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)) return s;
            if (v.TryGetValue<long>(out var l)) return l;
            if (v.TryGetValue<bool>(out var b)) return b;
        }
        return n.ToJsonString();
    }

    static bool IsBool(JsonNode? n) => n is JsonValue v && (v.TryGetValue<bool>(out _) && !v.TryGetValue<string>(out _));

    /// <summary>Entspricht @($x) in PowerShell: Array -> Elemente, null -> leer, sonst ein Element.</summary>
    static List<JsonNode?> Elements(JsonNode? n)
    {
        if (n == null) return new List<JsonNode?>();
        if (n is JsonArray a) return a.ToList();
        return new List<JsonNode?> { n };
    }

    // ---------- Validierung (rein) ----------

    /// <summary>Fehlermeldungen (deutsch) zur Konfiguration von settings.* (rein); leer = gültig.</summary>
    public static List<string> Validate(WinImagerConfig cfg)
    {
        var e = new List<string>();
        var sNode = cfg.Root["settings"];
        if (sNode == null) return e;
        if (sNode is not JsonObject s) { e.Add("settings muss ein Objekt sein."); return e; }
        bool structureOk = true;
        foreach (var kv in s.ToList())
        {
            var k = kv.Key;
            var sec = Schema.FirstOrDefault(x => string.Equals(x.Section, k, StringComparison.OrdinalIgnoreCase));
            var isRegistry = string.Equals(k, "registry", StringComparison.OrdinalIgnoreCase);
            if (sec.Section == null && !isRegistry) continue;   // unbekannte Abschnitte meldet die Konfigurationsprüfung
            if (isRegistry) continue;
            if (kv.Value is not JsonObject so) { e.Add($"settings.{k} muss ein Objekt sein."); structureOk = false; continue; }
            foreach (var k2 in so.Select(x => x.Key).ToList())
                if (!sec.Keys.Any(d => string.Equals(d.Key, k2, StringComparison.OrdinalIgnoreCase))) e.Add($"Unbekannter Schlüssel 'settings.{k}.{k2}'.");
            foreach (var d in sec.Keys)
                if (d.IsBool && Has(so, d.Key) && !IsBool(Get(so, d.Key))) e.Add($"settings.{k}.{d.Key} muss true oder false sein (ist '{Txt(Get(so, d.Key))}').");
        }
        foreach (var sec in Schema)
            if (!Has(s, sec.Section)) { structureOk = false; e.Add($"settings.{sec.Section} fehlt."); }
        if (!structureOk) return e;

        JsonObject Sec(string n) => (JsonObject)Get(s, n)!;
        void In(string path, string val, IEnumerable<string> allowed)
        {
            var list = allowed.ToList();
            if (!list.Any(a => string.Equals(a, val, StringComparison.OrdinalIgnoreCase))) e.Add($"{path} muss einer von [{string.Join(", ", list)}] sein (ist '{val}').");
        }
        var tel = Sec("telemetry"); var ed = Sec("edge"); var da = Sec("defaultApps"); var bl = Sec("bitlocker"); var pw = Sec("power");
        In("settings.telemetry.level", Txt(Get(tel, "level")), new[] { "unchanged" }.Concat(TelemetryLevels.Select(x => x.Key)));
        In("settings.edge.startupMode", Txt(Get(ed, "startupMode")), new[] { "unchanged", "homepage", "newtab", "restore" });
        foreach (var f in new[] { "homepage", "newTabPage" })
        {
            var v = Txt(Get(ed, f));
            if (v.Length > 0 && !Regex.IsMatch(v, @"^https?://[^\s""<>?@#]+$", RegexOptions.IgnoreCase))
                e.Add($"settings.edge.{f} muss eine http(s)-Adresse ohne Leerzeichen sein, ohne Zugangsdaten oder Token (keine Zeichen ? @ #); ist '{v}'.");
        }
        bool edEnabled = Get(ed, "enabled") is JsonValue ev && ev.TryGetValue<bool>(out var evb) && evb;
        if (edEnabled && string.Equals(Txt(Get(ed, "startupMode")), "homepage", StringComparison.OrdinalIgnoreCase) && Txt(Get(ed, "homepage")).Length == 0)
            e.Add("settings.edge.startupMode 'homepage' braucht settings.edge.homepage.");
        var assoc = Elements(Get(da, "associations"));
        if (Txt(Get(da, "associationsFile")).Length > 0 && assoc.Count > 0) e.Add("settings.defaultApps: entweder associationsFile ODER associations angeben, nicht beides.");
        foreach (var l in assoc)
            if (!TestAssociationLine(Txt(l))) e.Add($"settings.defaultApps.associations: '{Txt(l)}' ungültig (erwartet: Endung|ProgId|Anzeigename, z. B. .pdf|AcroExch.Document.DC|Adobe Acrobat).");
        In("settings.bitlocker.encryptionMethod", Txt(Get(bl, "encryptionMethod")), new[] { "XtsAes128", "XtsAes256" });
        In("settings.power.scheme", Txt(Get(pw, "scheme")), new[] { "unchanged" }.Concat(PowerSchemes.Select(x => x.Key)));
        In("settings.power.hibernate", Txt(Get(pw, "hibernate")), new[] { "unchanged", "off" });
        In("settings.power.fastStartup", Txt(Get(pw, "fastStartup")), new[] { "unchanged", "off" });
        In("settings.power.lidCloseAction", Txt(Get(pw, "lidCloseAction")), new[] { "unchanged" }.Concat(LidActions.Select(x => x.Key)));
        foreach (var f in new[] { "monitorTimeoutMin", "sleepTimeoutMin" })
        {
            if (!TryInt(Txt(Get(pw, f)), out var n) || n < -1 || n > 1440)
                e.Add($"settings.power.{f} muss -1 (unverändert) oder 0..1440 Minuten sein (ist '{Txt(Get(pw, f))}').");
        }
        int i = 0;
        var regKeys = new[] { "hive", "path", "name", "type", "value" };
        foreach (var rn in Elements(Get(s, "registry")))
        {
            i++;
            if (rn == null) continue;
            var tag = $"settings.registry (Eintrag {i})";
            if (rn is not JsonObject r) { e.Add($"{tag}: muss ein Objekt mit hive, path, name, type, value sein."); continue; }
            foreach (var k in r.Select(x => x.Key).ToList()) if (!regKeys.Any(x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase))) e.Add($"{tag}: unbekannter Schlüssel '{k}'.");
            foreach (var k in regKeys) if (!Has(r, k)) e.Add($"{tag}: Schlüssel '{k}' fehlt.");
            if (ConvertToRegistryTarget(Txt(Get(r, "hive")), Txt(Get(r, "path"))) == null)
                e.Add($"{tag}: hive/path nicht erlaubt (HKLM nur SOFTWARE\\... oder SYSTEM\\CurrentControlSet\\...; HKCU = Default-Benutzer).");
            if (Txt(Get(r, "name")).Trim().Length == 0) e.Add($"{tag}: name fehlt.");
            var type = Txt(Get(r, "type"));
            if (!RegistryKinds.Any(k => string.Equals(k, type, StringComparison.OrdinalIgnoreCase)))
                e.Add($"{tag}: type muss einer von [{string.Join(", ", RegistryKinds)}] sein.");
            else if (string.Equals(type, "DWord", StringComparison.OrdinalIgnoreCase) || string.Equals(type, "QWord", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(Txt(Get(r, "value")).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) e.Add($"{tag}: value muss bei {type} eine Ganzzahl sein.");
                else if (string.Equals(type, "DWord", StringComparison.OrdinalIgnoreCase) && (n < -2147483648L || n > 4294967295L)) e.Add($"{tag}: DWord-Wert ausserhalb des Bereichs.");
            }
            // keine Zugangsdaten/Geheimnisse in der Konfiguration (wie bei den Programm-Argumenten)
            if (RegistrySecretPattern.IsMatch($"{Txt(Get(r, "path"))} {Txt(Get(r, "name"))} {Txt(Get(r, "value"))}"))
                e.Add($"{tag}: Pfad, Name oder Wert wirkt wie ein Geheimnis (Passwort/Token/Schlüssel) - Zugangsdaten gehören nicht in die Konfiguration.");
        }
        if (Get(bl, "prepare") is JsonValue pv && pv.TryGetValue<bool>(out var prep) && prep)
        {
            foreach (var f in cfg.Strings("features.disable").Concat(cfg.Strings("capabilities.remove")))
                if (Regex.IsMatch(f, "bitlocker", RegexOptions.IgnoreCase)) e.Add($"settings.bitlocker.prepare ist aktiv, aber '{f}' wird entfernt/deaktiviert.");
        }
        // Smoke-Test: Abhängigkeiten, die sonst erst nach dem vollen Build (oder als Zeitlimit) auffallen
        if (cfg.Root["smokeTest"] is JsonObject)
        {
            bool required = cfg.Bool("smokeTest.required"), enabled = cfg.Bool("smokeTest.enabled");
            if (required && !enabled) e.Add("smokeTest.required braucht smokeTest.enabled (sonst gibt es nie ein Urteil).");
            if (enabled)
            {
                if (string.Equals(cfg.Str("drivers.onNoMatch"), "abort", StringComparison.OrdinalIgnoreCase))
                    e.Add("smokeTest: drivers.onNoMatch 'abort' bricht in der Test-VM (kein Dell-Modell) ab - für den Smoke-Test 'prompt' oder 'continue' verwenden.");
                if (TryInt(cfg.Str("smokeTest.diskGB"), out var d) && TryInt(cfg.Str("disk.minDiskGb"), out var m) && d < m)
                    e.Add($"smokeTest.diskGB ({d}) ist kleiner als disk.minDiskGb ({m}): der Wrapper würde die Test-VM-Platte ablehnen.");
            }
        }
        return e;
    }

    /// <summary>Kurzfassung für Manifest und Statusdatei: nur Namen/Anzahl, keine Werte.</summary>
    public static JsonObject GetSummary(WinImagerConfig c)
    {
        var plan = GetRegistryPlan(c);
        var pw = GetPowerCommandPlan(c);
        var sources = new JsonArray();
        foreach (var src in plan.Select(x => x.Source).Distinct(StringComparer.Ordinal)) sources.Add(JsonValue.Create(src));
        bool prepare = c.Bool("settings.bitlocker.prepare");
        return new JsonObject
        {
            ["registryEntries"] = plan.Count,
            ["sources"] = sources,
            ["defaultApps"] = c.Str("settings.defaultApps.associationsFile").Length > 0 || Elements(c.Root["settings"] is JsonObject so ? Get(so, "defaultApps") is JsonObject d ? Get(d, "associations") : null : null).Count > 0,
            ["startMenu"] = c.Str("settings.startMenu.layoutFile").Length > 0 || c.Str("settings.startMenu.taskbarLayoutFile").Length > 0,
            ["bitlocker"] = new JsonObject { ["prepare"] = prepare, ["method"] = prepare ? c.Str("settings.bitlocker.encryptionMethod") : "" },
            ["powerCommands"] = pw.Count,
        };
    }

    /// <summary>Soll-Werte für den Smoke-Test (kommen ins Manifest): nur eingebaute Einstellungen, nur HKLM (im laufenden System prüfbar).
    /// Eigene Registry-Einträge (Quelle 'registry') werden nicht ins Manifest übernommen.</summary>
    public static JsonObject GetVerification(WinImagerConfig c)
    {
        var reg = new JsonArray();
        foreach (var e in GetRegistryPlan(c).Where(x => x.OnlineKey.Length > 0 && x.Source != "registry"))
        {
            JsonNode? val = e.Value switch { null => null, long l => JsonValue.Create(l), string s => JsonValue.Create(s), bool b => JsonValue.Create(b), var o => JsonValue.Create(o.ToString()) };
            reg.Add(new JsonObject { ["key"] = e.OnlineKey, ["name"] = e.Name, ["kind"] = e.Kind, ["value"] = val, ["source"] = e.Source });
        }
        var guid = "";
        if (c.Bool("settings.power.enabled") && LookupS(PowerSchemeGuids, c.Str("settings.power.scheme")) is string g) guid = g;
        var files = new JsonArray();
        if (c.Str("settings.startMenu.layoutFile").Length > 0) files.Add(JsonValue.Create("LayoutModification.json"));
        if (c.Str("settings.startMenu.taskbarLayoutFile").Length > 0) files.Add(JsonValue.Create("LayoutModification.xml"));
        return new JsonObject
        {
            ["registry"] = reg, ["powerSchemeGuid"] = guid, ["powerCommands"] = GetPowerCommandPlan(c).Count,
            ["startMenuFiles"] = files, ["bitlockerPrepare"] = c.Bool("settings.bitlocker.prepare"),
        };
    }
}

/// <summary>Anwenden der Einstellungen im gemounteten Image: Hives laden/entladen, Registry-Plan, Standard-Apps, Startmenü-Layout.</summary>
public sealed class ImageSettingsApplier
{
    readonly BuildLog _log;
    readonly DismTool _dism;
    readonly IHiveOps _hives;

    public ImageSettingsApplier(BuildLog log, DismTool dism, IHiveOps hives) { _log = log; _dism = dism; _hives = hives; }

    /// <summary>Räumt verwaiste WIM_*-Hives auf (z. B. nach hartem Abbruch/Absturz); ein geladener Hive blockiert DISM Mount/Commit.
    /// TLR_* = Präfix früherer Vorabversionen, wird übergangsweise mit aufgeräumt.</summary>
    public void ClearOfflineHives()
    {
        foreach (var name in ImageSettings.HiveFiles.Keys.SelectMany(h => new[] { "WIM_" + h, "TLR_" + h }))
        {
            try
            {
                if (_hives.IsHiveLoaded(name)) { _log.Warn($"Verwaister Registry-Hive {name} gefunden - wird entladen."); _hives.UnloadHive(name); }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"Hive {name} konnte nicht bereinigt werden: {ex.Message}"); }
        }
    }

    public int InvokeRegistryPlan(string mountDir, IReadOnlyList<RegistryPlanEntry> plan)
    {
        if (plan.Count == 0) return 0;
        ClearOfflineHives();
        var loaded = new List<string>();
        int count = 0;
        try
        {
            foreach (var h in plan.Select(x => x.Hive).Distinct(StringComparer.Ordinal))
            {
                _hives.LoadHive(Path.Combine(mountDir, ImageSettings.HiveFiles[h].Replace('\\', Path.DirectorySeparatorChar)), "WIM_" + h);
                loaded.Add("WIM_" + h);
            }
            foreach (var e in plan)
            {
                _hives.SetValue(e.Hive, e.Path, e.Name, e.Kind, e.Value);
                count++;
                _log.Debug($"Registry [{e.Hive}] {e.Path}\\{e.Name} ({e.Source})");   // Werte werden nicht protokolliert
            }
        }
        finally
        {
            // jeden Hive einzeln entladen (ein Fehler darf die übrigen nicht geladen lassen); erst danach melden
            var unloadErrors = new List<string>();
            for (int i = loaded.Count - 1; i >= 0; i--)
            {
                try { _hives.UnloadHive(loaded[i]); } catch (Exception ex) when (ex is not OperationCanceledException) { unloadErrors.Add(ex.Message); }
            }
            if (unloadErrors.Count > 0) throw new InvalidOperationException("Registry-Hive(s) blieben geladen: " + string.Join(" | ", unloadErrors));
        }
        return count;
    }

    static string ResolvePath(string path, string root)
    {
        if (string.IsNullOrEmpty(path)) return path;
        if (Path.IsPathRooted(path)) return path;
        return Path.GetFullPath(Path.Combine(root, path));
    }

    /// <summary>Wendet settings.* auf das gemountete Image an (Registry/Richtlinien, Standard-Apps, Startmenü-Layout).</summary>
    public ImageSettingsResult Install(string mountDir, WinImagerConfig cfg, string root, string workDir)
    {
        int regCount = 0; bool defaultApps = false; var startMenu = new List<string>();
        if (string.Equals(cfg.Str("settings.telemetry.level"), "security", StringComparison.OrdinalIgnoreCase))
            _log.Warn("Telemetrie \"security\": wirkt nur in Enterprise/Education, Windows 11 Pro behandelt den Wert wie \"basic\".");
        if (cfg.Bool("settings.privacy.disableConsumerContent"))
            _log.Warn("DisableWindowsConsumerFeatures wirkt nur in Enterprise/Education; unter Pro greifen die Einstellungen im Default-Benutzer (ContentDeliveryManager).");

        var plan = ImageSettings.GetRegistryPlan(cfg);
        if (plan.Count > 0)
        {
            regCount = InvokeRegistryPlan(mountDir, plan);
            _log.Info($"Image-Einstellungen: {regCount} Registry-Wert(e) gesetzt ({string.Join(", ", plan.Select(x => x.Source).Distinct(StringComparer.Ordinal))}).");
        }
        else _log.Info("Image-Einstellungen: keine Registry-/Richtlinienwerte konfiguriert.");

        // Standard-Apps (DISM importiert die Zuordnungen für neue Benutzerprofile)
        var assoc = "";
        var assocFile = cfg.Str("settings.defaultApps.associationsFile");
        var assocLines = cfg.Strings("settings.defaultApps.associations");
        if (assocFile.Length > 0) assoc = ResolvePath(assocFile, root);
        else if (assocLines.Length > 0)
        {
            assoc = Path.Combine(workDir, "defaultapps.xml");
            File.WriteAllText(assoc, ImageSettings.NewDefaultAppAssociationsXml(assocLines), new UTF8Encoding(true));
        }
        if (assoc.Length > 0)
        {
            if (!ServicingUtil.Exists(assoc)) throw new FileNotFoundException($"Datei für Standard-Apps fehlt: {ServicingUtil.Leaf(assoc)}");
            _dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), ProcessRunner.Option("/Import-DefaultAppAssociations", assoc) }, "Import-DefaultAppAssociations");
            defaultApps = true;
            _log.Info("Standard-App-Zuordnungen importiert.");
        }

        // Startmenü-/Taskleisten-Layout für neue Profile (Windows 11: LayoutModification.json bzw. .xml im Shell-Ordner des Default-Benutzers)
        var shell = Path.Combine(mountDir, "Users", "Default", "AppData", "Local", "Microsoft", "Windows", "Shell");
        foreach (var (file, target) in new[] { (cfg.Str("settings.startMenu.layoutFile"), "LayoutModification.json"), (cfg.Str("settings.startMenu.taskbarLayoutFile"), "LayoutModification.xml") })
        {
            if (file.Length == 0) continue;
            var src = ResolvePath(file, root);
            if (!ServicingUtil.Exists(src)) throw new FileNotFoundException($"Layout-Datei fehlt: {ServicingUtil.Leaf(src)}");
            Directory.CreateDirectory(shell);
            File.Copy(src, Path.Combine(shell, target), true);
            startMenu.Add(target);
            _log.Info($"Layout-Datei ins Image kopiert: {target}");
        }
        return new ImageSettingsResult(regCount, defaultApps, startMenu);
    }
}
