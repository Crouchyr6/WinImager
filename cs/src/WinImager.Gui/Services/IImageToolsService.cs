using System.Diagnostics;
using WinImager.Core;
using WinImager.Gui.Models;

namespace WinImager.Gui.Services;

public sealed record IsoDetection(string? WindowsIso, string? LanguageIso, IReadOnlyList<string> Messages, IReadOnlyList<string> Warnings);
public sealed record InventoryItem(string Name, string State = "", bool Protected = false);
public sealed record ImageInventory(string Edition, IReadOnlyList<InventoryItem> Apps, IReadOnlyList<InventoryItem> Features, IReadOnlyList<InventoryItem> Capabilities);
public sealed record LanguageSource(IReadOnlyList<string> Languages, IReadOnlyList<string> Fods);

/// <summary>Werkzeuge rund um die ISO (Erkennung, Inventar, Sprachquelle, Standard-Apps-Export).
/// Die Inventar- und Erkennungslogik liegt im Core/CLI; hier steht nur die Schnittstelle der GUI.</summary>
public interface IImageToolsService
{
    Task<IsoDetection> DetectIsosAsync(WinImagerConfig config, CancellationToken ct);
    Task<ImageInventory> ReadInventoryAsync(WinImagerConfig config, CancellationToken ct);
    Task<LanguageSource> ScanLanguageSourceAsync(string path, string architecture, CancellationToken ct);
    Task<(bool Ok, string Message)> ExportDefaultAppsAsync(string targetFile, CancellationToken ct);
}

public sealed class ImageToolsService : IImageToolsService
{
    /// <summary>Verdrahtet mit WinImager.Core.IsoDetector: erkennt Windows- und Sprach-/FoD-ISO am Inhalt (haengt ISOs kurz ein, braucht Administratorrechte).</summary>
    // Hält Lesen und Aufräumen des Inventars zusammen: solange belegt, ist das Image noch eingehängt.
    static readonly SemaphoreSlim InventoryGate = new(1, 1);

    /// <summary>true, solange das Inventar gelesen oder sein Image noch im Hintergrund verworfen wird.</summary>
    public static bool InventoryBusy => InventoryGate.CurrentCount == 0;

    public Task<IsoDetection> DetectIsosAsync(WinImagerConfig config, CancellationToken ct) => Task.Run(() =>
    {
        if (!AppPaths.IsAdministrator())
            return new IsoDetection(null, null, Array.Empty<string>(),
                new[] { "ISO-Erkennung braucht Administratorrechte (die ISOs werden kurz eingehängt). Bitte das Programm als Administrator starten." });
        ConfigStore.ProjectRoot = AppPaths.Root;
        var work = ConfigMapper.Clone(config);
        var log = new BuildLog();
        var runner = new ProcessRunner(log);
        var dism = new DismTool(log, runner);
        var images = new ImageTools(log, runner, dism);
        var lang = new LanguageTools(log, dism, images, runner);
        var det = new IsoDetector(log, images, lang, dism);
        // Nicht während des Aufräumens: sonst würde dort die ISO unter der Erkennung ausgehängt.
        InventoryGate.Wait(ct);
        IsoDetectResult res;
        try { res = det.Detect(work, AppPaths.Root); }
        finally { InventoryGate.Release(); }
        var msgs = IsoDetector.SetDetectedPaths(work, res, AppPaths.Root);
        return new IsoDetection(res.Windows != null ? work.Str("source.isoPath") : null, res.LanguagePack != null ? work.Str("languages.lpFodIsoPath") : null, msgs, res.Warnings);
    }, ct);

    /// <summary>Liest Apps, Features und Capabilities der Quell-ISO : ISO schreibgeschuetzt einhaengen,
    /// install.wim mit /ReadOnly mounten, Inventar lesen (ImageCustomizer.GetImageInventory), danach Mount verwerfen und ISO aushaengen.
    /// Braucht Windows, Administratorrechte und das Windows ADK.</summary>
    public Task<ImageInventory> ReadInventoryAsync(WinImagerConfig config, CancellationToken ct) => Task.Run(() =>
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Das Inventar kann nur unter Windows gelesen werden (ISO einhängen, DISM).");
        if (!AppPaths.IsAdministrator()) throw new InvalidOperationException("Das Inventar braucht Administratorrechte (ISO einhängen, Image mounten). Bitte das Programm als Administrator starten.");
        var iso = AppPaths.Resolve(config.Str("source.isoPath"));
        if (iso.Length == 0) throw new InvalidOperationException("Keine Windows-ISO eingetragen. Bitte unter \"Quelle\" die ISO wählen oder erkennen lassen.");
        if (!File.Exists(iso)) throw new FileNotFoundException($"Die Windows-ISO wurde nicht gefunden: {iso}");
        ConfigStore.ProjectRoot = AppPaths.Root;

        // Schon einmal gelesen? Dann ohne DISM aus dem Zwischenspeicher (gilt, solange die ISO unverändert ist).
        var edition = config.Str("source.edition");
        var cacheDir = Path.Combine(AppPaths.InventoryDir, "cache");
        var isoInfo = new FileInfo(iso);
        var cacheKey = InventoryCache.Key(iso, isoInfo.Length, isoInfo.LastWriteTimeUtc, edition);
        var cached = InventoryCache.Load(cacheDir, cacheKey);
        if (cached != null) return ToInventory(cached);

        // Das Aufräumen eines vorigen Laufs kann noch laufen.
        InventoryGate.Wait(ct);
        var cleanupStarted = false;
        try
        {
        var log = new BuildLog();
        try { var logRoot = AppPaths.Resolve(config.Str("paths.logDir", "logs")); if (logRoot.Length > 0) log.Initialize(logRoot, LogLevel.Info, "inventory"); } catch { /* Log ist optional */ }
        var runner = new ProcessRunner(log);
        var tools = DismTool.FindAdk(config.Str("paths.adkRoot", "auto"))
            ?? throw new InvalidOperationException("Das Windows ADK (Deployment Tools) wurde nicht gefunden. Bitte das ADK installieren oder paths.adkRoot setzen.");
        var dism = new DismTool(log, runner, tools) { Cancellation = ct };
        var images = new ImageTools(log, runner, dism);
        var custom = new ImageCustomizer(log, dism);
        // Bewusst nicht im Arbeitsverzeichnis: das kann in einem synchronisierten Ordner (OneDrive) liegen.
        var mount = Path.Combine(AppPaths.InventoryDir, "mount_inv");
        string? tempWim = null;

        void Cleanup()
        {
            // Aufraeumen auch nach Abbruch: Abbruchtoken zuruecksetzen, sonst wuerde der Aufraeumaufruf sofort beendet.
            dism.Cancellation = CancellationToken.None;
            try { dism.DismountAll(); } catch { /* Cleanup ist best effort, Fehler stehen im Log */ }
            try { images.DismountAllIsos(); } catch { }
            try { if (tempWim != null && File.Exists(tempWim)) File.Delete(tempWim); } catch { }
            try { if (Directory.Exists(mount) && !Directory.EnumerateFileSystemEntries(mount).Any()) Directory.Delete(mount); } catch { }
            InventoryGate.Release();
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(mount)!);
            ct.ThrowIfCancellationRequested();
            var media = images.MountIso(iso);
            var wim = ImageTools.GetSourceWimFile(media) ?? throw new InvalidOperationException("In der ISO wurde keine install.wim/install.esd gefunden.");
            var ed = ImageTools.FindEditionIndex(images.GetWimImages(wim), edition);
            // Schneller Weg: für diesen Windows-Stand schon gelesen oder mitgeliefert? Dann muss nichts eingehängt werden.
            string? buildKey = null;
            try
            {
                var detail = images.GetWimImageDetail(wim, ed.Index);
                buildKey = InventoryCache.BuildKey(detail.Build, detail.Edition, detail.Languages);
                var known = InventoryCache.Load(cacheDir, buildKey) ?? KnownInventory.Find(detail.Build, detail.Edition, detail.Languages);
                if (known != null)
                {
                    known["edition"] = ed.Name;
                    InventoryCache.Save(cacheDir, cacheKey, known);
                    return ToInventory(known);
                }
            }
            catch (InvalidOperationException ex) { log.Warn($"Build des Images nicht lesbar, lese das Inventar direkt: {ex.Message}"); }
            dism.Invoke(new[] { "/Cleanup-Wim" }, "Cleanup-Wim", new[] { 0, 1 });   // verwaiste Mounts frueherer Laeufe
            if (Directory.Exists(mount) && Directory.EnumerateFileSystemEntries(mount).Any())
            {
                // Rest eines abgebrochenen Laufs, womöglich noch eingehängt: erst verwerfen, dann löschen.
                try { dism.Invoke(new[] { "/Unmount-Image", ProcessRunner.Option("/MountDir", mount), "/Discard" }, "Unmount-Image (Aufräumen)"); }
                catch (Exception ex) when (ex is not OperationCanceledException) { log.Warn($"Alter Inventar-Mount ließ sich nicht verwerfen: {ex.Message}"); }
            }
            if (Directory.Exists(mount)) Directory.Delete(mount, true);
            var mountIndex = ed.Index;
            if (wim.EndsWith(".esd", StringComparison.OrdinalIgnoreCase))
            {
                // Eine ESD lässt sich nicht einhängen: die gewählte Edition wird automatisch in eine temporäre WIM exportiert.
                log.Info($"Die ISO enthält eine install.esd; '{ed.Name}' wird für das Inventar in eine temporäre WIM umgewandelt (dauert einige Minuten).");
                tempWim = Path.Combine(Path.GetDirectoryName(mount)!, "inventar_tmp.wim");
                images.ExportEditionImage(wim, ed.Index, tempWim, temporary: true);
                wim = tempWim; mountIndex = 1;
            }
            log.Info($"Lese Inventar aus '{ed.Name}' (Index {mountIndex}), schreibgeschützt.");
            dism.MountWim(wim, mountIndex, mount, readOnly: true);
            var inv = custom.GetImageInventory(mount);
            inv["edition"] = ed.Name;
            InventoryCache.Save(cacheDir, cacheKey, inv);
            if (buildKey != null) InventoryCache.Save(cacheDir, buildKey, inv);
            return ToInventory(inv);
        }
        finally
        {
            // Das Verwerfen des Images dauert Minuten: im Hintergrund, damit die Liste sofort erscheint.
            cleanupStarted = true;
            _ = Task.Run(Cleanup);
        }
        }
        finally { if (!cleanupStarted) InventoryGate.Release(); }
    }, ct);

    internal static ImageInventory ToInventory(System.Text.Json.Nodes.JsonObject inv)
        => new(inv["edition"]?.ToString() ?? "", Items(inv, "apps", withState: false), Items(inv, "features", withState: true), Items(inv, "capabilities", withState: true));

    static IReadOnlyList<InventoryItem> Items(System.Text.Json.Nodes.JsonObject inv, string key, bool withState)
        => (inv[key] as System.Text.Json.Nodes.JsonArray ?? new System.Text.Json.Nodes.JsonArray())
            .OfType<System.Text.Json.Nodes.JsonObject>()
            .Select(o => new InventoryItem(o["name"]?.ToString() ?? "", withState ? o["state"]?.ToString() ?? "" : "", key == "apps" && ImageCustomizer.TestAppProtected(o["name"]?.ToString() ?? "")))
            .Where(i => i.Name.Length > 0)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Verdrahtet mit WinImager.Core.LanguageTools.GetLanguageSource (Ordner oder ISO).</summary>
    public Task<LanguageSource> ScanLanguageSourceAsync(string path, string architecture, CancellationToken ct) => Task.Run(() =>
    {
        var log = new BuildLog();
        var runner = new ProcessRunner(log);
        var dism = new DismTool(log, runner);
        var lang = new LanguageTools(log, dism, new ImageTools(log, runner, dism), runner);
        var r = lang.GetLanguageSource(path, architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase) ? "arm64" : "amd64");
        var fods = r.Fods.Values.SelectMany(x => x).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        return new LanguageSource(r.Languages.ToList(), fods);
    }, ct);

    public Task<(bool Ok, string Message)> ExportDefaultAppsAsync(string targetFile, CancellationToken ct) => Task.Run(() =>
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "dism.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("/Online");
            psi.ArgumentList.Add("/Export-DefaultAppAssociations:" + targetFile);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("dism.exe nicht startbar.");
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0 || !File.Exists(targetFile)) return (false, "Export fehlgeschlagen (Administratorrechte nötig):\n\n" + output.Trim());
            return (true, targetFile);
        }
        catch (Exception ex) { return (false, "Export fehlgeschlagen:\n\n" + ex.Message); }
    }, ct);
}
