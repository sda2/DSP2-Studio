# DSP2-Studio – Handbuch

Version 1.0 · © 2026 sda2 · [Firmware](FIRMWARE.md) · [Flasher](FLASHER.md) · [Kommandozeile](CLI.md)

## Inhalt

- [Voraussetzungen](#voraussetzungen)
- [Installation](#installation)
- [Anschluss](#anschluss)
- [Die Oberfläche](#die-oberfläche)
- [Übersicht](#übersicht)
- [Frequenzweiche](#frequenzweiche)
- [Filterkette und Filter-Editor](#filterkette-und-filter-editor)
- [Summenkurve](#summenkurve)
- [Ausgang kopieren](#ausgang-kopieren)
- [Delay](#delay)
- [Loudness](#loudness)
- [Expert-Ansichten](#expert-ansichten)
- [Speichern und Übertragen](#speichern-und-übertragen)
- [Sicherungen und Dateien](#sicherungen-und-dateien)
- [Einstellungen](#einstellungen)
- [Fehlersuche](#fehlersuche)

## Voraussetzungen

- Windows 10 oder 11, 64 Bit. Eine .NET-Installation ist nicht nötig.
- Verstärker BMW TOP-HiFi DSP2 (Teilenummer 9.138.102 oder 9.125.751), z. B. aus E83, E85, E86.
- Serielles Diagnoseinterface mit COM-Port, das 9600 Baud mit gerader Parität kann
  (K-Line-/INPA-Interface). Andere Teilenummern lassen sich lesen; für sie warnt das Studio, und
  Firmware-Funktionen sind gesperrt.

## Installation

**Installer:** `DSP2-Studio-1.0.0-x64.msi` ausführen. Installiert wird nach
`C:\Program Files\sda2\DSP2-Studio`, mit Einträgen im Startmenü (Programm, Handbuch, Deinstallation),
einer Verknüpfung auf dem Desktop und `dsp2.exe` im `PATH`. Ein Update installiert man einfach über die
alte Version; eine geänderte `appsettings.json` bleibt dabei erhalten.

**Portabel:** ZIP entpacken und `DSP2-Studio.exe` starten.

Daten (Sicherungen, Protokolle, Flash-Abbilder) liegen in `Dokumente\DSP2-Studio`. Beim Deinstallieren
bleibt dieser Ordner erhalten.

## Anschluss

| Connection | Anschluss | Wofür |
|---|---|---|
| **In-Car** | Diagnosebuchse des Fahrzeugs. DS2 über K-Line, das Kombiinstrument leitet auf den K-Bus des Verstärkers weiter. | normaler Gebrauch im Fahrzeug, auch Firmware schreiben |
| **Bench** | Interface direkt am K-Bus des ausgebauten Verstärkers (Versorgung über Netzteil) | Werkbank; schnellere Firmware-Vorgänge |

1. INPA, Tool32 oder andere Diagnoseprogramme schließen, damit der COM-Port frei ist.
2. Im Fahrzeug: Zündung an, Motor aus. Für längere Vorgänge ein Ladegerät anschließen.
3. **Connection** und **Port** wählen (↻ sucht die Ports neu), dann **Identify**.

Die Kopfzeile rechts zeigt danach Teilenummer, HW, SW, DI, CI und die erkannte Firmware.

## Die Oberfläche

![Übersicht (BMW-Firmware)](img/overview-bmw.png)

| Element | Funktion |
|---|---|
| **Read device** | liest alle 154 Codierblöcke und legt sofort eine Sicherung an |
| **Load file …** | öffnet eine Sicherung (`.json`, `.epb`, `.txt`) – ganz ohne Gerät |
| **Save file …** ▾ | speichert den bearbeiteten Stand (Pfeil: Format wählen oder alle drei) |
| **Revert all** | verwirft alle Änderungen seit dem Laden |
| **Send live …** | schickt die Änderungen in den DSP-RAM (hörbar sofort, nicht gespeichert) |
| **Live restore …** | sendet den gespeicherten Stand live zurück |
| **Write to device …** | speichert dauerhaft im EEPROM (mit Sicherung und Rücklesen) |
| Statuszeile | Zahl der Blöcke, Prüfsumme der Filterbank (`CRC … OK`) |

Reiter: **Overview**, **Delay** (nur Mod-Firmware), **Loudness** und **Expert** (alle Detailansichten).
Fast jedes Element hat einen Tooltip mit Firmwarestelle und Erklärung.

## Übersicht

Eine Zeile je DSP-Ausgang (0–11). Die Namen (Woofer, Midrange, Tweeter, Subwoofer …) ermittelt das
Studio aus dem Durchlassbereich der Filterkette, die Seite aus dem Eingang.

| Spalte | Wirkung |
|---|---|
| **Input** FL FR RL RR BL BR | Klick wählt den Eingang des Ausgangs |
| **Mute** | schaltet den Ausgang stumm (Zähler der eigenen Filterstufe = 0); zweiter Klick stellt den alten Wert her |
| **Invert** (Ø) | dreht die Polarität um 180° (Zähler der letzten eigenen Stufe negiert, Betragsgang gleich) |
| **Volume** | DAC-Dämpfung 0 bis −60 dB in 1-dB-Schritten |
| **High-pass / Low-pass** | zeigt die erkannte Weiche; Klick öffnet den [Weichen-Dialog](#frequenzweiche) |
| **EQ** | Zahl der EQ-Bänder in der Kette |
| **Delay** | Mod-Firmware: Feinverzögerung des Ausgangs in ms. BMW-Firmware: festes Heckdelay (3,02 ms) an/aus |

Haben Ausgänge keine eigene Filterstufe (z. B. beide Subwoofer am gemeinsamen Basszweig), bietet das
Studio für Mute/Invert an, eine neutrale Stufe aus einem freien Biquad anzuhängen.

## Frequenzweiche

![Weichen-Dialog](img/crossover.png)

Typen: **Butterworth** (6–48 dB/Okt), **Linkwitz-Riley** (12–48 dB/Okt) und **Bessel** (12/24 dB/Okt).
Jede 12 dB/Okt brauchen einen Biquad. Die Vorschau zeigt „jetzt“ (grau) gegen „neu“ (farbig).

- Vorhandene Sektionen werden aus dem Frequenzgang erkannt (Abgleich innerhalb 0,5 dB oberhalb −24 dB).
- Überzählige Biquads werden frei bzw. im Basszweig auf Durchlass gesetzt, fehlende kommen aus freien
  Records. Reichen sie nicht, bleibt alles unverändert und eine Meldung erklärt warum.
- Filter im Basszweig gelten für **beide** Subwoofer-Ausgänge.

## Filterkette und Filter-Editor

Unter der Tabelle steht die Kette des gewählten Ausgangs: Eingang → Filter → OUT.

- Ein Filter lässt sich ziehen: in eine Lücke der Kette, auf eine andere Ausgangszeile (ans Ende) oder auf
  **Remove** (wird frei).
- **+ EQ band** nimmt einen freien Record als neutrales Peak-EQ (1 kHz, Q 1, 0 dB).
- **Free:** listet die freien Records. Mit Mod-Firmware sind bq36–39 für das Delay reserviert und
  erscheinen nie als frei.
- Doppelklick öffnet den **Filter-Editor**: Typ, Frequenz, Q und Verstärkung oder die fünf Koeffizienten
  direkt, mit Frequenzgang und Prüfung auf Stabilität und Q3.21-Darstellbarkeit.

![Filter-Editor](img/filter-editor.png)

Fest sind die sechs Stufen des Basszweigs (feste Plätze im DSP-Programm, „thru“ = ungenutzt) und
Records, die mehrere Ausgänge speisen.

## Summenkurve

![Summenkurve links](img/overview-sum.png)

Über dem Frequenzgang wählt die Zeile **Sum:** Ausgänge (oder *Left*, *Right*, *All*, *None*). Die
gestrichelte Kurve ist die komplexe Summe aus Filterkette × DAC-Pegel × Laufzeit. Mit **Delay** an zeigt
sie die elektrische Summe, ohne Delay eine Schätzung für den Hörplatz, wenn die Delays die Abstände
genau ausgleichen. Annahmen: gleiches Signal auf allen Eingängen, ideale Lautsprecher, keine Akustik.

## Ausgang kopieren

**Copy to…** unter der Filterkette kopiert Filter (bitgenau, inklusive Mute und Polarität), Pegel und
auf Wunsch das Delay auf einen anderen Ausgang. Vorgabe ist der Stereopartner (0↔1, 2↔3 …),
**⇄ Swap** tauscht die Richtung. Die Vorschau zeigt Quelle, Ziel jetzt und Ziel danach. Abgelehnt wird
mit Begründung, z. B. wenn nicht genug freie Biquads da sind oder Basszweig und Hauptkanal gemischt würden.

![Ausgang kopieren](img/copy-output.png)

## Delay

Nur mit Mod-Firmware. Vier **Gruppen** (VL, VR, HL, HR) vor den Lautsprecherfiltern, je bis 61,88 ms,
und zwölf **Feinwerte** je Ausgang nach den Filtern, zusammen bis 11,34 ms. Raster 22,676 µs (1 Sample).

![Delay](img/delay.png)

- **Apply** rundet auf Samples und übernimmt die Werte in den geladenen Stand.
- **Send live …** überträgt sofort; die Wandler sind dabei kurz stumm.
- **Write …** speichert dauerhaft (ohne Neustart).
- **All zero** setzt alle Werte auf 0.

Hintergründe: [Firmware › Zweistufiges Delay](FIRMWARE.md#zweistufiges-delay).

## Loudness

![Loudness](img/loudness.png)

Einsatzschwelle (Lautstärkestufe), Steigung (Zähler/Nenner) und Eckfrequenz (50–400 Hz). Die Kurve
zeigt die Anhebung über der Lautstärkestufe: Anhebung = (Stufe − Schwelle) × Zähler/Nenner, höchstens 20.
Ein/Aus schaltet das Radio über den Bus.

## Expert-Ansichten

| Ansicht | Inhalt |
|---|---|
| **Signal flow** | Blockschaltbild Eingang → Routing → Filterkette → Ausgang; Klick zeigt Details, Doppelklick öffnet den Editor ([Bild](img/signal-flow.png)) |
| **Response** | Frequenzgänge aller Ausgänge, einzeln ein-/ausblendbar ([Bild](img/response.png)) |
| **Surround** | nur BMW-Firmware: Raumklang des DSP 1 (Leitungslängen, Diffusoren, Presets, Stufen), nur lesend |
| **Outputs** | je Ausgang Leitung/Slot, Rolle, Durchlassbereich, Lautsprecher; Mute je Zeile |
| **Volumes** | DAC-Pegel aller 12 Kanäle |
| **Timing** | Gruppenlaufzeit und Phase je Ausgang (Tabelle und Kurve), Spalte **Polarity**; mit BMW-Firmware das **Rear delay** ([Bild](img/timing.png)) |
| **Coding** | alle Parameter der C02-Codierdatei (Blöcke 45/46) mit Varianten; Knöpfe **E83 / E85 / E86** setzen die komplette BMW-Vorgabe einschließlich Filterbank ([Bild](img/coding.png)) |
| **Filter** | Tabelle aller 40 Records mit Typ, f0, Q, Verstärkung und Koeffizienten; Dämpfen einzelner Records |
| **Routing** | Routing-Bytes und Quellen der Records, mit Prüfung auf Schleifen |
| **Dynamics** | GAE-Kennfeld (Anhebung über Geschwindigkeit × Pegel), GAL-Schwellen, Kompressor (DSP 1), Sub-Limiter (DSP 2), Bass/Höhen-Verteilung ([Bild](img/dynamics.png)) |
| **Blocks** | alle Diagnoseblöcke roh (hex), Änderungen markiert |
| **Firmware** | Ident, Fehlerspeicher, Schutz- und Laufzeitwerte, Flash lesen, Mod bauen, Firmware schreiben → [Flasher](FLASHER.md) |
| **Log** | Protokoll aller Gerätezugriffe (auch in `Dokumente\DSP2-Studio\backups\studio\studio_log_*.txt`) |

## Speichern und Übertragen

| Weg | Wirkt | Bleibt nach Zündung aus | Neustart |
|---|---|---|---|
| **Send live …** | sofort im DSP-RAM | nein | nein |
| **Write to device …** | EEPROM, mit Rücklesen jedes Blocks | ja | nur wenn ein geänderter Teil keinen Live-Weg hat (dann `1C 00`) |
| **Live restore …** | sendet den gespeicherten Stand live | – | nein |

Vor jedem Schreiben liest das Studio den Gerätestand, vergleicht und schreibt nur geänderte Blöcke
(einschließlich CRC-Block). Der Bestätigungsdialog nennt die Blöcke und ob ein Neustart folgt.
Vor jedem Live-Senden prüft es, dass das Gerät noch die geladene Bank hält und zur erkannten Firmware
passt. Filter mit mehr als +12 dB Verstärkung oder instabile Filter werden nicht live gesendet.

## Sicherungen und Dateien

| Ordner (unter `Dokumente\DSP2-Studio`) | Inhalt |
|---|---|
| `backups\studio\` | automatische Sicherung bei jedem Lesen, vor jedem Schreiben; Studio-Protokoll |
| `backups\flash\` | Flash- und Codiersicherungen des Flashers, Flash-Protokolle |
| `backups\live_record_log.txt` | alles, was live gesendet wurde |

Dateiformate der Codierung: `.json` (lesbar, mit Ident), `.epb` und `.bin` (Rohblöcke). Flash-Abbilder:
`.bin` mit 2 MB im BDM-Layout und `.json`-Begleitdatei. Dateinamen folgen dem Schema
`DSP2_<Teilenummer>_HW<hw>_SW<sw>_DI<di>_CI<ci>_Backup` bzw. `_Flash`.

## Einstellungen

`appsettings.json` neben dem Programm (gilt für Studio und `dsp2.exe`). Kommandozeilenoptionen gehen vor.

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `Connection.Port` | `COM3` | COM-Port |
| `Connection.Transport` | `InCar` | `InCar` oder `Bench` |
| `Connection.Baud` / `Parity` | `9600` / `E` | Leitungsparameter |
| `Connection.TimeoutSeconds` / `GapSeconds` | `0.8` / `0.06` | Antwortfenster, Pause zwischen Telegrammen |
| `Paths.Root` | leer | leer = `Dokumente\DSP2-Studio`; relative Pfade beziehen sich darauf |
| `Paths.Backups`, `FlashLogs`, `LiveLog` | `backups` … | Ablage |
| `Paths.OriginalImage` | leer | Vorgabe für das Firmware-Abbild (sonst Dateiauswahl) |
| `Paths.Kernels` | leer | leer = eingebaute Flash-Kernels |
| `Files.SaveFormats` | `json, epb, bin` | Formate beim Speichern |

Im installierten Programm liegt die Datei in `C:\Program Files\sda2\DSP2-Studio` und braucht
Administratorrechte zum Ändern. `dsp2 config` zeigt alle wirksamen Werte.

## Fehlersuche

| Meldung / Verhalten | Ursache und Abhilfe |
|---|---|
| „no answer“ bei Identify | falscher Port oder falsche *Connection*; Zündung aus; anderes Diagnoseprogramm hält den Port |
| Schreiben der Blöcke 00–3F abgelehnt | Gerät hat Mod 0.2 (RX-Wächter) → auf Mod 0.3 flashen ([Firmware](FIRMWARE.md#rx-wächter-und-write37)) |
| Live-Senden verweigert | Gerät hält eine andere Bank als die geladene Datei → **Read device** |
| „Unknown firmware“ | nicht unterstützter Stand; Codierung funktioniert, Delay und Mod-Bau nicht |
| Reiter *Delay* fehlt | Gerät hat BMW-Firmware; nach dem Flashen der Mod **Identify** |
| Firmware-Schreiben abgebrochen | Meldung lesen (nennt Zustand und nächsten Schritt), siehe [Flasher › Fehlerfälle](FLASHER.md#fehlerfälle-und-recovery) |
