using System.Text.Json.Nodes;
using WinImager.Gui.Models;

namespace WinImager.Tests;

public class InventoryCacheTests
{
    static readonly DateTime T = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void KeyFollowsIsoEditionAndVersion()
    {
        var a = InventoryCache.Key(@"C:\a.iso", 10, T, "Pro", "1.0");
        Assert.Equal(a, InventoryCache.Key(@"c:\A.ISO", 10, T, "Pro", "1.0"));
        Assert.NotEqual(a, InventoryCache.Key(@"C:\a.iso", 11, T, "Pro", "1.0"));
        Assert.NotEqual(a, InventoryCache.Key(@"C:\a.iso", 10, T.AddSeconds(1), "Pro", "1.0"));
        Assert.NotEqual(a, InventoryCache.Key(@"C:\a.iso", 10, T, "Education", "1.0"));
        Assert.NotEqual(a, InventoryCache.Key(@"C:\a.iso", 10, T, "Pro", "1.1"));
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
