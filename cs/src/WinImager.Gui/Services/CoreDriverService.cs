using System.Net.Http;
using System.Text.Json.Nodes;
using WinImager.Core;
using WinImager.Core.Drivers;
using WinImager.Gui.Models;

namespace WinImager.Gui.Services;

/// <summary>Echte Treiberdienste auf Basis von WinImager.Core.Drivers.DriverManager (Dell, HP, Lenovo, Surface, Update Catalog, manueller Import).
/// Alle Fehler werden als verständliche deutsche Meldung zurückgegeben (Aufgaben) bzw. als Ausnahme mit deutschem Text (Suche).
/// Geräteerkennung und Export laufen nur unter Windows; Export braucht Administratorrechte.</summary>
public sealed class CoreDriverService : IDriverService
{
    const int MaxSearchResults = 500;

    // Suchergebnisse merken, damit der Import dasselbe Paket (inkl. Download-Adresse) ohne zweite Suche bekommt.
    readonly Dictionary<string, (DriverPackInfo Pack, IDriverProvider Provider)> _found = new(StringComparer.OrdinalIgnoreCase);
    readonly object _lock = new();

    // ---------- Aufbau ----------

    static WinImagerConfig BuildConfig(DriverContext ctx)
    {
        var cfg = new WinImagerConfig(new JsonObject());
        cfg.SetString("drivers.root", ctx.RootFolder);
        cfg.SetString("drivers.dell.osCode", string.IsNullOrWhiteSpace(ctx.OsCode) ? "Windows11" : ctx.OsCode);
        // Leere Liste würde im Core "alle aktiv" bedeuten; "Manual" ist immer erlaubt und hält die Liste nicht leer.
        var vendors = ctx.EnabledVendors.Where(v => !string.Equals(v, "Manual", StringComparison.OrdinalIgnoreCase)).Append("Manual").Distinct(StringComparer.OrdinalIgnoreCase);
        cfg.SetStrings("drivers.vendors", vendors);
        if (ctx.CatalogUrls != null)
            foreach (var kv in ctx.CatalogUrls)
                if (!string.IsNullOrWhiteSpace(kv.Value)) cfg.SetString("drivers.vendorCatalogUrls." + kv.Key, kv.Value);
        return cfg;
    }

    (DriverManager Manager, BuildLog Log, string Root) Create(DriverContext ctx, IProgress<string> progress)
    {
        if (string.IsNullOrWhiteSpace(ctx.RootFolder)) throw new InvalidOperationException("Der Treiber-Stammordner ist nicht gesetzt (Seite \"Treiber\" > Stammordner).");
        var log = new BuildLog();
        try { if (!string.IsNullOrWhiteSpace(ctx.LogFolder)) log.Initialize(ctx.LogFolder, LogLevel.Info, "drivers"); } catch { /* Log nur im Fenster */ }
        log.LineWritten += (_, line) => progress.Report(line);
        var baseDir = string.IsNullOrWhiteSpace(ctx.BaseDir) ? AppPaths.Root : ctx.BaseDir;
        return (DriverManager.CreateDefault(BuildConfig(ctx), baseDir, log), log, ctx.RootFolder);
    }

    static DriverModelEntry ToEntry(DriverModelConfig m) => new(m.Vendor, m.Id, m.Match, m.Path, m.SystemId, m.Scope);
    static DriverModelConfig ToConfig(DriverModelEntry m) => new(m.Id, m.Match.ToArray(), m.Path, m.Vendor, m.SystemId, m.Scope);
    static string Key(string vendor, string systemId, string name) => $"{VendorNames.Normalize(vendor)}|{systemId}|{name}";

    // ---------- Fehlertexte ----------

    /// <summary>Übersetzt Ausnahmen in eine verständliche deutsche Meldung (Core-Meldungen sind bereits deutsch und werden übernommen).</summary>
    public static string Friendly(Exception ex, string action, bool userCancelled = false)
    {
        switch (ex)
        {
            case OperationCanceledException: return userCancelled || ex is not TaskCanceledException ? "Der Vorgang wurde abgebrochen." : $"{action}: Zeitüberschreitung - der Server hat nicht rechtzeitig geantwortet.";
            case HttpRequestException h:
                var code = h.StatusCode is { } sc ? $" (HTTP {(int)sc})" : "";
                return $"{action}: Der Hersteller-Server ist nicht erreichbar oder hat die Anfrage abgelehnt{code}. Bitte Internetverbindung, Proxy und Firewall prüfen.\n\nDetails: {h.Message}";
            case UnauthorizedAccessException: return $"{action}: Zugriff verweigert. Bitte als Administrator starten und prüfen, dass der Treiber-Stammordner beschreibbar ist.\n\nDetails: {ex.Message}";
            case PlatformNotSupportedException: return OperatingSystem.IsWindows() ? $"{action}: Die Windows-Komponente für diese Funktion (z. B. WMI) steht nicht zur Verfügung.\n\nDetails: {ex.Message}" : $"{action}: Diese Funktion ist nur unter Windows verfügbar.";
            case DirectoryNotFoundException or FileNotFoundException: return $"{action}: Datei oder Ordner nicht gefunden.\n\nDetails: {ex.Message}";
            case InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException: return $"{action}: {ex.Message}";
            case IOException: return $"{action}: Dateizugriff fehlgeschlagen (Speicherplatz, gesperrte Datei oder Pfad zu lang?).\n\nDetails: {ex.Message}";
            default: return $"{action} ist fehlgeschlagen: {ex.Message}";
        }
    }

    static async Task<DriverTaskResult> Guard(string action, CancellationToken ct, Func<Task<DriverTaskResult>> work)
    {
        try { return await work().ConfigureAwait(false); }
        catch (Exception ex) { return DriverTaskResult.Fail(Friendly(ex, action, ct.IsCancellationRequested)); }
    }

    // ---------- IDriverService ----------

    public Task<DriverTaskResult> DetectThisDeviceAsync(DriverContext ctx, IProgress<string> log, CancellationToken ct) => Guard("Geräteerkennung", ct, async () =>
    {
        if (!OperatingSystem.IsWindows()) return DriverTaskResult.Fail("Die Geräteerkennung funktioniert nur unter Windows (WMI).");
        var (mgr, _, _) = Create(ctx, log);
        var dev = new WmiDeviceInfoSource().Read();
        var devText = $"{(dev.Manufacturer.Length > 0 ? dev.Manufacturer : "unbekannter Hersteller")} {dev.Model}".Trim();
        log.Report($"Gerät erkannt: {devText} (SKU/System-ID: {(dev.Sku.Length > 0 ? dev.Sku : "-")})");
        var provider = mgr.SelectProvider(dev.Manufacturer);
        if (provider == null)
            return DriverTaskResult.Fail($"Erkannt: {devText}.\n\nFür diesen Hersteller ist keine Treiberquelle eingeschaltet oder vorhanden. Quelle auf der Seite \"Treiber\" einschalten, oder die Treiber über \"Treiber dieses Geräts exportieren\" bzw. \"Paket importieren\" bereitstellen.");
        var model = await mgr.ImportThisDeviceAsync(ct).ConfigureAwait(false);
        if (model == null)
            return DriverTaskResult.Fail($"Erkannt: {devText}.\n\nIm {provider.Vendor}-Katalog wurde kein passendes Treiberpaket gefunden. Mit \"Modell suchen...\" kann das Modell von Hand ausgewählt werden.");
        return new DriverTaskResult(true, $"Erkannt: {devText}. Treiberpaket '{model.Id}' ({provider.Vendor}) wurde geladen und entpackt.", new[] { ToEntry(model) });
    });

    public async Task<IReadOnlyList<DriverCatalogEntry>> SearchModelsAsync(DriverContext ctx, string vendor, string query, IProgress<string> log, CancellationToken ct)
    {
        const string action = "Katalogsuche";
        try
        {
            var (mgr, _, _) = Create(ctx, log);
            var provider = mgr.ProviderByVendor(vendor)
                ?? throw new InvalidOperationException($"Die Quelle '{DriverVendors.DisplayName(vendor)}' ist nicht eingeschaltet oder unterstützt keine Suche.");
            if (provider is ManualFolderProvider) throw new InvalidOperationException("Der manuelle Import hat keinen Katalog - bitte \"Paket importieren...\" verwenden.");
            if (provider is CatalogHardwareIdProvider && string.IsNullOrWhiteSpace(query)) throw new InvalidOperationException("Für den Update Catalog bitte eine Hardware-ID eingeben, z. B. PCI\\VEN_8086&DEV_51F0.");
            var packs = await provider.SearchAsync(query ?? "", ctx.OsCode, ct).ConfigureAwait(false);
            if (packs.Count > MaxSearchResults) { log.Report($"{packs.Count} Treffer - es werden die ersten {MaxSearchResults} angezeigt. Bitte die Suche eingrenzen."); packs = packs.Take(MaxSearchResults).ToList(); }
            var list = new List<DriverCatalogEntry>();
            lock (_lock)
                foreach (var p in packs)
                {
                    _found[Key(provider.Vendor, p.ModelId, p.ModelName)] = (p, provider);
                    list.Add(new DriverCatalogEntry(provider.Vendor, p.ModelName, p.ModelId, p.Version, "", 0, p.Format));
                }
            return list;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new InvalidOperationException(Friendly(ex, action, ct.IsCancellationRequested), ex); }
    }

    public Task<DriverTaskResult> ImportCatalogEntriesAsync(DriverContext ctx, IReadOnlyList<DriverCatalogEntry> entries, IProgress<string> log, CancellationToken ct) => Guard("Paket laden", ct, async () =>
    {
        if (entries.Count == 0) return DriverTaskResult.Fail("Es wurde kein Paket ausgewählt.");
        var (mgr, _, _) = Create(ctx, log);
        var done = new List<DriverModelEntry>(); var errors = new List<string>();
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var provider = mgr.ProviderByVendor(e.Vendor) ?? throw new InvalidOperationException($"Die Quelle '{DriverVendors.DisplayName(e.Vendor)}' ist nicht eingeschaltet.");
                DriverPackInfo? pack = null;
                lock (_lock) if (_found.TryGetValue(Key(provider.Vendor, e.SystemId, e.Name), out var f)) pack = f.Pack;
                pack ??= (await provider.SearchAsync(e.SystemId.Length > 0 ? e.SystemId : e.Name, ctx.OsCode, ct).ConfigureAwait(false))
                    .FirstOrDefault(p => string.Equals(p.ModelId, e.SystemId, StringComparison.OrdinalIgnoreCase) || string.Equals(p.ModelName, e.Name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"'{e.Name}' ist im Katalog nicht mehr zu finden. Bitte die Suche wiederholen.");
                var match = new[] { e.Name, e.SystemId }.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var m = await mgr.ImportPackAsync(provider, pack, ModelIds.FromName(e.Name), match, ct).ConfigureAwait(false);
                done.Add(ToEntry(m));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add($"'{e.Name}': {Friendly(ex, "Import", false)}"); log.Report("Fehler bei " + e.Name + ": " + ex.Message); }
        }
        if (done.Count == 0) return DriverTaskResult.Fail("Es konnte kein Paket geladen werden:\n\n" + string.Join("\n\n", errors));
        var msg = $"{done.Count} von {entries.Count} Paket(en) geladen und entpackt.";
        if (errors.Count > 0) msg += "\n\nNicht geladen:\n" + string.Join("\n", errors);
        return new DriverTaskResult(true, msg, done);
    });

    public Task<DriverTaskResult> ImportLocalAsync(DriverContext ctx, string sourcePath, string vendor, string modelId, IReadOnlyList<string> match, IProgress<string> log, CancellationToken ct) => Guard("Paket importieren", ct, async () =>
    {
        if (!Directory.Exists(sourcePath) && !File.Exists(sourcePath)) return DriverTaskResult.Fail($"Die Quelle wurde nicht gefunden:\n{sourcePath}");
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (File.Exists(sourcePath) && ext is not (".cab" or ".zip" or ".msi" or ".exe"))
            return DriverTaskResult.Fail($"Das Dateiformat '{ext}' wird nicht unterstützt. Erlaubt sind CAB, ZIP, MSI und EXE oder ein bereits entpackter Ordner.");
        if (ext is ".msi" or ".exe" && !OperatingSystem.IsWindows())
            return DriverTaskResult.Fail("MSI- und EXE-Pakete lassen sich nur unter Windows entpacken. Bitte vorher entpacken und den Ordner importieren.");
        var (mgr, _, _) = Create(ctx, log);
        log.Report($"Importiere {sourcePath} als '{modelId}' ...");
        var m = await mgr.ImportManualAsync(sourcePath, modelId, match.ToArray(), ct).ConfigureAwait(false);
        var entry = ToEntry(m) with { Vendor = string.IsNullOrWhiteSpace(vendor) ? "Manual" : vendor };
        var n = DriverIo.CountInf(Path.Combine(ctx.RootFolder, m.Path, "pack"));
        return new DriverTaskResult(true, $"Paket '{m.Id}' übernommen ({n} INF-Dateien) nach {Path.Combine(ctx.RootFolder, m.Path)}.", new[] { entry });
    });

    public Task<DriverTaskResult> UpdatePacksAsync(DriverContext ctx, IReadOnlyList<DriverModelEntry> models, IProgress<string> log, CancellationToken ct) => Guard("Pakete aktualisieren", ct, async () =>
    {
        if (models.Count == 0) return DriverTaskResult.Fail("Die Modellliste ist leer.");
        var (mgr, _, _) = Create(ctx, log);
        var res = await mgr.UpdateAsync(models.Select(ToConfig).ToList(), false, ct).ConfigureAwait(false);
        var total = res.Updated.Count + res.Current.Count + res.Failed.Count;
        if (total == 0)
            return DriverTaskResult.Fail("Kein Modell konnte geprüft werden. Geprüft werden nur Modelle mit Hersteller (oder Dell-System-ID) und eingeschalteter Quelle; manuell importierte Pakete bleiben unverändert.");
        var msg = $"{res.Updated.Count} aktualisiert, {res.Current.Count} bereits aktuell, {res.Failed.Count} fehlgeschlagen.";
        if (res.Updated.Count > 0) msg += "\n\nAktualisiert: " + string.Join(", ", res.Updated);
        if (res.Failed.Count > 0) return DriverTaskResult.Fail(msg + "\n\nNicht aktualisiert (vorhandenes Paket bleibt in Verwendung): " + string.Join(", ", res.Failed) + "\nDetails stehen im Fortschrittsfenster bzw. im Log.");
        return new DriverTaskResult(true, msg);
    });

    public Task<DriverTaskResult> ExportThisDeviceAsync(DriverContext ctx, IProgress<string> log, CancellationToken ct) => Guard("Treiber exportieren", ct, async () =>
    {
        if (!OperatingSystem.IsWindows()) return DriverTaskResult.Fail("Der Export der Treiber des laufenden Geräts funktioniert nur unter Windows.");
        if (!AppPaths.IsAdministrator()) return DriverTaskResult.Fail("Der Treiberexport braucht Administratorrechte. Bitte das Programm als Administrator starten.");
        var (_, blog, root) = Create(ctx, log);
        var dev = new WmiDeviceInfoSource().Read();
        if (dev.Model.Length == 0) return DriverTaskResult.Fail("Das Gerätemodell konnte nicht gelesen werden (WMI).");
        var id = ModelIds.FromName(dev.Model);
        var dest = Path.Combine(root, id);
        var pack = Path.Combine(dest, "pack");
        log.Report($"Exportiere Treiber von {dev.Manufacturer} {dev.Model} nach {pack} ...");
        DriverIo.TryDeleteDir(pack);
        Directory.CreateDirectory(pack);
        var runner = new ProcessRunner(blog);
        var sys = Environment.SystemDirectory;
        await Task.Run(() =>
        {
            try { runner.Run(Path.Combine(sys, "dism.exe"), new[] { "/English", "/Online", "/Export-Driver", ProcessRunner.Option("/Destination", pack) }, new[] { 0 }, "DISM Export-Driver", false, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.Report("DISM-Export fehlgeschlagen (" + ex.Message + ") - versuche pnputil ...");
                runner.Run(Path.Combine(sys, "pnputil.exe"), new[] { "/export-driver", "*", ProcessRunner.Quote(pack) }, new[] { 0, 3010 }, "pnputil export-driver", false, ct);
            }
        }, ct).ConfigureAwait(false);
        var n = DriverIo.CountInf(pack);
        if (n == 0) return DriverTaskResult.Fail("Der Export hat keine Treiber geliefert (keine Drittanbieter-Treiber installiert?).");
        var vendor = VendorNames.Normalize(dev.Manufacturer);
        var match = new[] { dev.Model, dev.Sku }.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        DriverManifest.Write(dest, new JsonObject
        {
            ["id"] = id, ["match"] = new JsonArray(match.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray()), ["source"] = "export", ["vendor"] = vendor,
            ["systemId"] = dev.SystemId, ["packName"] = dev.Model, ["infCount"] = n, ["importedAt"] = DateTime.Now.ToString("s")
        });
        var entry = new DriverModelEntry(DriverVendors.Ids.Contains(vendor, StringComparer.OrdinalIgnoreCase) ? vendor : "Manual", id, match, id);
        return new DriverTaskResult(true, $"{n} Treiber (INF) von {dev.Manufacturer} {dev.Model} exportiert nach {pack}.", new[] { entry });
    });
}
