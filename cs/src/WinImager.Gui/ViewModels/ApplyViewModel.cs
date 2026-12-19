using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Input;
using WinImager.Core;
using WinImager.Gui.Services;

namespace WinImager.Gui.ViewModels;

public enum StepState { Pending, Running, Done, Warning, Failed, Skipped }
public enum ResultKind { None, Success, Warning, Error }
public enum RunMode { Check, Build }

public sealed class StepViewModel : ObservableObject
{
    StepState _state; string _name;
    public StepViewModel(int index) { Index = index; _name = $"Schritt {index}"; }
    public int Index { get; }
    public string Name { get => _name; set => Set(ref _name, value); }
    public StepState State { get => _state; set { if (Set(ref _state, value)) OnPropertyChanged(nameof(StateText)); } }
    public string StateText => State switch
    {
        StepState.Running => "läuft", StepState.Done => "fertig", StepState.Warning => "mit Hinweis", StepState.Failed => "fehlgeschlagen",
        StepState.Skipped => "übersprungen", _ => "ausstehend",
    };
    public string AutomationName => $"{Index}. {Name}: {StateText}";
}

/// <summary>Anwenden-Seite: Voraussetzungen pruefen, ISO bauen, Smoke-Test, Fortschritt, Live-Log, Abbruch.</summary>
public sealed class ApplyViewModel : ObservableObject
{
    readonly IDialogService _dlg;
    readonly IConfigService _cfgSvc;
    readonly BuildRunner _runner = new();
    readonly Func<WinImagerConfig?> _validConfig;
    readonly Action<string> _status;
    readonly StringBuilder _log = new();
    string _logText = "", _stepText = "Kein Vorgang aktiv.", _resultText = "", _abortLabel = "Abbrechen";
    double _percent;
    bool _running, _indeterminate, _autoScroll = true;
    ResultKind _result;
    RunMode _mode;
    // Restzeit: gemessene Schrittdauern früherer Läufe; aktueller Schritt und seine Startzeit.
    WinImager.Gui.Models.BuildTimeEstimator? _times;
    readonly System.Windows.Threading.DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };
    int _curStep, _totalSteps;
    DateTime _stepStart;
    string _remaining = "";

    public ApplyViewModel(IDialogService dlg, IConfigService cfgSvc, Func<WinImagerConfig?> validConfig, Action<string> status)
    {
        _dlg = dlg; _cfgSvc = cfgSvc; _validConfig = validConfig; _status = status;
        CheckCommand = new RelayCommand(() => Start(RunMode.Check), () => !IsRunning);
        BuildCommand = new RelayCommand(() => Start(RunMode.Build), () => !IsRunning);
        AbortCommand = new RelayCommand(Abort, () => IsRunning);
        OpenLogCommand = new RelayCommand(OpenLog, () => _runner.LogDirectory != null);
        CopyLogCommand = new RelayCommand(() => { try { Clipboard.SetText(_logText); } catch { } }, () => _logText.Length > 0);
        ClearLogCommand = new RelayCommand(() => { _log.Clear(); LogText = ""; ((RelayCommand)CopyLogCommand).RaiseCanExecuteChanged(); });
        _runner.LogAppended += AppendLog;
        _runner.ProgressChanged += OnProgress;
        _runner.Exited += OnExited;
        _clock.Tick += (_, _) => UpdateRemaining();
    }

    public ObservableCollection<StepViewModel> Steps { get; } = new();
    public ICommand CheckCommand { get; }
    public ICommand BuildCommand { get; }
    public ICommand AbortCommand { get; }
    public ICommand OpenLogCommand { get; }
    public ICommand CopyLogCommand { get; }
    public ICommand ClearLogCommand { get; }

    public bool IsRunning { get => _running; private set { if (Set(ref _running, value)) { OnPropertyChanged(nameof(IsIdle)); RaiseAll(); IsRunningChanged?.Invoke(value); } } }
    public bool IsIdle => !_running;
    public event Action<bool>? IsRunningChanged;
    public bool IsIndeterminate { get => _indeterminate; private set => Set(ref _indeterminate, value); }
    public double Percent { get => _percent; private set { if (Set(ref _percent, value)) OnPropertyChanged(nameof(PercentText)); } }
    public string PercentText => _remaining.Length > 0 ? $"{Percent:0} %  ·  Restzeit {_remaining}" : $"{Percent:0} %";

    void UpdateRemaining()
    {
        if (_times == null || _curStep < 1 || !IsRunning) { _remaining = ""; OnPropertyChanged(nameof(PercentText)); return; }
        _remaining = WinImager.Gui.Models.BuildTimeEstimator.Format(_times.Remaining(_curStep, _totalSteps, (DateTime.Now - _stepStart).TotalSeconds));
        OnPropertyChanged(nameof(PercentText));
    }
    public string StepText { get => _stepText; private set => Set(ref _stepText, value); }
    public string LogText { get => _logText; private set => Set(ref _logText, value); }
    public bool AutoScroll { get => _autoScroll; set => Set(ref _autoScroll, value); }
    public string AbortLabel { get => _abortLabel; private set => Set(ref _abortLabel, value); }
    public ResultKind Result { get => _result; private set { if (Set(ref _result, value)) OnPropertyChanged(nameof(HasResult)); } }
    public bool HasResult => _result != ResultKind.None;
    public string ResultText { get => _resultText; private set => Set(ref _resultText, value); }
    public bool HasSteps => Steps.Count > 0;

    bool _smoke;
    /// <summary>Smoke-Test in Hyper-V nach dem Build (CLI: --smoke-test bzw. --no-smoke-test). Gleicht sich mit smokeTest.enabled ab.</summary>
    public bool SmokeAfterBuild { get => _smoke; set { if (Set(ref _smoke, value)) SmokeAfterBuildChanged?.Invoke(value); } }
    public event Action<bool>? SmokeAfterBuildChanged;
    public void SetSmokeSilently(bool v) { _smoke = v; OnPropertyChanged(nameof(SmokeAfterBuild)); }

    void RaiseAll()
    {
        foreach (var c in new[] { CheckCommand, BuildCommand, AbortCommand, OpenLogCommand, CopyLogCommand }) ((RelayCommand)c).RaiseCanExecuteChanged();
    }

    /// <summary>Fuer das Schliessen des Fensters.</summary>
    public bool Busy => _runner.IsRunning;

    /// <summary>Wird nach einer fehlgeschlagenen Prüfung aufgerufen, wenn ADK oder WinPE-Add-on fehlen (Angebot zur Installation).</summary>
    public Action? OfferAdkInstall { get; set; }

    void Start(RunMode mode)
    {
        if (_runner.IsRunning) { _dlg.Show("Es läuft bereits ein Vorgang.", "WinImager ISO Builder", MessageKind.Warning); return; }
        if (WinImager.Gui.Services.ImageToolsService.InventoryBusy) { _dlg.Show("Das Image vom Inventar wird noch im Hintergrund aufgeräumt. Bitte in ein paar Minuten erneut starten.", "WinImager ISO Builder", MessageKind.Warning); return; }
        var cfg = _validConfig();
        if (cfg == null) return;
        if (mode == RunMode.Build &&
            _dlg.Ask("Die ISO wird gebaut (dauert je nach Rechner 30-90 Minuten, benötigt Internet für den Update-Download).\n\nFortfahren?", "ISO erstellen") != MessageResult.Yes) return;

        var cli = AppPaths.FindCli();
        if (cli == null)
        {
            _dlg.Show("WinImagerBuilder.Cli.exe wurde nicht gefunden. Sie muss neben der GUI, im Unterordner \"cli\" oder im Projektstamm liegen (Projekt WinImager.Cli bauen).", "Build-Programm fehlt", MessageKind.Error);
            return;
        }
        try
        {
            var workDir = AppPaths.Resolve(cfg.Str("paths.workDir", "work"));
            var logRoot = AppPaths.Resolve(cfg.Str("paths.logDir", "logs"));
            Directory.CreateDirectory(workDir);
            var runCfg = Path.Combine(workDir, "gui-run.config.json");
            _cfgSvc.Save(cfg, runCfg);

            var args = new List<string> { "--config", runCfg };
            if (mode == RunMode.Check) args.Add("--check-only");
            if (mode == RunMode.Build) args.Add(SmokeAfterBuild ? "--smoke-test" : "--no-smoke-test");

            _mode = mode;
            _curStep = 0; _totalSteps = 0; _remaining = "";
            _times = mode == RunMode.Build ? new WinImager.Gui.Models.BuildTimeEstimator(AppPaths.StepTimesFile) : null;
            _log.Clear(); LogText = ""; Steps.Clear(); OnPropertyChanged(nameof(HasSteps));
            Result = ResultKind.None; ResultText = ""; Percent = 0; IsIndeterminate = true; AbortLabel = "Abbrechen";
            StepText = mode == RunMode.Check ? "Prüfung läuft ..." : "Build läuft ...";
            _status(StepText);
            _runner.Start(new BuildRequest(cli, args, logRoot, workDir));
            IsRunning = true;
            if (_times != null) _clock.Start();
        }
        catch (Exception ex)
        {
            IsRunning = false; IsIndeterminate = false;
            _dlg.Show("Der Vorgang konnte nicht gestartet werden:\n\n" + ex.Message, "Start fehlgeschlagen", MessageKind.Error);
        }
    }

    void Abort()
    {
        var msg = _runner.RequestAbort();
        if (msg.Length == 0) return;
        _status(msg);
        AbortLabel = _runner.AbortRequests >= 1 ? "Sofort abbrechen" : "Abbrechen";
        StepText = msg;
    }

    void OpenLog()
    {
        var d = _runner.LogDirectory;
        if (d == null || !Directory.Exists(d)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + d + "\"") { UseShellExecute = true }); } catch { }
    }

    void AppendLog(string text)
    {
        _log.Append(text);
        if (_log.Length > 400_000) _log.Remove(0, _log.Length - 200_000);
        LogText = _log.ToString();
        ((RelayCommand)CopyLogCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenLogCommand).RaiseCanExecuteChanged();
    }

    static StepState Map(string status)
    {
        var s = status.ToLowerInvariant();
        if (s.Contains("fail") || s.Contains("error") || s.Contains("fehl")) return StepState.Failed;
        if (s.Contains("warn") || s.Contains("hinweis")) return StepState.Warning;
        if (s.Contains("skip") || s.Contains("übersprungen") || s.Contains("übersprungen")) return StepState.Skipped;
        if (s.Contains("done") || s.Contains("ok") || s.Contains("success") || s.Contains("complete") || s.Contains("finish") || s.Contains("fertig") || s.Contains("passed")) return StepState.Done;
        return StepState.Running;
    }

    void OnProgress(ProgressInfo p)
    {
        if (p.Total <= 0) return;
        IsIndeterminate = false;
        while (Steps.Count < p.Total) Steps.Add(new StepViewModel(Steps.Count + 1));
        OnPropertyChanged(nameof(HasSteps));
        var idx = Math.Clamp(p.Step, 1, p.Total) - 1;
        for (int i = 0; i < idx; i++) if (Steps[i].State is StepState.Pending or StepState.Running) Steps[i].State = StepState.Done;
        var cur = Steps[idx];
        if (p.Step != _curStep)
        {
            // Dauer des abgeschlossenen Schritts merken (nicht bei Fehlern; übersprungen zählt mit, das gilt für dieselben Einstellungen)
            if (_times != null && _curStep >= 1 && _curStep <= Steps.Count && Steps[_curStep - 1].State is not StepState.Failed)
                _times.Record(_curStep, (DateTime.Now - _stepStart).TotalSeconds);
            _curStep = p.Step; _totalSteps = p.Total; _stepStart = DateTime.Now;
        }
        if (p.Name.Length > 0) cur.Name = p.Name;
        cur.State = Map(p.Status);
        var done = Steps.Count(s => s.State is StepState.Done or StepState.Warning or StepState.Skipped);
        Percent = Math.Min(100, (done + (cur.State == StepState.Running ? 0.5 : 0)) * 100.0 / p.Total);
        StepText = $"Schritt {p.Step}/{p.Total}: {cur.Name} [{cur.StateText}]";
        _status(StepText);
        UpdateRemaining();
    }

    void OnExited(int code)
    {
        IsRunning = false; IsIndeterminate = false;
        var ok = code == 0;
        _clock.Stop();
        if (_times != null)
        {
            if (ok && _curStep >= 1) _times.Record(_curStep, (DateTime.Now - _stepStart).TotalSeconds);
            _times.Save();
            _times = null;
        }
        UpdateRemaining();
        foreach (var s in Steps)
        {
            if (s.State == StepState.Running) s.State = ok ? StepState.Done : StepState.Failed;
            else if (ok && s.State == StepState.Pending) s.State = StepState.Skipped;
        }
        if (ok) Percent = 100;
        string text; ResultKind kind;
        if (ok && _mode == RunMode.Check) { text = "Die Voraussetzungen sind erfüllt."; kind = ResultKind.Success; }
        else if (ok) { text = "Fertig - erfolgreich. Wenn der Smoke-Test nicht aktiv war: vor dem Einsatz in Hyper-V testen."; kind = ResultKind.Success; }
        else if (code == 2) { text = "Die Konfiguration wurde vom Build-Programm als ungültig abgelehnt (Exitcode 2). Details im Log."; kind = ResultKind.Error; }
        else if (code == 3) { text = "ISO erstellt, aber der Smoke-Test ist NICHT bestanden (bzw. nicht ausgeführt, obwohl erforderlich). ISO nicht einsetzen - Details im Log und in der .smoketest.json neben der ISO."; kind = ResultKind.Warning; }
        else { text = $"Beendet mit Fehler (Exitcode {code}). Details im Log."; kind = ResultKind.Error; }
        if (!ok) text = WinImager.Gui.Models.FailureReasons.Append(text, _log.ToString());
        Result = kind; ResultText = text; StepText = text; _status(text);
        _dlg.Show(text, "WinImager ISO Builder", kind == ResultKind.Success ? MessageKind.Info : kind == ResultKind.Warning ? MessageKind.Warning : MessageKind.Error);
        if (!ok && (text.Contains("ADK nicht gefunden") || text.Contains("WinPE_OCs nicht gefunden"))) OfferAdkInstall?.Invoke();
    }
}
