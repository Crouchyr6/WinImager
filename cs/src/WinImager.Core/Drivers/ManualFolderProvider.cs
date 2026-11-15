namespace WinImager.Core.Drivers;

/// <summary>
/// Beliebiger Hersteller: eigener, bereits entpackter Treiberordner oder Paketdatei (CAB/ZIP/MSI/EXE) importieren
/// (Vorbild Import-DriverFolder / Import-DriverPack). Wird nie automatisch nach Hersteller gewählt, sondern explizit
/// (GUI "Ordner/Datei importieren", models[].vendor = "Manual").
/// </summary>
public sealed class ManualFolderProvider : IDriverProvider
{
    readonly DriverServices _s;
    public ManualFolderProvider(DriverServices services) { _s = services; }
    public string Vendor => "Manual";
    public bool Matches(string manufacturer) => false;

    /// <summary>Selbstentpacker-Aufrufart für EXE-Pakete (Standard: Dell-Konvention; bei anderen Herstellern ggf. manuell entpacken).</summary>
    public ExeExtractStyle ExeStyle { get; set; } = ExeExtractStyle.Dell;

    /// <summary>query = Pfad zu Ordner oder Datei. Liefert genau ein Paket oder eine leere Liste.</summary>
    public Task<IReadOnlyList<DriverPackInfo>> SearchAsync(string query, string osCode, CancellationToken ct)
    {
        IReadOnlyList<DriverPackInfo> none = Array.Empty<DriverPackInfo>();
        if (string.IsNullOrWhiteSpace(query)) return Task.FromResult(none);
        var path = query.TrimEnd('\\', '/');
        if (Directory.Exists(path))
        {
            var n = DriverIo.CountInf(path);
            if (n == 0) throw new InvalidDataException("Der Ordner enthält keine .inf-Dateien.");
            var name = Path.GetFileName(path);
            return Task.FromResult<IReadOnlyList<DriverPackInfo>>(new[] { new DriverPackInfo("Manual", "", name, "", path, "", "folder", osCode) });
        }
        if (File.Exists(path))
        {
            var fmt = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            return Task.FromResult<IReadOnlyList<DriverPackInfo>>(new[] { new DriverPackInfo("Manual", "", Path.GetFileNameWithoutExtension(path), "", path, DriverIo.Sha256(path), fmt, osCode) });
        }
        throw new FileNotFoundException($"Ordner oder Paketdatei nicht gefunden: {query}");
    }

    public Task<DriverPackInfo?> ResolveForThisDeviceAsync(string osCode, CancellationToken ct) => Task.FromResult<DriverPackInfo?>(null);

    public async Task<string> DownloadAndExtractAsync(DriverPackInfo pack, string destinationFolder, CancellationToken ct)
    {
        int n;
        if (Directory.Exists(pack.DownloadUrl))
        {
            DriverIo.TryDeleteDir(destinationFolder);
            DriverIo.CopyDirectory(pack.DownloadUrl, destinationFolder);
            n = DriverIo.CountInf(destinationFolder);
            if (n == 0) throw new InvalidDataException("Der Ordner enthält keine .inf-Dateien.");
        }
        else if (File.Exists(pack.DownloadUrl)) n = await PackExtractor.ExtractAsync(_s, pack.DownloadUrl, destinationFolder, ExeStyle, ct).ConfigureAwait(false);
        else throw new FileNotFoundException($"Paketquelle nicht gefunden: {pack.DownloadUrl}");
        _s.Log.Info($"Eigenes Treiberpaket importiert: {pack.ModelName} ({n} INF)");
        return destinationFolder;
    }
}
