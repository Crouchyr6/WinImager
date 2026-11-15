using System.Runtime.Versioning;

namespace WinImager.Core.Drivers;

/// <summary>
/// Geräteerkennung über WMI (System.Management). Nur unter Windows; auf anderen Systemen wirft der Standardleser eine
/// <see cref="PlatformNotSupportedException"/>. Für Tests kann ein eigener Leser (Klasse, Eigenschaft) -> Wert übergeben werden.
/// </summary>
public sealed class WmiDeviceInfoSource : IDeviceInfoSource
{
    readonly Func<string, string, string?> _read;

    public WmiDeviceInfoSource() : this(null) { }
    public WmiDeviceInfoSource(Func<string, string, string?>? reader) { _read = reader ?? WmiQuery.ReadFirstString; }

    public IDeviceInfo Read() => Build(_read);

    /// <summary>Platzhalter, die manche Firmware statt echter Werte einträgt, gelten als "nicht verfügbar".</summary>
    static readonly string[] Placeholders =
    {
        "to be filled by o.e.m.", "to be filled by oem", "default string", "system product name", "system manufacturer",
        "system version", "system serial number", "not specified", "not applicable", "none", "n/a", "0", "o.e.m.", "oem"
    };

    public static string Clean(string? v)
    {
        var t = (v ?? "").Trim().Trim('\0');
        return Placeholders.Contains(t, StringComparer.OrdinalIgnoreCase) ? "" : t;
    }

    /// <summary>Baut die Geräteinformationen aus einem Lesefunktion (Klasse, Eigenschaft). Rein und testbar.</summary>
    public static DeviceInfo Build(Func<string, string, string?> read)
    {
        string G(string cls, string prop) { try { return Clean(read(cls, prop)); } catch (PlatformNotSupportedException) { throw; } catch { return ""; } }
        var maker = G("Win32_ComputerSystem", "Manufacturer");
        var model = G("Win32_ComputerSystem", "Model");
        var sku = G("Win32_ComputerSystem", "SystemSKUNumber");
        var family = G("Win32_ComputerSystem", "SystemFamily");
        var serial = G("Win32_BIOS", "SerialNumber");
        var board = G("Win32_BaseBoard", "Product");
        var prodName = G("Win32_ComputerSystemProduct", "Name");
        var prodVer = G("Win32_ComputerSystemProduct", "Version");
        return new DeviceInfo(maker, model, sku, BestSystemId(maker, sku, board, prodName), serial, board, prodName, prodVer, family);
    }

    /// <summary>Beste herstellerspezifische ID: Dell/Surface = SKU, HP = Baseboard-Product (Plattform-ID), Lenovo = Machine-Type (erste 4 Zeichen von Product.Name).</summary>
    public static string BestSystemId(string manufacturer, string sku, string boardProduct, string productName)
    {
        switch (VendorNames.Normalize(manufacturer))
        {
            case "HP": return boardProduct.Length > 0 ? boardProduct : sku;
            case "Lenovo": return productName.Length >= 4 ? productName[..4] : productName;
            default: return sku;
        }
    }
}

/// <summary>Hardware-IDs von Geräten ohne Treiber (Win32_PnPEntity, ConfigManagerErrorCode 28). Nur unter Windows.</summary>
public sealed class WmiHardwareIdSource : IHardwareIdSource
{
    readonly Func<IReadOnlyList<string[]>> _query;
    public WmiHardwareIdSource() : this(null) { }
    /// <param name="query">Testnaht: liefert je Gerät die Liste seiner Hardware-IDs (spezifischste zuerst).</param>
    public WmiHardwareIdSource(Func<IReadOnlyList<string[]>>? query) { _query = query ?? WmiQuery.ReadMissingDriverHardwareIds; }

    public IReadOnlyList<string> GetMissingDriverHardwareIds() => Normalize(_query());

    /// <summary>Je Gerät die spezifischste (erste) ID; Duplikate und Leerwerte entfallen, Reihenfolge bleibt.</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string[]> devices)
        => devices.Select(d => d.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim() ?? "")
            .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>Dünne WMI-Schicht (System.Management); alle Aufrufe sind per OperatingSystem.IsWindows() geschützt.</summary>
static class WmiQuery
{
    public static string? ReadFirstString(string wmiClass, string property)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Die Geräteerkennung über WMI ist nur unter Windows möglich.");
        return ReadWindows(wmiClass, property);
    }

    public static IReadOnlyList<string[]> ReadMissingDriverHardwareIds()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Die Hardware-ID-Abfrage über WMI ist nur unter Windows möglich.");
        return ReadMissingWindows();
    }

    [SupportedOSPlatform("windows")]
    static string? ReadWindows(string wmiClass, string property)
    {
        using var s = new System.Management.ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
        foreach (System.Management.ManagementBaseObject o in s.Get())
        {
            using (o) { var v = o[property]; if (v != null) return v.ToString(); }
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    static IReadOnlyList<string[]> ReadMissingWindows()
    {
        var list = new List<string[]>();
        using var s = new System.Management.ManagementObjectSearcher("SELECT HardwareID FROM Win32_PnPEntity WHERE ConfigManagerErrorCode = 28");
        foreach (System.Management.ManagementBaseObject o in s.Get())
        {
            using (o) { if (o["HardwareID"] is string[] ids) list.Add(ids); }
        }
        return list;
    }
}
