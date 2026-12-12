namespace WinImager.Gui.Models;

// Datenmodell der Oberflaeche: Seiten, Felder und Tabellen.
// Die Seiten werden daraus erzeugt; die Anzeige liegt in Views/ und ViewModels/.

public enum FieldType { Text, Int, Bool, Enum, Path, Lines }
public enum PickKind { None, File, Folder }
public enum PageKind { Standard, Apps, Drivers, Apply }

public sealed record GuiField(string Path, string Label, FieldType Type, string[]? Options = null,
    PickKind Pick = PickKind.None, string? Filter = null, string? Info = null);

public sealed record GuiColumn(string Name, string Header, string[]? Options = null, double Width = 0);

public sealed record GuiGrid(string Id, string ConfigPath, string Title, string Description, IReadOnlyList<GuiColumn> Columns);

/// <summary>Optionale Karte einer Seite: fasst zusammengehoerige Felder (nach Pfad) unter einer Ueberschrift zusammen.</summary>
public sealed record GuiCard(string Title, string Icon, string? Description, string[] Paths);

public sealed record GuiPage(string Id, string Title, string Group, string Icon, string Help,
    IReadOnlyList<GuiField> Fields, string? GridId = null, PageKind Kind = PageKind.Standard, bool Inventory = false,
    IReadOnlyList<GuiCard>? Cards = null);

public static class GuiModel
{
    const string IsoFilter = "ISO-Dateien (*.iso)|*.iso";
    const string XmlFilter = "XML-Dateien (*.xml)|*.xml";
    const string JsonFilter = "JSON-Dateien (*.json)|*.json";

    static GuiField T(string p, string l) => new(p, l, FieldType.Text);
    static GuiField I(string p, string l) => new(p, l, FieldType.Int);
    static GuiField B(string p, string l) => new(p, l, FieldType.Bool);
    static GuiField L(string p, string l) => new(p, l, FieldType.Lines);
    /// <summary>Haengt dem Feld einen Erklaerungstext an (Info-Knopf neben der Beschriftung).</summary>
    static GuiField Info(GuiField f, string info) => f with { Info = info };
    static GuiField E(string p, string l, params string[] o) => new(p, l, FieldType.Enum, o);
    static GuiField F(string p, string l, string filter) => new(p, l, FieldType.Path, null, PickKind.File, filter);
    static GuiField D(string p, string l) => new(p, l, FieldType.Path, null, PickKind.Folder);

    /// <summary>Selten nötige Einstellungen: stehen je Seite unter "Erweiterte Einstellungen" (eingeklappt), damit die Seiten übersichtlich bleiben.</summary>
    static readonly HashSet<string> AdvancedPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "source.autoDetectFolders", "source.minFreeGb", "paths.logDir", "paths.adkRoot", "logging.level", "logging.keepBuilds",
        "updates.catalog.includeNet", "updates.catalog.includeSafeOs", "updates.catalog.allowPreview", "updates.requireLcu",
        "updates.resetBase", "updates.applyToBootWim", "updates.updateWinRe", "updates.folder",
        "drivers.essentialClasses", "drivers.dell.osCode", "drivers.dell.winpeAuto", "drivers.winpeStoragePack", "drivers.onNoMatch",
        "settings.privacy.disableTailoredExperiences", "settings.privacy.disableOneDriveSync", "settings.privacy.disableWidgets",
        "settings.bitlocker.encryptionMethod", "settings.power.lidCloseAction", "settings.power.fastStartup",
        "iso.splitSizeMb", "iso.splitWim", "iso.recompressWim", "iso.secureBoot2023",
        "disk.efiMb", "disk.recoveryMb", "disk.minDiskGb",
        "phase2.domain.computerNamePrefix", "phase2.domain.ou",
        "smokeTest.memoryGB", "smokeTest.diskGB", "smokeTest.cpuCount", "smokeTest.switchName", "smokeTest.installTimeoutMin", "smokeTest.keepVm",
    };
    public static bool IsAdvanced(string path) => AdvancedPaths.Contains(path);
    public static IReadOnlyCollection<string> AdvancedFieldPaths => AdvancedPaths;

    /// <summary>Reihenfolge wie die Navigation: Quellen, Integration, Einstellungen, Setup, Anwenden.</summary>
    public static IReadOnlyList<GuiPage> Pages { get; } = new GuiPage[]
    {
        new("source", "Quelle", "QUELLEN", "Disc",
            "Windows-11-Quell-ISO, Edition und Arbeitsverzeichnisse. Die ISO muss die neueste Version sein; der Build wird aus dem Image gelesen. Mit der automatischen Erkennung (manuell ein-/ausschaltbar) sucht das Programm die Windows- und die Sprach-/FoD-ISO selbst; die Art erkennt es am Inhalt, nicht am Dateinamen.",
            new[]
            {
                B("source.autoDetect", "ISOs automatisch erkennen (ersetzt beim Start der GUI und beim Build die beiden ISO-Pfade)"),
                L("source.autoDetectFolders", "Suchordner für die Erkennung (eine pro Zeile; leer = input\\iso und input\\langpack)"),
                F("source.isoPath", "Windows-11-ISO", IsoFilter),
                T("source.edition", "Edition (exakter Image-Name, z. B. Windows 11 Pro oder Windows 11 Enterprise)"),
                I("source.minFreeGb", "Mindestens freier Platz (GB)"),
                D("paths.workDir", "Arbeitsverzeichnis"),
                D("paths.outputDir", "Ausgabeverzeichnis"),
                D("paths.logDir", "Log-Verzeichnis"),
                T("paths.adkRoot", "ADK-Pfad (auto = automatisch suchen)"),
                B("prerequisites.allowBuildMismatch", "Build-Abweichung von ADK/Sprach-ISO nur warnen (statt abbrechen)"),
                E("logging.level", "Log-Detailgrad", "Debug", "Info", "Warn", "Error"),
                I("logging.keepBuilds", "Build-Logs behalten"),
            },
            Cards: new[]
            {
                new GuiCard("Windows-Image", "Disc",
                    "Das Programm sucht die Windows- und die Sprach-/FoD-ISO selbst und erkennt die Art am Inhalt, nicht am Dateinamen.",
                    new[] { "source.autoDetect", "source.isoPath", "source.edition", "prerequisites.allowBuildMismatch" }),
                new GuiCard("Verzeichnisse", "Archive", "Arbeitsdateien und das fertige Image.",
                    new[] { "paths.workDir", "paths.outputDir" }),
            }),
        new("languages", "Sprachen", "QUELLEN", "Globe",
            "Basissprache, zusätzliche Anzeigesprachen, Tastatur und Zeitzone. Mit \"Sprachen auswählen...\" per Liste statt Code-Eingabe. Die Language-Pack-/FoD-ISO muss zur Build-Version des Images passen.",
            new[]
            {
                T("languages.base", "Basissprache"),
                L("languages.additional", "Zusätzliche Anzeigesprachen (eine pro Zeile)"),
                T("languages.inputLocale", "Tastatur (z. B. 0407:00000407 = Deutsch)"),
                T("languages.timeZone", "Zeitzone (Windows-ID)"),
                F("languages.lpFodIsoPath", "Languages-and-Optional-Features-ISO", IsoFilter),
                Info(B("languages.fodEnabled", "Features on Demand installieren"),
                    "Features on Demand sind optionale Sprachfunktionen wie Handschrift, Spracherkennung, Texterkennung (OCR) oder Sprachausgabe. Sie kommen aus der Languages-and-Optional-Features-ISO.\n\n" +
                    "Aus: Es werden keine Features on Demand installiert, die Liste darunter wird ignoriert und dafür ist keine Sprach-ISO nötig.\n" +
                    "An: Die Einträge der Liste werden installiert (Sprach-ISO erforderlich)."),
                L("languages.fods", "Features on Demand (eine pro Zeile)"),
            }),
        new("updates", "Updates", "INTEGRATION", "Update",
            "Updates werden aus dem Microsoft Update Catalog geladen und/oder manuell abgelegt. Reihenfolge: SSU, LCU (Checkpoint-Updates liefert der Katalog-Download automatisch mit), .NET, SafeOS.",
            new[]
            {
                B("updates.catalog.enabled", "Aus dem Update Catalog herunterladen"),
                T("updates.catalog.osVersion", "Windows-Version (z. B. 25H2)"),
                E("updates.catalog.architecture", "Architektur", "x64", "arm64"),
                B("updates.catalog.includeLcu", "Kumulatives Update (LCU)"),
                B("updates.catalog.includeNet", ".NET-Update"),
                B("updates.catalog.includeSafeOs", "Safe-OS-Dynamic-Update (WinRE)"),
                B("updates.requireLcu", "Build abbrechen, wenn kein kumulatives Update integriert wurde"),
                B("updates.catalog.allowPreview", "Vorabversionen (Preview) zulassen"),
                D("updates.folder", "Update-Ordner (Downloads und manuelle Dateien)"),
                B("updates.resetBase", "Komponentenbereinigung mit /ResetBase"),
                B("updates.applyToBootWim", "Kumulatives Update auch in die boot.wim"),
                B("updates.updateWinRe", "WinRE aktualisieren"),
            }, GridId: "updates"),
        new("drivers", "Treiber", "INTEGRATION", "Component1",
            "Herstellerunabhängig: Ein Ordner pro Modell (entpacktes Treiberpaket), getrennt und austauschbar. Der Wrapper erkennt das Modell beim Installieren und lädt nur das passende Paket. Treiberquellen (Dell, HP, Lenovo, Microsoft Surface, manueller Import, Update Catalog per Hardware-ID) lassen sich einzeln ein- und ausschalten. Die Spalte Umfang steuert je Modell, ob das ganze Paket (all) oder nur die wichtigen Treiber (essential) aufs Medium kommen (leer = globale Einstellung). Standardmäßig kommen nur die wichtigsten Treiber (Speicher, Netzwerk, Chipsatz) ins Image, den Rest prüft danach das Update-Werkzeug des Herstellers. Pakete lassen sich automatisch laden (Modellsuche oder \"Dieses Gerät erkennen\"); mit \"Beim Build aktualisieren\" prüft der Build wie bei den Windows-Updates auf neuere Pakete.",
            new[]
            {
                D("drivers.root", "Treiber-Stammordner"),
                B("drivers.essentialOnly", "Nur die wichtigsten Treiber ins Image (Speicher, Netzwerk, Chipsatz) - Rest übernimmt das Update-Werkzeug des Herstellers"),
                L("drivers.essentialClasses", "Wichtige INF-Klassen (eine pro Zeile; SCSIAdapter = RAID/VMD/NVMe, HDC = SATA, Net = LAN/WLAN, System = Chipsatz)"),
                B("drivers.autoUpdate", "Treiberpakete beim Build automatisch laden und aktualisieren (Dell, HP, Lenovo, Surface) - fehlende Pakete werden heruntergeladen"),
                B("drivers.dell.winpeAuto", "WinPE-Speichertreiber (RAID/VMD) automatisch aus dem Dell-Katalog laden"),
                E("drivers.dell.osCode", "Dell-Paket für Betriebssystem", "Windows11", "Windows10"),
                D("drivers.winpeStoragePack", "WinPE-Speichertreiber manuell (optional, Ordner; hat Vorrang vor der Automatik nur wenn gesetzt)"),
                E("drivers.onNoMatch", "Wenn kein Paket passt", "prompt", "continue", "abort"),
            }, GridId: "drivers", Kind: PageKind.Drivers),
        new("software", "Programme", "INTEGRATION", "Cube",
            "Vorinstallierte Programme (z. B. Agent-Client). Installer und Zusatzdateien (z. B. Konfigdatei) werden unverändert ins Image kopiert und beim ersten Start in Listenreihenfolge installiert. Inhalte werden nie gelesen oder angezeigt. Serverdaten/Zugangsdaten gehören in die Konfigdatei, nicht in die Argumente.",
            Array.Empty<GuiField>(), GridId: "software"),
        new("apps", "Windows-Apps", "INTEGRATION", "Layout",
            "Vorinstallierte Windows-Apps aus dem Image entfernen (Haken = App wird installiert (bleibt im Image); ohne Haken wird sie entfernt). System-Apps (Store, App-Installer, Sicherheit, Laufzeiten, Codecs) sind geschützt und werden nie entfernt. Entfernte Apps lassen sich nur mit einer neuen ISO zurückholen; ob eine App entbehrlich ist, sollte die Fachabteilung bestätigen.",
            Array.Empty<GuiField>(), Kind: PageKind.Apps),
        new("features", "Features & Funktionen", "INTEGRATION", "MixerHorizontal",
            "Windows-Features und Funktionen im Image ein- oder ausschalten. Je Zeile ein Name. Die genauen Namen wählen Sie am besten über \"Inventar aus ISO lesen...\". Neben jedem Feld erklärt der Info-Knopf (i) die Eingabe mit Beispielen. Unbekannte Namen brechen den Build ab (abschaltbar).",
            new[]
            {
                Info(L("features.enable", "Features aktivieren (eine pro Zeile)"),
                    "Schaltet Windows-Features im Image ein. Ein Feature-Name pro Zeile (DISM-Name).\n\n" +
                    "Beispiele:\n" +
                    "NetFx3  =  .NET Framework 3.5 (braucht den Ordner sources\\sxs der Windows-ISO)\n" +
                    "Microsoft-Hyper-V-All  =  Hyper-V\n" +
                    "Microsoft-Windows-Subsystem-Linux  =  WSL\n\n" +
                    "Die genauen Namen zeigt \"Inventar aus ISO lesen...\". Ein Feature darf nicht gleichzeitig in der Liste zum Deaktivieren stehen."),
                Info(L("features.disable", "Features deaktivieren (eine pro Zeile)"),
                    "Schaltet Windows-Features im Image aus. Ein Feature-Name pro Zeile (DISM-Name).\n\n" +
                    "Beispiele:\n" +
                    "SMB1Protocol  =  altes SMB1-Protokoll (aus Sicherheitsgründen oft abgeschaltet)\n" +
                    "MicrosoftWindowsPowerShellV2Root  =  veraltetes Windows PowerShell 2.0\n\n" +
                    "Das Feature bleibt im Image vorhanden und lässt sich später wieder einschalten, ausser Sie aktivieren die Option darunter."),
                Info(B("features.removePayload", "Beim Deaktivieren die Dateien aus dem Image entfernen (/Remove)"),
                    "Aus: Das Feature wird nur ausgeschaltet und bleibt im Image (später wieder aktivierbar).\n" +
                    "Ein: Die Dateien des Features werden mit /Remove ganz aus dem Image gelöscht. Das spart Platz, das Feature lässt sich später aber nur mit einer Installationsquelle wieder holen."),
                Info(B("features.failOnUnknown", "Build abbrechen bei unbekannten Feature-Namen"),
                    "Empfohlen. Steht ein Name in den Listen, den das Image nicht kennt (Tippfehler oder anderer Windows-Build), bricht der Build ab, statt den Fehler zu übergehen. Ist die Option aus, gibt es nur eine Warnung im Log."),
                Info(L("capabilities.remove", "Funktionen (Capabilities) entfernen (eine pro Zeile, Name ohne Version)"),
                    "Funktionen sind kleine Windows-Bausteine (\"Features on Demand\"). Sie werden mit dem Namen ohne Versionsnummer angegeben, ein Name pro Zeile.\n\n" +
                    "Beispiele:\n" +
                    "Microsoft.Windows.MSPaint  =  Paint\n" +
                    "Browser.InternetExplorer  =  Internet-Explorer-Modus\n" +
                    "App.StepsRecorder  =  Problemaufzeichnung\n\n" +
                    "Die genauen Namen zeigt \"Inventar aus ISO lesen...\"."),
                Info(L("capabilities.add", "Funktionen (Capabilities) installieren (Quelle: Sprach-/FoD-ISO)"),
                    "Installiert zusätzliche Funktionen ins Image. Die Dateien kommen aus der Sprach-/FoD-ISO (Languages and Optional Features), die zur Build-Version der Windows-ISO passen muss. Ein Name pro Zeile, ohne Versionsnummer, z. B. OpenSSH.Client. Die genauen Namen zeigt \"Inventar aus ISO lesen...\"."),
            }, Inventory: true),
        new("privacy", "Datenschutz & Telemetrie", "EINSTELLUNGEN", "LockClosed",
            "Richtlinien im Image (Registry): Datenschutz, Telemetrie, Vorschläge. Alles ist standardmäßig AUS bzw. \"unverändert\". Welche Richtlinie in welcher Windows-Edition wirkt, hängt von Edition und Build ab; die Einstellungen sollten mit Datenschutz/Betriebsrat abgestimmt werden (keine Rechtsberatung).",
            new[]
            {
                E("settings.telemetry.level", "Diagnosedaten (Telemetrie)", "unchanged", "security", "basic", "enhanced", "full"),
                B("settings.telemetry.disableFeedbackNotifications", "Feedback-Benachrichtigungen ausschalten"),
                B("settings.privacy.disableAdvertisingId", "Werbe-ID deaktivieren"),
                B("settings.privacy.disableTailoredExperiences", "Maßgeschneiderte Erlebnisse (Diagnosedaten) deaktivieren"),
                B("settings.privacy.disableActivityHistory", "Aktivitätsverlauf deaktivieren"),
                B("settings.privacy.disableLocation", "Standortdienst deaktivieren"),
                B("settings.privacy.disableWebSearch", "Websuche im Startmenü deaktivieren"),
                B("settings.privacy.disableConsumerContent", "Vorschläge und automatisch installierte Store-Apps (Consumer-Inhalte) deaktivieren"),
                B("settings.privacy.disableCopilot", "Copilot deaktivieren"),
                B("settings.privacy.disableRecall", "Recall (Schnappschüsse/KI-Datenanalyse) deaktivieren"),
                B("settings.privacy.disableWidgets", "Widgets/News-Feed per Richtlinie abschalten"),
                B("settings.privacy.disableOneDriveSync", "OneDrive-Dateisynchronisation per Richtlinie sperren"),
            }),
        new("edge", "Microsoft Edge", "EINSTELLUNGEN", "Link2",
            "Startseite und Startverhalten per Edge-Richtlinie. Die Einstellungen gelten für alle Benutzer (Richtlinie), nicht nur für neue Profile.",
            new[]
            {
                B("settings.edge.enabled", "Edge-Richtlinien setzen"),
                T("settings.edge.homepage", "Startseite (https://...)"),
                T("settings.edge.newTabPage", "Neue-Tab-Seite (https://...)"),
                E("settings.edge.startupMode", "Beim Start öffnen", "unchanged", "homepage", "newtab", "restore"),
                B("settings.edge.showHomeButton", "Startseite-Schaltfläche anzeigen"),
                B("settings.edge.hideFirstRun", "Willkommensseite beim ersten Start ausblenden"),
            }),
        new("shell", "Standard-Apps & Startmenü", "EINSTELLUNGEN", "ViewGrid",
            "Standard-Apps (Dateitypen/Protokolle) und Startmenü-/Taskleisten-Layout für NEUE Benutzerprofile. Standard-Apps: entweder eine exportierte XML-Datei ODER Zeilen \"Endung|ProgId|Anzeigename\" (z. B. .pdf|AcroExch.Document.DC|Adobe Acrobat); die ProgId muss auf dem Zielsystem existieren. Layout: LayoutModification.json (Startmenü-Pins) bzw. .xml (Taskleiste) nach Microsoft-Schema [prüfen: Verhalten je Edition/Build].",
            new[]
            {
                F("settings.defaultApps.associationsFile", "Standard-Apps-Datei (XML, DISM-Export)", XmlFilter),
                L("settings.defaultApps.associations", "Oder Zuordnungen (eine pro Zeile: Endung|ProgId|Anzeigename)"),
                F("settings.startMenu.layoutFile", "Startmenü-Layout (LayoutModification.json)", JsonFilter),
                F("settings.startMenu.taskbarLayoutFile", "Taskleisten-Layout (LayoutModification.xml)", XmlFilter),
            }),
        new("bitpower", "BitLocker & Energie", "EINSTELLUNGEN", "LightningBolt",
            "BitLocker-Vorbereitung: nur Richtlinien (Verschlüsselungsstärke, optional automatische Geräteverschlüsselung verhindern). Es wird NICHT verschlüsselt und es entstehen keine Wiederherstellungsschlüssel; die Verschlüsselung folgt später per Richtlinie/Intune mit Schlüssel-Hinterlegung. Energieeinstellungen werden beim ersten Start per powercfg gesetzt (-1 = unverändert, 0 = nie).",
            new[]
            {
                B("settings.bitlocker.prepare", "BitLocker vorbereiten (Richtlinien setzen)"),
                E("settings.bitlocker.encryptionMethod", "Verschlüsselungsstärke", "XtsAes256", "XtsAes128"),
                B("settings.bitlocker.preventAutoDeviceEncryption", "Automatische Geräteverschlüsselung verhindern"),
                B("settings.power.enabled", "Energieeinstellungen setzen"),
                E("settings.power.scheme", "Energieschema", "unchanged", "balanced", "highPerformance", "powerSaver"),
                I("settings.power.monitorTimeoutMin", "Bildschirm ausschalten nach (Minuten, -1 = unverändert, 0 = nie)"),
                I("settings.power.sleepTimeoutMin", "Standby nach (Minuten, -1 = unverändert, 0 = nie)"),
                E("settings.power.hibernate", "Ruhezustand", "unchanged", "off"),
                E("settings.power.fastStartup", "Schnellstart", "unchanged", "off"),
                E("settings.power.lidCloseAction", "Aktion beim Zuklappen (Notebook)", "unchanged", "nothing", "sleep", "hibernate", "shutdown"),
            }),
        new("registry", "Eigene Registry-Werte", "EINSTELLUNGEN", "Code",
            "Eigene Registry-Werte ins Image schreiben. HKLM nur unter SOFTWARE\\ und SYSTEM\\CurrentControlSet\\; HKCU = Default-Benutzer (gilt für neue Profile). Werte werden nicht ins Log geschrieben. Keine Zugangsdaten eintragen.",
            Array.Empty<GuiField>(), GridId: "registry"),
        new("oobe", "Setup / OOBE", "SETUP", "Play",
            "Seiten der Ersteinrichtung überspringen und Editionsauswahl.",
            new[]
            {
                B("oobe.hideEula", "Lizenzbedingungen-Seite ausblenden"),
                B("oobe.hideNetwork", "Netzwerkseite ausblenden"),
                B("oobe.hideAccount", "Konto-Seiten ausblenden"),
                B("oobe.hidePrivacy", "Datenschutzseiten ausblenden"),
                E("productKey.mode", "Produktschlüssel (generic = passend zur Edition, ohne Eingabe; none = Firmware-Schlüssel oder Eingabe)", "generic", "none"),
            }),
        new("account", "Temporäres Konto", "SETUP", "Person",
            "Lokales Administratorkonto für die Ersteinrichtung. Das Passwort wird nie gespeichert: zufällig bei der Installation (wird einmal angezeigt) oder dort eingegeben.",
            new[]
            {
                T("account.name", "Kontoname"),
                E("account.passwordSource", "Passwortquelle", "random-at-install", "prompt-at-install"),
                I("account.autoLogonCount", "Automatische Anmeldungen"),
                E("account.cleanup.mode", "Aufräumen", "task-on-join", "manual-script", "none"),
                E("account.cleanup.action", "Aktion beim Aufräumen", "remove", "disable"),
            }),
        new("disk", "Datenträger & Sicherheit", "SETUP", "Archive",
            "Die erste interne Platte (UEFI/GPT) wird gelöscht. USB-/SD-Medien und die Platte mit dem Installationsmedium werden nie gewählt. Vor dem Löschen erfolgt IMMER eine Sicherheitsabfrage (nicht abschaltbar).",
            new[]
            {
                E("safety.confirmationMode", "Bestätigung per", "type-serial-suffix", "type-word"),
                I("disk.efiMb", "EFI-Partition (MB)"),
                I("disk.recoveryMb", "Recovery-Partition (MB)"),
                I("disk.minDiskGb", "Mindestgröße der Zielplatte (GB)"),
            }),
        new("iso", "ISO", "SETUP", "Disc",
            "ISO-Erzeugung. Größer als 4 GB: install.wim wird gesplittet, damit der Stick auch FAT32-tauglich ist.",
            new[]
            {
                T("iso.label", "Volumenbezeichnung"),
                E("iso.splitWim", "install.wim splitten", "auto", "always", "never"),
                I("iso.splitSizeMb", "SWM-Teilgröße (MB)"),
                B("iso.recompressWim", "install.wim nach dem Servicing neu komprimieren"),
                B("iso.secureBoot2023", "Startdateien mit Secure-Boot-Zertifikat 2023 (neue Geräte; ältere Geräte ohne dieses Zertifikat starten dann nicht)"),
            }),
        new("phase2", "Domänen-Join", "SETUP", "Group",
            "Automatischer Beitritt zu einer Active-Directory-Domäne während der Installation (manuell ein-/ausschaltbar, Standard: aus). Hier steht nur das Ziel: Domäne, OU und Namensschema. Join-Konto und Kennwort werden NIE gespeichert, sondern bei der Installation in der WinPE abgefragt (leer lassen = ohne Join fortfahren). Empfehlung: ein eigenes Konto mit dem Recht, Computerobjekte in der Ziel-OU anzulegen. Der Beitritt braucht beim ersten Start Verbindung zu einem Domänencontroller (LAN/DHCP/DNS). Entra-Join ist per Unattend nicht möglich und nicht umgesetzt.",
            new[]
            {
                B("phase2.enabled", "Domänen-Join in der Installation aktivieren"),
                E("phase2.mode", "Art (domain = Active Directory; entra ist nicht umgesetzt)", "none", "domain", "entra"),
                T("phase2.domain.name", "Domäne (DNS-Name, z. B. corp.example.com)"),
                T("phase2.domain.ou", "Ziel-OU (optional, Distinguished Name)"),
                E("phase2.domain.computerNameMode", "Computername", "windows", "serial"),
                T("phase2.domain.computerNamePrefix", "Präfix des Computernamens (nur bei serial, max. 10 Zeichen)"),
            }),
        new("smoke", "Smoke-Test (Hyper-V)", "ANWENDEN", "Target",
            "Nach dem Build die ISO automatisch in Hyper-V (Generation 2) testen: Wrapper-Eingaben, Installation, postsetup.status.json und Image-Einstellungen werden geprüft. Ergebnis: Bestanden, Durchgefallen oder Nicht ausgeführt (Exitcode 3 bei Durchgefallen). Der Test braucht ein bekanntes Passwort; deshalb wird eine Test-ISO abgeleitet, die sich NUR in Bestätigung (Wort) und Passwort-Eingabe unterscheidet. Dauer typisch 20-60 Minuten; Voraussetzung: Windows mit Hyper-V und Administratorrechten.",
            new[]
            {
                B("smokeTest.enabled", "Nach dem Build automatisch in Hyper-V testen"),
                B("smokeTest.required", "Ohne verwendbares Hyper-V gilt der Build als nicht abgenommen (Exitcode 3)"),
                I("smokeTest.memoryGB", "Arbeitsspeicher der Test-VM (GB)"),
                I("smokeTest.diskGB", "Festplatte der Test-VM (GB)"),
                I("smokeTest.cpuCount", "Prozessoren der Test-VM"),
                T("smokeTest.switchName", "Virtueller Switch (leer = ohne Netzwerk)"),
                I("smokeTest.installTimeoutMin", "Zeitlimit für die Installation (Minuten)"),
                B("smokeTest.keepVm", "Test-VM zur Analyse behalten"),
            }),
        new("apply", "Anwenden", "ANWENDEN", "Rocket",
            "Konfiguration prüfen und ISO bauen. Test in Hyper-V (Gen 2) vor dem Einsatz auf Geräten nicht vergessen.",
            Array.Empty<GuiField>(), Kind: PageKind.Apply),
    };

    /// <summary>Tabellen. Breite 0 = Stern (fuellt), sonst Pixel.</summary>
    public static IReadOnlyDictionary<string, GuiGrid> Grids { get; } = new Dictionary<string, GuiGrid>
    {
        ["updates"] = new("updates", "updates.items", "Manuelle Update-Dateien (zusätzlich zum Katalog)",
            "Reihenfolge der Zeilen = Reihenfolge der Integration innerhalb einer Art.",
            new GuiColumn[] { new("file", "Datei (.msu/.cab)", null, 0), new("kind", "Art", new[] { "SSU", "LCU", "NET", "SafeOS", "Other" }, 140) }),
        ["software"] = new("software", "software.items", "Programme (Reihenfolge = Installationsreihenfolge)",
            "Eine Zeile je Programm. Zusatzdateien mit Semikolon trennen, Erfolgscodes mit Komma.",
            new GuiColumn[]
            {
                new("name", "Name", null, 160), new("enabled", "Aktiv", new[] { "true", "false" }, 80),
                new("installer", "Installer", null, 260), new("files", "Zusatzdateien (Semikolon-getrennt)", null, 240),
                new("args", "Argumente", null, 140), new("type", "Typ", new[] { "exe", "msi", "ps1", "cmd" }, 90),
                new("successCodes", "Erfolgscodes (Komma)", null, 150), new("detectService", "Dienst zur Prüfung", null, 160),
                new("timeoutMin", "Timeout (min)", null, 110), new("deleteStaging", "Dateien danach löschen", new[] { "true", "false" }, 170),
            }),
        ["registry"] = new("registry", "settings.registry", "Registry-Werte (Hive HKLM oder HKCU = Default-Benutzer)",
            "HKLM nur unter SOFTWARE\\ und SYSTEM\\CurrentControlSet\\. Keine Zugangsdaten eintragen.",
            new GuiColumn[]
            {
                new("hive", "Hive", new[] { "HKLM", "HKCU" }, 90), new("path", "Pfad", null, 0), new("name", "Name", null, 200),
                new("type", "Typ", new[] { "DWord", "QWord", "String", "ExpandString" }, 140), new("value", "Wert", null, 200),
            }),
        ["drivers"] = new("drivers", "drivers.models", "Modelle",
            "Eine Zeile je Gerätemodell. Hersteller bestimmt, welche Treiberquelle das Paket liefert.",
            new GuiColumn[]
            {
                new("vendor", "Hersteller", DriverVendors.Ids, 130), new("id", "Modell-ID", null, 170), new("match", "Erkennung (Komma-getrennt)", null, 0),
                new("path", "Ordner", null, 200), new("dellSystemId", "System-ID (Dell)", null, 130),
                new("scope", "Umfang", new[] { "", "essential", "all" }, 110),
            }),
    };

    public static string? GridDefault(string gridId, string column) => (gridId, column) switch
    {
        ("software", "enabled") => "true",
        ("software", "deleteStaging") => "true",
        ("software", "type") => "exe",
        ("software", "successCodes") => "0, 3010, 1641",
        ("software", "timeoutMin") => "15",
        ("software", "args") => "/S",
        ("updates", "kind") => "LCU",
        ("registry", "hive") => "HKLM",
        ("registry", "type") => "DWord",
        ("drivers", "vendor") => "Manual",
        _ => null,
    };
}

/// <summary>Treiberquellen (Ids entsprechen IDriverProvider.Vendor in WinImager.Core).</summary>
public sealed record DriverVendor(string Id, string Name, string Monogram, string Description, bool SupportsSearch);

public static class DriverVendors
{
    public static IReadOnlyList<DriverVendor> All { get; } = new DriverVendor[]
    {
        new("Dell", "Dell", "D", "Dell-Katalog: Modellsuche, Geräteerkennung, automatische Aktualisierung beim Build.", true),
        new("HP", "HP", "HP", "HP-Treiberpakete (Business-Notebooks und -Desktops) über den HP-Katalog.", true),
        new("Lenovo", "Lenovo", "L", "Lenovo-Katalog (ThinkPad, ThinkCentre) nach Maschinentyp.", true),
        new("Microsoft", "Microsoft Surface", "S", "Surface-Treiber- und Firmware-Pakete (MSI/ZIP) von Microsoft.", true),
        new("Manual", "Manueller Import", "+", "Beliebiger Hersteller: eigene Pakete (CAB, EXE, MSI, ZIP) oder bereits entpackte Treiberordner.", false),
        new("Catalog", "Update Catalog (Hardware-ID)", "ID", "Einzelne Treiber über die Hardware-ID aus dem Microsoft Update Catalog.", true),
    };

    public static string[] Ids { get; } = All.Select(v => v.Id).ToArray();
    public static string DisplayName(string id) => All.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase))?.Name ?? id;
}
