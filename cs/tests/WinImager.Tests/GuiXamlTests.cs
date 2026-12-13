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

    static string GuiDir()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "src", "WinImager.Gui"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return Path.Combine(dir!, "src", "WinImager.Gui");
    }

    static IEnumerable<string> Sources(string pattern) =>
        Directory.GetFiles(GuiDir(), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar));

    [Fact]
    public void Alle_verwendeten_Symbole_sind_in_IconData_vorhanden()
    {
        // Ein unbekannter Symbolname zeichnet nichts (leere Stelle in der Oberflaeche) und faellt sonst nirgends auf.
        var used = new SortedDictionary<string, string>();
        void Add(string name, string where) { if (!used.ContainsKey(name)) used[name] = where; }

        foreach (var f in Sources("*.xaml"))
        {
            var text = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(text, @"\bKind=""([A-Za-z0-9]+)""")) Add(m.Groups[1].Value, Path.GetFileName(f));
            foreach (Match m in Regex.Matches(text, @"Property=""Kind""\s+Value=""([A-Za-z0-9]+)""")) Add(m.Groups[1].Value, Path.GetFileName(f));
        }
        foreach (var page in WinImager.Gui.Models.GuiModel.Pages)
        {
            Add(page.Icon, "GuiModel:" + page.Id);
            foreach (var c in page.Cards ?? Array.Empty<WinImager.Gui.Models.GuiCard>()) Add(c.Icon, "GuiModel:" + page.Id + "/" + c.Title);
        }
        foreach (var f in Sources("*.cs"))
        {
            var text = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(text, @"new ActionViewModel\(""[^""]*"",\s*""([A-Za-z0-9]+)""")) Add(m.Groups[1].Value, Path.GetFileName(f));
            foreach (Match m in Regex.Matches(text, @"(?:BrowseIcon|ChevronIcon)\s*=>[^;]*;"))
                foreach (Match q in Regex.Matches(m.Value, @"""([A-Za-z0-9]+)""")) Add(q.Groups[1].Value, Path.GetFileName(f));
            foreach (Match m in Regex.Matches(text, @"\(""([A-Za-z0-9]+)"",\s*""Brush")) Add(m.Groups[1].Value, Path.GetFileName(f));
        }

        Assert.NotEmpty(used);
        var missing = used.Where(kv => !WinImager.Gui.Views.IconData.Paths.ContainsKey(kv.Key)).Select(kv => kv.Key + " (" + kv.Value + ")").ToList();
        Assert.True(missing.Count == 0, "Symbole ohne Pfaddaten: " + string.Join(", ", missing));
        foreach (var (name, d) in WinImager.Gui.Views.IconData.Paths)
            Assert.True(d.StartsWith("M") && d.Length > 20, "Pfaddaten unplausibel: " + name);
    }

    static HashSet<string> Keys(string file) =>
        Regex.Matches(File.ReadAllText(file), @"x:Key=""([^""]+)""").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void Alle_Farbschluessel_sind_in_jedem_Theme_definiert()
    {
        // Fehlt ein Schluessel in einem Theme, bleibt dort die Flaeche unsichtbar bzw. WPF meldet beim Umschalten einen Fehler.
        var themes = Path.Combine(GuiDir(), "Themes");
        var light = Keys(Path.Combine(themes, "Light.xaml"));
        foreach (var other in new[] { "Dark.xaml", "HighContrast.xaml" })
        {
            var keys = Keys(Path.Combine(themes, other));
            Assert.True(light.SetEquals(keys), other + " weicht ab: " + string.Join(", ", light.Except(keys).Concat(keys.Except(light))));
        }
        var used = Sources("*.xaml").Where(f => !Path.GetFileName(f).Equals("Light.xaml") && !f.Contains("Themes" + Path.DirectorySeparatorChar + "Dark") && !f.Contains("HighContrast"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\{DynamicResource (Brush[A-Za-z]+)\}").Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.True(used.IsSubsetOf(light), "Nicht definierte Farben: " + string.Join(", ", used.Except(light)));
    }

    [Fact]
    public void Verwendete_StaticResources_sind_definiert()
    {
        var defined = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Sources("*.xaml")) defined.UnionWith(Keys(f));
        var bad = new List<string>();
        foreach (var f in Sources("*.xaml"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{(?:Static|Dynamic)Resource ([A-Za-z0-9_.]+)\}"))
                if (!defined.Contains(m.Groups[1].Value)) bad.Add(Path.GetFileName(f) + ": " + m.Groups[1].Value);
        Assert.True(bad.Count == 0, "Nicht definierte Ressourcen: " + string.Join(" | ", bad.Distinct()));
    }

    [Fact]
    public void Trigger_TargetName_verweist_auf_vorhandene_Elemente()
    {
        // Ein Setter mit unbekanntem TargetName wirft beim Laden der Vorlage eine Ausnahme.
        var bad = new List<string>();
        foreach (var f in Sources("*.xaml"))
        {
            var text = File.ReadAllText(f);
            var names = Regex.Matches(text, @"x:Name=""([^""]+)""").Select(m => m.Groups[1].Value).ToHashSet();
            foreach (Match m in Regex.Matches(text, @"TargetName=""([^""]+)"""))
                if (!names.Contains(m.Groups[1].Value)) bad.Add(Path.GetFileName(f) + ": " + m.Groups[1].Value);
        }
        Assert.True(bad.Count == 0, string.Join(" | ", bad.Distinct()));
    }
}
