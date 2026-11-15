using System.Text.Json.Nodes;

namespace WinImager.Tests;

internal static class TestSupport
{
    public static string RepoRoot { get; } = FindRoot();

    static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "config", "build.config.example.json"))) return d.FullName;
        throw new InvalidOperationException("Projektwurzel nicht gefunden.");
    }

    public static string TempFile(string ext = ".json") => Path.Combine(Path.GetTempPath(), "winimager-" + Guid.NewGuid() + ext);
}
