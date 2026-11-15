using WinImager.Core;
using WinImager.Core.Drivers;
using Xunit;

namespace WinImager.Tests;

public class AutoDriverTests
{
    [Theory]
    [InlineData("Dell", "0CB5", "Latitude", true)]
    [InlineData("HP", "", "EliteBook 840", true)]
    [InlineData("Lenovo", "20XW", "", true)]
    [InlineData("", "0CB5", "", true)]
    [InlineData("", "", "Irgendwas", false)]
    [InlineData("Manual", "", "X", false)]
    [InlineData("Catalog", "", "X", false)]
    [InlineData("Dell", "", "", false)]
    public void Automatischer_Download_je_Hersteller(string vendor, string sysId, string match, bool expected)
    {
        var m = new DriverModelConfig("m", match.Length > 0 ? new[] { match } : Array.Empty<string>(), "m", vendor, sysId);
        Assert.Equal(expected, DriverManager.CanAutoDownload(m));
    }

    [Fact]
    public void AutoUpdate_ist_standardmaessig_aktiv_und_altes_Dell_Flag_zaehlt_mit()
    {
        var c = WinImager.Core.ConfigDefaults.Create();
        Assert.True(DriverManager.AutoUpdateEnabled(c));
        c.SetBool("drivers.autoUpdate", false);
        Assert.False(DriverManager.AutoUpdateEnabled(c));
        c.SetBool("drivers.dell.autoUpdate", true);
        Assert.True(DriverManager.AutoUpdateEnabled(c));
    }
}

public class LanguageIsoNeededTests
{
    static WinImager.Core.WinImagerConfig Cfg(string baseLang = "de-DE")
    {
        var c = WinImager.Core.ConfigDefaults.Create();
        c.SetString("languages.base", baseLang); c.SetStrings("languages.additional", Array.Empty<string>()); c.SetStrings("languages.fods", Array.Empty<string>());
        return c;
    }

    [Fact]
    public void Ohne_Zusatzwuensche_und_mit_Basissprache_im_Image_wird_keine_ISO_gebraucht()
    {
        Assert.False(LanguageTools.IsLanguageIsoNeeded(Cfg(), new[] { "de-DE" }));
        Assert.False(LanguageTools.IsLanguageIsoNeeded(Cfg(), null));
    }

    [Fact]
    public void Zusatzsprache_Features_oder_fremde_Basissprache_brauchen_die_ISO()
    {
        Assert.True(LanguageTools.IsLanguageIsoNeeded(Cfg(), new[] { "en-US" }));
        var c = Cfg(); c.SetStrings("languages.additional", new[] { "en-US" });
        Assert.True(LanguageTools.IsLanguageIsoNeeded(c, new[] { "de-DE" }));
        var d = Cfg(); d.SetStrings("capabilities.add", new[] { "Language.Basic~~~de-DE~0.0.1.0" });
        Assert.True(LanguageTools.IsLanguageIsoNeeded(d, new[] { "de-DE" }));
    }
}

public class DriverVendorsEmptyTests
{
    [Fact]
    public void Leere_Herstellerliste_schaltet_alle_Katalogquellen_aus()
    {
        var c = ConfigDefaults.Create();
        c.SetStrings("drivers.vendors", Array.Empty<string>());
        var o = DriverOptions.FromConfig(c, AppContext.BaseDirectory);
        Assert.False(o.IsVendorEnabled("Dell"));
        Assert.True(o.IsVendorEnabled("Manual"));
    }
}

public class DefaultLanguageTests
{
    [Fact]
    public void Standardkonfiguration_braucht_keine_Sprach_ISO()
    {
        var c = ConfigDefaults.Create();
        Assert.False(LanguageTools.IsLanguageIsoNeeded(c, new[] { "de-DE" }));
    }
}

public class FodSwitchTests
{
    [Fact]
    public void Aus_ignoriert_die_FoD_Liste_und_braucht_keine_Sprach_ISO()
    {
        var c = ConfigDefaults.Create();
        c.SetStrings("languages.fods", new[] { "Basic", "OCR" });
        Assert.True(LanguageTools.IsLanguageIsoNeeded(c, new[] { "de-DE" }));
        c.SetBool("languages.fodEnabled", false);
        Assert.Empty(LanguageTools.EffectiveFods(c));
        Assert.Empty(LanguageSettings.FromConfig(c).Fods);
        Assert.False(LanguageTools.IsLanguageIsoNeeded(c, new[] { "de-DE" }));
    }
}

public class AdkInstallerTests
{
    [Fact]
    public void Erkennung_und_Reihenfolge_der_fehlenden_Teile()
    {
        Assert.Equal(new[] { AdkInstaller.AdkId, AdkInstaller.PeAddonId }, AdkInstaller.MissingPackages(new AdkState(false, false)));
        Assert.Equal(new[] { AdkInstaller.PeAddonId }, AdkInstaller.MissingPackages(new AdkState(true, false)));
        Assert.Empty(AdkInstaller.MissingPackages(new AdkState(true, true)));
        var none = AdkInstaller.Detect("auto", () => null, _ => false);
        Assert.False(none.AdkFound);
        var adkOnly = AdkInstaller.Detect(@"C:\adk", null, p => p.EndsWith("dism.exe"));
        Assert.True(adkOnly.AdkFound); Assert.False(adkOnly.PeAddonFound);
    }

    [Fact]
    public async Task Installiert_nur_Fehlendes_und_wertet_die_erneute_Erkennung_aus()
    {
        var calls = new List<string>();
        var r = await AdkInstaller.InstallAsync(new AdkState(true, false),
            (a, _, _) => { calls.Add(a[2]); return Task.FromResult(0); },
            () => new AdkState(true, true), null, CancellationToken.None);
        Assert.Equal(new[] { AdkInstaller.PeAddonId }, calls);
        Assert.True(r.After.Complete); Assert.Empty(r.Failed);
    }

    [Fact]
    public async Task Fehler_werden_gemeldet_und_stoppen_die_Installation_nicht()
    {
        var r = await AdkInstaller.InstallAsync(new AdkState(false, false),
            (a, _, _) => a[2] == AdkInstaller.AdkId ? Task.FromResult(1) : throw new InvalidOperationException("kein winget"),
            () => new AdkState(false, false), null, CancellationToken.None);
        Assert.Equal(2, r.Attempted.Count); Assert.Equal(2, r.Failed.Count); Assert.False(r.After.Complete);
    }
}
