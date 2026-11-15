# Sicherheit

## Unterstützte Versionen

Sicherheitskorrekturen gibt es nur für die **jeweils neueste Version** (siehe [Releases](https://github.com/Crouchyr6/WinImager/releases/latest)). Bitte vor einer Meldung prüfen, ob das Problem dort noch besteht.

## Sicherheitslücke melden

Bitte **kein öffentliches Issue** anlegen. Melde Sicherheitslücken vertraulich über GitHub:

1. Im Repository auf **Security** → **Report a vulnerability** klicken ([direkt zum Formular](https://github.com/Crouchyr6/WinImager/security/advisories/new)).
2. Beschreiben: betroffene Version, Schritte zum Nachstellen, mögliche Auswirkung.
3. Keine echten Kennwörter, Schlüssel oder Firmendaten mitschicken; Logauszüge vorher schwärzen.

WinImager wird von einer einzelnen Person gepflegt; feste Reaktionszeiten gibt es nicht. Nach einer Korrektur wird die Lücke im [CHANGELOG](CHANGELOG.md) genannt und als Security Advisory veröffentlicht.

## Was WinImager sicherheitsrelevant tut

- **Kennwörter nur zur Laufzeit.** Konfiguration, ISO und Logs enthalten keine Kennwörter. Das Kennwort des temporären Kontos wird erst bei der Installation zufällig erzeugt oder abgefragt, das Konto für den Domänenbeitritt erst im WinPE-Wrapper. Das Log schwärzt Geheimnisse.
- **Plattenschutz.** Der Wrapper installiert nur auf interne Platten (nie USB) und erst nach einer Bestätigung; bei jedem Fehler startet Setup nicht.
- **Prüfsummen.** Treiberpakete werden nach dem Download gegen die Prüfsumme aus dem Herstellerkatalog geprüft, sofern der Katalog eine angibt; für eingebundene Programme und die fertige ISO steht die SHA-256 im Manifest.
- **Erlaubte Hosts.** Downloads laufen per HTTPS und nur von bekannten Hosts. Für jede Quelle ist festgelegt, welche Hosts erlaubt sind (z. B. für den Microsoft Update Catalog nur Microsoft-Hosts); ein anderer Host bricht den Download ab. Abgebrochene Downloads werden mit bis zu fünf Versuchen fortgesetzt.
- **Programm-Updates.** WinImager bietet neue Versionen nur an und installiert nie still. Der Installer wird vor dem Start gegen die SHA-256 geprüft, die GitHub zum Release angibt.
- **Administratorrechte.** Für DISM und das Einhängen von Images braucht das Programm Administratorrechte; die Oberfläche fordert sie beim Start an.

Bekannte Grenzen (z. B. Join-Kennwort im Klartext in der Unattend während der Installation, nicht signierte Exe) stehen in [docs/RISIKEN.md](docs/RISIKEN.md).
