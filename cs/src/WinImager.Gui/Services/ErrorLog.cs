using System.Text;

namespace WinImager.Gui.Services;

/// <summary>Schreibt Oberflaechenfehler samt Stapelspur nach logs\gui-error.log (neben dem Programm), damit Fehler nachvollziehbar sind.</summary>
public static class ErrorLog
{
    static readonly object Gate = new();

    public static string FilePath
    {
        get
        {
            try { return Path.Combine(AppPaths.Resolve("logs"), "gui-error.log"); }
            catch { return Path.Combine(Path.GetTempPath(), "WinImager-gui-error.log"); }
        }
    }

    public static void Write(string text)
    {
        try
        {
            var f = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            lock (Gate) File.AppendAllText(f, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}", new UTF8Encoding(false));
        }
        catch { }
    }

    public static void Write(Exception ex) => Write(ex.ToString());
}
