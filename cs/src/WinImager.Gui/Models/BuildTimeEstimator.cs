using System.Text.Json;

namespace WinImager.Gui.Models;

/// <summary>
/// Schätzt die Restzeit eines Builds aus den gemessenen Schrittdauern früherer Läufe (gespeichert neben dem GUI-Zustand).
/// Ohne Messwerte gelten Startwerte aus einem echten Build (Windows 11, rund 64 Minuten).
/// </summary>
public sealed class BuildTimeEstimator
{
    // Sekunden je Schritt (1-basiert) aus einem echten Lauf; unbekannte Schritte: Mittelwert der übrigen Zeit.
    static readonly Dictionary<int, double> Defaults = new()
    {
        [1] = 10, [2] = 80, [3] = 65, [4] = 460, [5] = 95, [6] = 20, [7] = 85, [8] = 900,
    };
    const double DefaultOther = 230;

    readonly string _file;
    readonly Dictionary<int, double> _measured = new();

    public BuildTimeEstimator(string file)
    {
        _file = file;
        try
        {
            if (!File.Exists(file)) return;
            var d = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(file));
            if (d != null) foreach (var (k, v) in d) if (int.TryParse(k, out var i) && v > 0) _measured[i] = v;
        }
        catch { /* Schätzung ist Komfort: defekte Datei ignorieren */ }
    }

    public double Expected(int step) => _measured.TryGetValue(step, out var v) ? v : Defaults.TryGetValue(step, out var d) ? d : DefaultOther;

    /// <summary>Restzeit in Sekunden: Rest des laufenden Schritts (mindestens 10 %) plus alle folgenden Schritte.</summary>
    public double Remaining(int currentStep, int total, double elapsedInCurrent)
    {
        if (total <= 0 || currentStep < 1) return 0;
        var exp = Expected(currentStep);
        var rest = Math.Max(exp * 0.1, exp - elapsedInCurrent);
        for (var i = currentStep + 1; i <= total; i++) rest += Expected(i);
        return rest;
    }

    /// <summary>Übernimmt eine gemessene Dauer (gleitender Mittelwert, damit Ausreißer nicht alles verschieben).</summary>
    public void Record(int step, double seconds)
    {
        if (step < 1 || seconds <= 0) return;
        _measured[step] = _measured.TryGetValue(step, out var old) ? (old + seconds) / 2 : seconds;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(_measured.ToDictionary(k => k.Key.ToString(), k => Math.Round(k.Value))));
        }
        catch { }
    }

    public static string Format(double seconds)
    {
        if (seconds < 60) return "unter 1 Minute";
        var m = (int)Math.Round(seconds / 60);
        return m < 60 ? $"ca. {m} min" : $"ca. {m / 60} h {m % 60:00} min";
    }
}
