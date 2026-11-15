using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WinImager.Core;

public sealed record LanguagePackItem(string Language, string Kind, string Path, bool Required);
public sealed record LanguagePackPlan(IReadOnlyList<LanguagePackItem> Plan, IReadOnlyList<string> Missing, IReadOnlyList<string> Warnings);
public sealed record LanguageCatalogEntry(string Tag, string Name, string Keyboard);
public sealed record LanguageChoice(string Tag, string Name, string Keyboard, bool? InSource, string Text);
public sealed record TimeZoneChoice(string Id, string Text);
public sealed record LanguageSourceInfo(IReadOnlyList<string> Languages, IReadOnlyDictionary<string, IReadOnlyList<string>> Fods);

/// <summary>Sprachkonfiguration (languages.*): Basissprache, Zusatzsprachen, FoDs, Eingabegebietsschema, Zeitzone.</summary>
public sealed record LanguageSettings(string Base, IReadOnlyList<string> Additional, IReadOnlyList<string> Fods, string InputLocale, string TimeZone)
{
    public static LanguageSettings FromConfig(WinImagerConfig c, string prefix = "languages")
        => new(c.Str(prefix + ".base"), c.Strings(prefix + ".additional"), LanguageTools.EffectiveFods(c, prefix), c.Str(prefix + ".inputLocale"), c.Str(prefix + ".timeZone"));
}

/// <summary>Sprachpakete und Features on Demand (FoD) aus der "Languages and Optional Features"-ISO (Port von Language.ps1).</summary>
public sealed class LanguageTools
{
    readonly BuildLog _log;
    readonly DismTool _dism;
    readonly ImageTools? _images;
    readonly ProcessRunner? _runner;

    public LanguageTools(BuildLog log, DismTool dism, ImageTools? images = null, ProcessRunner? runner = null) { _log = log; _dism = dism; _images = images; _runner = runner; }

    static IEnumerable<string> CabFiles(string root)
    {
        if (!Directory.Exists(root)) return Array.Empty<string>();
        try
        {
            return Directory.EnumerateFiles(root, "*.cab", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive })
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>Geordnete Liste der zu integrierenden CABs (Basissprache zuerst, LP vor FoD). Fehlende Pflichtpakete -> Missing; fehlende FoDs sind nur Warnungen.</summary>
    public static LanguagePackPlan GetLanguagePackPlan(string lpRoot, IEnumerable<string> languages, IEnumerable<string>? fods = null, string architecture = "amd64")
    {
        var files = CabFiles(lpRoot).Select(p => (Name: Path.GetFileName(p), Full: p)).ToList();
        var plan = new List<LanguagePackItem>(); var missing = new List<string>(); var warnings = new List<string>();
        var archShort = architecture == "amd64" ? "x64" : architecture;
        var fodList = (fods ?? Array.Empty<string>()).ToList();
        foreach (var lang in languages)
        {
            var l = lang.ToLowerInvariant();
            var lpName = $"Microsoft-Windows-Client-Language-Pack_{archShort}_{l}.cab";
            var lp = files.FirstOrDefault(f => ServicingUtil.Like(f.Name, lpName));
            if (lp.Full != null) plan.Add(new LanguagePackItem(lang, "LanguagePack", lp.Full, true));
            else missing.Add($"Sprachpaket {lang} ({lpName})");
            foreach (var f in fodList)
            {
                var pat = $"Microsoft-Windows-LanguageFeatures-{f}-{l}-Package*{architecture}*.cab";
                var hit = files.FirstOrDefault(x => ServicingUtil.Like(x.Name, pat));
                if (hit.Full != null) plan.Add(new LanguagePackItem(lang, $"FoD:{f}", hit.Full, false));
                else warnings.Add($"FoD '{f}' für {lang} nicht in der Sprach-ISO gefunden.");
            }
        }
        return new LanguagePackPlan(plan, missing, warnings);
    }

    /// <summary>Stimmt die Build-Nummer des Pakets mit dem Image überein?</summary>
    public static bool TestPackageBuildMatch(Version? packageVersion, int imageBuild) => packageVersion != null && packageVersion.Build == imageBuild;

    /// <summary>Version aus dem &lt;assemblyIdentity version="..."&gt; einer update.mum (rein, testbar).</summary>
    public static Version? ConvertFromMumVersion(string mumText)
    {
        var m = Regex.Match(mumText ?? "", "<assemblyIdentity\\b[^>]*\\bversion=\"(\\d+\\.\\d+\\.\\d+\\.\\d+)\"", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return m.Success ? Version.Parse(m.Groups[1].Value) : null;
    }

    /// <summary>Liest die Paketversion aus der update.mum der CAB (expand.exe unter Windows, sonst eigener CAB-Leser; ohne DISM-Image-Kontext).</summary>
    public Version? GetCabVersion(string cabPath)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "mum-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (_runner == null) throw new InvalidOperationException("Kein ProcessRunner für expand.exe vorhanden.");
                _runner.Run("expand.exe", new[] { ProcessRunner.Quote(cabPath), "-F:*.mum", ProcessRunner.Quote(tmp) }, activity: "CAB-Version lesen", noLogOutput: true);
            }
            else
            {
                try { CabTools.Expand(cabPath, tmp, leaf => leaf.EndsWith(".mum", StringComparison.OrdinalIgnoreCase)); }
                catch (NotSupportedException ex) { throw new PlatformNotSupportedException("CAB-Version lesen braucht unter Linux/macOS eine MSZIP-CAB; expand.exe gibt es nur unter Windows. " + ex.Message); }
            }
            var mum = Directory.EnumerateFiles(tmp, "*.mum", SearchOption.AllDirectories).FirstOrDefault()
                      ?? throw new InvalidOperationException($"Keine .mum-Datei in {ServicingUtil.Leaf(cabPath)}");
            return ConvertFromMumVersion(File.ReadAllText(mum));
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    /// <summary>Features on Demand laut Konfiguration; leer, wenn der Schalter languages.fodEnabled aus ist.</summary>
    public static string[] EffectiveFods(WinImagerConfig c, string prefix = "languages")
        => c.Bool(prefix + ".fodEnabled", true) ? c.Strings(prefix + ".fods") : Array.Empty<string>();

    /// <summary>Wird die Sprach-/FoD-ISO gebraucht? Ja bei Zusatzsprachen, Features on Demand, Capabilities zum Hinzufügen oder wenn die Basissprache nicht im Image enthalten ist (Sprachen des Images unbekannt = nein).</summary>
    public static bool IsLanguageIsoNeeded(WinImagerConfig cfg, IReadOnlyList<string>? imageLanguages)
    {
        if (cfg.Strings("languages.additional").Length > 0 || EffectiveFods(cfg).Length > 0 || cfg.Strings("capabilities.add").Length > 0) return true;
        var b = cfg.Str("languages.base");
        return imageLanguages is { Count: > 0 } && b.Length > 0 && !imageLanguages.Any(l => string.Equals(l, b, StringComparison.OrdinalIgnoreCase));
    }

    public void InstallLanguages(string mountDir, string? lpRoot, LanguageSettings cfg)
    {
        var langs = new List<string> { cfg.Base };
        langs.AddRange(cfg.Additional);
        var plan = lpRoot == null ? new LanguagePackPlan(new List<LanguagePackItem>(), new List<string>(), new List<string>()) : GetLanguagePackPlan(lpRoot, langs, cfg.Fods);
        if (lpRoot == null) _log.Info("Keine Sprach-/FoD-ISO nötig: Basissprache ist im Image, keine Zusatzsprachen oder Features. Es werden nur Tastatur und Zeitzone gesetzt.");
        if (plan.Missing.Count > 0) throw new InvalidOperationException("Pflichtpakete fehlen: " + string.Join("; ", plan.Missing));
        foreach (var w in plan.Warnings) _log.Warn(w);

        var intl = _dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), "/Get-Intl" }, "Get-Intl", noLogOutput: true);
        var current = DismTool.ParseIntl(intl.Output);
        if (!string.IsNullOrEmpty(current) && !string.Equals(current, cfg.Base, StringComparison.OrdinalIgnoreCase))
            _log.Warn($"Basissprache des Quellimages ist '{current}', gewünscht '{cfg.Base}'. Empfehlung: passende Quell-ISO verwenden.");
        foreach (var p in plan.Plan)
        {
            // "bereits installiert/nicht anwendbar" (z. B. Basissprache der Quell-ISO) ist hier kein Fehler; die Build-Pruefung der Sprach-ISO laeuft vorab
            _dism.AddPackage(mountDir, p.Path, $"({p.Language} {p.Kind})", tolerateNotApplicable: true);
        }
        // Basissprache, Tastatur, Zeitzone im Offline-Image setzen
        _dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), $"/Set-AllIntl:{cfg.Base}" }, "Set-AllIntl");
        _dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), $"/Set-InputLocale:{cfg.InputLocale}" }, "Set-InputLocale");
        _dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), ProcessRunner.Option("/Set-TimeZone", cfg.TimeZone) }, "Set-TimeZone");
    }

    // ---------- Auswahlhilfen für die Oberfläche (Sprachen, Tastaturen, Zeitzonen) ----------

    static readonly LanguageCatalogEntry[] Catalog =
    {
        new("de-DE", "Deutsch (Deutschland)", "0407:00000407"), new("de-AT", "Deutsch (Österreich)", "0C07:00000407"), new("de-CH", "Deutsch (Schweiz)", "0807:00000807"),
        new("en-US", "Englisch (USA)", "0409:00000409"), new("en-GB", "Englisch (Vereinigtes Königreich)", "0809:00000809"),
        new("fr-FR", "Französisch (Frankreich)", "040C:0000040C"), new("fr-BE", "Französisch (Belgien)", "080C:0000080C"), new("fr-CH", "Französisch (Schweiz)", "100C:0000100C"),
        new("es-ES", "Spanisch (Spanien)", "0C0A:0000040A"), new("it-IT", "Italienisch (Italien)", "0410:00000410"),
        new("nl-NL", "Niederländisch (Niederlande)", "0413:00020409"), new("nl-BE", "Niederländisch (Belgien)", "0813:00000813"),
        new("pt-PT", "Portugiesisch (Portugal)", "0816:00000816"), new("pt-BR", "Portugiesisch (Brasilien)", "0416:00000416"),
        new("pl-PL", "Polnisch (Polen)", "0415:00000415"), new("cs-CZ", "Tschechisch (Tschechien)", "0405:00000405"), new("sk-SK", "Slowakisch (Slowakei)", "041B:0000041B"),
        new("hu-HU", "Ungarisch (Ungarn)", "040E:0000040E"), new("ro-RO", "Rumänisch (Rumänien)", "0418:00000418"), new("bg-BG", "Bulgarisch (Bulgarien)", "0402:00000402"),
        new("hr-HR", "Kroatisch (Kroatien)", "041A:0000041A"), new("sl-SI", "Slowenisch (Slowenien)", "0424:00000424"), new("el-GR", "Griechisch (Griechenland)", "0408:00000408"),
        new("da-DK", "Dänisch (Dänemark)", "0406:00000406"), new("sv-SE", "Schwedisch (Schweden)", "041D:0000041D"), new("nb-NO", "Norwegisch Bokmal (Norwegen)", "0414:00000414"),
        new("fi-FI", "Finnisch (Finnland)", "040B:0000040B"), new("tr-TR", "Türkisch (Türkei)", "041F:0000041F"),
        new("ru-RU", "Russisch (Russland)", "0419:00000419"), new("uk-UA", "Ukrainisch (Ukraine)", "0422:00000422"),
        new("ja-JP", "Japanisch (Japan)", "0411:00000411"), new("ko-KR", "Koreanisch (Korea)", "0412:00000412"),
        new("zh-CN", "Chinesisch vereinfacht (China)", "0804:00000804"), new("zh-TW", "Chinesisch traditionell (Taiwan)", "0404:00000404"),
        new("ar-SA", "Arabisch (Saudi-Arabien)", "0401:00000401"), new("he-IL", "Hebräisch (Israel)", "040D:0000040D"),
    };

    /// <summary>Gängige Sprachen mit deutschem Namen und zugehöriger Tastatur (Eingabegebietsschema "Sprach-ID:Layout-ID").
    /// Die Layout-IDs folgen den Standard-Tastaturen von Windows [pruefen: gegen eine Referenzinstallation bestaetigen].</summary>
    public static IReadOnlyList<LanguageCatalogEntry> GetLanguageCatalog() => Catalog;

    /// <summary>"de-de" -> "de-DE", "sr-latn-rs" -> "sr-Latn-RS", "zh-cn" -> "zh-CN"</summary>
    public static string ConvertToLanguageTag(string value)
    {
        var parts = value.Split('-');
        var o = new List<string>();
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (i == 0) o.Add(p.ToLowerInvariant());
            else if (p.Length == 4 && Regex.IsMatch(p, "^[A-Za-z]+$")) o.Add(p.Substring(0, 1).ToUpperInvariant() + p.Substring(1).ToLowerInvariant());
            else o.Add(p.ToUpperInvariant());
        }
        return string.Join("-", o);
    }

    /// <summary>Liest aus Dateinamen der Languages-and-Optional-Features-Quelle, welche Sprachpakete und FoDs vorhanden sind (rein, testbar).
    /// Erwartetes Namensschema: Microsoft-Windows-Client-Language-Pack_&lt;arch&gt;_&lt;sprache&gt;.cab und
    /// Microsoft-Windows-LanguageFeatures-&lt;Feature&gt;-&lt;sprache&gt;-Package~...cab [unverifiziert: gegen echte Sprach-ISO bestaetigen].</summary>
    public static LanguageSourceInfo GetLanguageSourceFiles(IEnumerable<string>? fileNames, string architecture = "amd64")
    {
        var archShort = architecture == "amd64" ? "x64" : architecture;
        var langs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fods = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var archRx = new Regex($"{Regex.Escape(architecture)}|{Regex.Escape(archShort)}", RegexOptions.IgnoreCase);
        foreach (var n in fileNames ?? Array.Empty<string>())
        {
            var m = Regex.Match(n, @"^Microsoft-Windows-Client-Language-Pack_(?<arch>[A-Za-z0-9]+)_(?<lang>[A-Za-z]{2,3}(?:-[A-Za-z0-9]+)+)\.cab$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                if (string.Equals(m.Groups["arch"].Value, archShort, StringComparison.OrdinalIgnoreCase)) langs.Add(ConvertToLanguageTag(m.Groups["lang"].Value));
                continue;
            }
            var f = Regex.Match(n, @"^Microsoft-Windows-LanguageFeatures-(?<feat>[A-Za-z]+)-(?<lang>[A-Za-z]{2,3}(?:-[A-Za-z0-9]+)+)-Package", RegexOptions.IgnoreCase);
            if (f.Success && archRx.IsMatch(n))
            {
                var tag = ConvertToLanguageTag(f.Groups["lang"].Value);
                if (!fods.TryGetValue(tag, out var list)) fods[tag] = list = new List<string>();
                if (!ServicingUtil.ContainsCi(list, f.Groups["feat"].Value)) list.Add(f.Groups["feat"].Value);
            }
        }
        var sorted = langs.OrderBy(x => x, StringComparer.InvariantCultureIgnoreCase).ToList();
        return new LanguageSourceInfo(sorted, fods.ToDictionary(k => k.Key, k => (IReadOnlyList<string>)k.Value.ToList(), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Ordner oder ISO einlesen. Eine ISO wird nur kurz schreibgeschützt eingehängt und danach wieder ausgehängt.</summary>
    public LanguageSourceInfo GetLanguageSource(string path, string architecture = "amd64")
    {
        if (!ServicingUtil.Exists(path)) throw new FileNotFoundException($"Nicht gefunden: {path}");
        bool mounted = false; var root = path;
        if (!Directory.Exists(path))
        {
            if (!string.Equals(Path.GetExtension(path), ".iso", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"Weder Ordner noch ISO-Datei: {path}");
            if (_images == null) throw new InvalidOperationException("ISO-Unterstützung nicht verfügbar (kein ImageTools).");
            root = _images.MountIso(path); mounted = true;
        }
        try
        {
            var names = CabFiles(root).Select(Path.GetFileName).Where(n => n != null).Select(n => n!).ToList();
            return GetLanguageSourceFiles(names, architecture);
        }
        finally { if (mounted) _images!.DismountIso(path); }
    }

    /// <summary>Auswahlliste für die Oberfläche. Mit available (Tags aus der ISO): nur diese; sonst gängige Sprachen (Prüfung erst beim Build).</summary>
    public static List<LanguageChoice> GetLanguageChoices(IEnumerable<string>? available = null, IEnumerable<string>? include = null)
    {
        var avail = (available ?? Array.Empty<string>()).ToList();
        var inc = (include ?? Array.Empty<string>()).ToList();
        var list = new List<LanguageChoice>();
        static string TextOf(string name, string tag) => $"{name}   [{tag}]";
        if (avail.Count > 0)
        {
            var tags = avail.Concat(inc).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.InvariantCultureIgnoreCase);
            foreach (var t in tags)
            {
                var c = Catalog.FirstOrDefault(x => ServicingUtil.Eq(x.Tag, t));
                var name = c != null ? c.Name : t;
                list.Add(new LanguageChoice(t, name, c?.Keyboard ?? "", ServicingUtil.ContainsCi(avail, t), TextOf(name, t)));
            }
        }
        else
        {
            foreach (var c in Catalog) list.Add(new LanguageChoice(c.Tag, c.Name, c.Keyboard, null, TextOf(c.Name, c.Tag)));
            foreach (var t in inc)
                if (!string.IsNullOrEmpty(t) && !list.Any(x => ServicingUtil.Eq(x.Tag, t))) list.Add(new LanguageChoice(t, t, "", null, TextOf(t, t)));
        }
        return list;
    }

    static readonly TimeZoneChoice[] FallbackZones =
    {
        new("W. Europe Standard Time", "(UTC+01:00) Amsterdam, Berlin, Bern, Rom, Stockholm, Wien   [W. Europe Standard Time]"),
        new("GMT Standard Time", "(UTC+00:00) Dublin, Edinburgh, Lissabon, London   [GMT Standard Time]"),
        new("Central Europe Standard Time", "(UTC+01:00) Belgrad, Bratislava, Budapest, Ljubljana, Prag   [Central Europe Standard Time]"),
        new("Romance Standard Time", "(UTC+01:00) Brüssel, Kopenhagen, Madrid, Paris   [Romance Standard Time]"),
        new("E. Europe Standard Time", "(UTC+02:00) Chisinau   [E. Europe Standard Time]"),
        new("FLE Standard Time", "(UTC+02:00) Helsinki, Kiew, Riga, Sofia, Tallinn, Vilnius   [FLE Standard Time]"),
        new("Turkey Standard Time", "(UTC+03:00) Istanbul   [Turkey Standard Time]"),
        new("Eastern Standard Time", "(UTC-05:00) Ostküste (USA und Kanada)   [Eastern Standard Time]"),
        new("Pacific Standard Time", "(UTC-08:00) Pazifikküste (USA und Kanada)   [Pacific Standard Time]"),
    };

    /// <summary>Zeitzonen mit Windows-ID (wie DISM /Set-TimeZone sie erwartet); Anzeige mit Klartext. Ohne Windows: kleine feste Liste.</summary>
    public static List<TimeZoneChoice> GetTimeZoneChoices()
    {
        var zones = new List<TimeZoneChoice>();
        try { zones = TimeZoneInfo.GetSystemTimeZones().Select(z => new TimeZoneChoice(z.Id, $"{z.DisplayName}   [{z.Id}]")).ToList(); }
        catch { Debug.WriteLine("Zeitzonen nicht lesbar."); }
        if (zones.Count == 0 || !zones.Any(z => z.Id == "W. Europe Standard Time")) zones = FallbackZones.ToList();
        return zones;
    }

    public static string[] GetStandardFodNames() => new[] { "Basic", "OCR", "Handwriting", "TextToSpeech", "Speech" };
}
