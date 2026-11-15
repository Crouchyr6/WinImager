using System.Text.Json.Nodes;

namespace WinImager.Core;

/// <summary>Beitrag von Phase 2 zum Build (Schnittstelle wie Get-Phase2Contribution).</summary>
/// <param name="Enabled">Phase 2 aktiv.</param>
/// <param name="UnattendSettings">Fest gerenderte Fragmente (keine: der Join-Block entsteht erst zur Laufzeit im Wrapper).</param>
/// <param name="SetupCompleteLines">Zusaetzliche Zeilen fuer SetupComplete (keine: das Aufraeumen der Unattend-Reste ist Standard).</param>
/// <param name="RuntimePrompts">Eingaben, die der Wrapper zur Laufzeit abfragen muss (nie im Image speichern).</param>
/// <param name="Runtime">Inhalt fuer runtime.json (Abschnitt domainJoin).</param>
public sealed record Phase2Contribution(bool Enabled, IReadOnlyList<string> UnattendSettings, IReadOnlyList<string> SetupCompleteLines,
    IReadOnlyList<string> RuntimePrompts, JsonObject Runtime);

/// <summary>Phase 2: Domaenen-Join waehrend des Setups (Port von src/lib/Phase2.ps1; Unattend-Komponente Microsoft-Windows-UnattendedJoin im specialize-Pass).
/// Manuell ein-/ausschaltbar: phase2.enabled (Standard: aus) + phase2.mode = domain.
/// Der Build legt NUR Domaene, OU und Namensschema in die runtime.json (keine Geheimnisse). Join-Konto und Kennwort werden erst in der WinPE
/// beim Techniker abgefragt, nur in die kurzlebige unattend.runtime.xml (RAM) gerendert und nach dem Setup geloescht; sie gehoeren niemals in
/// Konfiguration, Image, Manifest oder Logs. Entra-Join ist per Unattend nicht moeglich und nicht umgesetzt.</summary>
public static class Phase2
{
    public static readonly string[] PromptNames = { "JoinAccount", "JoinPassword" };

    /// <summary>Teil der runtime.json (rein): aktiv nur bei phase2.enabled UND mode = domain.</summary>
    public static JsonObject GetDomainJoinRuntime(WinImagerConfig config) => new()
    {
        ["enabled"] = config.Bool("phase2.enabled") && string.Equals(Jx.Str(config, "phase2.mode"), "domain", StringComparison.OrdinalIgnoreCase),
        ["name"] = Jx.Str(config, "phase2.domain.name"),
        ["ou"] = Jx.Str(config, "phase2.domain.ou"),
        ["computerNameMode"] = Jx.Str(config, "phase2.domain.computerNameMode"),
        ["computerNamePrefix"] = Jx.Str(config, "phase2.domain.computerNamePrefix"),
    };

    /// <summary>Was Phase 2 zum Build beitraegt. Wirft bei aktiviertem Phase 2 mit mode != domain.</summary>
    public static Phase2Contribution GetContribution(WinImagerConfig config)
    {
        if (!config.Bool("phase2.enabled"))
            return new Phase2Contribution(false, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), GetDomainJoinRuntime(config));
        if (!string.Equals(Jx.Str(config, "phase2.mode"), "domain", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Phase 2 mit mode '{Jx.Str(config, "phase2.mode")}' ist nicht umgesetzt (nur mode = domain).");
        return new Phase2Contribution(true, Array.Empty<string>(), Array.Empty<string>(), PromptNames, GetDomainJoinRuntime(config));
    }
}
