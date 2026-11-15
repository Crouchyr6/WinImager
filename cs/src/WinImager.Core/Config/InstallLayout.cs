namespace WinImager.Core;

/// <summary>
/// Installierte Version (Installer legt "installed.flag" neben die Exe): Programmordner unter C:\Programme bleibt unverändert,
/// Arbeitsdaten (work, logs, output, input, eigene Presets) liegen unter Dokumente\WinImager. Die mitgelieferten Skripte
/// und Vorlagen werden dorthin gespiegelt, damit alle relativen Pfade wie in der portablen Version funktionieren.
/// Portable Version (ZIP, ohne Flag): alles bleibt neben der Exe.
/// </summary>
public static class InstallLayout
{
    public const string FlagFile = "installed.flag";
    const string StampFile = ".programmstand";

    public static bool IsInstalled(string programDir) => File.Exists(Path.Combine(programDir, FlagFile));

    public static string DefaultDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WinImager");

    /// <summary>Liefert den Datenordner der installierten Version und spiegelt bei neuem Programmstand die Ressourcen dorthin.</summary>
    public static string PrepareDataRoot(string programDir, string? dataRoot = null)
    {
        var data = dataRoot ?? DefaultDataRoot;
        Directory.CreateDirectory(data);
        foreach (var d in new[] { "work", "logs", "output", "config", Path.Combine("input", "iso"), Path.Combine("input", "drivers"), Path.Combine("input", "updates"), Path.Combine("input", "langpack") })
            Directory.CreateDirectory(Path.Combine(data, d));

        var stamp = Stamp(programDir);
        var stampPath = Path.Combine(data, StampFile);
        var current = File.Exists(stampPath) ? SafeRead(stampPath) : "";
        if (current == stamp) return data;

        // Skripte/Vorlagen gehören zum Programm: immer mit dem neuen Stand überschreiben.
        foreach (var dir in new[] { "src", "tests" })
        {
            var src = Path.Combine(programDir, dir);
            if (Directory.Exists(src)) CopyTree(src, Path.Combine(data, dir), overwrite: true);
        }
        // Konfiguration: Schema und Beispiel aktualisieren, eigene Presets nie überschreiben.
        var cfgSrc = Path.Combine(programDir, "config");
        if (Directory.Exists(cfgSrc))
            foreach (var f in Directory.EnumerateFiles(cfgSrc))
            {
                var name = Path.GetFileName(f);
                var dest = Path.Combine(data, "config", name);
                var shipped = name is "config.schema.json" or "build.config.example.json";
                if (shipped || !File.Exists(dest)) File.Copy(f, dest, true);
            }
        File.WriteAllText(stampPath, stamp);
        return data;
    }

    static string Stamp(string programDir)
    {
        var exe = Directory.EnumerateFiles(programDir, "WinImagerBuilder*.exe").OrderBy(f => f).FirstOrDefault();
        var v = typeof(InstallLayout).Assembly.GetName().Version?.ToString() ?? "?";
        return exe == null ? v : v + "|" + File.GetLastWriteTimeUtc(exe).Ticks;
    }

    static string SafeRead(string p) { try { return File.ReadAllText(p).Trim(); } catch { return ""; } }

    static void CopyTree(string src, string dst, bool overwrite)
    {
        Directory.CreateDirectory(dst);
        foreach (var d in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, d)));
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var t = Path.Combine(dst, Path.GetRelativePath(src, f));
            if (overwrite || !File.Exists(t)) File.Copy(f, t, true);
        }
    }
}
