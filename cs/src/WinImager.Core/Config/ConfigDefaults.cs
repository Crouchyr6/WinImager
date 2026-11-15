using System.Text.Json.Nodes;

namespace WinImager.Core;

/// <summary>Standardkonfiguration (Port von Get-WinImagerDefaultConfig, src/lib/Config.ps1 inkl. settings aus ImageSettings.ps1).
/// Die Konfiguration enthaelt bewusst KEINE Zugangsdaten, nur Dateipfade und Optionen.</summary>
public static class ConfigDefaults
{
    public const int SchemaVersion = 2;

    /// <summary>Aktivierbare Hersteller-Provider fuer Treiberpakete (drivers.vendors).</summary>
    public static readonly string[] DriverVendors = { "Dell", "HP", "Lenovo", "Microsoft", "Catalog" };

    /// <summary>Erlaubte Werte fuer drivers.models[].vendor (leer = automatisch ueber WMI-Hersteller); zusaetzlich "Manual" fuer eigene Ordner.</summary>
    public static readonly string[] ModelVendors = { "Dell", "HP", "Lenovo", "Microsoft", "Catalog", "Manual" };

    /// <summary>Frische Defaults (jeder Aufruf liefert einen neuen, unabhaengigen Baum).</summary>
    public static WinImagerConfig Create() => new(CreateJson());

    public static JsonObject CreateJson() => WinImagerConfig.Parse(Json).Root;

    // Kommentare im JSON werden von WinImagerConfig.Parse ueberlesen (Dokumentation bleibt 1:1 aus dem PowerShell-Original erhalten).
    const string Json = """
    {
      "schemaVersion": 2,
      "paths": { "workDir": "work", "outputDir": "output", "logDir": "logs", "adkRoot": "auto" },
      "prerequisites": { "allowBuildMismatch": false },   // nur wenn ADK/LP-Build nachweislich kompatibel ist (Warnung statt Abbruch)
      "source": {
        "isoPath": "input/iso/Win11_DE_x64.iso",
        "edition": "Windows 11 Pro",
        "minFreeGb": 60,
        "autoDetect": false,          // true: Windows- und Sprach-/FoD-ISO automatisch erkennen und isoPath/lpFodIsoPath ersetzen (Build und GUI)
        "autoDetectFolders": []       // Suchordner; leer = input/iso und input/langpack (die Ordner der konfigurierten ISOs zaehlen immer mit)
      },
      "languages": {
        "base": "de-DE",
        "additional": [],              // Zusatzsprachen (z. B. en-US): erfordern die Sprach-/FoD-ISO
        "inputLocale": "0407:00000407",
        "timeZone": "W. Europe Standard Time",
        "lpFodIsoPath": "input/langpack/LanguagesAndOptionalFeatures.iso",
        "fodEnabled": true,            // false: Features on Demand ganz auslassen (languages.fods wird ignoriert, keine Sprach-ISO dafür nötig)
        "fods": []                     // Features on Demand (z. B. Basic, OCR, Speech): erfordern die Sprach-/FoD-ISO
      },
      "updates": {
        "folder": "input/updates",
        "items": [],
        "requireLcu": true,           // Build bricht ab, wenn kein kumulatives Update beschafft/integriert wurde
        "resetBase": true,
        "applyToBootWim": true,
        "updateWinRe": true,
        "catalog": {
          "enabled": true,
          "osVersion": "25H2",
          "architecture": "x64",
          "includeLcu": true,
          "includeNet": true,
          "includeSafeOs": true,
          "allowPreview": false,
          "extraQueries": []
        }
      },
      "drivers": {
        "root": "input/drivers",
        "models": [],                 // je Modell: id, match[], path, optional scope, dellSystemId und vendor (Dell|HP|Lenovo|Microsoft|Catalog|Manual; leer = automatisch)
        "winpeStoragePack": "",
        "onNoMatch": "prompt",
        // Aktivierte Hersteller-Provider (Treiberquellen); Standard: alle.
        "vendors": ["Dell", "HP", "Lenovo", "Microsoft", "Catalog"],
        // Katalogquellen ueberschreiben (leer = eingebaute Standardwerte; HTTPS erforderlich, surfacePacks = Dateipfad).
        "vendorCatalogUrls": { "dell": "", "hp": "", "lenovo": "", "updateCatalog": "", "surfacePacks": "" },
        // Nur die wichtigsten Treiber ins Image (Speicher, Netzwerk, Chipsatz); alles weitere uebernimmt Dell Command Update nach der Installation.
        "autoUpdate": true,           // Treiberpakete (Dell, HP, Lenovo, Surface) beim Build automatisch laden bzw. aktualisieren; fehlende Pakete werden geladen
        "essentialOnly": true,
        "essentialClasses": ["SCSIAdapter", "HDC", "Net", "System"],   // INF-Klassen (SCSIAdapter = RAID/VMD/NVMe, HDC = SATA/IDE, Net = LAN/WLAN, System = Chipsatz)
        "dell": {
          "autoUpdate": false,        // beim Build Modelle mit dellSystemId auf das neueste Dell-Paket pruefen/aktualisieren
          "winpeAuto": true,          // WinPE-11-Speichertreiber automatisch laden, wenn winpeStoragePack leer ist
          "osCode": "Windows11",      // Windows11 oder Windows10 (Fallback, falls es kein Windows-11-Paket gibt)
          "cacheHours": 24            // Katalog-Cache
        }
      },
      "software": {
        // Vorinstallierte Programme; Reihenfolge = Installationsreihenfolge. Agent ist nur ein Eintrag.
        "items": [
          {
            "name": "Beispiel-Agent", "enabled": true, "installer": "input/software/Agent/SetupClient.exe",
            "files": ["input/software/Agent/agent-init.dat"], "args": "/S", "type": "exe",
            "successCodes": [0, 3010, 1641], "detectService": "Beispiel-Agent", "timeoutMin": 15, "deleteStagingAfterInstall": true
          }
        ]
      },
      "apps": { "remove": [] },
      "features": { "enable": [], "disable": [], "removePayload": false, "failOnUnknown": true },
      "capabilities": { "remove": [], "add": [] },
      "oobe": { "hideEula": true, "hideNetwork": true, "hideAccount": true, "hidePrivacy": true },
      "account": {
        "name": "WinImagerSetup",
        "passwordSource": "random-at-install",
        "autoLogonCount": 3,
        "cleanup": { "mode": "task-on-join", "action": "remove" }
      },
      "productKey": { "mode": "generic-pro" },
      "disk": { "target": "auto-internal", "layout": "gpt-uefi", "efiMb": 260, "recoveryMb": 1000, "minDiskGb": 60 },
      "safety": { "confirmationMode": "type-serial-suffix" },
      "settings": {
        "privacy": {
          "disableAdvertisingId": false,
          "disableTailoredExperiences": false,
          "disableActivityHistory": false,
          "disableLocation": false,
          "disableWebSearch": false,
          "disableConsumerContent": false,
          "disableCopilot": false,
          "disableRecall": false,
          "disableWidgets": false,
          "disableOneDriveSync": false
        },
        "telemetry": { "level": "unchanged", "disableFeedbackNotifications": false },
        "edge": { "enabled": false, "homepage": "", "newTabPage": "", "startupMode": "unchanged", "showHomeButton": false, "hideFirstRun": false },
        "defaultApps": { "associationsFile": "", "associations": [] },
        "startMenu": { "layoutFile": "", "taskbarLayoutFile": "" },
        "bitlocker": { "prepare": false, "encryptionMethod": "XtsAes256", "preventAutoDeviceEncryption": false },
        "power": { "enabled": false, "scheme": "unchanged", "monitorTimeoutMin": -1, "sleepTimeoutMin": -1, "hibernate": "unchanged", "fastStartup": "unchanged", "lidCloseAction": "unchanged" },
        "registry": []
      },
      "smokeTest": {
        "enabled": false,             // nach dem Build: Test-ISO in Hyper-V (Gen 2) booten und das Ergebnis auswerten
        "required": false,            // true: ohne verwendbares Hyper-V gilt der Build als nicht abgenommen (Exitcode 3)
        "memoryGB": 8,
        "diskGB": 100,
        "cpuCount": 4,
        "switchName": "",
        "installTimeoutMin": 120,
        "keepVm": false
      },
      "iso": { "label": "WINIMAGER_W11", "splitWim": "auto", "splitSizeMb": 3800, "fileSystem": "UDF", "recompressWim": true },
      "phase2": {
        "enabled": false,             // true: Domaenen-Join waehrend des Setups (mode = domain); Zugangsdaten werden nie konfiguriert, sondern in der WinPE abgefragt
        "mode": "none",               // none | domain | entra (entra ist per Unattend nicht moeglich und nicht umgesetzt)
        "domain": {
          "name": "",                 // DNS-Name der Domaene, z. B. corp.example.com
          "ou": "",                   // optional: Ziel-OU (Distinguished Name), z. B. OU=Clients,DC=corp,DC=example,DC=com
          "computerNameMode": "windows",  // windows = Windows vergibt den Namen | serial = Praefix + Seriennummer (max. 15 Zeichen)
          "computerNamePrefix": ""    // optional, nur bei serial (max. 10 Zeichen: Buchstaben, Ziffern, -)
        }
      },
      "logging": { "level": "Info", "keepBuilds": 10 }
    }
    """;
}
