# Mitmachen bei WinImager

Danke, dass du helfen willst. WinImager ist ein kleines Projekt eines einzelnen Entwicklers – kurze, klare Beiträge helfen am meisten. Besonders gefragt sind Erfahrungen mit **HP-, Lenovo- und Surface-Geräten** und mit der Option **Secure-Boot-Zertifikat 2023**.

## Fehler melden

1. Prüfe unter [Issues](https://github.com/Crouchyr6/WinImager/issues), ob der Fehler schon gemeldet ist.
2. Lege ein Issue mit der Vorlage **Fehler melden** an. Wichtig sind:
   - WinImager-Version (steht im Fenstertitel)
   - Windows-Version des Build-PCs
   - Build der Quell-ISO (z. B. 26200.xxxx)
   - Schritt, in dem der Fehler auftritt (Nummer und Name aus der Fortschrittsanzeige)
   - Auszug aus dem Log
3. Die Logs liegen im Arbeitsordner unter `logs\<Zeitstempel>\` (`build.log`, `progress.json`). Arbeitsordner: installiert `Dokumente\WinImager`, portabel neben der `WinImagerBuilder.exe`.

> [!WARNING]
> Logs, Manifest und ISO können **Domänenname, OU, Computernamen, Netzwerk- und Gerätedaten** enthalten. Sieh dir jeden Auszug vor dem Hochladen an und schwärze, was nicht öffentlich sein soll. Kennwörter schreibt WinImager nicht ins Log – falls du doch eines findest, melde das bitte vertraulich (siehe [SECURITY.md](SECURITY.md)).

Sicherheitslücken bitte **nicht** als öffentliches Issue melden, sondern wie in [SECURITY.md](SECURITY.md) beschrieben.

## Funktion wünschen

Nutze die Vorlage **Funktionswunsch**. Beschreibe das Problem aus deinem Alltag, nicht nur die Lösung. Was schon geplant ist, steht in der Roadmap im [README](README.md).

## Entwickeln

Voraussetzung: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
git clone https://github.com/Crouchyr6/WinImager.git
cd WinImager/cs
dotnet build WinImagerBuilder.sln      # die WPF-Oberfläche baut nur unter Windows
dotnet test tests/WinImager.Tests      # läuft auch unter Linux und macOS
```

Unter Linux und macOS laufen die Tests, die Oberfläche lässt sich dort aber nicht bauen oder starten. Alles, was DISM, WinPE, Hyper-V oder Hersteller-Downloads braucht, lässt sich nur unter Windows prüfen – dafür gibt es den Testplan in [docs/FUNKTIONSPRUEFUNG.md](docs/FUNKTIONSPRUEFUNG.md).

Aufbau des Codes: [docs/ARCHITEKTUR.md](docs/ARCHITEKTUR.md).

## Regeln für Pull Requests

- **Kleine PRs:** eine Änderung pro PR. Größere Umbauten vorher in einem Issue abstimmen.
- **Tests:** neue Logik bekommt xunit-Tests in `cs/tests/WinImager.Tests`. `dotnet test` muss grün sein.
- **Sprache:** Oberfläche, Meldungen und Code-Kommentare auf Deutsch.
- **Doku:** Ändert sich Verhalten oder Konfiguration, README, `config/config.schema.json`, `config/build.config.example.json` und [CHANGELOG.md](CHANGELOG.md) (Abschnitt `[Unreleased]`) mit anpassen.
- **Keine großen oder fremden Dateien committen:** keine ISOs, WIMs, Treiberpakete, Updates (MSU/CAB), Logs oder eigene Konfigurationen. Die `.gitignore` fängt das meiste ab – prüfe trotzdem vor dem Commit, was du hinzufügst.
- **Keine Zugangsdaten:** keine Kennwörter, Schlüssel oder internen Server-/Domänennamen in Code, Tests oder Beispielen.

## Lizenz

Mit einem Beitrag stimmst du zu, dass er unter der [MIT-Lizenz](LICENSE) des Projekts veröffentlicht wird.
