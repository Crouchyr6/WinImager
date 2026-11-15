using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WinImager.Core;

public sealed record AppxPackage(string DisplayName, string PackageName);
public sealed record DismFeature(string Name, string State);
public sealed record DismCapability(string Identity, string Name, string State);
public sealed record AppCandidate(string Pattern, string Label);
public sealed record SkippedApp(AppxPackage App, string Reason);
public sealed record AppRemovalSelection(IReadOnlyList<AppxPackage> Remove, IReadOnlyList<SkippedApp> Skipped, IReadOnlyList<string> Unmatched);
public sealed record AppSelectionSplit(IReadOnlyList<string> Checked, IReadOnlyList<string> Extra);

/// <summary>
/// Image-Anpassung: Windows-Apps (provisionierte Appx) entfernen, Windows-Features und Capabilities schalten, Inventar eines Images lesen
/// (Port von Customize.ps1). Parser/Auswahl sind rein und testbar; die DISM-Aufrufe stehen in den Instanzmethoden.
/// </summary>
public sealed class ImageCustomizer
{
    readonly BuildLog _log;
    readonly DismTool _dism;
    public ImageCustomizer(BuildLog log, DismTool dism) { _log = log; _dism = dism; }

    // Nie entfernbar (System, Store, Laufzeiten, Codecs). Schutz gewinnt immer gegen die Entfernen-Liste.
    static readonly string[] ProtectedPatterns =
    {
        "Microsoft.WindowsStore*", "Microsoft.StorePurchaseApp*", "Microsoft.DesktopAppInstaller*", "Microsoft.SecHealthUI*",
        "Microsoft.VCLibs*", "Microsoft.NET.Native*", "Microsoft.UI.Xaml*", "Microsoft.WindowsAppRuntime*",
        "MicrosoftWindows.Client.*", "Microsoft.*Extension*", "Microsoft.WindowsTerminal*"
    };

    public static IReadOnlyList<string> GetProtectedAppPatterns() => ProtectedPatterns;

    public static bool TestAppProtected(string displayName, IEnumerable<string>? protectedPatterns = null)
        => (protectedPatterns ?? ProtectedPatterns).Any(p => TestNamePatternMatch(displayName, p));

    /// <summary>Gängige Kandidaten für die GUI (Anzeigename der provisionierten Pakete). [pruefen] je Windows-Build mit dem Inventar abgleichen.</summary>
    public static IReadOnlyList<AppCandidate> GetAppCandidates() => new AppCandidate[]
    {
        new("Clipchamp.Clipchamp", "Clipchamp (Videoeditor)"),
        new("Microsoft.BingNews", "Nachrichten (Bing News)"),
        new("Microsoft.BingWeather", "Wetter"),
        new("Microsoft.BingSearch", "Bing-Suche"),
        new("Microsoft.GamingApp", "Xbox-App"),
        new("Microsoft.XboxGamingOverlay", "Xbox Game Bar"),
        new("Microsoft.Xbox.TCUI", "Xbox TCUI"),
        new("Microsoft.XboxSpeechToTextOverlay", "Xbox Speech-to-Text"),
        new("Microsoft.MicrosoftSolitaireCollection", "Solitaire Collection"),
        new("Microsoft.WindowsFeedbackHub", "Feedback-Hub"),
        new("Microsoft.GetHelp", "Hilfe anfordern"),
        new("Microsoft.Getstarted", "Tipps"),
        new("Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office-Hub)"),
        new("Microsoft.OutlookForWindows", "Neues Outlook"),
        new("Microsoft.People", "Kontakte"),
        new("Microsoft.PowerAutomateDesktop", "Power Automate"),
        new("Microsoft.Todos", "Microsoft To Do"),
        new("Microsoft.WindowsMaps", "Karten"),
        new("Microsoft.ZuneMusic", "Medienwiedergabe (Groove)"),
        new("Microsoft.ZuneVideo", "Filme & TV"),
        new("Microsoft.YourPhone", "Link zu Windows / Phone Link"),
        new("MicrosoftCorporationII.QuickAssist", "Schnellhilfe"),
        new("MSTeams", "Microsoft Teams (Privat)"),
        new("Microsoft.549981C3F5F10", "Cortana"),
        new("Microsoft.Windows.DevHome", "Dev Home"),
        new("Microsoft.MicrosoftStickyNotes", "Haftnotizen"),
        new("Microsoft.Copilot", "Copilot"),
    };

    /// <summary>"Typische Auswahl" für Firmen-Clients (Unterhaltung/Consumer). Anpassbar; vor Einsatz fachlich prüfen.</summary>
    public static IReadOnlyList<string> GetRecommendedAppPatterns() => new[]
    {
        "Clipchamp.Clipchamp", "Microsoft.BingNews", "Microsoft.BingWeather", "Microsoft.GamingApp", "Microsoft.XboxGamingOverlay",
        "Microsoft.Xbox.TCUI", "Microsoft.XboxSpeechToTextOverlay", "Microsoft.MicrosoftSolitaireCollection", "Microsoft.WindowsFeedbackHub",
        "Microsoft.GetHelp", "Microsoft.Getstarted", "Microsoft.MicrosoftOfficeHub", "Microsoft.People", "Microsoft.PowerAutomateDesktop",
        "Microsoft.WindowsMaps", "Microsoft.ZuneMusic", "Microsoft.ZuneVideo", "Microsoft.YourPhone", "MSTeams", "Microsoft.549981C3F5F10"
    };

    /// <summary>Remove-Liste -> angehakte Kandidaten + zusätzliche freie Muster.</summary>
    public static AppSelectionSplit SplitAppSelection(IEnumerable<string>? remove, IEnumerable<string> curated)
    {
        var cur = curated.ToList(); var rem = (remove ?? Array.Empty<string>()).ToList();
        return new AppSelectionSplit(rem.Where(r => ServicingUtil.ContainsCi(cur, r)).ToList(), rem.Where(r => !ServicingUtil.ContainsCi(cur, r)).ToList());
    }

    public static List<string> JoinAppSelection(IEnumerable<string>? @checked, IEnumerable<string>? extra)
        => (@checked ?? Array.Empty<string>()).Concat(extra ?? Array.Empty<string>()).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).ToList();

    // ---------- Parser (DISM /English, /Format:List) ----------

    public static List<AppxPackage> ParseAppx(IEnumerable<string> lines)
    {
        var items = new List<AppxPackage>(); string? name = null;
        foreach (var l in lines)
        {
            Match m;
            if ((m = Regex.Match(l, @"^\s*DisplayName\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase)).Success) name = m.Groups[1].Value;
            else if (name != null && (m = Regex.Match(l, @"^\s*PackageName\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase)).Success) { items.Add(new AppxPackage(name, m.Groups[1].Value)); name = null; }
        }
        return items;
    }

    public static List<DismFeature> ParseFeatures(IEnumerable<string> lines)
    {
        var items = new List<DismFeature>(); string? name = null;
        foreach (var l in lines)
        {
            Match m;
            if ((m = Regex.Match(l, @"^\s*Feature Name\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase)).Success) name = m.Groups[1].Value;
            else if (name != null && (m = Regex.Match(l, @"^\s*State\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase)).Success) { items.Add(new DismFeature(name, m.Groups[1].Value)); name = null; }
        }
        return items;
    }

    public static List<DismCapability> ParseCapabilities(IEnumerable<string> lines)
    {
        var items = new List<DismCapability>(); string? id = null;
        foreach (var l in lines)
        {
            Match m;
            if ((m = Regex.Match(l, @"^\s*Capability Identity\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase)).Success) id = m.Groups[1].Value;
            else if (id != null && (m = Regex.Match(l, @"^\s*State\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase)).Success)
            {
                items.Add(new DismCapability(id, id.Split(new[] { "~~~~" }, StringSplitOptions.None)[0], m.Groups[1].Value)); id = null;
            }
        }
        return items;
    }

    // ---------- Auswahl (rein) ----------

    /// <summary>Ohne Platzhalter exakter Vergleich, mit * oder ? Wildcard (jeweils ohne Beachtung der Groß-/Kleinschreibung).</summary>
    public static bool TestNamePatternMatch(string? name, string? pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        if (pattern.IndexOfAny(new[] { '*', '?' }) >= 0) return ServicingUtil.Like(name, pattern);
        return ServicingUtil.Eq(name, pattern);
    }

    public static AppRemovalSelection SelectAppsToRemove(IEnumerable<AppxPackage> installed, IEnumerable<string>? patterns = null, IEnumerable<string>? protectedPatterns = null)
    {
        var pats = (patterns ?? Array.Empty<string>()).ToList();
        var prot = (protectedPatterns ?? ProtectedPatterns).ToList();
        var remove = new List<AppxPackage>(); var skipped = new List<SkippedApp>();
        var hit = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in installed)
        {
            foreach (var p in pats)
            {
                if (!TestNamePatternMatch(app.DisplayName, p)) continue;
                hit.Add(p);
                var pr = prot.FirstOrDefault(x => TestNamePatternMatch(app.DisplayName, x));
                if (pr != null) skipped.Add(new SkippedApp(app, $"geschützt ({pr})"));
                else if (!remove.Any(r => ServicingUtil.Eq(r.PackageName, app.PackageName))) remove.Add(app);
                break;
            }
        }
        return new AppRemovalSelection(remove, skipped, pats.Where(p => !hit.Contains(p)).ToList());
    }

    /// <summary>Treffer über Name ohne Version ("Microsoft.Windows.Notepad.System") oder volle Identität; Wildcards erlaubt.</summary>
    public static List<DismCapability> SelectCapabilityMatches(IEnumerable<DismCapability> capabilities, IEnumerable<string>? patterns = null, IEnumerable<string>? states = null)
    {
        var pats = (patterns ?? Array.Empty<string>()).ToList(); var st = (states ?? Array.Empty<string>()).ToList();
        var hit = new List<DismCapability>();
        foreach (var c in capabilities)
        {
            if (st.Count > 0 && !ServicingUtil.ContainsCi(st, c.State)) continue;
            foreach (var p in pats)
                if (TestNamePatternMatch(c.Name, p) || TestNamePatternMatch(c.Identity, p)) { hit.Add(c); break; }
        }
        return hit;
    }

    /// <summary>Konfigurationsprüfung: gleiche Namen dürfen nicht in beiden Listen stehen.</summary>
    public static List<string> TestFeatureLists(IEnumerable<string>? enable, IEnumerable<string>? disable)
    {
        var dis = (disable ?? Array.Empty<string>()).ToList();
        return (enable ?? Array.Empty<string>()).Where(e => ServicingUtil.ContainsCi(dis, e)).ToList();
    }

    // ---------- DISM-Aufrufe ----------

    public List<AppxPackage> GetImageApps(string mountDir)
        => ParseAppx(_dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), "/Get-ProvisionedAppxPackages" }, "Get-ProvisionedAppxPackages", noLogOutput: true).Output);
    public List<DismFeature> GetImageFeatures(string mountDir)
        => ParseFeatures(_dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), "/Get-Features", "/Format:List" }, "Get-Features", noLogOutput: true).Output);
    public List<DismCapability> GetImageCapabilities(string mountDir)
        => ParseCapabilities(_dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), "/Get-Capabilities", "/Format:List" }, "Get-Capabilities", noLogOutput: true).Output);

    /// <summary>Entfernt passende, ungeschützte provisionierte Apps; liefert die Anzahl.</summary>
    public int RemoveApps(string mountDir, IReadOnlyCollection<string>? patterns = null)
    {
        patterns ??= Array.Empty<string>();
        if (patterns.Count == 0) { _log.Info("Keine Windows-Apps zum Entfernen konfiguriert."); return 0; }
        var sel = SelectAppsToRemove(GetImageApps(mountDir), patterns);
        foreach (var s in sel.Skipped) _log.Warn($"App nicht entfernt, {s.Reason}: {s.App.DisplayName}");
        foreach (var u in sel.Unmatched) _log.Warn($"Muster ohne Treffer im Image: {u}");
        int n = 0;
        foreach (var a in sel.Remove)
        {
            try
            {
                _dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), "/Remove-ProvisionedAppxPackage", $"/PackageName:{a.PackageName}" }, $"Remove-ProvisionedAppxPackage {a.DisplayName}", noLogOutput: true);
                _log.Info($"App entfernt: {a.DisplayName}"); n++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.Warn($"App konnte nicht entfernt werden ({a.DisplayName}): {ex.Message}"); }
        }
        return n;
    }

    public void SetFeatures(string mountDir, IReadOnlyCollection<string>? enable = null, IReadOnlyCollection<string>? disable = null, string source = "", bool removePayload = false, bool failOnUnknown = true)
    {
        enable ??= Array.Empty<string>(); disable ??= Array.Empty<string>();
        if (enable.Count + disable.Count == 0) { _log.Info("Keine Windows-Features zu schalten."); return; }
        var known = GetImageFeatures(mountDir);
        var unknown = enable.Concat(disable).Where(n => !known.Any(k => ServicingUtil.Eq(k.Name, n))).ToList();
        if (unknown.Count > 0)
        {
            var msg = "Unbekannte Features im Image: " + string.Join(", ", unknown);
            if (failOnUnknown) throw new InvalidOperationException(msg); else _log.Warn(msg);
        }
        foreach (var f in disable)
        {
            if (ServicingUtil.ContainsCi(unknown, f)) continue;
            var a = new List<string> { ProcessRunner.Option("/Image", mountDir), "/Disable-Feature", $"/FeatureName:{f}" };
            if (removePayload) a.Add("/Remove");
            _dism.Invoke(a, $"Disable-Feature {f}");
        }
        foreach (var f in enable)
        {
            if (ServicingUtil.ContainsCi(unknown, f)) continue;
            var a = new List<string> { ProcessRunner.Option("/Image", mountDir), "/Enable-Feature", $"/FeatureName:{f}", "/All" };
            if (!string.IsNullOrEmpty(source) && ServicingUtil.Exists(source)) { a.Add(ProcessRunner.Option("/Source", source)); a.Add("/LimitAccess"); }
            else if (ServicingUtil.Eq(f, "NetFx3")) _log.Warn("NetFx3 ohne Quelle (sources\\sxs der Windows-ISO) - Aktivierung wird voraussichtlich scheitern.");
            _dism.Invoke(a, $"Enable-Feature {f}");
        }
    }

    public void UpdateCapabilities(string mountDir, IReadOnlyCollection<string>? remove = null, IReadOnlyCollection<string>? add = null, string source = "")
    {
        remove ??= Array.Empty<string>(); add ??= Array.Empty<string>();
        if (remove.Count + add.Count == 0) { _log.Info("Keine Capabilities zu schalten."); return; }
        var caps = GetImageCapabilities(mountDir);
        foreach (var c in SelectCapabilityMatches(caps, remove, new[] { "Installed" }))
            _dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), "/Remove-Capability", $"/CapabilityName:{c.Identity}" }, $"Remove-Capability {c.Name}");
        var toAdd = SelectCapabilityMatches(caps, add, new[] { "Not Present" });
        if (add.Count > 0 && toAdd.Count == 0) _log.Warn("Keine der zu installierenden Capabilities gefunden oder bereits vorhanden.");
        foreach (var c in toAdd)
        {
            var a = new List<string> { ProcessRunner.Option("/Image", mountDir), "/Add-Capability", $"/CapabilityName:{c.Identity}" };
            if (!string.IsNullOrEmpty(source)) { a.Add(ProcessRunner.Option("/Source", source)); a.Add("/LimitAccess"); }
            _dism.Invoke(a, $"Add-Capability {c.Name}");
        }
    }

    /// <summary>Inventar für die GUI (Apps/Features/Capabilities) aus einem gemounteten Image.</summary>
    public JsonObject GetImageInventory(string mountDir)
    {
        var apps = new JsonArray();
        foreach (var a in GetImageApps(mountDir)) apps.Add(new JsonObject { ["name"] = a.DisplayName, ["protected"] = TestAppProtected(a.DisplayName) });
        var features = new JsonArray();
        foreach (var f in GetImageFeatures(mountDir)) features.Add(new JsonObject { ["name"] = f.Name, ["state"] = f.State });
        var caps = new JsonArray();
        foreach (var c in GetImageCapabilities(mountDir)) caps.Add(new JsonObject { ["name"] = c.Name, ["identity"] = c.Identity, ["state"] = c.State });
        return new JsonObject
        {
            ["created"] = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
            ["apps"] = apps, ["features"] = features, ["capabilities"] = caps
        };
    }
}
