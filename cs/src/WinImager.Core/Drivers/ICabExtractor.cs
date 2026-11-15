namespace WinImager.Core.Drivers;

/// <summary>
/// CAB-Entpacker (Adapter auf Servicing/CabTools.cs folgt). Entpackt <paramref name="onlyFileName"/> (oder alles, wenn null)
/// nach <paramref name="destinationFolder"/> und liefert die vollständigen Pfade der entpackten Dateien.
/// </summary>
public interface ICabExtractor
{
    Task<IReadOnlyList<string>> ExtractAsync(string cabPath, string destinationFolder, string? onlyFileName, CancellationToken ct);
}
