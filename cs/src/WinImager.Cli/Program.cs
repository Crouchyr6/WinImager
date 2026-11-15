using WinImager.Core;

namespace WinImager.Cli;

/// <summary>Kommandozeile des WinImager ISO Builders (Port von Build-WinImagerIso.ps1).
/// Exitcodes: 0 = ok, 1 = Build fehlgeschlagen, 2 = Konfiguration/Aufruf ungueltig, 3 = ISO erstellt, aber Smoke-Test durchgefallen.</summary>
public static class Program
{
    const string Usage = """
        WinImager ISO Builder
        Aufruf: WinImagerBuilder.Cli [--config <Pfad>] [--check-only] [--skip-catalog] [--keep-work] [--smoke-test] [--no-smoke-test]

          --config <Pfad>   JSON-Konfiguration (Standard: config/build.config.json)
          --check-only      nur Konfiguration und Voraussetzungen pruefen
          --skip-catalog    Katalog-Download ueberspringen (nur manuell abgelegte Updates)
          --keep-work       Arbeitsverzeichnis (Medienkopie) nach dem Build behalten
          --smoke-test      nach dem Build automatisch in Hyper-V testen (ueberschreibt smokeTest.enabled)
          --no-smoke-test   Smoke-Test ueberspringen (ueberschreibt smokeTest.enabled)

        Exitcodes: 0 = ok, 1 = Build fehlgeschlagen, 2 = Konfiguration ungueltig, 3 = ISO erstellt, aber Smoke-Test durchgefallen
        (bzw. bei smokeTest.required nicht ausgefuehrt) - ISO dann nicht einsetzen.
        """;

    public static int Main(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* Konsole ohne Kodierungswechsel */ }
        var root = FindRoot();
        ConfigStore.ProjectRoot = root;
        string? config = null;
        bool check = false, skipCatalog = false, keepWork = false, smoke = false, noSmoke = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--config" or "-c":
                    if (i + 1 >= args.Length) return Fail("--config erwartet einen Pfad.");
                    config = args[++i]; break;
                case "--check-only": check = true; break;
                case "--skip-catalog": skipCatalog = true; break;
                case "--keep-work": keepWork = true; break;
                case "--smoke-test": smoke = true; break;
                case "--no-smoke-test": noSmoke = true; break;
                case "-h" or "--help" or "-?": Console.WriteLine(Usage); return 0;
                default: return Fail($"Unbekanntes Argument: {args[i]}");
            }
        }
        config = Path.GetFullPath(config ?? Path.Combine(root, "config", "build.config.json"));

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var log = new BuildLog();
        log.LineWritten += Print;
        var orch = new BuildOrchestrator(new BuildOptions(config, check, skipCatalog, keepWork, smoke, noSmoke), root, log,
            (cfg, ct) => DefaultBuildWiring.Create(log, cfg, root, ct), (m, l) => Print(l, m));
        return orch.Run(cts.Token);
    }

    static int Fail(string message)
    {
        Print(LogLevel.Error, message);
        Console.Error.WriteLine(Usage);
        return 2;
    }

    static readonly object ConsoleLock = new();

    static void Print(LogLevel level, string line)
    {
        lock (ConsoleLock)
        {
            var old = Console.ForegroundColor;
            switch (level)
            {
                case LogLevel.Error: Console.ForegroundColor = ConsoleColor.Red; break;
                case LogLevel.Warn: Console.ForegroundColor = ConsoleColor.Yellow; break;
                case LogLevel.Debug: Console.ForegroundColor = ConsoleColor.DarkGray; break;
            }
            Console.WriteLine(line);
            Console.ForegroundColor = old;
        }
    }

    /// <summary>Projektwurzel: erster Ordner (von der Programmdatei bzw. dem Arbeitsverzeichnis nach oben), der config/build.config.example.json enthaelt.</summary>
    static string FindRoot()
    {
        if (InstallLayout.IsInstalled(AppContext.BaseDirectory))
        {
            try { return InstallLayout.PrepareDataRoot(AppContext.BaseDirectory); }
            catch (Exception ex) { Console.Error.WriteLine("Datenordner konnte nicht vorbereitet werden: " + ex.Message); }
        }
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "config", "build.config.example.json"))) return d.FullName;
        return Directory.GetCurrentDirectory();
    }
}
