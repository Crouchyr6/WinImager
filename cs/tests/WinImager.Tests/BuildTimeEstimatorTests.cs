using WinImager.Gui.Models;
using Xunit;

namespace WinImager.Tests;

public class BuildTimeEstimatorTests
{
    static string TempFile() => Path.Combine(Path.GetTempPath(), "wi-times-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void Ohne_Messwerte_gelten_Startwerte_und_Restzeit_sinkt()
    {
        var e = new BuildTimeEstimator(TempFile());
        var start = e.Remaining(1, 17, 0);
        var later = e.Remaining(8, 17, 0);
        Assert.True(start > 50 * 60 && start < 80 * 60, $"Startschätzung {start / 60:0} min");
        Assert.True(later < start);
        // Läuft ein Schritt länger als erwartet, bleiben mindestens 10 % davon übrig (nie negativ)
        Assert.True(e.Remaining(17, 17, 99999) > 0);
    }

    [Fact]
    public void Messwerte_werden_gespeichert_und_gemittelt()
    {
        var f = TempFile();
        try
        {
            var e = new BuildTimeEstimator(f);
            e.Record(4, 100);
            e.Record(4, 300);
            e.Save();
            Assert.Equal(200, new BuildTimeEstimator(f).Expected(4));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Defekte_Datei_wird_ignoriert()
    {
        var f = TempFile();
        File.WriteAllText(f, "{kaputt");
        try { Assert.Equal(460, new BuildTimeEstimator(f).Expected(4)); }
        finally { File.Delete(f); }
    }

    [Theory]
    [InlineData(30, "unter 1 Minute")]
    [InlineData(600, "ca. 10 min")]
    [InlineData(3900, "ca. 1 h 05 min")]
    public void Format(double s, string expected) => Assert.Equal(expected, BuildTimeEstimator.Format(s));
}
