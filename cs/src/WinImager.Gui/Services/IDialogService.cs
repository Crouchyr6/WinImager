using WinImager.Gui.ViewModels;

namespace WinImager.Gui.Services;

public enum MessageKind { Info, Warning, Error, Question }
public enum MessageButtons { Ok, YesNo, YesNoCancel }
public enum MessageResult { None, Ok, Yes, No, Cancel }

/// <summary>Alle Dialoge der GUI; die ViewModels kennen nur diese Schnittstelle (testbar, ohne WPF-Fenster).</summary>
public interface IDialogService
{
    void Show(string text, string title, MessageKind kind = MessageKind.Info);
    MessageResult Ask(string text, string title, MessageButtons buttons = MessageButtons.YesNo, MessageKind kind = MessageKind.Question);
    string? Input(string title, string prompt, string defaultValue = "");
    string? OpenFile(string filter, string? title = null, string? initialDirectory = null);
    string[]? OpenFiles(string filter, string? title = null);
    string? SaveFile(string filter, string defaultName, string? initialDirectory = null);
    string? PickFolder(string? title = null);

    bool ShowLanguageDialog(LanguageDialogViewModel vm);
    void ShowInventory(InventoryViewModel vm);
    bool ShowModelSearch(ModelSearchViewModel vm);
    bool ShowImportPackage(ImportPackageViewModel vm);

    /// <summary>Fuehrt eine Aufgabe mit Fortschrittsfenster (Live-Log, Abbrechen) aus; die Oberflaeche bleibt bedienbar im Sinne von "reagiert".</summary>
    Task<T> RunWithProgressAsync<T>(string title, Func<IProgress<string>, CancellationToken, Task<T>> work);
    void SetBusy(bool busy);
}
