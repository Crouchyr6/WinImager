using System.Net;
using WinImager.Core;

namespace WinImager.Tests;

public class CatalogTests
{
    sealed class FakeHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, string> Respond = _ => "";
        public List<(HttpMethod Method, string Uri, string Body)> Requests = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.Method, request.RequestUri!.AbsoluteUri, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Respond(request)) };
        }
    }

    static string Html => File.ReadAllText(ServicingFixtures.File("catalog-search.html"));

    [Fact]
    public void ParstSuchergebnisseUndWaehltNeuestesKumulativesOhnePreview()
    {
        var res = CatalogClient.ParseSearchHtml(Html);
        Assert.Equal(4, res.Count);
        var pick = CatalogClient.SelectUpdate(res, titleRegex: @"^\d{4}-\d{2} Cumulative Update for Windows 11");
        Assert.NotNull(pick);
        Assert.Equal("KB5127648", pick!.Kb);
        Assert.Equal("b9a50e37-4f50-4f50-bc24-9e7b1e1d4b70", pick.UpdateId);
        Assert.Equal(new DateTime(2026, 10, 13).Date, pick.LastUpdated!.Value.Date);   // Datum aus der Fixture (en-US)
        Assert.Null(CatalogClient.SelectUpdate(res, titleRegex: "Preview", allowPreview: false));
        Assert.Equal("KB5127999", CatalogClient.SelectUpdate(res, titleRegex: "Preview", allowPreview: true)!.Kb);
    }

    [Fact]
    public void ArchitekturFilterArm64()
    {
        var res = CatalogClient.ParseSearchHtml(Html);
        Assert.Equal("KB5127649", CatalogClient.SelectUpdate(res, "arm64")!.Kb);
    }

    [Fact]
    public void ZiehtDownloadUrls()
    {
        var urls = CatalogClient.ParseDownloadHtml("downloadInformation[0].files[0].url = 'https://catalog.sf.dl.delivery.mp.microsoft.com/x/a.msu'; downloadInformation[0].files[1].url = 'https://evil.example.com/b.msu';");
        Assert.Equal(2, urls.Count);
    }

    [Fact]
    public async Task KatalogHostPruefungMicrosoftErlaubtFremderHostBrichtAb()
    {
        var h = new FakeHandler { Respond = _ => "downloadInformation[0].files[0].url = 'https://catalog.sf.dl.delivery.mp.microsoft.com/a.msu';" };
        using var c = new CatalogClient(new BuildLog(), h);
        Assert.Single(await c.GetDownloadUrlsAsync("x"));
        Assert.Contains("updateIDs=", h.Requests[0].Body);
        Assert.Contains("DownloadDialog.aspx", h.Requests[0].Uri);
        h.Respond = _ => "downloadInformation[0].files[0].url = 'https://evil.example.com/a.msu';";
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => c.GetDownloadUrlsAsync("x"));
        Assert.Contains("Download-Host", ex.Message);
    }

    [Fact]
    public async Task SaveUpdateLaedtHerunterUndVerwendetVorhandenesWieder()
    {
        var dir = ServicingFixtures.TempDir("cat-");
        try
        {
            var h = new FakeHandler
            {
                Respond = r => r.Method == HttpMethod.Post ? "downloadInformation[0].files[0].url = 'https://catalog.sf.dl.delivery.mp.microsoft.com/x/a.msu';" : "PAYLOAD"
            };
            using var c = new CatalogClient(new BuildLog(), h);
            var saved = await c.SaveUpdateAsync("id1", dir);
            Assert.Equal(Path.Combine(dir, "a.msu"), Assert.Single(saved));
            Assert.Equal("PAYLOAD", File.ReadAllText(saved[0]));
            Assert.False(File.Exists(saved[0] + ".part"));
            var count = h.Requests.Count;
            await c.SaveUpdateAsync("id1", dir);
            Assert.Equal(count + 1, h.Requests.Count);   // nur der POST, kein erneuter Download
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task FindUpdatesSendetAcceptLanguageUndKodierteSuche()
    {
        var h = new FakeHandler { Respond = _ => Html };
        using var c = new CatalogClient(new BuildLog(), h);
        var res = await c.FindUpdatesAsync("Cumulative Update 25H2 x64");
        Assert.Equal(4, res.Count);
        Assert.Contains("Search.aspx?q=Cumulative%20Update%2025H2%20x64", h.Requests[0].Uri);
    }

    const string DefaultCatalog = @"{ ""updates"": { ""catalog"": { ""enabled"": true, ""osVersion"": ""25H2"", ""architecture"": ""x64"", ""includeLcu"": true, ""includeNet"": true, ""includeSafeOs"": true, ""allowPreview"": false, ""extraQueries"": [] } } }";

    [Fact]
    public void AbfrageplanAusDerKonfiguration()
    {
        var plan = CatalogClient.GetQueryPlan(WinImagerConfig.Parse(DefaultCatalog));
        Assert.Equal(new[] { "LCU", "NET", "SafeOS" }, plan.Select(p => p.Kind));
        Assert.Matches("25H2", plan[0].Query);
        Assert.Equal("Cumulative Update for Windows 11 Version 25H2 for x64-based Systems", plan[0].Query);
        Assert.Equal("Cumulative Update for .NET Framework Windows 11 25H2 x64", plan[1].Query);
        Assert.Equal("Safe OS Dynamic Update Windows 11 25H2 x64", plan[2].Query);
    }

    [Fact]
    public void AbfrageplanArm64UndExtraQueries()
    {
        var cfg = WinImagerConfig.Parse(@"{ ""updates"": { ""catalog"": { ""osVersion"": ""24H2"", ""architecture"": ""arm64"", ""includeLcu"": true, ""includeNet"": false, ""includeSafeOs"": false,
            ""extraQueries"": [ { ""kind"": ""Other"", ""query"": ""Foo"", ""titleRegex"": ""Foo"" }, { ""kind"": ""SSU"", ""query"": ""Bar"" } ] } } }");
        var plan = CatalogClient.GetQueryPlan(cfg);
        Assert.Equal(3, plan.Count);
        Assert.Contains("ARM64-based Systems", plan[0].Query);
        Assert.Equal(new CatalogQueryStep("Other", "Foo", "Foo"), plan[1]);
        Assert.Equal(new CatalogQueryStep("SSU", "Bar", ""), plan[2]);
    }

    [Fact]
    public async Task GetUpdatesLaedtLcuMitErwarteterVersionAusTitel()
    {
        var dir = ServicingFixtures.TempDir("cat2-");
        try
        {
            var h = new FakeHandler
            {
                Respond = r =>
                {
                    var u = r.RequestUri!.ToString();
                    if (u.Contains("Search.aspx")) return Html;
                    if (r.Method == HttpMethod.Post) return "downloadInformation[0].files[0].url = 'https://catalog.sf.dl.delivery.mp.microsoft.com/x/windows11.0-kb5127648-x64.msu';";
                    return "X";
                }
            };
            using var c = new CatalogClient(new BuildLog(), h);
            var cfg = WinImagerConfig.Parse(DefaultCatalog.Replace("\"includeNet\": true", "\"includeNet\": false").Replace("\"includeSafeOs\": true", "\"includeSafeOs\": false"));
            var items = await c.GetUpdatesAsync(cfg, dir);
            var it = Assert.Single(items);
            Assert.Equal("LCU", it.Kind); Assert.Equal("KB5127648", it.Kb); Assert.Equal("26200.9711", it.ExpectedVersion);
            Assert.EndsWith("windows11.0-kb5127648-x64.msu", it.Path);
        }
        finally { Directory.Delete(dir, true); }
    }
}
