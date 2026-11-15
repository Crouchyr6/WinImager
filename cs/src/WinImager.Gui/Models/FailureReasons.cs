using System.Text.RegularExpressions;

namespace WinImager.Gui.Models;

/// <summary>Zieht aus dem Build-Log die konkreten Fehlergründe, damit sie direkt im Fehlerfenster stehen.</summary>
public static class FailureReasons
{
    static readonly Regex Line = new(@"^\S+\s+\S+\s+\[ERROR\s*\]\s*(?:\[Fail\]\s*)?(.+)$", RegexOptions.Compiled);

    public static IReadOnlyList<string> Extract(string log, int max = 8)
    {
        var all = new List<string>();
        foreach (var raw in log.Split('\n'))
        {
            var m = Line.Match(raw.TrimEnd('\r'));
            if (!m.Success) continue;
            var t = m.Groups[1].Value.Trim();
            if (t.Length > 0 && !all.Contains(t)) all.Add(t);
        }
        // Sammelzeilen ("Schritt ... fehlgeschlagen", "BUILD FEHLGESCHLAGEN") nur zeigen, wenn nichts Genaueres da ist.
        var detail = all.Where(t => !t.StartsWith("Schritt '") && !t.StartsWith("BUILD FEHLGESCHLAGEN")).ToList();
        var list = detail.Count > 0 ? detail : all;
        return list.Take(max).ToList();
    }

    public static string Append(string text, string log)
    {
        var r = Extract(log);
        return r.Count == 0 ? text : text + "\n\nGründe:\n• " + string.Join("\n• ", r);
    }
}
