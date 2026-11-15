using System.Text;
using System.Text.RegularExpressions;

namespace WinImager.Core;

public enum LogLevel { Debug = 0, Info = 1, Warn = 2, Error = 3 }

/// <summary>Logging mit Schwärzung von Geheimnissen (Port von Common.ps1). Schreibt build.log und meldet Zeilen an Zuhörer (GUI).</summary>
public sealed class BuildLog
{
    readonly List<string> _secrets = new();
    readonly object _lock = new();
    public string? LogDir { get; private set; }
    public string? LogFile { get; private set; }
    public LogLevel Level { get; set; } = LogLevel.Info;
    public event Action<LogLevel, string>? LineWritten;

    public string Initialize(string logRoot, LogLevel level, string name = "build")
    {
        LogDir = Path.Combine(logRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(LogDir);
        LogFile = Path.Combine(LogDir, name + ".log");
        Level = level;
        return LogDir;
    }

    public void AddSecret(string? value) { if (!string.IsNullOrEmpty(value) && value.Length >= 4 && !_secrets.Contains(value)) _secrets.Add(value); }

    static readonly Regex KeyVal = new(@"\b(password|passwd|pwd|secret|token|apikey|api[-_ ]key|kennwort|passwort)(\s*[=:]\s*)(""[^""]*""|\S+)", RegexOptions.IgnoreCase);
    static readonly Regex UnattendValue = new(@"(<Value>)[A-Za-z0-9+/=]{12,}(</Value>)", RegexOptions.IgnoreCase);
    static readonly Regex LongB64 = new(@"(?<![A-Za-z0-9+/=])[A-Za-z0-9+/]{60,}={0,2}(?![A-Za-z0-9+/=])");

    public string Protect(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var t = text;
        foreach (var s in _secrets) t = t.Replace(s, "***");
        t = KeyVal.Replace(t, "$1$2***");
        t = UnattendValue.Replace(t, "$1***$2");
        t = LongB64.Replace(t, m => Regex.IsMatch(m.Value, "^[0-9A-Fa-f]+$") ? m.Value : "***");
        return t;
    }

    public void Write(string message, LogLevel level = LogLevel.Info)
    {
        if (level < Level) return;
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level.ToString().ToUpperInvariant(),-5}] {Protect(message)}";
        lock (_lock)
        {
            if (LogFile != null) { try { File.AppendAllText(LogFile, line + Environment.NewLine, new UTF8Encoding(true)); } catch { } }
        }
        LineWritten?.Invoke(level, line);
    }
    public void Info(string m) => Write(m);
    public void Warn(string m) => Write(m, LogLevel.Warn);
    public void Error(string m) => Write(m, LogLevel.Error);
    public void Debug(string m) => Write(m, LogLevel.Debug);
}
