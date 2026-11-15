using System.Text.RegularExpressions;
using Xunit;

namespace WinImager.Tests;

/// <summary>Prueft die XAML-Dateien der Oberflaeche auf Fehler, die erst zur Laufzeit unter Windows auffallen wuerden.</summary>
public class GuiXamlTests
{
    static IEnumerable<string> XamlFiles()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "src", "WinImager.Gui"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return Directory.GetFiles(Path.Combine(dir!, "src", "WinImager.Gui"), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void Verwendete_Assets_existieren_und_sind_als_Resource_eingebunden()
    {
        // Fehlt eine Datei oder ist sie keine Resource, wirft WPF beim Laden des Fensters (Icon/Image) eine Ausnahme.
        var gui = Path.GetDirectoryName(XamlFiles().First(f => f.EndsWith("MainWindow.xaml")))!;
        var proj = File.ReadAllText(Path.Combine(gui, "WinImager.Gui.csproj"));
        var bad = new List<string>();
        foreach (var f in XamlFiles())
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"""/Assets/([^""]+)"""))
            {
                var name = m.Groups[1].Value;
                if (!File.Exists(Path.Combine(gui, "Assets", name))) bad.Add("fehlt: " + name);
                if (!proj.Contains(@"<Resource Include=""Assets\" + name + @"""")) bad.Add("keine Resource: " + name);
            }
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
    }

    [Fact]
    public void ProgressBar_Value_ist_nie_TwoWay_gebunden()
    {
        // ProgressBar.Value bindet standardmaessig in beide Richtungen: bei schreibgeschuetzter Quelle wirft WPF beim Anzeigen eine Ausnahme.
        var bad = new List<string>();
        foreach (var f in XamlFiles())
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"<ProgressBar\b[^>]*>", RegexOptions.Singleline))
                if (Regex.IsMatch(m.Value, @"\bValue=""\{Binding") && !m.Value.Contains("Mode=OneWay"))
                    bad.Add(Path.GetFileName(f) + ": " + m.Value.Substring(0, Math.Min(90, m.Value.Length)));
        Assert.True(bad.Count == 0, "ProgressBar.Value ohne Mode=OneWay: " + string.Join(" | ", bad));
    }

    [Fact]
    public void ComboBoxColumn_nutzt_keinen_TextBlock_Style()
    {
        // DataGridComboBoxColumn erzeugt ein ComboBox-Element; ein TextBlock-Style fuehrt zur Laufzeit zu InvalidOperationException.
        var dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "src", "WinImager.Gui"))) dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "src", "WinImager.Gui", "Views", "GridEditor.xaml.cs"));
        var m = Regex.Match(code, @"new DataGridComboBoxColumn\s*\{.*?\};", RegexOptions.Singleline);
        Assert.True(m.Success);
        Assert.DoesNotContain("textStyle", m.Value);
    }
}
