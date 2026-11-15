# Architektur

```
Build-WinImagerIso.ps1 ── lädt src\WinImager.psm1 (dot-sourct src\lib\*.ps1 in einen Modulbereich)
  Common   Logging (Schwärzung), Fortschritt (progress.json), Schrittausführung, Abbruchflag
  Native   externe Programme (Streaming ins Log, Exitcodes)
  Config   Defaults, Laden/Speichern, Validierung (deutsche Meldungen)
  Dism     ADK-Suche, DISM-Aufruf/-Parser, Mount-Verfolgung (Aufräumen bei Fehler)
  Prereq   Voraussetzungen   Image   ISO/WIM   IsoDetect   ISO-Erkennung (source.autoDetect)   Language   LP/FoD   Updates + Catalog   Drivers
  Software  Programmliste (Validierung, Payload, Migration)   Customize  Apps/Features/Capabilities/Inventar
  BootWim  WinPE-Komponenten, Wrapper, winpeshl.ini   Payload   SetupComplete/Agent/WinRE
  IsoBuild ei.cfg, WIM-Split, oscdimg, Manifest   Phase2 (Domaenen-Join: Ziel in runtime.json, Konto/Kennwort zur Laufzeit im Wrapper)   GuiModel (Seiten/Felder)
  Unattend + WinPE   EIGENSTÄNDIG (keine Abhängigkeiten) – laufen auch in der boot.wim
src\gui\Gui.ps1     WPF-GUI (NTLite-Aufbau); startet Build-WinImagerIso.ps1 als Prozess, liest Log/Fortschritt
src\winpe\          Wrapper + Launcher (kommen in die boot.wim nach X:\WinImager)
src\payload\        SetupComplete.cmd, Invoke-WinImagerPostSetup.ps1 (Programme je Eintrag), Cleanup-TempAccount.ps1 (kommen ins Windows-Image)
Export-ImageInventory.ps1  Inventar (Apps/Features/Capabilities) aus der Quell-ISO, schreibgeschuetzt
src\templates\      unattend.template.xml (Platzhalter {{...}}), keine autounattend.xml
```

## Medium (ISO) – was wohin kommt
- `sources\install.wim|swm` (nur Pro, aktualisiert, mit Sprachen + Payload), `sources\boot.wim` (Index 2 mit Wrapper), `sources\ei.cfg`
- `WinImager\Drivers\<Modell-ID>\` (entpackte Dell-Packs, pro Modell getauscht), `WinImager\media.marker`
- in der boot.wim: `\WinImager\` (Wrapper, `lib\Unattend.ps1`, `lib\WinPE.ps1`, Vorlage, `runtime.json` ohne Geheimnisse, `winpeshl.ini.orig`)

## Treiber – warum nicht in die WIM
Alle Modelle in einer WIM wären riesig und nicht austauschbar. Der Wrapper erkennt das Modell (WMI) und trägt den Medienpfad
in `Microsoft-Windows-PnpCustomizationsNonWinPE` (`offlineServicing`) ein; Windows Setup injiziert nur dieses Paket in das frisch aufgespielte Image.
Speichertreiber für WinPE (RAID/VMD) kommen separat in die boot.wim (`drivers.winpeStoragePack`).

## Konfiguration
`config\build.config.json` (Preset, lokal, ignoriert), Beispiel `config\build.config.example.json`, Schema `config\config.schema.json`.
Passwörter und Join-Zugangsdaten gibt es in der Konfiguration nicht; `account.passwordSource` ist `random-at-install` oder `prompt-at-install`.
