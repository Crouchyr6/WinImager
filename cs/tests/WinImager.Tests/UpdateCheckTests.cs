using WinImager.Gui.Models;
using Xunit;

namespace WinImager.Tests;

public class UpdateCheckTests
{
    static string Json(string tag, bool pre = false, string asset = "WinImager-Setup.exe", string? digest = "sha256:ABCDEF",
        string url = "https://github.com/Crouchyr6/WinImager/releases/download/v1.0.4/WinImager-Setup.exe") => $$"""
        {"tag_name":"{{tag}}","prerelease":{{(pre ? "true" : "false")}},"draft":false,"html_url":"https://github.com/Crouchyr6/WinImager/releases/tag/{{tag}}",
         "assets":[{"name":"WinImager-win-x64.zip","browser_download_url":"https://x"},{"name":"{{asset}}","browser_download_url":"{{url}}"{{(digest == null ? "" : $",\"digest\":\"{digest}\"")}}}]}
        """;

    [Theory]
    [InlineData("v1.0.4", "1.0.4")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("v2.0.0-beta", "2.0.0")]
    [InlineData("vorabversion", null)]
    public void Versionen_aus_Tags(string tag, string? expected) => Assert.Equal(expected, UpdateCheck.ParseVersion(tag)?.ToString());

    [Fact]
    public void Neuere_Version_mit_Installer_und_Pruefsumme()
    {
        var o = UpdateCheck.Parse(Json("v1.0.4"), new Version(1, 0, 3, 0));
        Assert.NotNull(o);
        Assert.Equal(new Version(1, 0, 4), o!.Version);
        Assert.EndsWith("/WinImager-Setup.exe", o.SetupUrl);
        Assert.Equal("abcdef", o.SetupSha256);
    }

    [Fact]
    public void Gleiche_oder_aeltere_Version_und_Vorabversion_ergeben_kein_Angebot()
    {
        Assert.Null(UpdateCheck.Parse(Json("v1.0.3"), new Version(1, 0, 3, 0)));
        Assert.Null(UpdateCheck.Parse(Json("v1.0.2"), new Version(1, 0, 3)));
        Assert.Null(UpdateCheck.Parse(Json("v9.0.0", pre: true), new Version(1, 0, 3)));
        Assert.Null(UpdateCheck.Parse("{kaputt", new Version(1, 0, 3)));
    }

    [Fact]
    public void Installer_von_fremdem_Host_wird_nicht_angeboten()
    {
        var o = UpdateCheck.Parse(Json("v1.0.4", url: "https://evil.example/WinImager-Setup.exe"), new Version(1, 0, 3));
        Assert.NotNull(o);
        Assert.Null(o!.SetupUrl);   // nur Release-Seite öffnen
    }

    [Fact]
    public async Task Ohne_Pruefsumme_wird_nicht_geladen()
    {
        var o = UpdateCheck.Parse(Json("v1.0.4", digest: null), new Version(1, 0, 3))!;
        using var http = new HttpClient();
        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateCheck.DownloadSetupAsync(http, o, Path.GetTempPath(), default));
    }

    [Fact]
    public void Hashvergleich()
    {
        var f = Path.GetTempFileName();
        try
        {
            File.WriteAllText(f, "abc");
            Assert.True(UpdateCheck.HashMatches(f, "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD"));
            Assert.False(UpdateCheck.HashMatches(f, "00"));
        }
        finally { File.Delete(f); }
    }
}
