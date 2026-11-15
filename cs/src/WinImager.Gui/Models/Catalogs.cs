namespace WinImager.Gui.Models;

public sealed record LanguageInfo(string Tag, string Name, string Keyboard)
{
    public string Text => $"{Name}   [{Tag}]";
}

public sealed record AppChoice(string Pattern, string Label);
public sealed record TimeZoneChoice(string Id, string Text);

/// <summary>Auswahllisten der Oberflaeche (Port aus Language.ps1 und Customize.ps1).</summary>
public static class Catalogs
{
    public static IReadOnlyList<LanguageInfo> Languages { get; } = new LanguageInfo[]
    {
        new("de-DE", "Deutsch (Deutschland)", "0407:00000407"), new("de-AT", "Deutsch (Österreich)", "0C07:00000407"), new("de-CH", "Deutsch (Schweiz)", "0807:00000807"),
        new("en-US", "Englisch (USA)", "0409:00000409"), new("en-GB", "Englisch (Vereinigtes Königreich)", "0809:00000809"),
        new("fr-FR", "Französisch (Frankreich)", "040C:0000040C"), new("fr-BE", "Französisch (Belgien)", "080C:0000080C"), new("fr-CH", "Französisch (Schweiz)", "100C:0000100C"),
        new("es-ES", "Spanisch (Spanien)", "0C0A:0000040A"), new("it-IT", "Italienisch (Italien)", "0410:00000410"),
        new("nl-NL", "Niederländisch (Niederlande)", "0413:00020409"), new("nl-BE", "Niederländisch (Belgien)", "0813:00000813"),
        new("pt-PT", "Portugiesisch (Portugal)", "0816:00000816"), new("pt-BR", "Portugiesisch (Brasilien)", "0416:00000416"),
        new("pl-PL", "Polnisch (Polen)", "0415:00000415"), new("cs-CZ", "Tschechisch (Tschechien)", "0405:00000405"), new("sk-SK", "Slowakisch (Slowakei)", "041B:0000041B"),
        new("hu-HU", "Ungarisch (Ungarn)", "040E:0000040E"), new("ro-RO", "Rumänisch (Rumänien)", "0418:00000418"), new("bg-BG", "Bulgarisch (Bulgarien)", "0402:00000402"),
        new("hr-HR", "Kroatisch (Kroatien)", "041A:0000041A"), new("sl-SI", "Slowenisch (Slowenien)", "0424:00000424"), new("el-GR", "Griechisch (Griechenland)", "0408:00000408"),
        new("da-DK", "Dänisch (Dänemark)", "0406:00000406"), new("sv-SE", "Schwedisch (Schweden)", "041D:0000041D"), new("nb-NO", "Norwegisch Bokmal (Norwegen)", "0414:00000414"),
        new("fi-FI", "Finnisch (Finnland)", "040B:0000040B"), new("tr-TR", "Türkisch (Türkei)", "041F:0000041F"),
        new("ru-RU", "Russisch (Russland)", "0419:00000419"), new("uk-UA", "Ukrainisch (Ukraine)", "0422:00000422"),
        new("ja-JP", "Japanisch (Japan)", "0411:00000411"), new("ko-KR", "Koreanisch (Korea)", "0412:00000412"),
        new("zh-CN", "Chinesisch vereinfacht (China)", "0804:00000804"), new("zh-TW", "Chinesisch traditionell (Taiwan)", "0404:00000404"),
        new("ar-SA", "Arabisch (Saudi-Arabien)", "0401:00000401"), new("he-IL", "Hebräisch (Israel)", "040D:0000040D"),
    };

    public static string[] StandardFodNames { get; } = { "Basic", "OCR", "Handwriting", "TextToSpeech", "Speech" };

    public static IReadOnlyList<TimeZoneChoice> TimeZones()
    {
        var list = new List<TimeZoneChoice>();
        try { list.AddRange(TimeZoneInfo.GetSystemTimeZones().Select(z => new TimeZoneChoice(z.Id, $"{z.DisplayName}   [{z.Id}]"))); }
        catch { /* Fallback unten */ }
        if (!list.Any(z => z.Id == "W. Europe Standard Time"))
        {
            list = new List<TimeZoneChoice>
            {
                new("W. Europe Standard Time", "(UTC+01:00) Amsterdam, Berlin, Bern, Rom, Stockholm, Wien   [W. Europe Standard Time]"),
                new("GMT Standard Time", "(UTC+00:00) Dublin, Edinburgh, Lissabon, London   [GMT Standard Time]"),
                new("Central Europe Standard Time", "(UTC+01:00) Belgrad, Bratislava, Budapest, Ljubljana, Prag   [Central Europe Standard Time]"),
                new("Romance Standard Time", "(UTC+01:00) Brüssel, Kopenhagen, Madrid, Paris   [Romance Standard Time]"),
                new("E. Europe Standard Time", "(UTC+02:00) Chisinau   [E. Europe Standard Time]"),
                new("FLE Standard Time", "(UTC+02:00) Helsinki, Kiew, Riga, Sofia, Tallinn, Vilnius   [FLE Standard Time]"),
                new("Turkey Standard Time", "(UTC+03:00) Istanbul   [Turkey Standard Time]"),
                new("Eastern Standard Time", "(UTC-05:00) Ostküste (USA und Kanada)   [Eastern Standard Time]"),
                new("Pacific Standard Time", "(UTC-08:00) Pazifikküste (USA und Kanada)   [Pacific Standard Time]"),
            };
        }
        return list;
    }

    public static IReadOnlyList<AppChoice> AppCandidates { get; } = new AppChoice[]
    {
        new("Clipchamp.Clipchamp", "Clipchamp (Videoeditor)"), new("Microsoft.BingNews", "Nachrichten (Bing News)"), new("Microsoft.BingWeather", "Wetter"),
        new("Microsoft.BingSearch", "Bing-Suche"), new("Microsoft.GamingApp", "Xbox-App"), new("Microsoft.XboxGamingOverlay", "Xbox Game Bar"),
        new("Microsoft.Xbox.TCUI", "Xbox TCUI"), new("Microsoft.XboxSpeechToTextOverlay", "Xbox Speech-to-Text"),
        new("Microsoft.MicrosoftSolitaireCollection", "Solitaire Collection"), new("Microsoft.WindowsFeedbackHub", "Feedback-Hub"),
        new("Microsoft.GetHelp", "Hilfe anfordern"), new("Microsoft.Getstarted", "Tipps"), new("Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office-Hub)"),
        new("Microsoft.OutlookForWindows", "Neues Outlook"), new("Microsoft.People", "Kontakte"), new("Microsoft.PowerAutomateDesktop", "Power Automate"),
        new("Microsoft.Todos", "Microsoft To Do"), new("Microsoft.WindowsMaps", "Karten"), new("Microsoft.ZuneMusic", "Medienwiedergabe (Groove)"),
        new("Microsoft.ZuneVideo", "Filme & TV"), new("Microsoft.YourPhone", "Link zu Windows / Phone Link"), new("MicrosoftCorporationII.QuickAssist", "Schnellhilfe"),
        new("MSTeams", "Microsoft Teams (Privat)"), new("Microsoft.549981C3F5F10", "Cortana"), new("Microsoft.Windows.DevHome", "Dev Home"),
        new("Microsoft.MicrosoftStickyNotes", "Haftnotizen"), new("Microsoft.Copilot", "Copilot"),
    };

    /// <summary>"Typische Auswahl" fuer Firmen-Clients; vor Einsatz fachlich pruefen.</summary>
    public static IReadOnlySet<string> RecommendedApps { get; } = new HashSet<string>
    {
        "Clipchamp.Clipchamp", "Microsoft.BingNews", "Microsoft.BingWeather", "Microsoft.GamingApp", "Microsoft.XboxGamingOverlay",
        "Microsoft.Xbox.TCUI", "Microsoft.XboxSpeechToTextOverlay", "Microsoft.MicrosoftSolitaireCollection", "Microsoft.WindowsFeedbackHub",
        "Microsoft.GetHelp", "Microsoft.Getstarted", "Microsoft.MicrosoftOfficeHub", "Microsoft.People", "Microsoft.PowerAutomateDesktop",
        "Microsoft.WindowsMaps", "Microsoft.ZuneMusic", "Microsoft.ZuneVideo", "Microsoft.YourPhone", "MSTeams", "Microsoft.549981C3F5F10",
    };

    public static string? SoftwareTypeFromPath(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".exe" => "exe",
        ".msi" => "msi",
        ".ps1" => "ps1",
        ".cmd" or ".bat" => "cmd",
        _ => null,
    };
}
