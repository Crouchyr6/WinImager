# Architektur

WinImager besteht aus einem C#/.NET-8-Teil, der die ISO baut, und wenigen PowerShell-Skripten, die erst auf dem Zielgerät laufen (in WinPE bzw. im neuen Windows).

```
cs\WinImagerBuilder.sln
  WinImager.Core   Build-Ablauf und Logik, ohne Oberfläche
    Build       BuildOrchestrator (17 Schritte), StepRunner (progress.json, abort.flag), Prerequisites, AdkInstaller,
                IsoDetect (source.autoDetect), BootWim (WinPE-Komponenten, Wrapper, winpeshl.ini, Secure Boot 2023),
                Payload (SetupComplete, Programme), IsoBuild (ei.cfg, WIM-Split, oscdimg, Manifest), SmokeTest (Hyper-V)
    Common      BuildLog (build.log mit Schwärzung), ProcessRunner, ResumableDownload (5 Versuche, HTTP Range), Konfigzugriff
    Config      Standardwerte, Laden/Speichern, Validierung (deutsche Meldungen), Installationslayout
    Servicing   DismTool, ImageTools, Language (LP/FoD), Updates + CatalogClient (Update Catalog), Customize (Apps/Features/
                Capabilities/Inventar), ImageSettings (Offline-Registry, Zweige WIM_SOFTWARE, WIM_SYSTEM, ...), CabTools
    Drivers     DriverManager, Anbieter Dell/HP/Lenovo/Surface, Update Catalog per Hardware-ID, manueller Import
    Software    Programmliste (Validierung, Payload)
    Unattend    UnattendBuilder (Platzhalterwerte für die Vorlage)
    Phase2      Domänenbeitritt: Ziel in runtime.json, Konto/Kennwort erst zur Laufzeit im Wrapper
  WinImager.Gui    WPF-Oberfläche (MVVM); startet WinImagerBuilder.Cli.exe als Prozess und liest build.log/progress.json
  WinImager.Cli    Kommandozeile (--config, --check-only, --skip-catalog, --keep-work, --smoke-test, --no-smoke-test)
cs\tests\WinImager.Tests   xunit-Tests (Core und GUI-Logik ohne WPF), laufen auch unter Linux

src\lib\Unattend.ps1, WinPE.ps1   EIGENSTÄNDIG (keine Abhängigkeiten), laufen in der boot.wim (Unattend, Plattenwahl, Bestätigung)
src\winpe\          Wrapper + Launcher (kommen in die boot.wim nach X:\WinImager)
src\payload\        SetupComplete.cmd, Invoke-WinImagerPostSetup.ps1 (Programme je Eintrag), Cleanup-TempAccount.ps1 (kommen ins Windows-Image)
src\templates\      unattend.template.xml (Platzhalter {{...}}), keine autounattend.xml
tests\Test-HyperV.ps1   eigenständiger Hyper-V-Smoke-Test; der Build ruft ihn mit --smoke-test auf
installer\WinImager.iss Inno-Setup-Skript
```

Die Oberfläche fordert über ihr Manifest selbst Administratorrechte an. Die Kommandozeile muss aus einer Konsole mit Administratorrechten gestartet werden.

## Medium (ISO) – was wohin kommt
- `sources\install.wim|swm` (gewählte Edition, aktualisiert, mit Sprachen und Payload), `sources\boot.wim` (Index 2 mit Wrapper), `sources\ei.cfg`
- `WinImager\Drivers\<Modell-ID>\` (entpackte Herstellerpakete, je Modell austauschbar), `WinImager\media.marker`
- in der boot.wim: `\WinImager\` (Wrapper, `lib\Unattend.ps1`, `lib\WinPE.ps1`, Vorlage, `runtime.json` ohne Geheimnisse, `winpeshl.ini.orig`)
- nur mit `iso.secureBoot2023`: Startdateien mit Zertifikat „Windows UEFI CA 2023“ aus der boot.wim (`bootmgfw_EX.efi` → `efi\boot\bootx64.efi`, `bootmgr_EX.efi` → `bootmgr.efi`, Fonts, `boot.stl`); oscdimg nutzt dann `efisys_noprompt_EX.bin` bzw. `efisys_EX.bin` als UEFI-Startabbild (wie Microsofts `Make2023BootableMedia.ps1`, KB5053484)

## Treiber – warum nicht in die WIM
Alle Modelle in einer WIM wären riesig und nicht austauschbar. Der Wrapper erkennt das Modell (WMI) und trägt den Medienpfad
in `Microsoft-Windows-PnpCustomizationsNonWinPE` (`offlineServicing`) ein; Windows Setup injiziert nur dieses Paket in das frisch aufgespielte Image.
Speichertreiber für WinPE (RAID/VMD) kommen separat in die boot.wim (`drivers.winpeStoragePack`).

## Konfiguration
`config\build.config.json` (Preset, lokal, ignoriert), Beispiel `config\build.config.example.json`, Schema `config\config.schema.json`.
Passwörter und Join-Zugangsdaten gibt es in der Konfiguration nicht; `account.passwordSource` ist `random-at-install` oder `prompt-at-install`.
