namespace WinImager.Core.Drivers;

/// <summary>Ein Treiberpaket eines Herstellers für ein Modell. ModelId = herstellerspezifische System-ID (Dell SystemID, HP SysID, Lenovo Machine-Type, Surface Modell/SKU), ModelName = Anzeigename; Format zusätzlich "folder" (ManualFolder); Sha256OrHash = SHA-256 (oder MD5/leer).</summary>
public sealed record DriverPackInfo(string Vendor, string ModelId, string ModelName, string Version, string DownloadUrl, string Sha256OrHash, string Format /* cab|exe|msi|zip */, string OsCode);

/// <summary>Herstellerunabhängige Treiberquelle. Implementierungen: Dell, HP, Lenovo, Surface, ManualFolder, UpdateCatalog (Hardware-ID).</summary>
public interface IDriverProvider
{
    string Vendor { get; }                       // "Dell", "HP", "Lenovo", "Microsoft", "Manual", "Catalog"
    bool Matches(string manufacturer);           // WMI-Hersteller (Win32_ComputerSystem.Manufacturer)
    Task<IReadOnlyList<DriverPackInfo>> SearchAsync(string query, string osCode, CancellationToken ct);
    Task<DriverPackInfo?> ResolveForThisDeviceAsync(string osCode, CancellationToken ct);   // WMI Modell/SKU/Systemfamilie
    Task<string> DownloadAndExtractAsync(DriverPackInfo pack, string destinationFolder, CancellationToken ct);
}
