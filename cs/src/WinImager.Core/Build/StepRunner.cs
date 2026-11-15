using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinImager.Core;

/// <summary>Zustand eines Bauschritts in progress.json.</summary>
public enum StepStatus { Running, Ok, Warn, Failed, Done, Skipped }

/// <summary>Abbruch durch den Benutzer (abort.flag oder CancellationToken).</summary>
public sealed class BuildAbortedException : OperationCanceledException
{
    public BuildAbortedException(string message) : base(message) { }
}

/// <summary>Schrittausfuehrung mit Logging, Zeitmessung, Fortschrittsdatei und Abbruchpruefung
/// (Port von Start-WinImagerSteps, Invoke-WinImagerStep, Set-WinImagerProgress, Set-WinImagerAbortFile, Test-WinImagerAbortRequested aus Common.ps1).</summary>
public sealed class StepRunner
{
    readonly BuildLog _log;
    public StepRunner(BuildLog log) { _log = log; }

    public int Total { get; private set; }
    public int Index { get; private set; }
    /// <summary>Pfad der Abbruch-Marke (abort.flag); die GUI legt sie an, um den Build zu stoppen.</summary>
    public string? AbortFile { get; set; }
    public CancellationToken Cancellation { get; set; }

    public static string ProgressFileName => "progress.json";

    public static string ToText(StepStatus s) => s.ToString().ToLowerInvariant();

    public void Start(int total) { Total = total; Index = 0; }

    public bool AbortRequested => Cancellation.IsCancellationRequested || (!string.IsNullOrEmpty(AbortFile) && File.Exists(AbortFile));

    /// <summary>Schreibt progress.json im Log-Ordner: { step, total, name, status, time }.</summary>
    public void SetProgress(string name, StepStatus status)
    {
        if (string.IsNullOrEmpty(_log.LogDir)) return;
        var obj = new JsonObject
        {
            ["step"] = Index, ["total"] = Total, ["name"] = name, ["status"] = ToText(status),
            ["time"] = DateTime.Now.ToString("s"),
        };
        try
        {
            File.WriteAllText(Path.Combine(_log.LogDir, ProgressFileName),
                obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Fortschritt nicht schreibbar */ }
    }

    /// <summary>Fuehrt einen Bauschritt aus. Deaktivierte Schritte zaehlen mit und werden als uebersprungen vermerkt.</summary>
    public void Run(string name, Action action, bool enabled = true)
    {
        Index++;
        if (!enabled)
        {
            _log.Info($"Schritt {Index}/{Total} übersprungen: {name}");
            SetProgress(name, StepStatus.Skipped);
            return;
        }
        if (AbortRequested) throw new BuildAbortedException($"Abbruch angefordert (vor Schritt '{name}').");
        _log.Info($"=== Schritt {Index}/{Total}: {name} ===");
        SetProgress(name, StepStatus.Running);
        var sw = Stopwatch.StartNew();
        try { action(); }
        catch (Exception ex)
        {
            _log.Error($"Schritt '{name}' fehlgeschlagen: {ex.Message}");
            SetProgress(name, StepStatus.Failed);
            throw;
        }
        sw.Stop();
        _log.Info($"Schritt '{name}' abgeschlossen in {sw.Elapsed.TotalSeconds:N0} s.");
        SetProgress(name, StepStatus.Ok);
    }
}
