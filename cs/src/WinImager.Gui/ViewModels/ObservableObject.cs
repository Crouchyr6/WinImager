using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace WinImager.Gui.ViewModels;

/// <summary>Basisklasse fuer ViewModels (MVVM-light, ohne externe Pakete).</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Einfacher ICommand mit optionaler CanExecute-Pruefung.</summary>
public sealed class RelayCommand : ICommand
{
    readonly Action<object?> _execute;
    readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Asynchroner Befehl: Fehler werden an <see cref="ErrorHandler"/> gemeldet, nie verschluckt.</summary>
public sealed class AsyncCommand : ICommand
{
    readonly Func<object?, Task> _execute;
    readonly Func<object?, bool>? _canExecute;
    bool _busy;

    public static Action<Exception>? ErrorHandler { get; set; }

    public AsyncCommand(Func<Task> execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public AsyncCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !_busy && (_canExecute?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        if (_busy) return;
        _busy = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await _execute(parameter); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ErrorHandler?.Invoke(ex); }
        finally
        {
            _busy = false;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Beschriftete Aktion (Schaltflaeche) auf einer Seite.</summary>
public sealed class ActionViewModel
{
    public ActionViewModel(string text, string icon, ICommand command, bool isPrimary = false, string? toolTip = null)
    {
        Text = text; Icon = icon; Command = command; IsPrimary = isPrimary; ToolTip = toolTip ?? text;
    }
    public string Text { get; }
    /// <summary>Name des Symbols (Radix Icons, siehe Views/IconData.cs).</summary>
    public string Icon { get; }
    public ICommand Command { get; }
    public bool IsPrimary { get; }
    public string ToolTip { get; }
}
