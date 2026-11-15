using WinImager.Core;
using Xunit;

namespace WinImager.Tests;

public class InstallLayoutTests
{
    static string Tmp() { var d = Path.Combine(Path.GetTempPath(), "wi-inst-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    static string FakeProgramDir()
    {
        var p = Tmp();
        File.WriteAllText(Path.Combine(p, InstallLayout.FlagFile), "");
        File.WriteAllText(Path.Combine(p, "WinImagerBuilder.exe"), "x");
        Directory.CreateDirectory(Path.Combine(p, "src", "winpe"));
        File.WriteAllText(Path.Combine(p, "src", "winpe", "a.ps1"), "v1");
        Directory.CreateDirectory(Path.Combine(p, "config"));
        File.WriteAllText(Path.Combine(p, "config", "build.config.example.json"), "{}");
        File.WriteAllText(Path.Combine(p, "config", "preset.json"), "mitgeliefert");
        return p;
    }

    [Fact]
    public void Portable_ohne_Flag_ist_nicht_installiert() => Assert.False(InstallLayout.IsInstalled(Tmp()));

    [Fact]
    public void Datenordner_wird_angelegt_und_Ressourcen_gespiegelt()
    {
        var prog = FakeProgramDir(); var data = Tmp();
        Assert.True(InstallLayout.IsInstalled(prog));
        Assert.Equal(data, InstallLayout.PrepareDataRoot(prog, data));
        foreach (var d in new[] { "work", "logs", "output", Path.Combine("input", "iso") }) Assert.True(Directory.Exists(Path.Combine(data, d)), d);
        Assert.Equal("v1", File.ReadAllText(Path.Combine(data, "src", "winpe", "a.ps1")));
        Assert.True(File.Exists(Path.Combine(data, "config", "build.config.example.json")));
    }

    [Fact]
    public void Neuer_Programmstand_aktualisiert_Skripte_aber_nie_eigene_Presets()
    {
        var prog = FakeProgramDir(); var data = Tmp();
        InstallLayout.PrepareDataRoot(prog, data);
        File.WriteAllText(Path.Combine(data, "config", "preset.json"), "vom Nutzer geändert");
        File.WriteAllText(Path.Combine(prog, "src", "winpe", "a.ps1"), "v2");
        File.SetLastWriteTimeUtc(Path.Combine(prog, "WinImagerBuilder.exe"), DateTime.UtcNow.AddMinutes(5));   // "Update"
        InstallLayout.PrepareDataRoot(prog, data);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(data, "src", "winpe", "a.ps1")));
        Assert.Equal("vom Nutzer geändert", File.ReadAllText(Path.Combine(data, "config", "preset.json")));
    }
}
