using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WinImager.Core;

public sealed record ProcResult(int ExitCode, string[] Output);

/// <summary>Ausführen externer Programme (Schnittstelle für Tests, umgesetzt von <see cref="ProcessRunner"/>).</summary>
public interface IProcessExec
{
    ProcResult Run(string file, IEnumerable<string> args, int[]? allowed = null, string? activity = null, bool noLogOutput = false, CancellationToken ct = default);
}

/// <summary>Aufruf externer Programme (DISM, oscdimg, expand ...) mit Streaming ins Log.</summary>
public sealed class ProcessRunner : IProcessExec
{
    readonly BuildLog _log;
    public ProcessRunner(BuildLog log) { _log = log; }

    public static string Quote(string v)
    {
        if (!Regex.IsMatch(v, "[\\s\"]")) return v;
        var s = Regex.Replace(v, @"(\\+)$", "$1$1");
        return "\"" + s.Replace("\"", "\\\"") + "\"";
    }
    public static string Option(string name, string value) => $"{name}:{Quote(value)}";

    static readonly Regex Progress = new(@"^\s*\[[= ]*\s*[\d.,]+%\s*[= ]*\]\s*$");

    public ProcResult Run(string file, IEnumerable<string> args, int[]? allowed = null, string? activity = null, bool noLogOutput = false, CancellationToken ct = default)
    {
        allowed ??= new[] { 0 };
        activity ??= Path.GetFileName(file);
        var argLine = string.Join(' ', args);
        _log.Debug($"> {Path.GetFileName(file)} {argLine}");
        var psi = new ProcessStartInfo(file, argLine) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        using var p = new Process { StartInfo = psi };
        p.Start();
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var errTask = p.StandardError.ReadToEndAsync();
        var output = new List<string>();
        string? line;
        while ((line = p.StandardOutput.ReadLine()) != null)
        {
            output.Add(line);
            if (Progress.IsMatch(line)) continue;
            if (!noLogOutput && line.Trim().Length > 0) _log.Info("  | " + line.TrimEnd());
        }
        p.WaitForExit();
        var stderr = errTask.Result;
        if (!string.IsNullOrWhiteSpace(stderr) && !noLogOutput)
            foreach (var l in stderr.Split('\n')) if (l.Trim().Length > 0) _log.Warn("  ! " + l.TrimEnd());
        ct.ThrowIfCancellationRequested();   // abgebrochen (Prozess beendet): als Abbruch melden, nicht als "fehlgeschlagen (Exit -1)"
        if (!allowed.Contains(p.ExitCode))
        {
            var tail = string.Join(" / ", output.Where(o => o.Trim().Length > 0).TakeLast(8));
            var errTail = string.Join(" / ", stderr.Split('\n').Where(o => o.Trim().Length > 0).TakeLast(4));
            if (errTail.Length > 0) tail += " / Fehlerausgabe: " + errTail;
            throw new InvalidOperationException($"{activity} fehlgeschlagen (Exit {p.ExitCode}). Letzte Ausgabe: {_log.Protect(tail)}");
        }
        return new ProcResult(p.ExitCode, output.ToArray());
    }
}
