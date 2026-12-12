using WinImager.Core;

namespace WinImager.Cli;

/// <summary>Kommandozeile des WinImager ISO Builders.
/// Exitcodes: 0 = ok, 1 = Build fehlgeschlagen, 2 = Konfiguration/Aufruf ungueltig, 3 = ISO erstellt, aber Smoke-Test durchgefallen.</summary>
public static class Program
{
    const string Usage = """
        WinImager ISO Builder
        Aufruf: WinImagerBuilder.Cli [--config <Pfad>] [--check-only] [--skip-catalog] [--keep-work] [--smoke-test] [--no-smoke-test]
                WinImagerBuilder.Cli [--config <Pfad>] --recover
                WinImagerBuilder.Cli --list-usb
                WinImagerBuilder.Cli --write-usb <Datentraeger-Nr> --iso <Pfad> [--yes]

          --config <Pfad>   JSON-Konfiguration (Standard: config/build.config.json)
          --check-only      nur Konfiguration und Voraussetzungen pruefen
          --skip-catalog    Katalog-Download ueberspringen (nur manuell abgelegte Updates)
          --keep-work       Arbeitsverzeichnis (Medienkopie) nach dem Build behalten
          --smoke-test      nach dem Build automatisch in Hyper-V testen (ueberschreibt smokeTest.enabled)
          --no-smoke-test   Smoke-Test ueberspringen (ueberschreibt smokeTest.enabled)
          --recover         nur aufraeumen nach einem hart abgebrochenen Build (eingehaengte Images und ISOs, Registry-Hives)
          --list-usb        USB-Sticks auflisten, die beschrieben werden duerfen
          --write-usb <Nr>  ISO bootfaehig auf den USB-Stick mit dieser Datentraeger-Nummer schreiben (ALLE DATEN DARAUF GEHEN VERLOREN)
          --iso <Pfad>      ISO fuer --write-usb
          --yes             Rueckfrage bei --write-usb ueberspringen (fuer Skripte)

        Exitcodes: 0 = ok, 1 = Build fehlgeschlagen, 2 = Konfiguration ungueltig, 3 = ISO erstellt, aber Smoke-Test durchgefallen
        (bzw. bei smokeTest.required nicht ausgefuehrt) - ISO dann nicht einsetzen.
        USB: 0 = Stick fertig, 1 = fehlgeschlagen oder abgebrochen, 2 = Aufruf ungueltig / keine Adminrechte.
        """;

    public static int Main(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* Konsole ohne Kodierungswechsel */ }
        var root = FindRoot();
        ConfigStore.ProjectRoot = root;
        string? config = null;
        bool check = false, skipCatalog = false, keepWork = false, smoke = false, noSmoke = false, listUsb = false, yes = false, recover = false;
        int? usbDisk = null; string? usbIso = null;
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
                case "--recover": recover = true; break;
                case "--list-usb": listUsb = true; break;
                case "--yes" or "-y": yes = true; break;
                case "--write-usb":
                    if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out var nr)) return Fail("--write-usb erwartet eine Datentraeger-Nummer (siehe --list-usb).");
                    usbDisk = nr; i++; break;
                case "--iso":
                    if (i + 1 >= args.Length) return Fail("--iso erwartet einen Pfad.");
                    usbIso = args[++i]; break;
                case "-h" or "--help" or "-?": Console.WriteLine(Usage); return 0;
                default: return Fail($"Unbekanntes Argument: {args[i]}");
            }
        }
        if (listUsb || usbDisk.HasValue) return RunUsb(listUsb, usbDisk, usbIso, yes);
        if (usbIso != null || yes) return Fail("--iso und --yes gelten nur zusammen mit --write-usb.");
        if (recover && (check || skipCatalog || keepWork || smoke || noSmoke)) return Fail("--recover laesst sich nur mit --config kombinieren.");
        config = Path.GetFullPath(config ?? Path.Combine(root, "config", "build.config.json"));

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var log = new BuildLog();
        log.LineWritten += Print;
        var orch = new BuildOrchestrator(new BuildOptions(config, check, skipCatalog, keepWork, smoke, noSmoke, recover), root, log,
            (cfg, ct) => DefaultBuildWiring.Create(log, cfg, root, ct), (m, l) => Print(l, m));
        return orch.Run(cts.Token);
    }

    /// <summary>USB-Sticks auflisten bzw. eine ISO bootfaehig auf einen Stick schreiben.</summary>
    static int RunUsb(bool list, int? diskNumber, string? iso, bool yes)
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        var log = new BuildLog();
        log.LineWritten += Print;
        if (!IsAdministrator()) { Print(LogLevel.Error, "Fuer USB-Sticks braucht es Administratorrechte: Konsole als Administrator starten."); return 2; }
        UsbWriter? writer = null;
        try
        {
            writer = new UsbWriter(log, new ProcessRunner(log));
            var disks = writer.ListDisks();
            if (list)
            {
                var ok = UsbWriter.Eligible(disks);
                if (ok.Count == 0) Console.WriteLine("Kein passender USB-Stick gefunden (mindestens 8 GB, Anschluss USB).");
                foreach (var d in ok) Console.WriteLine($"{d.Display} - enthaelt: {d.ContentText}");
                foreach (var d in disks.Where(d => d.BusType.Equals("USB", StringComparison.OrdinalIgnoreCase) && !UsbWriter.IsEligible(d, out _)))
                {
                    UsbWriter.IsEligible(d, out var why);
                    Console.WriteLine($"{d.Display} - nicht verwendbar: {why}");
                }
                if (!diskNumber.HasValue) return 0;
            }
            if (string.IsNullOrWhiteSpace(iso)) return Fail("--write-usb braucht --iso <Pfad>.");
            iso = Path.GetFullPath(iso);
            var disk = disks.FirstOrDefault(d => d.Number == diskNumber) ?? throw new InvalidOperationException($"Datentraeger {diskNumber} nicht gefunden (siehe --list-usb).");
            if (!UsbWriter.IsEligible(disk, out var reason)) return Fail($"{disk.Display} wird nicht beschrieben: {reason}.");
            if (UsbWriter.IsoOnDisk(disk, iso)) return Fail("Die ISO liegt auf genau diesem USB-Stick und wuerde beim Loeschen zerstoert. Die ISO zuerst auf die Festplatte kopieren.");
            if (yes && disk.NeedsExtraConfirm) return Fail($"{disk.Display} ist groesser als ein typischer Stick oder enthaelt Daten ({disk.ContentText}). --yes ist dafuer gesperrt; bitte ohne --yes interaktiv bestaetigen.");
            if (!yes)
            {
                Console.WriteLine($"ACHTUNG: Alle Daten auf {disk.Display} werden geloescht.");
                Console.WriteLine($"Enthaelt: {disk.ContentText}");
                Console.Write($"Zum Bestaetigen die Datentraeger-Nummer ({disk.Number}) eingeben: ");
                if ((Console.ReadLine() ?? "").Trim() != disk.Number.ToString()) { Print(LogLevel.Warn, "Abgebrochen, nichts geaendert."); return 1; }
            }
            writer.Write(disk, iso, cts.Token);
            return 0;
        }
        catch (Exception ex)
        {
            var erased = writer?.DiskErased == true;
            Print(LogLevel.Error, ex is OperationCanceledException
                ? (erased ? "Abgebrochen. Der Stick ist unvollstaendig und muss neu beschrieben werden." : "Abgebrochen, der Stick wurde nicht veraendert.")
                : ex.Message);
            return 1;
        }
    }

    static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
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
