using System.Text.Json.Nodes;
using WinImager.Core.Drivers;

namespace WinImager.Core;

// Schmale Schnittstellen, gegen die der BuildOrchestrator arbeitet. Die Standard-Adapter (unten) haengen an den fertigen Modulen
// (Servicing, Drivers, Catalog); fuer Voraussetzungen, ISO-Erkennung, ISO-Bau und Smoke-Test siehe DefaultBuildWiring.

/// <summary>Ergebnis einer Voraussetzungspruefung. Status: OK | Warn | Fail.</summary>
public sealed record BuildCheckResult(string Status, string Name, string Detail = "");

/// <summary>Ergebnis der Voraussetzungspruefung inkl. gefundener ADK-Werkzeuge (null, wenn nicht gefunden).</summary>
public sealed record PrerequisiteOutcome(IReadOnlyList<BuildCheckResult> Results, AdkTools? Tools);

/// <summary>Voraussetzungen und Administratorrechte prüfen.</summary>
public interface IPrerequisites
{
    bool IsAdministrator();
    PrerequisiteOutcome Check(WinImagerConfig config, string root, bool smokeTestRequested);
}

/// <summary>Meldungen (Info) und Warnungen der ISO-Erkennung.</summary>
public sealed record IsoDetectOutcome(IReadOnlyList<string> Messages, IReadOnlyList<string> Warnings);

/// <summary>Erkennt ISOs und traegt sie in die Konfiguration ein.</summary>
public interface IIsoDetector
{
    IsoDetectOutcome DetectAndApply(WinImagerConfig config, string root);
}

/// <summary>Medium fertigstellen, ISO und Manifest erzeugen.</summary>
public interface IIsoBuilder
{
    /// <summary>image: exportierte Edition (für ei.cfg); null = Edition über den konfigurierten Namen.</summary>
    void WriteMediaFiles(string mediaDir, WinImagerConfig config, WimImageInfo? image);
    bool ShouldSplitWim(long wimSizeBytes, string mode);
    /// <summary>Teilt install.wim in SWM-Dateien und liefert deren Anzahl.</summary>
    int SplitInstallWim(string mediaDir, int sizeMb);
    IReadOnlyList<string> FindOversizedFiles(string mediaDir);
    FileInfo CreateIso(AdkTools tools, string mediaDir, string isoPath, string label);
    void WriteManifest(string path, JsonObject data);
    void RemoveOldBuildLogs(string logRoot, int keep);
}

/// <summary>Ergebnis des Smoke-Tests; Json = komplettes Ergebnisobjekt (verdict, reason, testIsoDerived, checks, seconds).</summary>
public sealed record SmokeOutcome(string Verdict, string Reason, JsonObject Json)
{
    public const string Passed = "Bestanden";
    public const string Failed = "Durchgefallen";
    public const string NotRun = "Nicht ausgeführt";
}

/// <summary>Smoke-Test ausführen (wirft nie; Probleme werden zum Urteil).</summary>
public interface ISmokeTest
{
    SmokeOutcome Run(WinImagerConfig config, string isoPath, string mediaDir, AdkTools? tools, string root, string workDir, int expectedBuild);
}

/// <summary>Quelle fuer Katalog-Updates.</summary>
public interface IUpdateSource
{
    List<UpdateItem> GetCatalogUpdates(WinImagerConfig config, string folder);
}

/// <summary>Treiber-Schritte des Builds (Update-DellDriverPacks, Get-DriverModelStatus, Copy-DriverPacksToMedia).</summary>
public interface IDriverOps
{
    DriverUpdateResult Update(IReadOnlyList<DriverModelConfig> models, bool winpeAuto);
    IReadOnlyList<DriverModelStatus> Status(IReadOnlyList<DriverModelConfig> models);
    void CopyToMedia(IReadOnlyList<DriverModelConfig> models, string mediaDir);
}

/// <summary>Quellmedium: ISO einhaengen, Medienbaum kopieren, Edition exportieren.</summary>
public interface IMediaOps
{
    string MountIso(string isoPath);
    void DismountIso(string isoPath);
    void DismountAllIsos();
    /// <summary>Hängt ISOs aus, die ein hart abgebrochener früherer Lauf eingehängt gelassen hat; liefert deren Zahl.</summary>
    int RecoverIsoMounts();
    string? FindSourceWim(string mediaRoot);
    WimImageInfo GetEditionDetail(string wimPath, string edition);
    void CopyMediaTree(string source, string destination);
    void ExportEditionImage(string sourceWim, int index, string destinationWim);
}

/// <summary>Servicing im gemounteten Image (Sprachen, Features, Apps, Updates, Einstellungen).</summary>
public interface IServicing
{
    void InstallLanguages(string mountDir, string? lpRoot, LanguageSettings settings);
    void SetFeatures(string mountDir, IReadOnlyCollection<string> enable, IReadOnlyCollection<string> disable, string source, bool removePayload, bool failOnUnknown);
    void UpdateCapabilities(string mountDir, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, string source);
    int RemoveApps(string mountDir, IReadOnlyCollection<string> patterns);
    Version? InstallUpdates(string mountDir, IEnumerable<UpdateItem> items, bool resetBase, IReadOnlyCollection<string>? onlyKinds);
    ImageSettingsResult InstallImageSettings(string mountDir, WinImagerConfig config, string root, string workDir);
    void ClearOfflineHives();
}

/// <summary>Alle Abhaengigkeiten des Orchestrators. Nicht gesetzte Dienste fuehren beim Zugriff zu einer klaren Fehlermeldung.</summary>
public sealed class BuildServices : IDisposable
{
    public required BuildLog Log { get; init; }
    public required ProcessRunner Runner { get; init; }
    public required DismTool Dism { get; init; }
    public IPrerequisites? Prerequisites { get; init; }
    public IIsoDetector? IsoDetector { get; init; }
    public IUpdateSource? UpdateSource { get; init; }
    public IDriverOps? Drivers { get; init; }
    public IMediaOps? Media { get; init; }
    public IServicing? Servicing { get; init; }
    public IIsoBuilder? IsoBuilder { get; init; }
    public ISmokeTest? Smoke { get; init; }
    /// <summary>Wird mit dem Dienstesatz freigegeben (z. B. HttpClient).</summary>
    public IDisposable? Owned { get; init; }

    static T Need<T>(T? service, string name) where T : class
        => service ?? throw new InvalidOperationException($"Dienst '{name}' ist nicht verdrahtet (siehe DefaultBuildWiring).");

    internal IPrerequisites PrerequisitesOrThrow => Need(Prerequisites, nameof(IPrerequisites));
    internal IIsoDetector IsoDetectorOrThrow => Need(IsoDetector, nameof(IIsoDetector));
    internal IUpdateSource UpdateSourceOrThrow => Need(UpdateSource, nameof(IUpdateSource));
    internal IDriverOps DriversOrThrow => Need(Drivers, nameof(IDriverOps));
    internal IMediaOps MediaOrThrow => Need(Media, nameof(IMediaOps));
    internal IServicing ServicingOrThrow => Need(Servicing, nameof(IServicing));
    internal IIsoBuilder IsoBuilderOrThrow => Need(IsoBuilder, nameof(IIsoBuilder));
    internal ISmokeTest SmokeOrThrow => Need(Smoke, nameof(ISmokeTest));

    public void Dispose() => Owned?.Dispose();

    /// <summary>Standard-Dienste, die nur von fertigen Modulen abhaengen (Servicing, Treiber, Katalog, Medium).
    /// Voraussetzungen, ISO-Erkennung, ISO-Bau und Smoke-Test ergaenzt <see cref="DefaultBuildWiring"/>.</summary>
    public static BuildServices CreateCore(BuildLog log, WinImagerConfig config, string root, CancellationToken ct = default)
    {
        var runner = new ProcessRunner(log);
        var dism = new DismTool(log, runner) { Cancellation = ct };
        var http = new HttpClient();
        var images = new ImageTools(log, runner, dism);
        return new BuildServices
        {
            Log = log, Runner = runner, Dism = dism,
            UpdateSource = new CatalogUpdateSource(log, ct),
            Drivers = new DriverManagerOps(DriverManager.CreateDefault(config, root, log, http), ct),
            Media = new ImageToolsMediaOps(images),
            Servicing = new DefaultServicing(log, dism, new ImageSettingsApplier(log, dism, new WindowsHiveOps(runner)), images, runner),
            Owned = http,
        };
    }
}

// ---------- Standard-Adapter ----------

internal sealed class CatalogUpdateSource : IUpdateSource
{
    readonly BuildLog _log; readonly CancellationToken _ct;
    public CatalogUpdateSource(BuildLog log, CancellationToken ct) { _log = log; _ct = ct; }
    public List<UpdateItem> GetCatalogUpdates(WinImagerConfig config, string folder)
    {
        using var client = new CatalogClient(_log);
        return client.GetUpdatesAsync(config, folder, _ct).GetAwaiter().GetResult();
    }
}

internal sealed class DriverManagerOps : IDriverOps
{
    readonly DriverManager _m; readonly CancellationToken _ct;
    public DriverManagerOps(DriverManager m, CancellationToken ct) { _m = m; _ct = ct; }
    public DriverUpdateResult Update(IReadOnlyList<DriverModelConfig> models, bool winpeAuto) => _m.UpdateAsync(models, winpeAuto, _ct).GetAwaiter().GetResult();
    public IReadOnlyList<DriverModelStatus> Status(IReadOnlyList<DriverModelConfig> models) => _m.Status(models);
    public void CopyToMedia(IReadOnlyList<DriverModelConfig> models, string mediaDir) => _m.CopyToMedia(models, mediaDir);
}

internal sealed class ImageToolsMediaOps : IMediaOps
{
    readonly ImageTools _t;
    public ImageToolsMediaOps(ImageTools t) { _t = t; }
    public string MountIso(string isoPath) => _t.MountIso(isoPath);
    public void DismountIso(string isoPath) => _t.DismountIso(isoPath);
    public void DismountAllIsos() => _t.DismountAllIsos();
    public int RecoverIsoMounts() => _t.RecoverIsoMounts();
    public string? FindSourceWim(string mediaRoot) => ImageTools.GetSourceWimFile(mediaRoot);
    public WimImageInfo GetEditionDetail(string wimPath, string edition)
        => _t.GetWimImageDetail(wimPath, ImageTools.FindEditionIndex(_t.GetWimImages(wimPath), edition).Index);
    public void CopyMediaTree(string source, string destination) => _t.CopyMediaTree(source, destination);
    public void ExportEditionImage(string sourceWim, int index, string destinationWim) => _t.ExportEditionImage(sourceWim, index, destinationWim);
}

internal sealed class DefaultServicing : IServicing
{
    readonly ImageCustomizer _custom; readonly LanguageTools _lang; readonly UpdateInstaller _updates; readonly ImageSettingsApplier _settings;
    public DefaultServicing(BuildLog log, DismTool dism, ImageSettingsApplier settings, ImageTools images, ProcessRunner runner)
    {
        _custom = new ImageCustomizer(log, dism);
        _lang = new LanguageTools(log, dism, images, runner);
        _updates = new UpdateInstaller(log, dism);
        _settings = settings;
    }
    public void InstallLanguages(string mountDir, string? lpRoot, LanguageSettings settings) => _lang.InstallLanguages(mountDir, lpRoot, settings);
    public void SetFeatures(string mountDir, IReadOnlyCollection<string> enable, IReadOnlyCollection<string> disable, string source, bool removePayload, bool failOnUnknown)
        => _custom.SetFeatures(mountDir, enable, disable, source, removePayload, failOnUnknown);
    public void UpdateCapabilities(string mountDir, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, string source)
        => _custom.UpdateCapabilities(mountDir, remove, add, source);
    public int RemoveApps(string mountDir, IReadOnlyCollection<string> patterns) => _custom.RemoveApps(mountDir, patterns);
    public Version? InstallUpdates(string mountDir, IEnumerable<UpdateItem> items, bool resetBase, IReadOnlyCollection<string>? onlyKinds)
        => _updates.Install(mountDir, items, resetBase, onlyKinds);
    public ImageSettingsResult InstallImageSettings(string mountDir, WinImagerConfig config, string root, string workDir) => _settings.Install(mountDir, config, root, workDir);
    public void ClearOfflineHives() => _settings.ClearOfflineHives();
}

/// <summary>Kleine Hilfen des Builds (Hash, UTF-8 mit BOM wie Set-Content -Encoding UTF8 in Windows PowerShell 5.1).</summary>
internal static class BuildUtil
{
    public static readonly System.Text.Encoding Utf8Bom = new System.Text.UTF8Encoding(true);

    public static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
    }

    public static readonly System.Text.Json.JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void WriteJson(string path, JsonNode node) => File.WriteAllText(path, Clean(node).ToJsonString(Pretty), Utf8Bom);

    /// <summary>Normalisiert einen JSON-Baum (Bereinigung per Roundtrip). Knoten aus JsonArray.Add&lt;string&gt;(...) sind "customized" und
    /// lassen sich nicht mit eigenen Serialisierungsoptionen schreiben; nach dem Roundtrip sind es gewoehnliche Knoten.</summary>
    public static JsonObject Clean(JsonObject node) => JsonNode.Parse(node.ToJsonString())!.AsObject();
    static JsonNode Clean(JsonNode node) => JsonNode.Parse(node.ToJsonString())!;
}
