using System.Windows;
using WinImager.Gui.Services;
using WinImager.Gui.ViewModels;
using WinImager.Gui.Views;

namespace WinImager.Gui;

public partial class App : Application
{
    // Kompositionswurzel: hier werden die Dienste verdrahtet.
    //  - IConfigService: CoreConfigService (WinImager.Core.ConfigStore / ConfigValidator).
    //  - IDriverService: CoreDriverService (WinImager.Core.Drivers.DriverManager.CreateDefault: CabTools, WMI, Hersteller-Kataloge).
    //  - IImageToolsService: ISO-Erkennung, Inventar (ISO einhaengen, install.wim schreibgeschuetzt mounten) und Sprachquelle ueber WinImager.Core; Standard-Apps-Export (DISM).
    static readonly List<DateTime> _errorTimes = new();
    static bool _errorShowing, _fatalShown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            ErrorLog.Write(args.Exception);
            var now = DateTime.Now;
            _errorTimes.RemoveAll(t => now - t > TimeSpan.FromSeconds(10));
            _errorTimes.Add(now);
            if (_errorTimes.Count > 3)
            {
                // Dauerfehler (z. B. in jedem Zeichentakt): nur einmal melden und sauber beenden statt endlos Fenster zu zeigen.
                if (_fatalShown) return;
                _fatalShown = true;
                MessageBox.Show("Wiederholter Fehler in der Oberfläche, das Programm wird beendet.\n\n" + args.Exception.Message + "\n\nDetails: " + ErrorLog.FilePath, "WinImager ISO Builder", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }
            if (_errorShowing) return;
            _errorShowing = true;
            try { MessageBox.Show("Unerwarteter Fehler:\n\n" + args.Exception.Message + "\n\nDetails: " + ErrorLog.FilePath, "WinImager ISO Builder", MessageBoxButton.OK, MessageBoxImage.Error); }
            finally { _errorShowing = false; }
        };

        var theme = new ThemeService();
        theme.Initialize();

        var dialogs = new WpfDialogService();
        var main = new MainViewModel(new CoreConfigService(), new CoreDriverService(), new ImageToolsService(), dialogs, theme, ParseConfigArg(e.Args));
        var window = new MainWindow { DataContext = main };
        MainWindow = window;
        window.Show();
        _ = main.DetectAtStartAsync();   // nur wenn source.autoDetect eingeschaltet ist
    }

    static string? ParseConfigArg(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if ((args[i] is "--config" or "-c" or "/config") && i + 1 < args.Length) return args[i + 1];
            if (!args[i].StartsWith('-') && !args[i].StartsWith('/')) return args[i];
        }
        return null;
    }
}
