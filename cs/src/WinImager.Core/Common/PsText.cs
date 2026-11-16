using System.Text;

namespace WinImager.Core;

/// <summary>Texte sicher in erzeugte PowerShell-Skripte einbetten.
/// Einfache Anführungszeichen reichen nicht: PowerShell beendet '…'-Strings auch an typografischen Hochkommas (‘ ’ ‚ ‛).
/// Deshalb wird der Text Base64-kodiert eingebettet und erst zur Laufzeit dekodiert – im Skripttext steht kein Zeichen des Werts.</summary>
public static class PsText
{
    /// <summary>PowerShell-Ausdruck, der genau <paramref name="value"/> ergibt.</summary>
    public static string Literal(string value)
        => "([System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "')))";

    /// <summary>PowerShell-Anweisung, die <paramref name="expression"/> als Base64 (UTF-8) mit Präfix ausgibt – unabhängig von der Codepage der Konsole.</summary>
    public static string WriteBase64(string prefix, string expression)
        => $"Write-Output ('{prefix}' + [System.Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes([string]({expression}))))";
}
