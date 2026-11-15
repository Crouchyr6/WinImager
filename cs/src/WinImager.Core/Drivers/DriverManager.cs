using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WinImager.Core.Drivers;

/// <summary>Ein Eintrag aus drivers.models[] (neu: optionales Feld "vendor"; "systemId" ersetzt das alte "dellSystemId", beide werden gelesen).</summary>
public sealed record DriverModelConfig(string Id, string[] Match, string Path, string Vendor = "", string SystemId = "", string Scope = "")
{
    public JsonObject ToJson()
    {
        var o = new JsonObject { ["id"] = Id, ["match"] = new JsonArray(Match.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray()), ["path"] = Path };
        if (Vendor.Length > 0) o["vendor"] = Vendor;
        if (SystemId.Length > 0) { o["systemId"] = SystemId; if (VendorNames.Same(Vendor, "Dell")) o["dellSystemId"] = SystemId; }
        if (Scope.Length > 0) o["scope"] = Scope;
        return o;
    }
}

public enum NoMatchMode { Prompt, Continue, Abort }

public sealed record DriverUpdateResult(List<string> Updated, List<string> Current, List<string> Failed, string WinPEPath);
public sealed record DriverModelStatus(string Id, string Path, bool Exists, int InfCount, long SizeMb);
public sealed record EssentialSelection(IReadOnlyList<string> Dirs, IReadOnlyDictionary<string, int> Counts, int TotalInf, int SelectedInf);

/// <summary>Treiberverwaltung für alle Hersteller (Port von Drivers.ps1 + Teilen von Dell.ps1/Invoke-DriverTask.ps1).</summary>
public sealed class DriverManager
{
    readonly IReadOnlyList<IDriverProvider> _providers;
    readonly DriverServices _s;

    public DriverManager(DriverServices services, IEnumerable<IDriverProvider> providers)
    {
        _s = services;
        _providers = providers.ToList();
    }

    /// <summary>Standard-Providersatz (Dell, HP, Lenovo, Surface, Manual; Catalog nur wenn aktiviert).</summary>
    public static DriverManager CreateDefault(DriverServices s)
    {
        var list = new List<IDriverProvider> { new DellProvider(s), new HpProvider(s), new LenovoProvider(s), new SurfaceProvider(s), new ManualFolderProvider(s) };
        if (s.Options.IsVendorEnabled("Catalog")) list.Add(new CatalogHardwareIdProvider(s));
        return new DriverManager(s, list);
    }

    // Gemeinsamer HttpClient für Katalog- und Paket-Downloads (langer Timeout für große Treiberpakete).
    static readonly Lazy<HttpClient> SharedHttp = new(() =>
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("WinImagerBuilder");
        return c;
    });

    /// <summary>Fertig verdrahteter Standard-Manager: CabTools-Entpacker, WMI-Geräte- und Hardware-ID-Erkennung (nur Windows), echte Prozessaufrufe.
    /// Optionen aus der Konfiguration (drivers.*); relative Pfade beziehen sich auf <paramref name="baseDir"/>.
    /// Ohne gesetzten Pfad wird eine neben der Assembly liegende Drivers/surface-packs.json verwendet.</summary>
    public static DriverManager CreateDefault(WinImagerConfig config, string baseDir, BuildLog log, HttpClient? http = null)
    {
        var options = DriverOptions.FromConfig(config, baseDir);
        if (options.SurfacePacksPath.Length == 0)
        {
            var shipped = System.IO.Path.Combine(AppContext.BaseDirectory, "Drivers", "surface-packs.json");
            if (File.Exists(shipped)) options.SurfacePacksPath = shipped;
        }
        var services = new DriverServices(http ?? SharedHttp.Value, new CabToolsExtractor(), new ProcessProgramRunner(new ProcessRunner(log)), log, options,
            new WmiDeviceInfoSource(), new WmiHardwareIdSource());
        return CreateDefault(services);
    }

    public IReadOnlyList<IDriverProvider> Providers => _providers;

    /// <summary>drivers.autoUpdate (neu, alle Hersteller) oder das ältere drivers.dell.autoUpdate.</summary>
    public static bool AutoUpdateEnabled(WinImagerConfig c) => c.Bool("drivers.autoUpdate") || c.Bool("drivers.dell.autoUpdate");

    /// <summary>Kann der Build zu diesem Modell ein Paket aus einem Herstellerkatalog laden? (Hersteller bekannt oder System-ID gesetzt, Suchbegriff vorhanden.)</summary>
    public static bool CanAutoDownload(DriverModelConfig m)
    {
        if (m.SystemId.Length == 0 && m.Match.Length == 0) return false;
        if (m.Vendor.Length == 0) return m.SystemId.Length > 0;
        return !(VendorNames.Same(m.Vendor, "Manual") || VendorNames.Same(m.Vendor, "Catalog"));
    }

    // ---------- Konfiguration ----------

    public static IReadOnlyList<DriverModelConfig> ReadModels(WinImagerConfig c)
    {
        var list = new List<DriverModelConfig>();
        foreach (var n in c.Arr("drivers.models"))
        {
            if (n is not JsonObject o) continue;
            string S(string k) => o[k]?.ToString()?.Trim() ?? "";
            var id = S("id");
            var sid = S("systemId"); if (sid.Length == 0) sid = S("dellSystemId");
            var path = S("path"); if (path.Length == 0) path = id;
            list.Add(new DriverModelConfig(id, (o["match"] as JsonArray)?.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToArray() ?? Array.Empty<string>(), path, S("vendor"), sid, S("scope")));
        }
        return list;
    }

    public static NoMatchMode ParseNoMatch(string? v) => (v ?? "prompt").Trim().ToLowerInvariant() switch
    {
        "continue" => NoMatchMode.Continue,
        "abort" => NoMatchMode.Abort,
        "prompt" or "" => NoMatchMode.Prompt,
        _ => throw new ArgumentException($"Ungültiger Wert für drivers.onNoMatch: '{v}' (prompt|continue|abort)")
    };

    // ---------- Providerwahl / Modellerkennung ----------

    public IDriverProvider? ProviderByVendor(string vendor)
        => _providers.FirstOrDefault(p => VendorNames.Same(p.Vendor, vendor) && _s.Options.IsVendorEnabled(p.Vendor));

    /// <summary>Provider anhand des WMI-Herstellers: erst herstellerspezifische (aktivierte), dann ein aktivierter Fallback (Catalog).</summary>
    public IDriverProvider? SelectProvider(string manufacturer)
    {
        var enabled = _providers.Where(p => _s.Options.IsVendorEnabled(p.Vendor)).ToList();
        return enabled.FirstOrDefault(p => p is not IFallbackDriverProvider && p.Matches(manufacturer))
            ?? enabled.FirstOrDefault(p => p is IFallbackDriverProvider && p.Matches(manufacturer));
    }

    /// <summary>Findet das Treibermodell zum Gerät: Teilstring-Muster (ohne Groß-/Kleinschreibung) gegen Modellname und SKU/System-ID; längstes Muster gewinnt.
    /// Einträge mit "vendor" passen nur zu Geräten dieses Herstellers.</summary>
    public static DriverModelConfig? FindModel(string? model, string? sku, IEnumerable<DriverModelConfig> models, string? manufacturer = null)
    {
        DriverModelConfig? best = null; var bestLen = -1;
        foreach (var m in models)
        {
            if (m.Vendor.Length > 0 && !string.IsNullOrWhiteSpace(manufacturer) && !VendorNames.Same(m.Vendor, manufacturer!) && !VendorNames.Same(m.Vendor, "Manual")) continue;
            foreach (var p in m.Match)
            {
                if (p.Length == 0) continue;
                var hit = (!string.IsNullOrEmpty(model) && model!.Contains(p, StringComparison.OrdinalIgnoreCase)) || (!string.IsNullOrEmpty(sku) && sku!.Contains(p, StringComparison.OrdinalIgnoreCase));
                if (hit && p.Length > bestLen) { best = m; bestLen = p.Length; }
            }
        }
        return best;
    }

    /// <summary>onNoMatch: abort = Fehler, continue = ohne Treiber weiter (false), prompt = Rückfrage; ohne Rückfrage-Callback sicherheitshalber Abbruch.</summary>
    public bool ResolveNoMatch(NoMatchMode mode, string deviceModel, Func<string, bool>? promptContinue = null)
    {
        switch (mode)
        {
            case NoMatchMode.Continue: _s.Log.Warn($"Kein Treiberpaket für '{deviceModel}' - weiter ohne Treiber (drivers.onNoMatch = continue)."); return false;
            case NoMatchMode.Prompt when promptContinue != null:
                if (promptContinue($"Kein Treiberpaket für '{deviceModel}'. Ohne Treiber fortfahren?")) return false;
                throw new OperationCanceledException($"Kein Treiberpaket für '{deviceModel}' (vom Benutzer abgebrochen).");
            default: throw new InvalidOperationException($"Kein Treiberpaket für '{deviceModel}' (drivers.onNoMatch = {(mode == NoMatchMode.Abort ? "abort" : "prompt, keine Rückfrage möglich")}).");
        }
    }

    // ---------- Import ----------

    public async Task<DriverModelConfig> ImportPackAsync(IDriverProvider provider, DriverPackInfo pack, string id, string[] match, CancellationToken ct, string? folder = null)
    {
        ModelIds.Validate(id);
        folder = string.IsNullOrWhiteSpace(folder) ? id : folder;   // Zielordner = Spalte "Ordner" des Modells (sonst Modell-ID)
        var dest = System.IO.Path.Combine(_s.Options.DriversRoot, folder);
        var packDir = System.IO.Path.Combine(dest, "pack");
        await provider.DownloadAndExtractAsync(pack, packDir, ct).ConfigureAwait(false);
        var n = DriverIo.CountInf(packDir);
        DriverManifest.Write(dest, new JsonObject
        {
            ["id"] = id, ["match"] = new JsonArray(match.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray()),
            ["source"] = provider.Vendor.ToLowerInvariant(), ["vendor"] = provider.Vendor, ["systemId"] = pack.ModelId, ["version"] = pack.Version,
            ["sha256"] = pack.Sha256OrHash, ["packName"] = pack.ModelName, ["infCount"] = n, ["importedAt"] = DateTime.Now.ToString("s")
        });
        _s.Log.Info($"{provider.Vendor}-Treiberpaket importiert: {id} (Version {pack.Version}, {n} INF)");
        return new DriverModelConfig(id, match, folder, provider.Vendor, pack.ModelId);
    }

    /// <summary>Modell dieses Rechners erkennen, Provider nach Hersteller wählen, Paket laden und importieren. Null = kein Paket gefunden (onNoMatch anwenden).</summary>
    public async Task<DriverModelConfig?> ImportThisDeviceAsync(CancellationToken ct)
    {
        var dev = _s.Device?.Read() ?? throw new InvalidOperationException("Keine Geräteerkennung (IDeviceInfoSource) konfiguriert.");
        var provider = SelectProvider(dev.Manufacturer);
        if (provider == null) { _s.Log.Warn($"Kein aktivierter Treiber-Provider für Hersteller '{dev.Manufacturer}' (drivers.vendors)."); return null; }
        var pack = await provider.ResolveForThisDeviceAsync(_s.Options.OsCode, ct).ConfigureAwait(false);
        if (pack == null) return null;
        var name = pack.ModelName.Length > 0 ? pack.ModelName : dev.Model;
        return await ImportPackAsync(provider, pack, ModelIds.FromName(name), new[] { name, dev.Sku, pack.ModelId }.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), ct).ConfigureAwait(false);
    }

    /// <summary>OPTIONAL (Provider "Catalog"): fehlende Treiber per Hardware-ID aus dem Microsoft Update Catalog nach &lt;root&gt;/&lt;id&gt;/pack laden.</summary>
    public async Task<DriverModelConfig?> ImportByHardwareIdsAsync(string id, string[] match, CancellationToken ct)
    {
        ModelIds.Validate(id);
        var cat = _providers.OfType<CatalogHardwareIdProvider>().FirstOrDefault(p => _s.Options.IsVendorEnabled(p.Vendor))
            ?? throw new InvalidOperationException("Der optionale Katalog-Fallback ist nicht aktiviert (\"Catalog\" in drivers.vendors).");
        var ids = _s.HardwareIds?.GetMissingDriverHardwareIds() ?? throw new InvalidOperationException("Keine Hardware-ID-Quelle (IHardwareIdSource) konfiguriert.");
        var packs = await cat.FindForHardwareIdsAsync(ids, _s.Options.OsCode, ct).ConfigureAwait(false);
        if (packs.Count == 0) return null;
        var dest = System.IO.Path.Combine(_s.Options.DriversRoot, id);
        var packDir = System.IO.Path.Combine(dest, "pack");
        DriverIo.TryDeleteDir(packDir);
        foreach (var p in packs) await cat.DownloadAndExtractAsync(p, packDir, ct).ConfigureAwait(false);
        var n = DriverIo.CountInf(packDir);
        DriverManifest.Write(dest, new JsonObject { ["id"] = id, ["source"] = "catalog", ["vendor"] = "Catalog", ["hardwareIds"] = new JsonArray(packs.Select(p => (JsonNode?)JsonValue.Create(p.ModelId)).ToArray()), ["infCount"] = n, ["importedAt"] = DateTime.Now.ToString("s") });
        return new DriverModelConfig(id, match, id, "Catalog");
    }

    /// <summary>Eigenen Ordner oder eigene Paketdatei importieren (beliebiger Hersteller).</summary>
    public async Task<DriverModelConfig> ImportManualAsync(string sourcePath, string id, string[] match, CancellationToken ct)
    {
        var mp = _providers.OfType<ManualFolderProvider>().FirstOrDefault() ?? throw new InvalidOperationException("ManualFolderProvider nicht registriert.");
        var pack = (await mp.SearchAsync(sourcePath, _s.Options.OsCode, ct).ConfigureAwait(false)).FirstOrDefault() ?? throw new FileNotFoundException(sourcePath);
        return await ImportPackAsync(mp, pack, id, match, ct).ConfigureAwait(false);
    }

    // ---------- Update beim Build ----------

    /// <summary>Build-Schritt: Pakete aller Modelle mit Provider und System-ID auf den neuesten Stand bringen (nur wenn nötig).
    /// Fehlt ein Paket und das Laden scheitert, wird abgebrochen; ein vorhandenes Paket wird bei Fehlern weiterverwendet. Optional WinPE-Speichertreiber (Dell).</summary>
    public async Task<DriverUpdateResult> UpdateAsync(IEnumerable<DriverModelConfig> models, bool winpeAuto, CancellationToken ct)
    {
        var r = new DriverUpdateResult(new(), new(), new(), "");
        foreach (var m in models)
        {
            var provider = m.Vendor.Length > 0 ? ProviderByVendor(m.Vendor) : (m.SystemId.Length > 0 ? ProviderByVendor("Dell") : null);
            if (provider == null && CanAutoDownload(m) && !Directory.Exists(System.IO.Path.Combine(_s.Options.DriversRoot, m.Path, "pack")))
                throw new InvalidOperationException($"[{m.Id}] Treiberpaket fehlt, und die Treiberquelle '{(m.Vendor.Length > 0 ? m.Vendor : "Dell")}' ist ausgeschaltet. Quelle auf der Treiber-Seite einschalten oder das Paket manuell importieren.");
            if (provider == null || provider is ManualFolderProvider || provider is IFallbackDriverProvider || (m.SystemId.Length == 0 && m.Match.Length == 0)) continue;
            var dir = System.IO.Path.Combine(_s.Options.DriversRoot, m.Path);
            var hasPack = Directory.Exists(System.IO.Path.Combine(dir, "pack"));
            try
            {
                var query = m.SystemId.Length > 0 ? m.SystemId : m.Match[0];
                var hits = await provider.SearchAsync(query, _s.Options.OsCode, ct).ConfigureAwait(false);
                var pack = hits.FirstOrDefault(h => string.Equals(h.ModelId, m.SystemId, StringComparison.OrdinalIgnoreCase))
                    ?? hits.FirstOrDefault(h => m.Match.Any(x => string.Equals(h.ModelName, x, StringComparison.OrdinalIgnoreCase)))
                    ?? throw new InvalidOperationException($"Kein {provider.Vendor}-Paket zu '{query}' im Katalog.");
                if (hasPack && DriverManifest.IsCurrent(DriverManifest.Read(dir), pack)) { _s.Log.Info($"[{m.Id}] Treiberpaket aktuell ({pack.Version})."); r.Current.Add(m.Id); }
                else { await ImportPackAsync(provider, pack, m.Id, m.Match, ct, m.Path).ConfigureAwait(false); r.Updated.Add(m.Id); }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                r.Failed.Add(m.Id);
                if (hasPack) _s.Log.Warn($"[{m.Id}] Aktualisierung nicht möglich, vorhandenes Paket wird verwendet: {ex.Message}");
                else throw new InvalidOperationException($"[{m.Id}] Treiberpaket fehlt und konnte nicht geladen werden: {ex.Message}", ex);
            }
        }
        var pe = winpeAuto ? await UpdateWinPEAsync(ct).ConfigureAwait(false) : "";
        return r with { WinPEPath = pe };
    }

    async Task<string> UpdateWinPEAsync(CancellationToken ct)
    {
        var dell = _providers.OfType<DellProvider>().FirstOrDefault(p => _s.Options.IsVendorEnabled(p.Vendor));
        if (dell == null) return "";
        var pe = await dell.FindWinPEPackAsync(ct).ConfigureAwait(false);
        if (pe == null) { _s.Log.Warn("Kein WinPE-11-Treiberpaket im Dell-Katalog gefunden."); return ""; }
        var dir = System.IO.Path.Combine(_s.Options.DriversRoot, "_winpe-auto");
        var packDir = System.IO.Path.Combine(dir, "pack");
        if (!(Directory.Exists(packDir) && DriverManifest.IsCurrent(DriverManifest.Read(dir), pe)))
        {
            await dell.DownloadAndExtractAsync(pe, packDir, ct).ConfigureAwait(false);
            DriverManifest.Write(dir, new JsonObject { ["id"] = "_winpe-auto", ["source"] = "dell", ["version"] = pe.Version, ["sha256"] = pe.Sha256OrHash, ["packName"] = pe.ModelName, ["infCount"] = DriverIo.CountInf(packDir), ["importedAt"] = DateTime.Now.ToString("s") });
        }
        else _s.Log.Info($"WinPE-Treiberpaket aktuell ({pe.Version}).");
        return packDir;
    }

    // ---------- Status / Essential-Filter / Medium ----------

    public IReadOnlyList<DriverModelStatus> Status(IEnumerable<DriverModelConfig> models)
        => models.Select(m =>
        {
            var p = System.IO.Path.Combine(_s.Options.DriversRoot, m.Path);
            var ex = Directory.Exists(p);
            return new DriverModelStatus(m.Id, p, ex, ex ? DriverIo.CountInf(p) : 0, ex ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) / (1024 * 1024) : 0);
        }).ToList();

    static readonly Dictionary<string, string> InfClassGuids = new(StringComparer.OrdinalIgnoreCase)
    {
        ["4D36E97B-E325-11CE-BFC1-08002BE10318"] = "SCSIAdapter", ["4D36E96A-E325-11CE-BFC1-08002BE10318"] = "HDC",
        ["4D36E972-E325-11CE-BFC1-08002BE10318"] = "Net", ["4D36E97D-E325-11CE-BFC1-08002BE10318"] = "System",
        ["4D36E968-E325-11CE-BFC1-08002BE10318"] = "Display", ["4D36E96C-E325-11CE-BFC1-08002BE10318"] = "MEDIA",
        ["E0CBF06C-CD8B-4647-BB8A-263B43F0F974"] = "Bluetooth", ["745A17A0-74D3-11D0-B6FE-00A0C90F57DA"] = "HIDClass",
    };
    static readonly Regex ClassRx = new(@"^Class\s*=\s*""?([A-Za-z0-9_-]+)""?\s*$", RegexOptions.IgnoreCase);
    static readonly Regex GuidRx = new(@"^ClassGuid\s*=\s*\{?([0-9A-Fa-f-]{36})\}?", RegexOptions.IgnoreCase);

    /// <summary>INF-Klasse aus [Version] (Class= oder ClassGUID=), nur die ersten 120 Zeilen.</summary>
    public static string? GetInfClass(string path)
    {
        string? cls = null, guid = null;
        try
        {
            foreach (var line in File.ReadLines(path).Take(120))
            {
                var semi = line.IndexOf(';');
                var t = (semi >= 0 ? line[..semi] : line).Trim();
                if (cls == null) { var m = ClassRx.Match(t); if (m.Success) cls = m.Groups[1].Value; }
                if (guid == null) { var m = GuidRx.Match(t); if (m.Success) guid = m.Groups[1].Value.ToUpperInvariant(); }
                if (cls != null && guid != null) break;
            }
        }
        catch (IOException) { }
        if (cls == null && guid != null && InfClassGuids.TryGetValue(guid, out var c)) cls = c;
        return cls;
    }

    /// <summary>Wählt die Treiberordner (Verzeichnis einer .inf), deren INF-Klasse in <paramref name="classes"/> liegt; Unterordner gewählter Ordner entfallen.</summary>
    public static EssentialSelection SelectEssentialDirs(string packRoot, IEnumerable<string> classes)
    {
        var cl = classes.ToList();
        var infs = Directory.Exists(packRoot) ? Directory.EnumerateFiles(packRoot, "*.inf", SearchOption.AllDirectories).ToList() : new List<string>();
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in infs)
        {
            var c = GetInfClass(f);
            if (c != null && cl.Any(x => string.Equals(x, c, StringComparison.OrdinalIgnoreCase)))
            {
                dirs.Add(System.IO.Path.GetDirectoryName(f)!);
                counts[c] = counts.GetValueOrDefault(c) + 1;
            }
        }
        var sep = System.IO.Path.DirectorySeparatorChar;
        var min = new List<string>();
        foreach (var d in dirs.OrderBy(d => d.Length))
            if (!min.Any(x => d.StartsWith(x.TrimEnd(sep) + sep, StringComparison.OrdinalIgnoreCase))) min.Add(d);
        return new EssentialSelection(min, counts, infs.Count, counts.Values.Sum());
    }

    /// <summary>Kopiert die Modellordner nach &lt;Medium&gt;\WinImager\Drivers\&lt;Id&gt;. Mit essentialOnly nur wichtige Treiber (INF-Klasse);
    /// findet der Filter nichts, wird das ganze Paket kopiert (Warnung). scope je Modell: all | essential | leer = globale Einstellung.</summary>
    public void CopyToMedia(IEnumerable<DriverModelConfig> models, string mediaDir, bool? essentialOnly = null, IEnumerable<string>? essentialClasses = null)
    {
        var target = System.IO.Path.Combine(mediaDir, "WinImager", "Drivers");
        Directory.CreateDirectory(target);
        var classes = (essentialClasses ?? _s.Options.EssentialClasses).ToList();
        foreach (var m in models)
        {
            var src = System.IO.Path.Combine(_s.Options.DriversRoot, m.Path);
            if (!Directory.Exists(src)) throw new DirectoryNotFoundException($"Treiberordner fehlt: {src}");
            var dst = System.IO.Path.Combine(target, m.Id);
            var filter = m.Scope.ToLowerInvariant() switch { "all" => false, "essential" => true, _ => essentialOnly ?? _s.Options.EssentialOnly };
            EssentialSelection? sel = null;
            var packSrc = Directory.Exists(System.IO.Path.Combine(src, "pack")) ? System.IO.Path.Combine(src, "pack") : src;
            if (filter)
            {
                sel = SelectEssentialDirs(packSrc, classes);
                if (sel.Dirs.Count == 0) { _s.Log.Warn($"[{m.Id}] Keine Treiber der Klassen {string.Join(", ", classes)} gefunden - kopiere das ganze Paket."); sel = null; }
                else
                {
                    _s.Log.Info($"[{m.Id}] Nur wichtige Treiber: {sel.SelectedInf} von {sel.TotalInf} INF ({string.Join(", ", sel.Counts.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"))}); Rest übernimmt das Hersteller-Updatetool.");
                    foreach (var dir in sel.Dirs) DriverIo.CopyDirectory(dir, System.IO.Path.Combine(dst, System.IO.Path.GetRelativePath(packSrc, dir)));
                }
            }
            if (sel == null) { _s.Log.Info($"Kopiere Treiberpaket {m.Id} (vollständig)"); DriverIo.CopyDirectory(src, dst); }
        }
    }
}
