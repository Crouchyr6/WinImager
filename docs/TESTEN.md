# Testen

## Aktueller Stand

| Bereich | Stand |
|---|---|
| Logik (xunit) | läuft bei jedem Push in der Pipeline (Windows) und lokal auch unter Linux |
| Kompletter Build unter Windows | **erfolgreich**: Windows 11 26H2/Insider-ISO, Dell-Treiber, ca. 64 min, ISO ca. 12 GB |
| Installer, Update-Prüfung, Restzeit-Anzeige | unter Windows noch nicht getestet |
| Hyper-V-Smoke-Test | unter Windows noch nicht getestet |
| Treiber HP, Lenovo, Surface | unter Windows noch nicht getestet |
| Option `iso.secureBoot2023` | unter Windows noch nicht getestet |
| Installation auf echter Hardware | noch offen (Abschnitt 3) |

Den vollständigen Windows-Testplan mit Nachweisen enthält [FUNKTIONSPRUEFUNG.md](FUNKTIONSPRUEFUNG.md).

## 1. Automatisch: Logik (Windows, Linux, macOS)

```bash
cd cs
dotnet build WinImagerBuilder.sln          # die WPF-Oberfläche baut nur unter Windows
dotnet test tests/WinImager.Tests
```

Geprüft werden Core-Logik (Konfiguration, Updates, Treiber-Anbieter, Unattend, Image-Einstellungen, Build-Ablauf mit Attrappen) und die GUI-Logik ohne WPF (ViewModels, Modelle, XAML-Ressourcen). **Echtes WPF-Rendering** (Styles, Dark Mode, DPI) wird dadurch nicht geprüft und braucht einen Blick auf Windows.

## 2. Hyper-V (Gen 2) – PFLICHT für jede ISO vor dem Einsatz auf Geräten
Test-Build mit abweichender Konfiguration (Preset „test“):
- `safety.confirmationMode = "type-word"`, `account.passwordSource = "prompt-at-install"`, `drivers.onNoMatch = "continue"` (oder `prompt`)

```powershell
.\tests\Test-HyperV.ps1 -IsoPath .\output\WinImager_Win11Pro_<Stamp>.iso -ExpectedBuild <Build>
```
Das Skript ist eigenständig. Es legt eine Gen-2-VM mit Secure Boot + vTPM an, beantwortet die Wrapper-Abfragen per Tastatur-Injektion, wartet auf das fertige System
und prüft per PowerShell Direct: Edition, Build/UBR, Sprachen, Tastatur, Zeitzone, Konto, Aufräumaufgabe, SetupComplete, Unattend-Reste, Agent, Partitionen, `setuperr.log`.
`-Manual`: VM starten und selbst bedienen (Passwort danach eingeben). `-KeepVm`: VM zur Analyse behalten.

### Automatisch nach dem Build (Smoke-Test)
Statt `Test-HyperV.ps1` von Hand: `WinImagerBuilder.Cli.exe --config <Datei> --smoke-test` (oder `smokeTest.enabled`). Der Build leitet bei Bedarf eine Test-ISO ab (nur Wrapper-Einstellungen anders), startet `tests\Test-HyperV.ps1` mit `-ResultPath` und wertet das Ergebnis aus: **Bestanden / Durchgefallen / Nicht ausgeführt**; Exitcode 3 bei Durchgefallen. Die Auswertung ist per xunit getestet; die VM-Steuerung läuft nur auf Windows mit Hyper-V und ist dort noch nicht erprobt [prüfen].

### Domänen-Join und ISO-Erkennung manuell prüfen
- **ISO-Erkennung:** `source.autoDetect = true`, Windows- und Sprach-ISO nach `input\iso` bzw. `input\langpack` legen, `WinImagerBuilder.Cli.exe --config <Datei> --check-only`: Das Log zeigt „Windows-ISO übernommen/bestätigt …“ und „Sprach-/FoD-ISO …“ samt Build; in der GUI zusätzlich Button „ISOs jetzt automatisch erkennen“ (Seite Quelle) bzw. automatisch beim Start, wenn eingeschaltet.
- **Domänen-Join (Produktiv-Ablauf, braucht eine Test-Domäne):** `phase2.enabled = true`, `phase2.mode = domain`, `phase2.domain.name` (und optional `ou`) setzen, ISO bauen und mit einer VM im Netz der Test-Domäne installieren (Smoke-Test schaltet den Join in seiner Test-ISO ab). Prüfen: Wrapper fragt Konto und Kennwort (leer = ohne Join); nach dem Start ist das Gerät in der Domäne und in der Ziel-OU (`(Get-CimInstance Win32_ComputerSystem).PartOfDomain`); `C:\Windows\Panther` enthält keine Datei mit `UnattendedJoin`/Kennwort (`Get-ChildItem C:\Windows\Panther -Recurse -File | Select-String UnattendedJoin`); das temporäre Konto wird nach dem Join von der Aufgabe `WinImager-TempAccountCleanup` entfernt. Zusätzlich: Verhalten bei falschem Kennwort und ohne Netzwerk beobachten [prüfen].

## 3. Tests auf echter Hardware (nicht in Hyper-V prüfbar)
- Stick mit **echtem USB**: Wrapper wählt die interne Platte, nie den Stick (Disk-Nummern im Log `X:\WinImager\wrapper.log`).
- Modellerkennung (`Win32_ComputerSystem.Model`/SKU) und Treiberinjektion je Modell und Hersteller.
- RAID/VMD-Modus: Platte sichtbar (WinPE-Speichertreiber)?
- **SetupComplete.cmd läuft?** (`C:\ProgramData\WinImager\Logs\setupcomplete.log`, `postsetup.status.json`) – bei OEM-Produktschlüsseln überspringt Windows es (außer Enterprise). Dann startet die Unattend die Nachinstallation bei der ersten Anmeldung; `postsetup.status.json` zeigt den Weg im Feld `trigger`, `postsetup.log` den Grund. Auf echter OEM-Hardware mit `productKey.mode` `none` prüfen.
- **Andere Edition als Pro?** Edition im Hyper-V-Test kommt aus dem Manifest (`image.editionId`), sonst `-ExpectedEdition`. Bei englischer Quell-ISO und deutscher Basissprache: Setup-Oberfläche englisch, installiertes Windows deutsch.
- Aktivierung (OEM-Firmware-Key vs. generischer Pro-Key); Lizenzfragen gehören nicht zu diesem Tool.
- Secure Boot: Medium ohne und mit `iso.secureBoot2023` auf Geräten mit und ohne Zertifikat „Windows UEFI CA 2023“ in der Firmware starten.

## Offene Prüfpunkte (im ersten Hyper-V-Lauf bestätigen)
1. `boot.wim` Index 2: Original-`winpeshl.ini` (steht im Build-Log und in `\WinImager\winpeshl.ini.orig`) – startet der Wrapper korrekt?
2. OOBE: werden bei der aktuellen Build alle Seiten übersprungen, greift AutoLogon?
3. Checkpoint-CU: wird die LCU samt Checkpoint ins Image integriert (`cumulativeUpdate` im Manifest)?
4. Welche Reste mit Passwortmaterial bleiben in `C:\Windows\Panther`? (Skript löscht bekannte Dateien.)
5. Image-Einstellungen: Wirkung der Richtlinien in Windows 11 Pro (Edge, Telemetrie, Startmenü-Layout, Standard-Apps), `DISM /Import-DefaultAppAssociations` mit eigener XML.
6. Smoke-Test: Test-ISO-Ableitung (Hardlinks + kopierte `boot.wim`), Dauer, Ergebnisdatei.
