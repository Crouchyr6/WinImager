using WinImager.Core;
using WinImager.Gui.Models;
using WinImager.Gui.ViewModels;
using Xunit;

namespace WinImager.Tests;

/// <summary>Windows-Apps-Seite: Haken = App wird installiert, ohne Haken = wird entfernt (apps.remove).</summary>
public class AppsViewModelTests
{
    static AppsViewModel Make() => new(() => { });

    [Fact]
    public void Leere_Konfiguration_ergibt_alle_Haken_und_keine_Entfernung()
    {
        var vm = Make(); var cfg = ConfigStore.Defaults();
        vm.Load(cfg);
        Assert.All(vm.Items, i => Assert.True(i.IsChecked));
        vm.Store(cfg);
        Assert.Empty(cfg.Strings("apps.remove"));
        Assert.Contains("0 werden entfernt", vm.Summary);
    }

    [Fact]
    public void Nur_abgewaehlte_Apps_landen_in_apps_remove()
    {
        var vm = Make(); var cfg = ConfigStore.Defaults();
        vm.Load(cfg);
        vm.Items.First(i => i.Pattern == "Microsoft.BingNews").IsChecked = false;
        vm.Store(cfg);
        Assert.Equal(new[] { "Microsoft.BingNews" }, cfg.Strings("apps.remove"));
    }

    [Fact]
    public void Bestehende_apps_remove_Eintraege_erscheinen_ohne_Haken_und_freie_Namen_in_der_Zusatzliste()
    {
        var vm = Make(); var cfg = ConfigStore.Defaults();
        cfg.SetStrings("apps.remove", new[] { "Microsoft.BingNews", "*Xbox*" });
        vm.Load(cfg);
        Assert.False(vm.Items.First(i => i.Pattern == "Microsoft.BingNews").IsChecked);
        Assert.True(vm.Items.First(i => i.Pattern == "Microsoft.BingWeather").IsChecked);
        Assert.Equal("*Xbox*", vm.Extra);
    }

    [Fact]
    public void Alles_deinstallieren_waehlt_alle_ab_und_Alles_installieren_setzt_alle_und_leert_die_Zusatzliste()
    {
        var vm = Make(); var cfg = ConfigStore.Defaults();
        vm.Load(cfg);
        vm.Extra = "*Xbox*";
        vm.UninstallAllCommand.Execute(null);
        Assert.All(vm.Items, i => Assert.False(i.IsChecked));
        vm.Store(cfg);
        Assert.Equal(vm.Items.Count + 1, cfg.Strings("apps.remove").Length);

        vm.InstallAllCommand.Execute(null);
        Assert.All(vm.Items, i => Assert.True(i.IsChecked));
        Assert.Equal("", vm.Extra);
        vm.Store(cfg);
        Assert.Empty(cfg.Strings("apps.remove"));
    }

    [Fact]
    public void Empfohlene_Auswahl_waehlt_nur_die_empfohlenen_Apps_ab()
    {
        var vm = Make();
        vm.TypicalCommand.Execute(null);
        foreach (var i in vm.Items) Assert.Equal(!Catalogs.RecommendedApps.Contains(i.Pattern), i.IsChecked);
    }

    [Fact]
    public void Inventar_Vormerken_waehlt_bekannte_ab_und_haengt_unbekannte_an()
    {
        var vm = Make(); var cfg = ConfigStore.Defaults();
        vm.Load(cfg);
        vm.MarkForRemoval(new[] { "Microsoft.BingNews", "Contoso.Demo" });
        Assert.False(vm.Items.First(i => i.Pattern == "Microsoft.BingNews").IsChecked);
        Assert.Equal("Contoso.Demo", vm.Extra);
    }
}
