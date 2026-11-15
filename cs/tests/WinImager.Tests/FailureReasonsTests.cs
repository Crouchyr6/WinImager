using WinImager.Gui.Models;
using Xunit;

namespace WinImager.Tests;

public class FailureReasonsTests
{
    const string Log =
        "2026-11-13 22:38:06 [INFO ] [OK] Administratorrechte \n" +
        "2026-11-13 22:38:06 [ERROR] [Fail] ADK WinPE-Add-on WinPE_OCs nicht gefunden - das WinPE-Add-on zum ADK installieren.\n" +
        "2026-11-13 22:38:06 [ERROR] [Fail] Treiber X Ordner fehlt: I:\\X\n" +
        "2026-11-13 22:38:06 [ERROR] Schritt 'Voraussetzungen prüfen' fehlgeschlagen: Voraussetzungen nicht erfüllt (siehe Log).\n" +
        "2026-11-13 22:38:06 [ERROR] BUILD FEHLGESCHLAGEN: Voraussetzungen nicht erfüllt (siehe Log).\n" +
        "2026-11-13 22:38:06 [INFO ]   | Version: 10.0.26100.9457\n";

    [Fact]
    public void Zeigt_konkrete_Gruende_statt_Sammelzeilen()
    {
        var r = FailureReasons.Extract(Log);
        Assert.Equal(2, r.Count);
        Assert.StartsWith("ADK WinPE-Add-on", r[0]);
        Assert.Contains("Ordner fehlt", r[1]);
    }

    [Fact]
    public void Ohne_Details_bleiben_die_Sammelzeilen_und_ohne_Fehler_bleibt_der_Text()
    {
        Assert.NotEmpty(FailureReasons.Extract("2026-01-01 00:00:00 [ERROR] BUILD FEHLGESCHLAGEN: x\n"));
        Assert.Equal("Text", FailureReasons.Append("Text", "2026-01-01 00:00:00 [INFO ] ok\n"));
        Assert.Contains("Gründe:", FailureReasons.Append("Text", Log));
    }
}
