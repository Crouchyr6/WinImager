namespace WinImager.Gui.Services;

// Schnittstelle der GUI zu den Treiberquellen. Umgesetzt von CoreDriverService (WinImager.Core.Drivers.DriverManager).

/// <summary>Modellzeile fuer drivers.models[] (herstellerunabhaengig).</summary>
public sealed record DriverModelEntry(string Vendor, string Id, IReadOnlyList<string> Match, string Path, string SystemId = "", string Scope = "");

/// <summary>Eintrag aus einem Hersteller-Katalog (Suchergebnis).</summary>
public sealed record DriverCatalogEntry(string Vendor, string Name, string SystemId, string Version, string Date, int SizeMb, string Format);

public sealed record DriverTaskResult(bool Ok, string Message, IReadOnlyList<DriverModelEntry>? Models = null)
{
    public static DriverTaskResult Fail(string message) => new(false, message);
}

/// <summary>Kontext fuer Treiberaufgaben (aus der aktuellen Oberflaeche abgeleitet, enthaelt keine Zugangsdaten).</summary>
/// <param name="CatalogUrls">Optionale Überschreibungen aus drivers.vendorCatalogUrls (Schlüssel dell, hp, lenovo, updateCatalog, surfacePacks).</param>
/// <param name="BaseDir">Basis für relative Pfade (leer = Projektstamm).</param>
public sealed record DriverContext(string RootFolder, string OsCode, IReadOnlyList<string> EnabledVendors, string LogFolder,
    IReadOnlyDictionary<string, string>? CatalogUrls = null, string BaseDir = "");

public interface IDriverService
{
    /// <summary>Hersteller des laufenden Geraets erkennen (WMI), passendes Paket laden und entpacken.</summary>
    Task<DriverTaskResult> DetectThisDeviceAsync(DriverContext ctx, IProgress<string> log, CancellationToken ct);
    /// <summary>Katalogsuche bei einem Hersteller (Modellname/System-ID bzw. Hardware-ID bei "Catalog").</summary>
    Task<IReadOnlyList<DriverCatalogEntry>> SearchModelsAsync(DriverContext ctx, string vendor, string query, IProgress<string> log, CancellationToken ct);
    Task<DriverTaskResult> ImportCatalogEntriesAsync(DriverContext ctx, IReadOnlyList<DriverCatalogEntry> entries, IProgress<string> log, CancellationToken ct);
    /// <summary>Eigenes Paket (CAB/EXE/MSI/ZIP) oder entpackten Ordner importieren.</summary>
    Task<DriverTaskResult> ImportLocalAsync(DriverContext ctx, string sourcePath, string vendor, string modelId, IReadOnlyList<string> match, IProgress<string> log, CancellationToken ct);
    /// <summary>Vorhandene Pakete mit neueren Versionen abgleichen.</summary>
    Task<DriverTaskResult> UpdatePacksAsync(DriverContext ctx, IReadOnlyList<DriverModelEntry> models, IProgress<string> log, CancellationToken ct);
    /// <summary>Treiber des laufenden Rechners (Drittanbieter) als Paket exportieren.</summary>
    Task<DriverTaskResult> ExportThisDeviceAsync(DriverContext ctx, IProgress<string> log, CancellationToken ct);
}
