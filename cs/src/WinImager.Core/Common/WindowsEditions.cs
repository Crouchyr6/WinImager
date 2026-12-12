using System.Text;
using System.Text.RegularExpressions;

namespace WinImager.Core;

/// <summary>Eine Windows-Edition, für die WinImager einen Installationsschlüssel kennt.
/// VolumeKey = true: der Schlüssel ist Microsofts KMS-Clientschlüssel (GVLK); aktiviert wird über KMS, AD-basierte Aktivierung
/// oder Abonnement-Aktivierung. false: generischer Installationsschlüssel; aktiviert wird über Firmware-Schlüssel oder digitale Lizenz.</summary>
public sealed record WindowsEdition(string EditionId, string Name, string GenericKey, bool VolumeKey);

/// <summary>Edition (EditionID aus dem Image), Produktschlüssel und ei.cfg passend zueinander. Rein und testbar.
/// productKey.mode: "generic" (Standard; früher "generic-pro") = passender Installationsschlüssel per Unattend, "none" = kein Schlüssel
/// (Setup nimmt den Firmware-Schlüssel des Geräts oder fragt nach einem Schlüssel).</summary>
public static class WindowsEditions
{
    /// <summary>Generischer Installationsschlüssel für Windows 11/10 Pro (kein Lizenzschlüssel).</summary>
    public const string GenericProKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T";

    public const string ModeGeneric = "generic";
    public const string ModeNone = "none";
    /// <summary>Alter Name von "generic" (Konfigurationen vor dieser Version); wird weiter angenommen.</summary>
    public const string ModeGenericLegacy = "generic-pro";

    public static readonly string[] AllowedModes = { ModeGeneric, ModeNone, ModeGenericLegacy };

    /// <summary>Unterstützte Editionen. Schlüssel außer Pro: KMS-Clientschlüssel laut Microsoft Learn
    /// "KMS client activation and product keys" (Windows 11 und Windows 10, Semi-Annual Channel).</summary>
    public static readonly IReadOnlyList<WindowsEdition> Supported = new WindowsEdition[]
    {
        new("Professional", "Windows 11 Pro", GenericProKey, false),
        new("ProfessionalN", "Windows 11 Pro N", "MH37W-N47XK-V7XM9-C7227-GCQG9", true),
        new("ProfessionalWorkstation", "Windows 11 Pro for Workstations", "NRG8B-VKK3Q-CXVCJ-9G2XF-6Q84J", true),
        new("ProfessionalWorkstationN", "Windows 11 Pro N for Workstations", "9FNHH-K3HBT-3W4TD-6383H-6XYWF", true),
        new("ProfessionalEducation", "Windows 11 Pro Education", "6TP4R-GNPTD-KYYHQ-7B7DP-J447Y", true),
        new("ProfessionalEducationN", "Windows 11 Pro Education N", "YVWGF-BXNMC-HTQYQ-CPQ99-66QFC", true),
        new("Education", "Windows 11 Education", "NW6C2-QMPVW-D7KKK-3GKT6-VCFB2", true),
        new("EducationN", "Windows 11 Education N", "2WH4N-8QGBV-H22JP-CT43Q-MDWWJ", true),
        new("Enterprise", "Windows 11 Enterprise", "NPPR9-FWDCX-D2C8J-H872K-2YT43", true),
        new("EnterpriseN", "Windows 11 Enterprise N", "DPH2V-TTNVB-4X9Q3-TJR4H-KHJW4", true),
    };

    static readonly Regex RxKey = new(@"^[0-9A-Z]{5}(-[0-9A-Z]{5}){4}$");
    static readonly Regex RxEditionId = new(@"^[A-Za-z]{2,40}$");

    /// <summary>"generic-pro" -> "generic"; sonst klein geschrieben und getrimmt.</summary>
    public static string NormalizeKeyMode(string? mode)
    {
        var m = (mode ?? "").Trim().ToLowerInvariant();
        return m == ModeGenericLegacy ? ModeGeneric : m;
    }

    public static bool UsesGenericKey(string? mode) => NormalizeKeyMode(mode) == ModeGeneric;

    public static bool IsProductKeyFormat(string? key) => key != null && RxKey.IsMatch(key);

    public static WindowsEdition? Find(string? editionId)
        => Supported.FirstOrDefault(e => string.Equals(e.EditionId, editionId?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static WindowsEdition? FindByName(string? name)
        => Supported.FirstOrDefault(e => string.Equals(e.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>EditionID des Builds: aus dem Image (DISM), sonst über den konfigurierten Namen, sonst Professional (Verhalten früherer Versionen).</summary>
    public static string ResolveEditionId(WimImageInfo? image, string? configuredName)
        => !string.IsNullOrWhiteSpace(image?.Edition) ? image!.Edition.Trim() : FindByName(configuredName)?.EditionId ?? "Professional";

    static string SupportedList => string.Join(", ", Supported.Select(e => e.Name));

    /// <summary>Prüft, ob Edition und Schlüsselmodus zusammenpassen. Liefert false mit verständlichem Grund, wenn der Build scheitern würde.</summary>
    public static bool Check(string? editionId, string? mode, out string message)
    {
        var m = NormalizeKeyMode(mode);
        if (m != ModeGeneric && m != ModeNone) { message = $"Ungültiger productKey.mode '{mode}' (erlaubt: generic, none)."; return false; }
        if (string.IsNullOrWhiteSpace(editionId)) { message = "Edition des Images unbekannt (DISM hat keine EditionID geliefert)."; return false; }
        if (!RxEditionId.IsMatch(editionId.Trim())) { message = $"Ungültige EditionID '{editionId}'."; return false; }
        var e = Find(editionId);
        if (m == ModeNone)
        {
            message = e is { VolumeKey: true }
                ? $"{e.Name}: kein Schlüssel im Medium, Setup verwendet den Volumenlizenz-Standardschlüssel (Aktivierung über KMS/AD/Abonnement)."
                : $"EditionID {editionId.Trim()}: kein Schlüssel im Medium, Setup nimmt den Firmware-Schlüssel des Geräts oder fragt nach einem Schlüssel.";
            return true;
        }
        if (e == null)
        {
            message = $"Für die Edition '{editionId.Trim()}' ist kein Installationsschlüssel hinterlegt. Unterstützt: {SupportedList}. " +
                      "Andere Editionen nur mit productKey.mode = none (Setup nimmt dann den Firmware-Schlüssel oder fragt nach einem Schlüssel).";
            return false;
        }
        message = e.VolumeKey
            ? $"{e.Name}: KMS-Clientschlüssel von Microsoft (Aktivierung über KMS, AD-basierte Aktivierung oder Abonnement)."
            : $"{e.Name}: generischer Installationsschlüssel (Aktivierung über Firmware-Schlüssel oder digitale Lizenz).";
        return true;
    }

    /// <summary>Schlüssel für die Unattend: "" bei none, sonst der Schlüssel der Edition. Wirft, wenn die Kombination nicht passt.</summary>
    public static string ResolveKey(string? editionId, string? mode)
    {
        if (!Check(editionId, mode, out var why)) throw new InvalidOperationException(why);
        return UsesGenericKey(mode) ? Find(editionId)!.GenericKey : "";
    }

    /// <summary>ei.cfg passend zu Edition und Schlüsselmodus. Volumenlizenz-Editionen: Channel Volume, VL 1 (Setup fragt nicht nach einem
    /// Schlüssel). Sonst: generic = Retail (Schlüssel kommt per Unattend), none = OEM (Setup nimmt den Firmware-Schlüssel).</summary>
    public static string NewEiCfgContent(string? editionId, string? mode)
    {
        if (!Check(editionId, mode, out var why)) throw new ArgumentException(why, nameof(editionId));
        var id = Find(editionId)?.EditionId ?? editionId!.Trim();
        var volume = Find(editionId) is { VolumeKey: true };
        var channel = volume ? "Volume" : UsesGenericKey(mode) ? "Retail" : "OEM";
        return $"[EditionID]\r\n{id}\r\n[Channel]\r\n{channel}\r\n[VL]\r\n{(volume ? 1 : 0)}\r\n";
    }

    /// <summary>Kurzname für Dateinamen: "Windows 11 Pro" -> "Win11Pro", "Windows 11 Pro for Workstations" -> "Win11ProForWorkstations".</summary>
    public static string FileTag(string? editionName)
    {
        var n = (editionName ?? "").Trim();
        if (n.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)) n = n[7..];
        var sb = new StringBuilder("Win");
        foreach (var w in Regex.Split(n, @"[^A-Za-z0-9]+").Where(w => w.Length > 0))
            sb.Append(char.ToUpperInvariant(w[0])).Append(w[1..]);
        var tag = sb.Length > 3 ? sb.ToString() : "Windows";
        return tag.Length > 40 ? tag[..40] : tag;
    }
}
