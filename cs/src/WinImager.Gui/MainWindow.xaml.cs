using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using WinImager.Gui.Services;
using WinImager.Gui.ViewModels;

namespace WinImager.Gui;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        SetResourceReference(StyleProperty, typeof(Window));   // implizite Styles gelten nicht fuer abgeleitete Fenstertypen
        InitializeComponent();
        // Einmal nach dem ersten Anzeigen still nach einer neueren Version suchen
        ContentRendered += async (_, _) => { if (DataContext is MainViewModel vm) await vm.CheckForUpdatesAsync(false); };
    }

    void Window_SourceInitialized(object? sender, EventArgs e) => TitleBar.Apply(this);

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (DataContext is MainViewModel vm && !vm.CanClose()) e.Cancel = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Strg+F: Fokus ins Suchfeld
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; return;
        }
        base.OnPreviewKeyDown(e);
    }
}
