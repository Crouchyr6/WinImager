using System.Text.Json.Nodes;
using WinImager.Gui.Models;

namespace WinImager.Tests;

public class InventoryCacheTests
{
    static readonly DateTime T = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void KeyFollowsIsoAndEdition()
    {
        var a = InventoryCache.Key(@"C:\a.iso", 10, T, "Pro");
        Assert.Equal(a, InventoryCache.Key(@"c:\A.ISO", 10, T, "Pro"));
        Assert.NotEqual(a, InventoryCache.Key(@"C:\a.iso", 11, T, "Pro"));
        Assert.NotEqual(a, InventoryCache.Key(@"C:\a.iso", 10, T.AddSeconds(1), "Pro"));
        Assert.NotEqual(a, InventoryCache.Key(@"C:\a.iso", 10, T, "Education"));
    }

    [Fact]
    public void BuildKeyAndBundledList()
    {
        var a = InventoryCache.BuildKey(26300, "Professional", new[] { "de-DE" });
        Assert.Equal(a, InventoryCache.BuildKey(26300, "professional", new[] { "DE-de" }));
        Assert.NotEqual(a, InventoryCache.BuildKey(26100, "Professional", new[] { "de-DE" }));
        Assert.NotEqual(a, InventoryCache.BuildKey(26300, "Professional", new[] { "en-US" }));
        var known = WinImager.Core.KnownInventory.Find(26300, "Professional", new[] { "de-DE" });
        Assert.NotNull(known);
        Assert.NotEmpty(known!["apps"]!.AsArray());
        Assert.NotEmpty(known["features"]!.AsArray());
        Assert.NotEmpty(known["capabilities"]!.AsArray());
        Assert.Null(WinImager.Core.KnownInventory.Find(26300, "Professional", new[] { "en-US" }));
    }

    [Fact]
    public void SaveAndLoadButNeverEmptyOrBroken()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wi_inv_" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Null(InventoryCache.Load(dir, "k"));
            InventoryCache.Save(dir, "k", new JsonObject { ["apps"] = new JsonArray() });
            Assert.Null(InventoryCache.Load(dir, "k"));
            InventoryCache.Save(dir, "k", new JsonObject { ["apps"] = new JsonArray(new JsonObject { ["name"] = "x" }) });
            Assert.NotNull(InventoryCache.Load(dir, "k"));
            File.WriteAllText(Path.Combine(dir, "k.json"), "{kaputt");
            Assert.Null(InventoryCache.Load(dir, "k"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
