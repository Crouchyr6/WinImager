using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace WinImager.Gui.Services;

/// <summary>Zustand aus progress.json im Log-Ordner: {step,total,name,status}.</summary>
public sealed record ProgressInfo(int Step, int Total, string Name, string Status);

public sealed record BuildRequest(string CliPath, IReadOnlyList<string> Arguments, string LogRoot, string WorkDir);

/// <summary>Startet WinImagerBuilder.Cli.exe als Prozess, liest Fortschritt (progress.json) und Log (build.log) im Sekundentakt
/// und meldet beides an die Oberflaeche. Abbruch ueber abort.flag im Arbeitsverzeichnis, beim zweiten Mal hart.
/// Die Ereignisse kommen im UI-Thread an. Es werden keine Zugangsdaten verarbeitet; das Log ist bereits vom Core geschwaerzt.</summary>
public sealed class BuildRunner
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    Process? _proc;
    Process? _recovery;          // Aufraeumlauf (CLI --recover) nach hartem Abbruch
    readonly System.Collections.Concurrent.ConcurrentQueue<string> _recoveryLines = new();
    BuildRequest? _req;
    int? _buildExitCode;
    DateTime _start;
    string? _logRoot, _logDir, _logFile, _abortFile;
    long _logPos;
    int _abortClicks;
    string _lastProgress = "";

    public BuildRunner() { _timer.Tick += (_, _) => Poll(); }

    /// <summary>Laeuft der Build oder (nach hartem Abbruch) noch das Aufraeumen? Solange darf kein neuer Lauf starten.</summary>
    public bool IsRunning => _proc is { HasExited: false } || _recovery is { HasExited: false } || (_proc != null && _timer.IsEnabled);
    public string? LogDirectory => _logDir;
    public int AbortRequests => _abortClicks;

    public event Action<string>? LogAppended;
    public event Action<ProgressInfo>? ProgressChanged;
    public event Action<int>? Exited;

    public void Start(BuildRequest req)
    {
        if (IsRunning) throw new InvalidOperationException("Es läuft bereits ein Vorgang.");
        Directory.CreateDirectory(req.WorkDir);
        _start = DateTime.Now; _logRoot = req.LogRoot; _logDir = null; _logFile = null; _logPos = 0; _abortClicks = 0; _lastProgress = "";
        _req = req; _recovery = null; _buildExitCode = null;
        while (_recoveryLines.TryDequeue(out _)) { }
        _abortFile = Path.Combine(req.WorkDir, "abort.flag");
        try { File.Delete(_abortFile); } catch { }   // alte Abbruchmarke eines frueheren Laufs

        var psi = new ProcessStartInfo(req.CliPath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppPaths.Root };
        foreach (var a in req.Arguments) psi.ArgumentList.Add(a);
        _proc = Process.Start(psi) ?? throw new InvalidOperationException("Der Prozess konnte nicht gestartet werden.");
        _timer.Start();
    }

    /// <summary>Erster Aufruf: sauberer Abbruch nach dem aktuellen Schritt. Zweiter: Prozessbaum beenden und danach aufraeumen
    /// (CLI --recover: eingehaengte Images verwerfen, ISOs aushaengen, Registry-Hives entladen). Exited kommt erst nach dem Aufraeumen.</summary>
    public string RequestAbort()
    {
        if (!IsRunning || _recovery != null) return "";
        _abortClicks++;
        if (_abortClicks == 1)
        {
            try { File.WriteAllText(_abortFile!, ""); } catch (Exception ex) { return "Abbruchmarke konnte nicht angelegt werden: " + ex.Message; }
            return "Abbruch nach dem aktuellen Schritt angefordert. Erneut klicken erzwingt den Abbruch sofort.";
        }
        try { _proc!.Kill(true); _proc.WaitForExit(15000); } catch { }
        try
        {
            _recovery = StartRecovery(_req!);
            return "Build hart abgebrochen; eingehängte Images und ISOs werden jetzt aufgeräumt (bitte warten).";
        }
        catch (Exception ex)
        {
            return "Build hart abgebrochen. Aufräumen konnte nicht starten (" + ex.Message + "): vor dem nächsten Build als Administrator "
                 + "\"WinImagerBuilder.Cli --recover\" ausführen oder den Rechner neu starten.";
        }
    }

    /// <summary>Startet die CLI mit --recover und derselben Konfiguration; die Ausgabe erscheint im Log der Oberflaeche.</summary>
    Process StartRecovery(BuildRequest req)
    {
        var psi = new ProcessStartInfo(req.CliPath)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppPaths.Root,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in RecoveryArguments(req.Arguments)) psi.ArgumentList.Add(a);
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        void Line(string? l) { if (!string.IsNullOrEmpty(l)) _recoveryLines.Enqueue(l); }   // Ausgabe kommt aus einem Hintergrund-Thread; Poll gibt sie im UI-Thread weiter
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        if (!p.Start()) throw new InvalidOperationException("Prozess nicht gestartet.");
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        return p;
    }

    /// <summary>Argumente fuer den Aufraeumlauf: nur --config des Builds plus --recover (rein, testbar).</summary>
    public static IReadOnlyList<string> RecoveryArguments(IReadOnlyList<string> buildArguments)
    {
        var a = new List<string>();
        for (int i = 0; i < buildArguments.Count - 1; i++)
            if (buildArguments[i] is "--config" or "-c") { a.Add("--config"); a.Add(buildArguments[i + 1]); break; }
        a.Add("--recover");
        return a;
    }

    void Poll()
    {
        if (_buildExitCode == null) { try { FindLog(); ReadLog(); ReadProgress(); } catch { /* naechster Takt */ } }
        if (_proc == null || !_proc.HasExited) return;
        if (_buildExitCode == null)
        {
            try { FindLog(); ReadLog(); ReadProgress(); } catch { }
            _buildExitCode = _proc.ExitCode;
        }
        DrainRecoveryLines();
        if (_recovery is { HasExited: false }) return;   // erst melden, wenn das Aufraeumen fertig ist
        _timer.Stop();
        if (_recovery != null)
        {
            try { _recovery.WaitForExit(); } catch { }   // ausstehende Ausgabezeilen abholen
            DrainRecoveryLines();
            var rc = _recovery.ExitCode;
            LogAppended?.Invoke(rc == 0 ? "[Aufräumen] abgeschlossen." + Environment.NewLine
                : $"[Aufräumen] unvollständig (Exit {rc}) - Rechner neu starten oder als Administrator \"WinImagerBuilder.Cli --recover\" ausführen." + Environment.NewLine);
            _recovery.Dispose(); _recovery = null;
        }
        try { if (_abortFile != null) File.Delete(_abortFile); } catch { }
        Exited?.Invoke(_buildExitCode.Value);
    }

    void DrainRecoveryLines()
    {
        var sb = new StringBuilder();
        while (_recoveryLines.TryDequeue(out var l)) sb.Append("[Aufräumen] ").Append(l).Append(Environment.NewLine);
        if (sb.Length > 0) LogAppended?.Invoke(sb.ToString());
    }

    void FindLog()
    {
        if (_logDir != null || _logRoot == null || !Directory.Exists(_logRoot)) return;
        var d = new DirectoryInfo(_logRoot).EnumerateDirectories()
            .Where(x => x.CreationTime >= _start.AddSeconds(-5))
            .OrderByDescending(x => x.Name)
            .FirstOrDefault(x => File.Exists(Path.Combine(x.FullName, "build.log")) || File.Exists(Path.Combine(x.FullName, "progress.json")));
        if (d == null) return;
        _logDir = d.FullName; _logFile = Path.Combine(d.FullName, "build.log");
    }

    void ReadLog()
    {
        if (_logFile == null || !File.Exists(_logFile)) return;
        using var fs = new FileStream(_logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length <= _logPos) return;
        fs.Seek(_logPos, SeekOrigin.Begin);
        var buf = new byte[fs.Length - _logPos];
        int n = fs.Read(buf, 0, buf.Length);
        int last = Array.LastIndexOf(buf, (byte)'\n', n - 1);
        if (last < 0) return;                                  // nur ganze Zeilen uebernehmen
        var text = Encoding.UTF8.GetString(buf, 0, last + 1);
        if (_logPos == 0) text = text.TrimStart('﻿');
        _logPos += last + 1;
        if (text.Length > 0) LogAppended?.Invoke(text);
    }

    void ReadProgress()
    {
        if (_logDir == null) return;
        var pj = Path.Combine(_logDir, "progress.json");
        if (!File.Exists(pj)) return;
        string json;
        using (var fs = new FileStream(pj, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var sr = new StreamReader(fs, Encoding.UTF8)) json = sr.ReadToEnd();
        if (json == _lastProgress || string.IsNullOrWhiteSpace(json)) return;
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        _lastProgress = json;
        int Int(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
        string Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        ProgressChanged?.Invoke(new ProgressInfo(Int("step"), Int("total"), Str("name"), Str("status")));
    }
}
