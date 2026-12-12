using System.Text.Json.Nodes;
using WinImager.Core.Drivers;

namespace WinImager.Core;

/// <summary>Standard-Verdrahtung des Builds: echte Module (Voraussetzungen, ISO-Erkennung, ISO-Bau, Smoke-Test, Servicing, Treiber).</summary>
public static class DefaultBuildWiring
{
    public static BuildServices Create(BuildLog log, WinImagerConfig config, string root, CancellationToken ct = default)
    {
        var runner = new ProcessRunner(log);
        var dism = new DismTool(log, runner) { Cancellation = ct };
        var http = new HttpClient();
        var images = new ImageTools(log, runner, dism)
        {
            // eingehängte ISOs festhalten: nach einem harten Abbruch hängt der nächste Lauf (oder --recover) sie aus
            MountStateFile = Path.Combine(ConfigStore.ResolvePath(config.Str("paths.workDir"), root), "mounted-isos.json"),
        };
        var lang = new LanguageTools(log, dism, images, runner);
        var host = new HostEnvironment();
        var hyperV = new PowerShellHyperV(runner, host);
        var driverOps = new DriverManagerOps(DriverManager.CreateDefault(config, root, log, http), ct);
        var iso = new IsoBuilder(log, runner, dism);
        return new BuildServices
        {
            Log = log, Runner = runner, Dism = dism,
            Prerequisites = new PrerequisitesAdapter(new Prerequisites(log, dism, images, lang, host, hyperV, models => driverOps.Status(models)), host, dism),
            IsoDetector = new IsoDetectorAdapter(new IsoDetector(log, images, lang, dism)),
            UpdateSource = new CatalogUpdateSource(log, ct),
            Drivers = driverOps,
            Media = new ImageToolsMediaOps(images),
            Servicing = new DefaultServicing(log, dism, new ImageSettingsApplier(log, dism, new WindowsHiveOps(runner)), images, runner),
            IsoBuilder = new IsoBuilderAdapter(iso, log),
            Smoke = new SmokeTesterAdapter(new SmokeTester(log, dism, iso, hyperV), ct),
            Owned = http,
        };
    }
}

internal sealed class PrerequisitesAdapter : IPrerequisites
{
    readonly Prerequisites _p; readonly IHostEnvironment _host; readonly DismTool _dism;
    public PrerequisitesAdapter(Prerequisites p, IHostEnvironment host, DismTool dism) { _p = p; _host = host; _dism = dism; }
    public bool IsAdministrator() => _host.IsAdministrator();
    public PrerequisiteOutcome Check(WinImagerConfig config, string root, bool smokeTestRequested)
    {
        var res = _p.Test(config, root, false, smokeTestRequested);
        return new PrerequisiteOutcome(res.Select(r => new BuildCheckResult(r.Status.ToString(), r.Name, r.Detail)).ToList(), _dism.Tools);
    }
}

internal sealed class IsoDetectorAdapter : IIsoDetector
{
    readonly IsoDetector _d;
    public IsoDetectorAdapter(IsoDetector d) { _d = d; }
    public IsoDetectOutcome DetectAndApply(WinImagerConfig config, string root)
    {
        var det = _d.Detect(config, root);
        var msgs = IsoDetector.SetDetectedPaths(config, det, root);
        return new IsoDetectOutcome(msgs, det.Warnings);
    }
}

internal sealed class IsoBuilderAdapter : IIsoBuilder
{
    readonly IsoBuilder _b; readonly BuildLog _log;
    public IsoBuilderAdapter(IsoBuilder b, BuildLog log) { _b = b; _log = log; }
    public void WriteMediaFiles(string mediaDir, WinImagerConfig config, WimImageInfo? image) => _b.WriteMediaFiles(mediaDir, config, image);
    public bool ShouldSplitWim(long wimSizeBytes, string mode) => IsoBuilder.GetWimSplitDecision(wimSizeBytes, mode);
    public int SplitInstallWim(string mediaDir, int sizeMb) => _b.SplitInstallWim(mediaDir, sizeMb);
    public IReadOnlyList<string> FindOversizedFiles(string mediaDir) => IsoBuilder.FindOversizedFiles(mediaDir).Select(f => f.FullName).ToList();
    public FileInfo CreateIso(AdkTools tools, string mediaDir, string isoPath, string label) => _b.NewIso(tools, mediaDir, isoPath, label);
    public void WriteManifest(string path, JsonObject data) => IsoBuilder.WriteBuildManifest(path, data);
    public void RemoveOldBuildLogs(string logRoot, int keep) => IsoBuilder.RemoveOldBuildLogs(logRoot, keep);
}

internal sealed class SmokeTesterAdapter : ISmokeTest
{
    readonly SmokeTester _t; readonly CancellationToken _ct;
    public SmokeTesterAdapter(SmokeTester t, CancellationToken ct) { _t = t; _ct = ct; }
    public SmokeOutcome Run(WinImagerConfig config, string isoPath, string mediaDir, AdkTools? tools, string root, string workDir, int expectedBuild)
    {
        var r = _t.Run(config, isoPath, mediaDir, tools, root, workDir, expectedBuild, _ct);
        return new SmokeOutcome(r.Verdict, r.Reason, SmokeTester.ToJson(r));
    }
}
