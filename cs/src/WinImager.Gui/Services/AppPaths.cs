namespace WinImager.Gui.Services;

/// <summary>Auffinden von Programmordner, Presets und Hilfsprogrammen.</summary>
public static class AppPaths
{
    static string? _root;

    /// <summary>Projektstamm: der naechste uebergeordnete Ordner mit "config", sonst der Programmordner.</summary>
    public static string Root
    {
        get
        {
            if (_root != null) return _root;
            // Installierte Version: Daten unter Dokumente\WinImager (Programmordner ist schreibgeschützt gedacht)
            if (WinImager.Core.InstallLayout.IsInstalled(AppContext.BaseDirectory))
            {
                try { _root = WinImager.Core.InstallLayout.PrepareDataRoot(AppContext.BaseDirectory); return _root; }
                catch { /* Rückfall: Programmordner */ }
            }
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "config")))
                { _root = dir.FullName; return _root; }
                dir = dir.Parent;
            }
            _root = AppContext.BaseDirectory;
            return _root;
        }
    }

    /// <summary>Kleine Zustandsdatei der GUI (zuletzt benutztes Preset), pro Benutzer.</summary>
    public static string StepTimesFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinImager", "step-times.json");
    public static string StateFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinImager", "gui-state.json");
    /// <summary>Temporäre Dateien und Zwischenspeicher des Inventars: lokal, nie im (evtl. synchronisierten) Arbeitsverzeichnis.</summary>
    public static string InventoryDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinImager", "inventory");
    public static string ConfigDir => Path.Combine(Root, "config");

    public static string Resolve(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var p = path.Trim().Replace('/', Path.DirectorySeparatorChar);
        return Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(Root, p));
    }

    public static string UserDataDir
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinImagerIsoBuilder");
            return d;
        }
    }

    /// <summary>WinImagerBuilder.Cli.exe: neben der GUI, in cli\, im Projektstamm oder im Build-Ausgabeordner von WinImager.Cli.</summary>
    public static string? FindCli()
    {
        var names = new[] { "WinImagerBuilder.Cli.exe", "WinImagerBuilder.Cli" };
        var bases = new List<string> { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "cli"), Root, Path.Combine(Root, "cli") };
        foreach (var cfg in new[] { "Debug", "Release" })   // Debug zuerst: während der Entwicklung ist das der frischeste Build
            bases.Add(Path.Combine(Root, "cs", "src", "WinImager.Cli", "bin", cfg, "net8.0"));
        foreach (var b in bases)
            foreach (var n in names)
            {
                var p = Path.Combine(b, n);
                if (File.Exists(p)) return p;
            }
        return null;
    }

    public static bool IsAdministrator()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }
}
