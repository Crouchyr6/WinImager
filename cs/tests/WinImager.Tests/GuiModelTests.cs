using WinImager.Gui.Models;
using Xunit;

namespace WinImager.Tests;

public class GuiModelTests
{
    [Fact]
    public void Jedes_Feld_der_Features_Seite_hat_einen_Info_Text()
    {
        var page = GuiModel.Pages.Single(p => p.Id == "features");
        Assert.NotEmpty(page.Fields);
        Assert.All(page.Fields, f => Assert.False(string.IsNullOrWhiteSpace(f.Info), f.Path + " ohne Info"));
    }

    [Fact]
    public void Info_Texte_der_Features_Seite_nennen_Beispiele_fuer_die_Listenfelder()
    {
        var page = GuiModel.Pages.Single(p => p.Id == "features");
        foreach (var f in page.Fields.Where(f => f.Type == FieldType.Lines && f.Path != "capabilities.add"))
            Assert.Contains("Beispiele", f.Info);
    }
}

public class AdvancedFieldsTests
{
    [Fact]
    public void Erweiterte_Felder_existieren_und_keine_Seite_wird_leer()
    {
        var all = WinImager.Gui.Models.GuiModel.Pages.SelectMany(p => p.Fields).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var a in WinImager.Gui.Models.GuiModel.AdvancedFieldPaths) Assert.Contains(a, all);
        foreach (var p in WinImager.Gui.Models.GuiModel.Pages.Where(p => p.Fields.Count > 0))
            Assert.Contains(p.Fields, f => !WinImager.Gui.Models.GuiModel.IsAdvanced(f.Path));
    }
}

public class LastPresetStoreTests
{
    [Fact]
    public void Merkt_sich_das_Preset_nur_wenn_die_Datei_existiert()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wi-last-" + Guid.NewGuid().ToString("N"));
        try
        {
            var state = Path.Combine(dir, "state", "gui-state.json");
            Assert.Equal("", LastPresetStore.Read(state));
            var preset = Path.Combine(dir, "mein.json");
            Directory.CreateDirectory(dir); File.WriteAllText(preset, "{}");
            LastPresetStore.Write(state, preset);
            Assert.Equal(preset, LastPresetStore.Read(state));
            File.Delete(preset);
            Assert.Equal("", LastPresetStore.Read(state));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

public class PresetRoundtripTests
{
    [Fact]
    public void Jede_Einstellung_ueberlebt_Speichern_und_erneutes_Laden()
    {
        var cfg = WinImager.Core.ConfigDefaults.Create();
        var changed = new Dictionary<string, string>();
        foreach (var f in GuiModel.Pages.SelectMany(p => p.Fields))
        {
            var cur = ConfigMapper.ReadField(cfg, f);
            string val = f.Type switch
            {
                FieldType.Bool => cur == "true" ? "false" : "true",
                FieldType.Lines => "eins" + Environment.NewLine + "zwei",
                FieldType.Int => "7",
                FieldType.Enum => f.Options!.Last() == cur ? f.Options!.First() : f.Options!.Last(),
                _ => "wert-" + f.Path.Replace('.', '-'),
            };
            ConfigMapper.WriteField(cfg, f, val);
            changed[f.Path] = ConfigMapper.ReadField(cfg, f);
        }
        var file = Path.Combine(Path.GetTempPath(), "wi-rt-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WinImager.Core.ConfigStore.Save(cfg, file);
            var back = WinImager.Core.ConfigStore.Load(file);
            foreach (var f in GuiModel.Pages.SelectMany(p => p.Fields))
                Assert.True(changed[f.Path] == ConfigMapper.ReadField(back, f), $"{f.Path}: erwartet '{changed[f.Path]}', gelesen '{ConfigMapper.ReadField(back, f)}'");
        }
        finally { try { File.Delete(file); } catch { } }
    }
}
