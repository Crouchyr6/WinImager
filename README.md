<div align="center">

<img src="docs/images/banner.png" alt="WinImager – eigene Windows-11-ISOs automatisch bauen" width="100%">

<br>

[![Release](https://img.shields.io/github/v/release/Crouchyr6/WinImager?style=for-the-badge&label=Version&color=2563EB)](https://github.com/Crouchyr6/WinImager/releases/latest)
[![Build](https://img.shields.io/github/actions/workflow/status/Crouchyr6/WinImager/build.yml?style=for-the-badge&label=Build)](https://github.com/Crouchyr6/WinImager/actions/workflows/build.yml)
[![Downloads](https://img.shields.io/github/downloads/Crouchyr6/WinImager/total?style=for-the-badge&color=0EA5E9)](https://github.com/Crouchyr6/WinImager/releases)
[![Lizenz](https://img.shields.io/badge/Lizenz-MIT-22C55E?style=for-the-badge)](LICENSE)

![Windows 11](https://img.shields.io/badge/Windows%2011-0078D4?style=flat-square&logo=windows11&logoColor=white)
![.NET 8](https://img.shields.io/badge/.NET%208-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/Oberfl%C3%A4che-WPF-5C2D91?style=flat-square)
![DISM](https://img.shields.io/badge/DISM%20%2B%20ADK-Microsoft-00A4EF?style=flat-square)

**Aus einer Windows-11-ISO wird deine fertige Installations-ISO:**<br>
aktuelle Updates, passende Treiber, ohne Werbe-Apps, mit deinen Einstellungen –<br>
vom USB-Stick ohne Klicken installiert.

[**⬇️ Herunterladen**](https://github.com/Crouchyr6/WinImager/releases/latest) ·
[Schnellstart](#-schnellstart) ·
[Funktionen](#-funktionen) ·
[So funktioniert's](#-so-funktionierts) ·
[FAQ](#-faq)

</div>

---

## 💡 Warum WinImager?

Wer regelmäßig Rechner neu aufsetzt, kennt das: Windows installieren, eine Stunde Updates, Treiber beim Hersteller suchen, Werbe-Apps entfernen, Datenschutz-Schalter umlegen, Programme installieren. Bei jedem Gerät aufs Neue.

**WinImager erledigt das einmal – in der ISO.** Du klickst zusammen, was du willst, und bekommst eine ISO, die genau so installiert. Ohne Abo, ohne Cloud, nur mit den offiziellen Werkzeugen von Microsoft.

<table>
<tr>
<td width="33%" valign="top">

### 🔄 Immer aktuell
Das neueste kumulative Update sowie .NET- und Safe-OS-Updates werden beim Bauen aus dem **Microsoft Update Catalog** geladen und direkt ins Image eingespielt. Nach der Installation ist Windows sofort auf dem Stand.

</td>
<td width="33%" valign="top">

### 🧩 Treiber automatisch
Modell suchen – fertig. Treiberpakete von **Dell, HP, Lenovo und Surface** kommen aus den Herstellerkatalogen. Bei der Installation erkennt WinImager das Gerät und nimmt nur die passenden Treiber.

</td>
<td width="33%" valign="top">

### 🖱️ Ohne Klicken installiert
Stick rein, booten, einmal bestätigen. Sprache, Konto, OOBE, Programme und optional der **Domänenbeitritt** laufen automatisch. Eine Sicherheitsabfrage schützt vor dem Löschen der falschen Platte.

</td>
</tr>
</table>

---

## ✨ Funktionen

| | Bereich | Was geht |
|:---:|---|---|
| 📦 | **Updates** | Kumulatives Update inkl. Checkpoint-Updates, .NET und Safe OS – aus dem Update Catalog oder einem lokalen Ordner. WinRE und `boot.wim` werden mit aktualisiert. |
| 🧩 | **Treiber** | Dell, HP, Lenovo und Microsoft Surface per Herstellerkatalog, eigene Pakete (CAB, EXE, MSI, ZIP) oder Treiber per Hardware-ID aus dem Update Catalog. Wahlweise nur das Nötigste (Speicher, Netzwerk, Chipsatz) oder alles. |
| 🗑️ | **Apps & Features** | Vorinstallierte Apps entfernen (Xbox, Clipchamp, Bing, Teams …), Windows-Features und Capabilities an- oder abschalten. Was in der ISO steckt, liest WinImager selbst aus. |
| 🌍 | **Sprachen** | Basissprache, weitere Anzeigesprachen, Tastatur, Zeitzone, Features on Demand. |
| 🛡️ | **Datenschutz** | Telemetrie, Werbe-ID, Vorschläge, Edge-Einstellungen und mehr – gesetzt, bevor sich jemand anmeldet. |
| ⚙️ | **Einstellungen** | Standard-Apps, Startmenü- und Taskleisten-Layout, Energieoptionen, BitLocker-Richtlinien, eigene Registry-Werte. |
| 💿 | **Programme** | Beliebige Installer (EXE, MSI, PS1, CMD) mit Argumenten und Reihenfolge, installiert beim ersten Start. |
| 🏢 | **Setup** | OOBE überspringen, temporäres lokales Konto mit automatischem Aufräumen, optionaler Active-Directory-Beitritt. Zugangsdaten werden erst bei der Installation abgefragt und nie gespeichert. |
| 🧪 | **Prüfung** | Optionaler Smoke-Test: die fertige ISO wird automatisch in einer Hyper-V-VM installiert und geprüft. |
| 🖥️ | **Bedienung** | Moderne Oberfläche (Hell, Dunkel, Hochkontrast) mit Presets, Suche und Restzeit-Anzeige – oder komplett per Kommandozeile und JSON. |

> [!TIP]
> Alles ist optional und steht standardmäßig auf „unverändert“. Du stellst nur ein, was du wirklich ändern willst.

---

## 🚀 Schnellstart

### Voraussetzungen

| | |
|---|---|
| 💻 **Build-PC** | Windows 11 x64 mit Administratorrechten |
| 🧰 **Windows ADK** | Deployment Tools + WinPE-Add-on – fehlt etwas, installiert WinImager es auf Knopfdruck per `winget` |
| 💽 **Speicher** | mindestens 60 GB frei im Arbeitsordner (SSD empfohlen) |
| 🌐 **Internet** | für Updates und Treiber |
| 📀 **Windows-ISO** | offizielle Windows-11-ISO von [microsoft.com](https://www.microsoft.com/software-download/windows11) |

.NET muss nicht installiert sein, es ist eingebaut.

### In fünf Schritten zur ISO

1. **Installieren** – [`WinImager-Setup.exe`](https://github.com/Crouchyr6/WinImager/releases/latest) herunterladen und ausführen.<br>
   <sub>Lieber portabel? Die ZIP in einen leeren Ordner entpacken und `WinImagerBuilder.exe` starten.</sub>
2. **Quelle wählen** – Windows-ISO auswählen. Edition und Version erkennt WinImager selbst.
3. **Anpassen** – die Seiten links durchgehen: Updates, Treiber (Modell suchen), Apps, Datenschutz … und *Speichern*.
4. **Bauen** – *Voraussetzungen prüfen*, dann *ISO erstellen*. Die Restzeit wird live angezeigt.
5. **Installieren** – ISO mit [Rufus](https://rufus.ie) auf einen USB-Stick schreiben und das Zielgerät davon booten.

> [!IMPORTANT]
> Teste jede neue ISO zuerst in einer VM (Hyper-V, Generation 2) und auf einem Testgerät, bevor du sie breit einsetzt.

### Wo liegen meine Dateien?

| Variante | Arbeitsordner (`work`, `logs`, `output`, Presets) |
|---|---|
| Installiert | `Dokumente\WinImager` – im Startmenü unter *Arbeitsordner* |
| Portabel (ZIP) | neben der `WinImagerBuilder.exe` |

Die fertige ISO landet in `output\`, daneben eine `.manifest.json` mit allem, was drinsteckt.

---

## 🔧 So funktioniert's

### Beim Bauen

```mermaid
flowchart LR
    A[📀 Windows-ISO] --> B[🔍 Prüfen]
    B --> C[⬇️ Updates &<br/>Treiber laden]
    C --> D[📂 Image<br/>vorbereiten]
    D --> E[🌍 Sprachen<br/>🗑️ Apps]
    E --> F[📦 Updates<br/>einspielen]
    F --> G[⚙️ Einstellungen<br/>💿 Programme]
    G --> H[🥾 boot.wim<br/>+ Treiber]
    H --> I[✅ Neue ISO]
    I -.-> J[🧪 Smoke-Test<br/>Hyper-V]

    style A fill:#1e293b,stroke:#64748b,color:#fff
    style I fill:#2563eb,stroke:#1d4ed8,color:#fff
    style J fill:#0f172a,stroke:#0ea5e9,color:#fff,stroke-dasharray: 5 5
```

<details>
<summary><b>Alle 17 Schritte mit typischer Dauer</b></summary>

<br>

Richtwerte aus einem echten Build (Windows 11 26H2 Pro, Dell-Treiber, 17 Apps entfernt). Gesamtdauer ohne Smoke-Test: rund **60 Minuten**.

| # | Schritt | Dauer |
|---:|---|---:|
| 1 | Voraussetzungen prüfen | 10 s |
| 2 | Updates beschaffen | 1–2 min |
| 3 | Treiberpakete laden | ~1 min |
| 4 | Quellmedium vorbereiten (Edition exportieren) | 7–10 min |
| 5 | Windows-Image mounten | ~1,5 min |
| 6 | Sprachen und Features on Demand | ~20 s |
| 7 | Windows-Features, Capabilities und Apps | ~1,5 min |
| 8 | Updates integrieren | 10–15 min |
| 9 | Image-Einstellungen | |
| 10 | Programme und SetupComplete | |
| 11 | Image speichern | |
| 12 | `boot.wim` (Wrapper, Speichertreiber) | |
| 13 | Treiber und Mediendateien | |
| 14 | ISO erzeugen | |
| 15 | Manifest schreiben | |
| 16 | Smoke-Test (optional) | 20–60 min |
| 17 | Aufräumen | |

WinImager merkt sich die Dauer jedes Schritts und schätzt die Restzeit damit von Build zu Build genauer.

</details>

### Beim Installieren

```mermaid
sequenceDiagram
    autonumber
    participant U as 👤 Du
    participant P as 🥾 WinPE (Stick)
    participant S as 🪟 Windows Setup
    participant W as 💻 Neues Windows

    U->>P: Vom USB-Stick booten
    P->>P: Interne Platte wählen (nie USB)<br/>Gerätemodell erkennen
    P->>U: Sicherheitsabfrage vor dem Löschen
    U->>P: Bestätigen (+ optional Domänen-Konto)
    P->>S: Setup mit passender Unattend + Treibern
    S->>W: Installation, OOBE automatisch
    W->>W: Programme installieren,<br/>Domänenbeitritt, Aufräumen
    W-->>U: ✅ Bereit zur Anmeldung
```

Es liegt bewusst **keine** `autounattend.xml` im Stamm der ISO: eine feste Disk-Nummer könnte sonst den falschen Datenträger löschen. Die Unattend-Datei entsteht erst auf dem Gerät, nachdem die Zielplatte sicher bestimmt ist.

---

## 🧩 Treiber

| Hersteller | Quelle | Stand |
|---|---|:---:|
| ![Dell](https://img.shields.io/badge/-Dell-007DB8?style=flat-square&logo=dell&logoColor=white) | Dell Driver Pack Catalog + WinPE-Treiber | ✅ unter Windows erprobt |
| ![HP](https://img.shields.io/badge/-HP-0096D6?style=flat-square&logo=hp&logoColor=white) | HP Client Driver Pack Catalog | 🧪 noch ungetestet |
| ![Lenovo](https://img.shields.io/badge/-Lenovo-E2231A?style=flat-square&logo=lenovo&logoColor=white) | Lenovo Catalog v2 | 🧪 noch ungetestet |
| ![Surface](https://img.shields.io/badge/-Surface-0078D4?style=flat-square&logo=microsoft&logoColor=white) | Microsoft-Surface-Treiberpakete | 🧪 noch ungetestet |
| 📁 Eigene | Ordner oder Paket (CAB, EXE, MSI, ZIP) | ✅ jeder Hersteller |
| 🔎 Update Catalog | Treiber per Hardware-ID | ⚙️ optional |

**So geht's:** Auf der Seite *Treiber* das Modell suchen (z. B. „Latitude 5450“ oder „Pro 14“) und das Paket wählen. Beim Build lädt WinImager es herunter, prüft die Prüfsumme und entpackt es. Abgebrochene Downloads werden automatisch fortgesetzt.

> [!NOTE]
> Herstellerkataloge sind keine garantierten Schnittstellen. Ändert ein Hersteller sein Format, hilft der manuelle Import. Rückmeldungen zu HP, Lenovo und Surface sind sehr willkommen!

---

## ⌨️ Kommandozeile & Konfiguration

Alles, was die Oberfläche kann, geht auch per Skript – ideal für wiederkehrende Builds:

```powershell
# Nur Voraussetzungen prüfen
WinImagerBuilder.Cli.exe --config config\meine-firma.json --check-only

# ISO bauen und danach in Hyper-V testen
WinImagerBuilder.Cli.exe --config config\meine-firma.json --smoke-test
```

Ein Build wird durch eine JSON-Datei beschrieben ([Vorlage](config/build.config.example.json) · [Schema](config/config.schema.json)):

```json
{
  "source":    { "isoPath": "input/iso/Win11_26H2_German_x64.iso", "edition": "Windows 11 Pro" },
  "languages": { "base": "de-DE", "timeZone": "W. Europe Standard Time" },
  "updates":   { "catalog": { "enabled": true, "osVersion": "26H2" } },
  "drivers":   { "essentialOnly": true },
  "apps":      { "remove": ["Microsoft.BingNews", "Microsoft.GamingApp", "Clipchamp.Clipchamp"] }
}
```

| Exitcode | Bedeutung |
|:---:|---|
| `0` | Erfolgreich |
| `1` | Build fehlgeschlagen (Grund im Log) |
| `2` | Konfiguration ungültig |
| `3` | ISO gebaut, Smoke-Test nicht bestanden |

---

## 🔐 Sicherheit

- 🛑 **Sicherheitsabfrage vor dem Löschen** – nur interne Platten (nie USB), Bestätigung mit den letzten Zeichen der Seriennummer. Nicht abschaltbar.
- 🔑 **Keine Zugangsdaten in ISO, Konfiguration oder Log.** Das Kennwort des temporären Kontos wird bei der Installation zufällig erzeugt; das Domänen-Konto wird erst auf dem Gerät abgefragt.
- 🧹 **Temporäres Konto** wird erst entfernt, wenn das Gerät in der Domäne ist und ein anderer Administrator existiert.
- ✅ **Prüfsummen** für Treiber und Programm-Updates; Downloads nur per HTTPS von bekannten Hosts.
- 🔒 **BitLocker:** WinImager setzt nur Richtlinien und verschlüsselt selbst nichts.
- 🔄 **Programm-Updates** werden angeboten, nie still installiert – der Installer wird vorher gegen die SHA-256 von GitHub geprüft.

Details und bekannte Grenzen: [docs/RISIKEN.md](docs/RISIKEN.md)

---

## 🆚 Einordnung

| | WinImager | Manuell mit DISM | Kommerzielle Tools |
|---|:---:|:---:|:---:|
| Updates automatisch laden | ✅ | ❌ | teils |
| Herstellertreiber per Modell | ✅ | ❌ | teils |
| Unbeaufsichtigte Installation mit Plattenschutz | ✅ | ⚠️ selbst bauen | teils |
| Reproduzierbar per JSON und CLI | ✅ | ⚠️ eigene Skripte | teils |
| Nur Microsoft-Bordmittel | ✅ | ✅ | ❌ |
| Kostenlos und Open Source | ✅ | ✅ | ❌ |

---

## 🗺️ Roadmap

- [x] Oberfläche, Kommandozeile, kompletter Build-Ablauf
- [x] Updates aus dem Update Catalog inkl. Checkpoint-Updates
- [x] Dell-Treiber inkl. WinPE-Speichertreiber
- [x] Installer, Update-Prüfung, Restzeit-Anzeige
- [ ] Installation auf echter Hardware bestätigen (läuft)
- [ ] HP, Lenovo und Surface gegen die Live-Kataloge prüfen
- [ ] Hyper-V-Smoke-Test unter Windows erproben
- [ ] Vorbereitetes Image zwischen Builds wiederverwenden (spart ~9 min)
- [ ] Screenshots und kurze Video-Anleitung
- [ ] Englische Oberfläche

---

## ❓ FAQ

<details>
<summary><b>Ist das legal? Brauche ich eine Lizenz?</b></summary>
<br>
WinImager verändert nur deine eigene, offizielle Windows-ISO mit Microsofts eigenen Werkzeugen (DISM, ADK). Eine Windows-Lizenz brauchst du wie immer; bei OEM-Geräten steckt der Schlüssel in der Firmware und wird automatisch aktiviert. WinImager verteilt weder Windows noch Treiber oder Updates – es lädt sie nur von den offiziellen Quellen.
</details>

<details>
<summary><b>Welche Windows-Versionen werden unterstützt?</b></summary>
<br>
Windows 11 x64. Erprobt ist bisher Windows 11 Pro 26H2; andere Versionen und Editionen sollten funktionieren, sind aber noch nicht getestet. Windows 10 ist nicht vorgesehen.
</details>

<details>
<summary><b>Warum dauert ein Build so lange?</b></summary>
<br>
Die meiste Zeit braucht DISM für den Export der Edition (7–10 min) und das Einspielen des kumulativen Updates (10–15 min). Das lässt sich nicht beschleunigen, ohne an Qualität zu verlieren. Eine SSD für den Arbeitsordner hilft spürbar.
</details>

<details>
<summary><b>„DISM ist älter als das Image“ – was tun?</b></summary>
<br>
Das ADK sollte mindestens die Version des Windows-Images haben. Für Insider- und sehr neue ISOs gibt es oft noch kein passendes ADK; meist reicht es dann, die Abweichung nur als Warnung zu behandeln (Einstellung „Build-Abweichung von ADK/Sprach-ISO nur warnen“).
</details>

<details>
<summary><b>Mein Hersteller ist nicht dabei.</b></summary>
<br>
Treiberordner oder Paket über <i>Treiber → Paket importieren</i> hinzufügen – das klappt mit jedem Hersteller. Optional sucht WinImager fehlende Treiber per Hardware-ID im Microsoft Update Catalog.
</details>

<details>
<summary><b>Kann ich entfernte Apps später zurückholen?</b></summary>
<br>
Apps meistens über den Microsoft Store. Entfernte Windows-Features und Capabilities lassen sich nur mit einer neu gebauten ISO zurückholen.
</details>

<details>
<summary><b>Wie bekomme ich neue Versionen von WinImager?</b></summary>
<br>
Beim Start prüft WinImager, ob es eine neuere Version gibt, und bietet sie an. Manuell: <i>Quelle → Nach Programm-Updates suchen</i>.
</details>

---

## 🛠️ Entwickeln

```bash
git clone https://github.com/Crouchyr6/WinImager.git
cd WinImager/cs
dotnet test tests/WinImager.Tests      # läuft auch unter Linux und macOS
dotnet build WinImagerBuilder.sln      # die WPF-Oberfläche baut unter Windows
```

| Ordner | Inhalt |
|---|---|
| `cs/src/WinImager.Core` | Build-Ablauf, DISM, Updates, Treiber-Anbieter, Unattend, Konfiguration |
| `cs/src/WinImager.Gui` | WPF-Oberfläche (MVVM) |
| `cs/src/WinImager.Cli` | Kommandozeile |
| `cs/tests/WinImager.Tests` | rund 300 xunit-Tests |
| `src/winpe`, `src/payload` | PowerShell-Skripte, die im WinPE bzw. auf dem neuen Windows laufen |
| `installer/` | Inno-Setup-Skript für den Installer |

Jeder Push baut über GitHub Actions die Exe, den Installer und eine **Vorabversion** auf der Release-Seite. Ein Tag `v*` erzeugt ein normales Release.

Mehr: [Architektur](docs/ARCHITEKTUR.md) · [Testen](docs/TESTEN.md) · [Windows-Testplan](docs/FUNKTIONSPRUEFUNG.md) · [Risiken](docs/RISIKEN.md)

---

## 🤝 Mitmachen

Fehlerberichte, Ideen und Pull Requests sind willkommen – besonders Erfahrungen mit **HP-, Lenovo- und Surface-Geräten**.

- 🐛 [Fehler melden](https://github.com/Crouchyr6/WinImager/issues/new) – am besten mit dem `build.log` aus `logs\`
- 🔏 Bitte keine Seriennummern, Kennwörter oder internen Dateien in Issues posten.

## 📄 Lizenz

[MIT](LICENSE) – frei nutzbar, auch kommerziell. Ohne Gewährleistung.

<sub>WinImager ist ein unabhängiges Projekt und steht in keiner Verbindung zu Microsoft, Dell, HP, Lenovo oder anderen genannten Herstellern. Windows, Surface und die übrigen Marken gehören ihren jeweiligen Inhabern.</sub>

<div align="center">
<br>
<img src="docs/images/logo.png" width="48" alt="">
<br>
<sub>Gebaut mit ☕ und DISM.</sub>
</div>
