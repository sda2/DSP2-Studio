# DSP2-Studio

**Codierung, Live-Abstimmung und Firmware für den BMW-Verstärker TOP-DSP2 (E83/E85/E86)**

*English summary: DSP2-Studio is a Windows tool for the BMW TOP-HiFi DSP2 amplifier (part numbers
9.125.751 / 9.138.102). It reads, edits and writes the amplifier coding (filters, crossovers,
routing, levels, loudness, dynamics), sends changes live into the DSP RAM, and contains a DS2
firmware flasher plus a mod firmware with a two-stage delay (time alignment). UI and CLI are
English, the documentation is German.*

![DSP2-Studio – Übersicht mit Mod-Firmware](docs/img/overview.png)

> **Warnung:** DSP2-Studio schreibt Codierdaten und Firmware in ein Fahrzeugsteuergerät. Ein
> abgebrochener Firmware-Schreibvorgang kann den Verstärker bis zur Wiederherstellung (Loader-Recovery
> oder BDM) stilllegen. Benutzung auf eigene Gefahr, siehe [Lizenz](LICENSE) (keine Gewährleistung).
> Die Mod-Firmware ist experimentell und nicht vom Fahrzeughersteller freigegeben.

## Funktionen

| Bereich | Was DSP2-Studio kann |
|---|---|
| **Übersicht** | Eine Zeile je Ausgang (12 Kanäle): Eingangsmatrix, Mute, Polarität, DAC-Lautstärke, Hoch-/Tiefpass, EQ-Bänder und Delay. Darunter der Filterketten-Editor (Drag & Drop) und der Frequenzgang mit Summenkurve. |
| **Frequenzweichen** | Butterworth (6–48 dB/Okt), Linkwitz-Riley (12–48) und Bessel (12/24) mit Vorschau „jetzt/neu“. Vorhandene Sektionen werden erkannt und freie Biquads automatisch belegt. |
| **Filter** | Biquad-Editor (Hoch-/Tiefpass, Peak-EQ, Shelf …), Ausgang kopieren (Filter, Pegel und Delay auf den Stereopartner), Q3.21-Quantisierung wie im DSP. |
| **Delay (Mod-Firmware)** | Zweistufig: 4 Gruppen vor den Lautsprecherfiltern (je bis 61,9 ms) und 12 Feinwerte je Ausgang (zusammen bis 11,3 ms), Raster 1 Sample = 22,7 µs. → [Firmware](docs/FIRMWARE.md) |
| **Loudness, Dynamik** | Loudness-Kurve, GAE-Kennfeld (geschwindigkeitsabhängige Anhebung), GAL-Schwellen, Kompressor (DSP 1), Sub-Limiter (DSP 2), Bass-/Höhenverteilung. |
| **Codierung** | Alle Parameter der C02-Codierdatei (Blöcke 45/46) mit Varianten, Fahrzeugvorgaben E83/E85/E86, Rohblöcke mit CRC. |
| **Übertragung** | *Send live* (nur DSP-RAM), *Write to device* (EEPROM mit Rücklesen und Sicherung), *Live restore*. Jeder Lesevorgang wird als Sicherung abgelegt. |
| **Firmware** | Ident und Firmwareerkennung, Fehlerspeicher, Flash lesen (2 MB), **Mod-Firmware aus der eigenen Sicherung bauen**, **Firmware schreiben** (Bench oder im Fahrzeug über das Kombi), Recovery aus dem Loader. → [Flasher](docs/FLASHER.md) |
| **Kommandozeile** | `dsp2.exe` mit allen Funktionen für Skripte, u. a. `read`, `write`, `decode`, `patch`, `live-bank`, `fwid`, `mod-build`, `flash`. → [CLI](docs/CLI.md) |

## Download und Installation

Auf der [Release-Seite](https://github.com/sda2/DSP2-Studio/releases/latest):

| Datei | Inhalt |
|---|---|
| `DSP2-Studio-1.0.0-x64.msi` | Installer für Windows 10/11 x64. Installiert nach `C:\Program Files\sda2\DSP2-Studio`, Startmenü und Desktop, `dsp2.exe` im `PATH`. |
| `DSP2-Studio-1.0.0-portable-win-x64.zip` | Dieselben Programme ohne Installation (entpacken und `DSP2-Studio.exe` starten). |
| `SHA256SUMS.txt` | Prüfsummen. |

Beide Programme sind eigenständig: eine .NET-Installation ist nicht nötig. Daten, Sicherungen und
Protokolle landen in `Dokumente\DSP2-Studio`. Die Einstellungen stehen in `appsettings.json` neben
dem Programm (Port, Verbindungsart, Pfade).

Der Installer ist nicht signiert; Windows SmartScreen fragt deshalb beim ersten Start nach
(„Weitere Informationen → Trotzdem ausführen“).

## Schnellstart

1. Adapter anschließen (K-Line-/INPA-Interface, siehe [Handbuch › Anschluss](docs/HANDBUCH.md#anschluss)),
   INPA/Tool32 schließen.
2. DSP2-Studio starten, **Connection** wählen (*In-Car* = Diagnosebuchse, *Bench* = direkt am
   K-Bus des Verstärkers) und den **Port**.
3. **Identify** – zeigt Teilenummer, HW/SW/CI und die erkannte Firmware (BMW oder Mod).
4. **Read device** – liest alle Codierblöcke und legt sofort eine Sicherung an.
5. Bearbeiten, mit **Send live …** anhören, mit **Write to device …** dauerhaft speichern.

Ohne Gerät: **Load file …** öffnet eine Sicherung (`.json`, `.epb`, `.txt`) zum Ansehen und Bearbeiten.

## Dokumentation

| Dokument | Inhalt |
|---|---|
| [Handbuch](docs/HANDBUCH.md) | Anschluss, Oberfläche, alle Ansichten, Speichern und Live-Übertragung, Einstellungen |
| [Firmware und Sonderfunktionen](docs/FIRMWARE.md) | BMW-Firmware, Mod-Firmware 0.3 (Delay, RX-Wächter, write37), Erkennung, Patch-Prinzip |
| [Firmware-Flasher](docs/FLASHER.md) | Ablauf, Bench und In-Car, Crossflash, Recovery, Fehlerfälle, Kernels, Messwerte |
| [Kommandozeile](docs/CLI.md) | Alle Befehle von `dsp2.exe` |
| [Änderungen](CHANGELOG.md) | Versionshistorie |

## Teststand 1.0

| Funktion | Stand |
|---|---|
| Lesen, Firmwareerkennung, Flash lesen | am Gerät belegt (Bench und Fahrzeug) |
| Firmware schreiben, Bench (K-Bus) | am Gerät belegt (02.12. und 04.12.2026, je 0 Byte Abweichung) |
| Firmware schreiben, In-Car über das Kombi | am Gerät belegt (04.12. und 05.12.2026, je 0 Byte Abweichung) |
| Mod 0.3 auf 9.138.102 CI03 und 9.125.751 CI02 | geflasht und erkannt; Delay-Laufzeittest am Bench bestanden |
| Mod-Patch („Build mod firmware“) | ergibt bytegleich die geflashten Abbilder (SHA-256, automatischer Test) |
| Codierung schreiben | Blockschreiben (u. a. Blöcke 12 und 47) mit Mod 0.3 am Bench belegt; Schreiben aus dem Studio im Fahrzeug und die Dynamik-Ansicht am Gerät noch nicht erprobt |
| Recovery aus dem Loader | nur im Simulator getestet |
| Polarität, Summenkurve | Rechnung getestet, akustisch nicht vermessen |

98 automatische Tests (Referenzwerte, Simulator des Flashers mit ausgeführten RAM-Kernels, Mixer,
Weichen, Dynamik, Mod-Patch). Die meisten brauchen private Geräte- und Firmwaredaten, die nicht im
Repository liegen; in einem öffentlichen Checkout laufen die übrigen, der Rest wird übersprungen.

## Aus dem Quellcode bauen

Voraussetzung: [.NET SDK 10](https://dotnet.microsoft.com/download), Windows.

```powershell
dotnet test DSP2-Studio.slnx
powershell -ExecutionPolicy Bypass -File build-release.ps1      # Programme, MSI, ZIP, Prüfsummen
```

Einzeln: `dotnet publish src/Dsp2.Studio -c Release -r win-x64 -o artifacts/publish`
(ebenso `src/Dsp2.Cli`). Der Installer nutzt das WiX Toolset 5 (wird als NuGet-SDK geladen).

| Ordner | Inhalt |
|---|---|
| `src/Dsp2.Core` | Bibliothek: DS2/K-Bus, Codierdaten, Filterbank, Filterentwurf, Mixer, Weichen, Dynamik, Live, Flash lesen/schreiben, Firmwareerkennung, Mod-Patch |
| `src/Dsp2.Studio` | WPF-Oberfläche `DSP2-Studio.exe` |
| `src/Dsp2.Cli` | Kommandozeile `dsp2.exe` |
| `tests/Dsp2.Tests` | xUnit-Tests; Tests mit privaten Gerätedaten werden ohne `DSP2_RESEARCH` übersprungen |
| `firmware/` | Quellen der RAM-Flashkernels und der Delay-Routinen (DSP56300-Assembler) |
| `installer/` | WiX-Projekt, Bitmaps, Lizenztext |
| `tools/` | Patch-Generator, Doku-Konverter, Icon, Screenshots, Python-Brücke für den Flash-Simulator |

## Rechtliches

Copyright © 2026 **sda2**. Lizenz: [GNU GPL v3.0 oder später](LICENSE).

DSP2-Studio ist ein unabhängiges Projekt und steht in keiner Verbindung zur BMW AG oder zu Harman.
BMW ist eine Marke der BMW AG und wird hier nur zur Beschreibung der Kompatibilität genannt.
Das Repository enthält **keine Firmware des Herstellers**: Die Mod-Firmware wird als Patch
ausgeliefert, der nur den eigenen Mod-Code und Verweise in das vom Nutzer selbst ausgelesene Abbild
enthält ([Patch-Prinzip](docs/FIRMWARE.md#patch-prinzip)).
