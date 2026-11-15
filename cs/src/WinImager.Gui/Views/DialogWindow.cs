using System.Windows;
using System.Windows.Input;
using WinImager.Gui.Services;

namespace WinImager.Gui.Views;

/// <summary>Basis aller Dialoge: zentriert ueber dem Hauptfenster, Titelleiste passend zum Theme, Esc schliesst.</summary>
public class DialogWindow : Window
{
    public DialogWindow()
    {
        SetResourceReference(StyleProperty, typeof(Window));   // implizite Styles gelten nicht fuer abgeleitete Fenstertypen
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SourceInitialized += (_, _) => TitleBar.Apply(this);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled) { e.Handled = true; OnEscape(); }
        };
    }

    protected virtual void OnEscape() { try { DialogResult = false; } catch (InvalidOperationException) { Close(); } }
}
