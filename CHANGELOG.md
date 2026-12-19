# Changelog

Alle wichtigen Änderungen an WinImager stehen in dieser Datei.
Das Format folgt [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), die Versionsnummern folgen [Semantic Versioning](https://semver.org/lang/de/).

## [Unreleased]

## [1.0.6] – 2026-12-19

### Hinzugefügt
- Mitgelieferte Liste der Apps, Features und Funktionen (Windows 11 Pro, Build 26300, de-DE): Knopf *Aus mitgelieferter Liste wählen…*, ohne ISO und ohne Wartezeit. *Inventar aus ISO lesen* nutzt sie für passende ISOs ebenfalls.

### Geändert
- Das gelesene Inventar gilt jetzt je Windows-Build, Edition und Sprache (auch für neu heruntergeladene ISOs) und bleibt bei Programm-Updates erhalten.
- Einhängen ohne `/Optimize` (war in der Praxis nicht schneller).

## [1.0.5] – 2026-12-19

### Geändert
- *Inventar aus ISO lesen* zeigt die Liste, sobald sie gelesen ist; das Image wird danach im Hintergrund verworfen (vorher mehrere Minuten Wartezeit). Solange das läuft, lässt sich kein Build starten. Das Image wird mit `/Optimize` eingehängt. Noch nicht unter Windows gemessen.

## [1.0.4] – 2026-12-19

### Hinzugefügt
- Option `iso.secureBoot2023` (Standard aus, GUI: Seite *ISO*, erweiterte Einstellung): übernimmt aus der `boot.wim` die Startdateien mit Zertifikat „Windows UEFI CA 2023“ ins Medium (`bootmgfw_EX.efi` → `efi\boot\bootx64.efi`, `bootmgr_EX.efi` → `bootmgr.efi`, Fonts, `boot.stl`) und baut die ISO mit `efisys_(noprompt_)EX.bin`, wie Microsofts `Make2023BootableMedia.ps1` (KB5053484). Hintergrund: Die Microsoft-Zertifikate von 2011 laufen ab Juni 2026 aus. **Achtung:** Geräte ohne das 2023er-Zertifikat in der Firmware starten so ein Medium mit aktivem Secure Boot nicht. Die Quell-ISO braucht Stand 2024-04 oder neuer, sonst bricht der Build mit klarer Meldung ab. Noch nicht unter Windows getestet.
- ISO bootfähig auf einen USB-Stick schreiben: GUI-Aktion *ISO auf USB-Stick schreiben…* (Seiten *ISO* und *Anwenden*, schlägt die neueste ISO vor) und Kommandozeile `--list-usb` / `--write-usb <Nr> --iso <Pfad> [--yes]`. Stick wird per `diskpart` gelöscht (MBR, aktive FAT32-Partition bis 32 GB), der ISO-Inhalt kopiert, eine `install.wim` über 4 GB mit DISM in `.swm` geteilt und der BIOS-Bootsektor gesetzt (`bootsect /nt60`). Nur Datenträger mit Anschluss USB (ca. 8–512 GB), nie Start-/Systemplatte und nie der Datenträger, auf dem die ISO liegt; Nummer, Kennung und Größe des Sticks werden direkt vor dem Löschen erneut geprüft. Die Sicherheitsabfrage zeigt die vorhandenen Partitionen; bei großen oder belegten Datenträgern kommt eine zweite Abfrage (in der Kommandozeile ist `--yes` dann gesperrt). Am Ende wird geprüft, ob alle Setup-Dateien auf dem Stick sind. Werte (Pfade, Datenträgerkennung) werden Base64-kodiert in die erzeugten PowerShell-Skripte eingebettet, damit Sonderzeichen wie typografische Hochkommas weder Fehler noch eingeschleusten Code verursachen; die Datenträgerliste kommt Base64-kodiert zurück (unabhängig von der Konsolen-Codepage). Noch nicht unter Windows getestet.
- Projektdateien: `CONTRIBUTING.md`, `SECURITY.md`, dieser Changelog, Issue- und PR-Vorlagen, Dependabot.
- Weitere Editionen: Neben Windows 11 Pro lassen sich jetzt Pro N, Pro for Workstations, Pro Education, Education und Enterprise (jeweils auch N) bauen. `ei.cfg`, Installationsschlüssel, ISO-Name, Medienmarke, WinPE-Banner und die Editionsprüfung im Hyper-V-Test richten sich nach der EditionID des exportierten Images. Pro bekommt wie bisher den generischen Installationsschlüssel, die übrigen Editionen Microsofts KMS-Clientschlüssel (Aktivierung über KMS, AD-basierte Aktivierung oder Abonnement). Eine Edition ohne hinterlegten Schlüssel (z. B. Home) bricht mit `productKey.mode` `generic` schon in der Voraussetzungsprüfung ab statt erst auf dem Gerät. Noch nicht unter Windows getestet.
- Kommandozeile `--recover`: räumt nach einem hart abgebrochenen Build auf (noch eingehängte Images im Arbeitsordner verwerfen, eingehängte ISOs aushängen, `WIM_*`-Hives entladen).

### Geändert
- *Inventar aus ISO lesen* ist schneller: Das Ergebnis wird je ISO und Edition gespeichert (ab dem zweiten Mal sofort da, neu gelesen wird bei geänderter ISO oder neuer Programmversion), eine `install.esd` wird dafür nur schnell und ohne Integritätsprüfung umgewandelt, und die temporären Dateien liegen unter `%LOCALAPPDATA%\WinImager\inventory` statt im Arbeitsverzeichnis (das z. B. in OneDrive liegen kann). Noch nicht unter Windows getestet.
- Neue Oberfläche im Stil von shadcn/ui: ruhige Grautöne mit Blau als Akzent, größere Rundungen, Karten mit Überschrift und Beschreibung (Seite *Quelle*), Schalter mit der Beschriftung rechts daneben, Pfadangabe über dem Seitentitel, Suche und Preset-Name in der Kopfzeile, Treiberquellen als Kacheln, Fortschritt mit Statussymbolen. Hell, Dunkel und Hochkontrast bleiben erhalten; die Rahmen der Eingabefelder sind bewusst etwas kräftiger als bei shadcn, damit sie den Kontrast von 3:1 erreichen.
- Symbole stammen jetzt aus den [Radix Icons](https://www.radix-ui.com/icons) (Vektoren, MIT-Lizenz, siehe `THIRD-PARTY-NOTICES.md`) statt aus der Windows-Symbolschrift; sie sehen auf jedem Windows gleich aus und skalieren scharf. Neue Tests prüfen, dass jeder verwendete Symbolname, jeder Farbschlüssel und jede Ressource existiert.
- `productKey.mode` heißt jetzt `generic` statt `generic-pro`; alte Konfigurationen werden beim Laden umgestellt, `generic-pro` wird weiter angenommen. Für Pro ändert sich nichts.
- Die Sprache der Setup-Oberfläche (`SetupUILanguage`) ist jetzt die Basissprache nur, wenn die `boot.wim` sie enthält, sonst deren Standardsprache (Warnung im Log); Windows selbst wird weiter in der Basissprache installiert. Die WinPE-Komponenten bekommen ihre Sprachpakete für die Sprachen der `boot.wim` statt für `languages.base` (eine englische Quell-ISO mit Basissprache de-DE hätte sonst nicht installierbare Pakete erhalten).
- Ein zweiter Build im selben Arbeitsordner wird abgelehnt (Sperrdatei `build.lock`, die das Betriebssystem auch nach einem harten Abbruch freigibt).
- Pipeline: Artefakte werden nach 3 (Paket) bzw. 7 Tagen (Testergebnis) gelöscht; ein voller Artefakt-Speicher macht den Build nicht mehr rot.
- Updates aus dem Microsoft Update Catalog werden wie die Treiberpakete mit bis zu 5 Versuchen und Fortsetzen (HTTP Range) geladen.
- Registry-Zweige beim Offline-Bearbeiten des Images heißen jetzt `WIM_SOFTWARE`, `WIM_SYSTEM` usw.
- Test-Pakete aktualisiert (xunit 2.9, aktuelles Microsoft.NET.Test.Sdk 17.x).

### Behoben
- Die Update-Prüfung meldete „Du hast die aktuelle Version“, auch wenn GitHub gar kein reguläres Release lieferte oder die Abfrage abgelehnt wurde. Sie zeigt jetzt den Fehler.
- Geräteerkennung (und Treiber-Export) meldeten unter Windows „nur unter Windows verfügbar“: `System.Management` 11.0.1 (Dependabot) liefert für net8.0 nur einen Platzhalter. Zurück auf 8.0.0, Dependabot ignoriert Major-Updates dieses Pakets; die Meldung nennt unter Windows jetzt die Einzelheiten.
- Die Nachinstallation (Programme, Aufräumaufgabe für das temporäre Konto, Löschen der Unattend-Reste mit Kennwörtern) lief nicht, wenn Windows mit einem OEM-Produktschlüssel installiert wurde: Windows überspringt `SetupComplete.cmd` dann (außer bei Enterprise). Die Unattend startet das Skript jetzt zusätzlich bei der ersten Anmeldung (`FirstLogonCommands`); eine Erledigt-Marke (`C:\ProgramData\WinImager\postsetup.done`) verhindert einen doppelten Lauf.
- „Sofort abbrechen“ in der Oberfläche ließ eingehängte Images, ISOs und Registry-Hives zurück (`dism /Cleanup-Wim` entfernt nur beschädigte Mounts), sodass der nächste Build scheitern konnte. Jetzt räumt die Oberfläche nach dem Beenden mit `--recover` auf und meldet das Ende erst danach; jeder Build räumt zudem beim Start Reste früherer Läufe auf und bricht ab, statt ein noch eingehängtes Image-Verzeichnis zu löschen.

### Entfernt
- Der alte PowerShell-Teil: PowerShell-Oberfläche (`src/gui`), Modul `src/WinImager.psm1` mit den Bibliotheken unter `src/lib` (außer `Unattend.ps1` und `WinPE.ps1`, die in WinPE laufen), `Build-WinImagerIso.ps1`, die `Start-Gui`-Startskripte, Hilfsskripte und die Pester-Tests samt GUI-Testumgebung. Gestartet wird nur noch über `WinImagerBuilder.exe` (fordert selbst Administratorrechte an) bzw. `WinImagerBuilder.Cli.exe`. `tests/Test-HyperV.ps1` bleibt und läuft jetzt eigenständig.

## [1.0.3] – 2026-11-15

Erste öffentliche Version.

### Hinzugefügt
- WPF-Oberfläche (Hell, Dunkel, Hochkontrast) mit Presets, Suche und Restzeit-Anzeige; Kommandozeile `WinImagerBuilder.Cli.exe` mit JSON-Konfiguration und Schema.
- Updates aus dem Microsoft Update Catalog (kumulatives Update inkl. Checkpoint-Updates, .NET, Safe OS) oder aus einem lokalen Ordner; WinRE und `boot.wim` werden mit aktualisiert.
- Treiber: Dell, HP, Lenovo und Surface per Herstellerkatalog, eigene Pakete, Treiber per Hardware-ID aus dem Update Catalog; Auswahl der Treiber je Gerät bei der Installation.
- Apps, Windows-Features und Capabilities entfernen oder aktivieren; Inventar aus der Quell-ISO.
- Sprachen, Datenschutz- und Image-Einstellungen, Standard-Apps, Startmenü-Layout, Energieoptionen, BitLocker-Richtlinien, eigene Registry-Werte.
- Programme (EXE, MSI, PS1, CMD), installiert beim ersten Start.
- Unbeaufsichtigte Installation mit WinPE-Wrapper: Plattenwahl nur intern, Sicherheitsabfrage, Kennwörter nur zur Laufzeit, optionaler Active-Directory-Beitritt.
- Optionaler Hyper-V-Smoke-Test der fertigen ISO.
- Installer (Inno Setup) und portable ZIP, Update-Prüfung mit SHA-256-Prüfung des Installers, Logo.

[Unreleased]: https://github.com/Crouchyr6/WinImager/compare/v1.0.6...HEAD
[1.0.6]: https://github.com/Crouchyr6/WinImager/releases/tag/v1.0.6
[1.0.5]: https://github.com/Crouchyr6/WinImager/releases/tag/v1.0.5
[1.0.4]: https://github.com/Crouchyr6/WinImager/releases/tag/v1.0.4
[1.0.3]: https://github.com/Crouchyr6/WinImager/releases/tag/v1.0.3
