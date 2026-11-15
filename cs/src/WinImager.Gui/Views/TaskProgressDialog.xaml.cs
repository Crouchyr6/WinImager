using System.ComponentModel;
using System.Text;
using System.Windows;
using WinImager.Gui.ViewModels;

namespace WinImager.Gui.Views;

public sealed class TaskProgressViewModel : ObservableObject
{
    readonly StringBuilder _log = new();
    string _logText = "", _cancelText = "Abbrechen";
    bool _running = true;
    public TaskProgressViewModel(string heading) { Heading = heading; }
    public string Heading { get; }
    public string LogText { get => _logText; private set => Set(ref _logText, value); }
    public bool IsRunning { get => _running; set => Set(ref _running, value); }
    public string CancelText { get => _cancelText; set => Set(ref _cancelText, value); }
    public void Append(string line)
    {
        _log.AppendLine(line);
        if (_log.Length > 200_000) _log.Remove(0, 100_000);
        LogText = _log.ToString();
    }
}

/// <summary>Fortschrittsfenster mit Live-Log. Schliessen/Abbrechen meldet den Abbruch; das Fenster schliesst sich erst, wenn die Aufgabe endet.</summary>
public partial class TaskProgressDialog : DialogWindow
{
    readonly TaskProgressViewModel _vm;
    readonly CancellationTokenSource _cts;
    public bool Finished { get; private set; }

    public TaskProgressDialog(TaskProgressViewModel vm, CancellationTokenSource cts, string title)
    {
        InitializeComponent();
        DataContext = _vm = vm; _cts = cts; Title = title;
    }

    public void Complete() { Finished = true; _vm.IsRunning = false; Close(); }

    void Cancel_Click(object sender, RoutedEventArgs e) => RequestCancel();
    protected override void OnEscape() => RequestCancel();

    void RequestCancel()
    {
        if (Finished) { Close(); return; }
        _cts.Cancel();
        _vm.CancelText = "Wird abgebrochen ...";
        _vm.Append("Abbruch angefordert ...");
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!Finished) { e.Cancel = true; RequestCancel(); }
        base.OnClosing(e);
    }
}
