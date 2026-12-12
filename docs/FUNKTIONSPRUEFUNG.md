# Funktionsprüfung unter Windows

Checkliste für den Test auf einem echten Windows-11-Rechner mit ADK und Hyper-V. Die Logik ist per xunit getestet (Pipeline unter Windows, lokal auch unter Linux); alles, was DISM, WinPE, Hyper-V, die WPF-Oberfläche oder Hersteller-Downloads braucht, lässt sich nur hier prüfen.

## Stand

Erledigt: ein kompletter Build unter Windows (Windows 11 26H2/Insider-ISO, Dell-Treiber, ca. 64 min, ISO ca. 12 GB). Noch nicht unter Windows getestet: Installer, Update-Prüfung, Restzeit-Anzeige, Hyper-V-Smoke-Test (Nr. 30–32), HP-, Lenovo- und Surface-Treiber (Nr. 20–22) und die Option `iso.secureBoot2023` (Nr. 43). Ergebnisse einzelner Punkte werden in [TESTEN.md](TESTEN.md) eingetragen.

## Windows-Testplan (Build-PC Windows 11, ADK, Hyper-V)

Vorbereitung: Test-Konfiguration „test“ (`safety.confirmationMode=type-word`, `account.passwordSource=prompt-at-install`, `drivers.onNoMatch=continue`), Quell-ISO Windows 11 (aktueller Build), Sprach-/FoD-ISO, ADK + WinPE-Add-on in passender Version, Admin-Rechte, .NET-8-SDK. Nachweis jeweils: Log-Datei, Screenshot, Ausgabedatei oder Befehlsausgabe in `logs\<Zeitstempel>\` archivieren.

### 1 Grundlagen

| Nr. | Schritt | Erwartung | Nachweis |
|---|---|---|---|
| 1 | `dotnet build cs/WinImagerBuilder.sln -c Release` auf Windows | 0 Fehler/Warnungen, `WinImagerBuilder.exe` und `WinImagerBuilder.Cli.exe` entstehen | Build-Ausgabe |
| 2 | `dotnet test cs/tests/WinImager.Tests` auf Windows | alle grün (inkl. Windows-Zweige) | Testausgabe |
| 3 | `WinImager-Setup.exe` installieren (SmartScreen-Hinweis, da unsigniert), Startmenü-Einträge, Arbeitsordner `Dokumente\WinImager`, Deinstallation; portable ZIP | Programm startet und fordert Adminrechte an, Arbeitsordner wie im README beschrieben | Screenshots |
| 4 | `WinImagerBuilder.Cli.exe --check-only` mit Testkonfig, einmal ohne Admin, einmal mit | ohne Admin: klare Meldung/Exit 2 oder 1; mit Admin: alle Prüfungen ok (ADK, DISM-Version vs. Image-Build, Platz, Dateien) | Log, Exitcode |
| 5 | Ungültige Konfiguration (z. B. Entra-Join, doppelte Modell-IDs) | Exit 2 mit deutscher Meldung | Log |
| 5a | Update-Prüfung: beim Start und über *Quelle → Nach Programm-Updates suchen*, mit älterer installierter Version | neuere Version wird angeboten, nicht still installiert; Installer wird vor dem Start gegen SHA-256 geprüft | Screenshot, Log |

### 2 Build (CLI)

| Nr. | Schritt | Erwartung | Nachweis |
|---|---|---|---|
| 6 | ISO-Autoerkennung (`source.autoDetect=true`, ISOs in `input\iso`, `input\langpack`) | Windows- und Sprach-ISO erkannt, Build übernommen; ISOs werden danach ausgehängt | Log, `Get-DiskImage` leer |
| 7 | Vollbuild ohne Updates-Katalog (`--skip-catalog`, manuelle MSU) | 17 Schritte laufen, `progress.json` zeigt Status, ISO und Manifest in `output\`; Restzeit-Anzeige in der GUI plausibel und beim zweiten Build genauer | Log, `progress.json`, Manifest, Screenshot |
| 8 | Vollbuild mit Update-Catalog (LCU + Checkpoint, .NET, SafeOS); einmal Netzwerk während des Downloads kurz trennen | Download wird fortgesetzt (Log „Versuch n/5“), Katalog liefert Treffer, LCU wirksam (neue RollupFix-Version im Manifest `cumulativeUpdate`), Checkpoints installiert | Log, Manifest, `dism /Get-Packages` am Ergebnisimage |
| 9 | `requireLcu=true` ohne beschafftes LCU | Build bricht ab (Exit 1) | Log |
| 10 | Sprachen: Basis de-DE + en-US + FoDs | Pakete installiert, `Set-AllIntl` gesetzt, Image zeigt beide Sprachen | `dism /Get-Intl`, Log |
| 11 | Apps/Features/Capabilities: Beispielauswahl entfernen/aktivieren, unbekanntes Feature, geschützte App | entfernt nur ungeschützte; unbekanntes Feature bricht ab (`failOnUnknown`) | `Get-AppxProvisionedPackage`, Log |
| 12 | Image-Einstellungen: Datenschutz, Telemetrie, Edge, Energie, BitLocker-Prep, eigene Registry-Werte, Standard-Apps, Startmenü-Layout | Hives einmal geladen und entladen, Commit klappt (keine blockierten Hives), Werte im Zielsystem vorhanden | `reg query` im installierten System, Smoke-Auswertung, Log |
| 13 | Abbruch mit `abort.flag` und hartem Kill mitten in der Registry-Phase | GUI räumt nach dem Kill mit `--recover` auf (Log-Zeilen `[Aufräumen]`); sonst räumt der nächste Build beim Start auf (`WIM_*`-Hives, `Unmount-Image /Discard` im Arbeitsordner, ISOs aus `mounted-isos.json`, `Cleanup-Wim`) | Log, `dism /Get-MountedWimInfo`, `Get-DiskImage` |
| 14 | Programmliste (EXE, MSI, PS1, CMD, Erfolgscodes, `detectService`) | Dateien im Image, `payload.json` ohne Inhalte, Installation beim ersten Start | `postsetup.status.json`, Log |
| 15 | boot.wim: Wrapper, PowerShell-Komponenten, Speichertreiber, `winpeshl.ini` | Wrapper startet in WinPE, Original-INI als `.orig` gesichert | boot.wim mounten, Hyper-V-Konsole |
| 16 | WIM-Split bei > 3,8 GB, `oscdimg` | `install.swm`-Teile ≤ Grenze, ISO bootet BIOS+UEFI (UDF) | Dateiliste, Boot in VM |
| 17 | Zweiter Build direkt danach | keine verwaisten Mounts, neuer Log-Ordner `logs\<Zeitstempel>\` | `dism /Get-MountedWimInfo` leer |

### 3 Treiber (alle Hersteller)

| Nr. | Schritt | Erwartung | Nachweis |
|---|---|---|---|
| 18 | Dell: Katalog laden, Modell suchen (z. B. Latitude), Paket laden, Prüfsumme, EXE `/s /e=` entpacken | `pack\` enthält INF, `manifest.json` geschrieben | Log, Dateiliste |
| 19 | Dell: Katalog offline (Cache vorhanden / nicht vorhanden) | Cache-Rückfall bzw. klare Fehlermeldung | Log |
| 20 | HP: Katalog-URL erreichbar? Format wie im Parser erwartet? Modell suchen, SoftPaq laden, entpacken (`-pdf -f … -s -e`) | wenn ja: Paket mit INF; wenn nein: Parser/URL korrigieren | Katalogauszug (als Fixture übernehmen), Log |
| 21 | Lenovo: `catalogv2.xml` Format, Machine-Type aus WMI, Paket laden, Inno-Entpacken | wie 20 | Katalogauszug, Log |
| 22 | Surface: Tabelle `surface-packs.json` mit echtem MSI-Link füllen, Download, `msiexec /a` | INF-Dateien entstehen | Log |
| 23 | Update Catalog per Hardware-ID auf Gerät ohne Herstellerpaket | Treiber gefunden, Host-Allowlist greift, INF vorhanden | Log |
| 24 | Manueller Import (CAB, ZIP, MSI, EXE, Ordner ohne INF) | gültige werden übernommen, Ordner ohne INF abgelehnt | Log |
| 25 | `essentialOnly` / `scope` je Modell | nur Klassen SCSIAdapter/HDC/Net/System bzw. ganzes Paket; Rückfall auf ganzes Paket mit Warnung | Medienordner |
| 26 | Treiberexport vom laufenden Gerät (`ExportThisDevice`) | DISM-Export (oder pnputil-Rückfall), Manifest | Log |
| 27 | Echte Hardware je Hersteller (mind. Dell, HP, Lenovo, Surface): ISO per USB installieren | richtiges Paket erkannt (Wrapper-Log `X:\WinImager\wrapper.log`), Treiber im Gerätemanager vorhanden, keine unbekannten Geräte außer bewusst ausgeschlossenen | Wrapper-Log, `pnputil /enum-devices /problem` |
| 28 | Gerät ohne Modelleintrag mit `onNoMatch=prompt/continue/abort` | Verhalten wie konfiguriert | Wrapper-Log |
| 29 | RAID/VMD-Modus: Platte in WinPE sichtbar mit `winpeStoragePack` | Platte erscheint, Installation läuft | Konsole/Log |

### 4 Hyper-V-Smoke-Test und Installation

| Nr. | Schritt | Erwartung | Nachweis |
|---|---|---|---|
| 30 | `--smoke-test` (oder `tests\Test-HyperV.ps1`) | Gen-2-VM, Secure Boot + vTPM, Wrapper-Eingaben per Tastatur, Installation durchläuft, Prüfungen PASS, Urteil „Bestanden“ | Ergebnisdatei, Konsole, Exitcode 0 |
| 31 | Smoke-Test absichtlich gestört (z. B. Software fehlschlagen lassen) | Urteil „Durchgefallen“, Exitcode 3 | Ergebnisdatei |
| 32 | Smoke-Test ohne Hyper-V / mit `required=true` | „Nicht ausgeführt“, Exitcode 3 bei required | Log |
| 33 | Installiertes System: Edition, Build/UBR, Sprachen, Tastatur, Zeitzone, Konto, Aufräumaufgabe, `setuperr.log` | alles wie konfiguriert, keine Unattend-Reste mit Kennwort | PowerShell-Direct-Auswertung |
| 34 | OOBE: alle Seiten übersprungen, AutoLogon, temporäres Konto (zufällig bzw. eingegeben) | greift auf aktueller Build | Screenshots |
| 35 | `SetupComplete.cmd` läuft, Software installiert, `postsetup.status.json` | Status je Eintrag ok, `trigger` = `SetupComplete`; auf einem Gerät mit OEM-Schlüssel und `productKey.mode` `none`: `trigger` = `FirstLogon` | `C:\ProgramData\WinImager\Logs` |

### 5 Sicherheit, Plattenwahl, Domäne

| Nr. | Schritt | Erwartung | Nachweis |
|---|---|---|---|
| 36 | USB-Stick als Disk 0 am physischen Gerät (und interne NVMe) | Wrapper wählt die interne Platte, nie den Stick | `wrapper.log`, Datenträgerverwaltung |
| 37 | Nur USB-Platte vorhanden / Medienplatte unbekannt | kein Setup, Exit 1 (fail-closed) | `wrapper.log` |
| 38 | Falsche Bestätigung 3-mal / leere Eingabe | kein Setup, Exit 2 | `wrapper.log` |
| 39 | Kennwort nirgends im Klartext (Wrapper-Log, `build.log`, ISO-Dateien, `C:\Windows\Panther`) | keine Treffer | `Select-String` über alle Ausgaben |
| 40 | Domänen-Join mit Testdomäne (richtig, falsches Kennwort, ohne Netz, leeres Konto) | Join in Ziel-OU; Fehlerverhalten dokumentiert; keine `UnattendedJoin`-Reste in Panther; Aufräumaufgabe entfernt temp. Konto erst nach Join und nur mit anderem Admin | `PartOfDomain`, Dateisuche, Aufgabenverlauf |
| 41 | Computername aus Seriennummer (max. 15 Zeichen, Platzhalter-Seriennummer) | wie in den xunit-Tests | `hostname` |
| 42 | Aktivierung (OEM-Firmware vs. generischer Pro-Key) | Status dokumentiert, Lizenzfrage geklärt | `slmgr /dlv` |
| 43 | Secure Boot: Build mit `iso.secureBoot2023=true` (Quell-ISO ab 2024-04) und mit zu alter Quell-ISO; Medium auf Gerät mit und ohne Zertifikat „Windows UEFI CA 2023“ in der Firmware starten, zusätzlich Gen-2-VM | neue ISO: `efi\boot\bootx64.efi` aus `bootmgfw_EX.efi`, startet auf Gerät mit 2023-Zertifikat; ohne Zertifikat startet sie mit aktivem Secure Boot nicht (erwartet); zu alte Quell-ISO: Abbruch mit klarer Meldung; ohne Option unverändertes Startverhalten | Log, Dateiliste, Boot-Test |
| 43a | USB-Stick schreiben (GUI und `--write-usb`): Stick 16 GB und 64 GB, ISO mit install.wim > 4 GB, zweiter Stick gesteckt, Stick während der Auswahl tauschen, externe USB-Festplatte gesteckt | nur USB-Sticks auswählbar, USB-Festplatte > 512 GB nicht; Tausch → Abbruch „Datenträger hat sich geändert“, nichts gelöscht; install.swm auf dem Stick; Zielgerät startet per UEFI (und BIOS) | Log `logs\…usb…`, Dateiliste, Boot-Test |

### 6 GUI

| Nr. | Schritt | Erwartung | Nachweis |
|---|---|---|---|
| 44 | GUI starten (fordert Adminrechte an), alle Seiten öffnen | keine Ausnahme, Navigation, Suche, Hilfetexte | Screenshots, Log |
| 45 | Hell, Dunkel, System, Hochkontrast umschalten | Texte lesbar (Kontrast), keine fehlenden Brushes | Screenshots |
| 46 | Konfiguration neu/öffnen/speichern/speichern unter, Validierung mit Fehler | Round-trip identisch, Fehler in deutscher Meldung | Datei-Diff |
| 47 | Treiberseite: Modellsuche (alle Hersteller), „Dieses Gerät erkennen“, Import-Paket-Dialog, Update | Aufgaben laufen mit Fortschrittsfenster, Ergebnis in der Tabelle | Screenshots, Log |
| 48 | Inventar aus ISO lesen, Apps/Features übernehmen | Liste, Übernahme in Felder, ISO danach ausgehängt | Screenshot |
| 49 | Sprachdialog, Standard-Apps exportieren, ISO-Erkennung (Button und beim Start) | Werte in Feldern | Screenshot |
| 50 | Anwenden: Prüfen, Bauen, Abbrechen (sauber, dann hart), Log öffnen/kopieren | Fortschritt/Log aktualisieren, nach Abbruch keine hängenden Mounts | Screenshot, `dism /Get-MountedWimInfo` |
| 51 | Hohe DPI/Skalierung, 2 Monitore | Layout bleibt bedienbar | Screenshot |

### 7 Abschluss „vollständig getestet“

Als vollständig getestet gilt eine Version erst, wenn: Nr. 1–5a bestanden, Nr. 7–12 und 14–17 am Ergebnis nachweisbar, Nr. 18 bis 29 für jeden als „unterstützt“ beworbenen Hersteller (sonst in README als „nicht unterstützt“ führen), Nr. 30–35 und 40 bestanden, Nr. 36–38 auf **echter** Hardware nachgewiesen, Nr. 44–50 mit Screenshots dokumentiert; die Ergebnisse gehören in `docs/TESTEN.md` (mit Build-Nummer, Datum, Geräten).
