# Testen

## 1. Automatisch (überall, auch Linux): Logik
`pwsh -Command "Invoke-Pester ./tests/WinImager.Tests.ps1"` und `Invoke-ScriptAnalyzer -Path . -Recurse`.

### GUI-Smoke-Test (ohne Windows)
`tests/GuiHarness` enthält WPF-Attrappen (`WpfStubs.cs`) und `Run-GuiSmoke.ps1`: Das echte `src/gui/Gui.ps1` läuft darin durch (Start, Seiten, Navigation, Tabellen, Themes, Klick-Handler, Dialoge). Das findet PowerShell-Logikfehler; **echtes WPF-Rendering** (Styles, Dark Mode) wird dadurch nicht geprüft und braucht einen Blick auf Windows.

## 2. Hyper-V (Gen 2) – PFLICHT für jede ISO vor dem Einsatz auf Geräten
Test-Build mit abweichender Konfiguration (Preset „test“):
- `safety.confirmationMode = "type-word"`, `account.passwordSource = "prompt-at-install"`, `drivers.onNoMatch = "continue"` (oder `prompt`)

```powershell
.\tests\Test-HyperV.ps1 -IsoPath .\output\WinImager_Win11Pro_<Stamp>.iso -ExpectedBuild <Build> 
```
Das Skript legt eine Gen-2-VM mit Secure Boot + vTPM an, beantwortet die Wrapper-Abfragen per Tastatur-Injektion, wartet auf das fertige System
und prüft per PowerShell Direct: Edition, Build/UBR, Sprachen, Tastatur, Zeitzone, Konto, Aufräumaufgabe, SetupComplete, Unattend-Reste, Agent, Partitionen, `setuperr.log`.
`-Manual`: VM starten und selbst bedienen (Passwort danach eingeben). `-KeepVm`: VM zur Analyse behalten.

### Automatisch nach dem Build (Smoke-Test)
Statt `Test-HyperV.ps1` von Hand: `Build-WinImagerIso.ps1 -SmokeTest` (oder `smokeTest.enabled`). Der Build leitet bei Bedarf eine Test-ISO ab (nur Wrapper-Einstellungen anders), startet `tests\Test-HyperV.ps1` mit `-ResultPath` und wertet das Ergebnis aus: **Bestanden / Durchgefallen / Nicht ausgefuehrt**; Exitcode 3 bei Durchgefallen. Die Auswertung (Urteil, `postsetup.status.json`, Soll/Ist der Image-Einstellungen) ist als Logik unter Linux getestet (Pester); die VM-Steuerung selbst läuft nur auf Windows mit Hyper-V und ist im ersten Lauf zu bestätigen [prüfen].

### Domänen-Join und ISO-Erkennung manuell prüfen
- **ISO-Erkennung:** `source.autoDetect = true`, Windows- und Sprach-ISO nach `input\iso` bzw. `input\langpack` legen, `Build-WinImagerIso.ps1 -CheckOnly`: Das Log zeigt „Windows-ISO übernommen/bestätigt …“ und „Sprach-/FoD-ISO …“ samt Build; in der GUI zusätzlich Button „ISOs jetzt automatisch erkennen“ (Seite Quelle) bzw. automatisch beim Start, wenn eingeschaltet.
- **Domänen-Join (Produktiv-Ablauf, braucht eine Test-Domäne):** `phase2.enabled = true`, `phase2.mode = domain`, `phase2.domain.name` (und optional `ou`) setzen, ISO bauen und mit einer VM im Netz der Test-Domäne installieren (Smoke-Test schaltet den Join in seiner Test-ISO ab). Prüfen: Wrapper fragt Konto und Kennwort (leer = ohne Join); nach dem Start ist das Gerät in der Domäne und in der Ziel-OU (`(Get-CimInstance Win32_ComputerSystem).PartOfDomain`); `C:\Windows\Panther` enthält keine Datei mit `UnattendedJoin`/Kennwort (`Get-ChildItem C:\Windows\Panther -Recurse -File | Select-String UnattendedJoin`); das temporäre Konto wird nach dem Join von der Aufgabe `WinImager-TempAccountCleanup` entfernt. Zusätzlich: Verhalten bei falschem Kennwort und ohne Netzwerk beobachten [prüfen].

## 3. Resttests auf echter Hardware (nicht in Hyper-V prüfbar)
- Stick mit **echtem USB** am Dell: Wrapper wählt die interne Platte, nie den Stick (Disk-Nummern im Log `X:\WinImager\wrapper.log`).
- Modellerkennung (`Win32_ComputerSystem.Model`/SKU) und Treiberinjektion je Modell.
- RAID/VMD-Modus: Platte sichtbar (WinPE-Speichertreiber)?
- **SetupComplete.cmd läuft?** (`C:\ProgramData\WinImager\Logs\setupcomplete.log`, `postsetup.status.json`) – Microsoft nennt Szenarien, in denen es nicht ausgeführt wird; auf echter Dell-Hardware bestätigen [prüfen].
- Aktivierung (OEM-Firmware-Key vs. generischer Pro-Key) – Lizenzfragen mit den Lizenzexperten klären.
- Secure-Boot-Verhalten auf aktuellen Dell-BIOS-Ständen.

## Prototyp-Prüfpunkte (im ersten Hyper-V-Lauf bestätigen)
1. `boot.wim` Index 2: Original-`winpeshl.ini` (steht im Build-Log und in `\WinImager\winpeshl.ini.orig`) – startet der Wrapper korrekt?
2. OOBE: werden bei der aktuellen Build alle Seiten übersprungen, AutoLogon greift?
5. Image-Einstellungen: Hive-Laden/-Entladen im Build (Image lässt sich danach speichern), Wirkung der Richtlinien in Windows 11 Pro (Edge, Telemetrie, Startmenü-Layout, Standard-Apps), `DISM /Import-DefaultAppAssociations` mit Ihrer XML.
6. Smoke-Test: Test-ISO-Ableitung (Hardlinks + kopierte `boot.wim`), Dauer, Ergebnisdatei.
3. Checkpoint-CU: wird die LCU samt Checkpoint ins Image integriert (`cumulativeUpdate` im Manifest)?
4. Welche Reste mit Passwortmaterial bleiben in `C:\Windows\Panther`? (Skript löscht bekannte Dateien.)
