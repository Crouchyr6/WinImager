using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using WinImager.Gui.ViewModels;
using WinImager.Gui.Views;

namespace WinImager.Gui.Services;

/// <summary>WPF-Umsetzung der Dialoge (alle im Theme der Anwendung).</summary>
public sealed class WpfDialogService : IDialogService
{
    static Window? Owner => System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? System.Windows.Application.Current?.MainWindow;

    static T Prepare<T>(T w) where T : Window { var o = Owner; if (o != null && o != w) w.Owner = o; return w; }

    public void Show(string text, string title, MessageKind kind = MessageKind.Info) => Ask(text, title, MessageButtons.Ok, kind);

    // Schutz gegen Meldungsfluten: nie zwei Meldungsfenster gleichzeitig, und dieselbe Meldung nicht erneut kurz nach dem Schliessen.
    static bool _messageOpen;
    static string _lastText = "";
    static DateTime _lastClosed = DateTime.MinValue;

    public MessageResult Ask(string text, string title, MessageButtons buttons = MessageButtons.YesNo, MessageKind kind = MessageKind.Question)
    {
        bool plain = buttons == MessageButtons.Ok;
        if (plain && (_messageOpen || (text == _lastText && DateTime.Now - _lastClosed < TimeSpan.FromSeconds(3))))
        {
            ErrorLog.Write("Meldung unterdrückt (Doppelmeldung): " + text);
            return MessageResult.Ok;
        }
        _messageOpen = true;
        try
        {
            var d = Prepare(new MessageDialog(text, title, kind, buttons));
            d.ShowDialog();
            return d.Result;
        }
        finally { _messageOpen = false; _lastText = text; _lastClosed = DateTime.Now; }
    }

    public string? Input(string title, string prompt, string defaultValue = "")
    {
        var d = Prepare(new InputDialog(title, prompt, defaultValue));
        return d.ShowDialog() == true ? d.Value : null;
    }

    public string? OpenFile(string filter, string? title = null, string? initialDirectory = null)
    {
        var d = new OpenFileDialog { Filter = filter, Title = title ?? "Datei wählen" };
        if (!string.IsNullOrEmpty(initialDirectory)) d.InitialDirectory = initialDirectory;
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    public string[]? OpenFiles(string filter, string? title = null)
    {
        var d = new OpenFileDialog { Filter = filter, Title = title ?? "Dateien wählen", Multiselect = true };
        return d.ShowDialog(Owner) == true ? d.FileNames : null;
    }

    public string? SaveFile(string filter, string defaultName, string? initialDirectory = null)
    {
        var d = new SaveFileDialog { Filter = filter, FileName = defaultName, OverwritePrompt = true };
        if (!string.IsNullOrEmpty(initialDirectory)) d.InitialDirectory = initialDirectory;
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    public string? PickFolder(string? title = null)
    {
        var d = new OpenFolderDialog { Title = title ?? "Ordner wählen" };
        return d.ShowDialog(Owner) == true ? d.FolderName : null;
    }

    public bool ShowLanguageDialog(LanguageDialogViewModel vm) => Prepare(new LanguageDialog { DataContext = vm }).ShowDialog() == true;
    public void ShowInventory(InventoryViewModel vm) => Prepare(new InventoryDialog { DataContext = vm }).ShowDialog();
    public bool ShowModelSearch(ModelSearchViewModel vm) => Prepare(new ModelSearchDialog { DataContext = vm }).ShowDialog() == true;
    public bool ShowImportPackage(ImportPackageViewModel vm) => Prepare(new ImportPackageDialog { DataContext = vm }).ShowDialog() == true;

    public async Task<T> RunWithProgressAsync<T>(string title, Func<IProgress<string>, CancellationToken, Task<T>> work)
    {
        var vm = new TaskProgressViewModel(title);
        var cts = new CancellationTokenSource();
        var win = Prepare(new TaskProgressDialog(vm, cts, title));
        var progress = new Progress<string>(vm.Append);
        var task = Task.Run(() => work(progress, cts.Token));
        _ = task.ContinueWith(_ => win.Dispatcher.BeginInvoke(new Action(win.Complete)), TaskScheduler.Default);
        win.ShowDialog();
        return await task;   // Fehler und Abbruch laufen an den Aufrufer
    }

    public void SetBusy(bool busy) => Mouse.OverrideCursor = busy ? Cursors.Wait : null;
}
