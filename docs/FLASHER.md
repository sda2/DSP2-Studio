# Firmware-Flasher

DSP2-Studio schreibt den Flash der MCU über die normale Diagnoseleitung, **ohne BDM und ohne Öffnen des
Geräts**: direkt am K-Bus des Verstärkers (*Bench*) oder im Fahrzeug über die Diagnosebuchse und das
Kombiinstrument (*In-Car*). Der Flasher nutzt den Boot-Loader des Geräts und zwei kleine eigene
RAM-Programme (Kernels) zum Löschen und Programmieren.

> **Vor dem ersten Flashen lesen.** Ein Abbruch nach dem Löschen lässt den Verstärker im Boot-Loader
> stehen: kein Ton, bis er neu geschrieben ist (Recovery über dieselbe Leitung, im Notfall BDM).
> Stabile Versorgung (Ladegerät bzw. Netzteil), Laptop am Netz, kein anderes Diagnoseprogramm,
> Kabel nicht abziehen.

## Inhalt

- [Was geschrieben wird](#was-geschrieben-wird)
- [Ablauf](#ablauf)
- [Bench und In-Car](#bench-und-in-car)
- [Im Studio](#im-studio)
- [Kommandozeile](#kommandozeile)
- [Welche Abbilder angenommen werden](#welche-abbilder-angenommen-werden)
- [Crossflash und Loader behalten](#crossflash-und-loader-behalten)
- [Fehlerfälle und Recovery](#fehlerfälle-und-recovery)
- [RAM-Kernels](#ram-kernels)
- [Protokolle und Sicherungen](#protokolle-und-sicherungen)
- [Erprobung am Gerät](#erprobung-am-gerät)

## Was geschrieben wird

| Bereich | Flash | Verhalten |
|---|---|---|
| Anwendung | Seiten `38–3E:8000–BFFF` und `3F:8000–9FFF` | wird gelöscht und neu programmiert |
| Flash-CRC und Gültigkeitsmarke | `3F:9FFC–9FFF` | schreibt der Loader am Ende (`1C 32`) |
| Boot-Loader, Vektoren, Schutzbytes | `3F:A000–FFFF` | **bleibt unverändert** (geschützt) |
| internes EEPROM, SPI-EEPROM | – | **bleiben unverändert** (Codierung, Kennfelder) |

Die Codierung bleibt also erhalten. Vorher wird sie trotzdem gesichert.

## Ablauf

```mermaid
flowchart TD
    A[Abbild prüfen: 2 MB, SHA-256 bekannt, CRC und Marke] --> B[Ident: Teilenummer, Loader-Vergleich]
    B --> C[Flash vollständig lesen und sichern<br/>Codierung sichern]
    C --> D{schon gleich?}
    D -- ja --> Z[nichts zu tun]
    D -- nein --> E[Bestätigung FLASH]
    E --> F[1C 30 + 21 × 07 F0: Kernels in den RAM<br/>per 06 zurücklesen]
    F --> G[1C 31: Loader löscht die Anwendung]
    G --> H[07 FF: ca. 2080 Pakete programmieren]
    H --> I[1C 32: CRC und Marke, Neustart]
    I --> J[Ident, Flash zurücklesen, Byte-Vergleich]
    J --> K[BESTANDEN: 0 abweichende Bytes]
```

1. **Prüfen ohne Gerätezugriff.** Abbild 2 MB im BDM-Layout, SHA-256 ist ein bekanntes Abbild (siehe
   unten), gespeicherte CRC = berechnete CRC, Marke `0000`. Kernelpaar: Größen 310/212 Byte,
   SHA-256 laut Manifest, Loader-CRC `8389`.
2. **Gerät prüfen und sichern.** Ident; die Teilenummer darf sich nicht ändern (außer mit `--expect`).
   Der Flash wird vollständig gelesen (einfach, abgesichert über die Flash-CRC; nur bei CRC-Fehler
   strenger) und als Sicherung gespeichert. Der Bereich außerhalb der Anwendung (Loader, Vektoren,
   Schutzbytes) muss zum Ziel passen. Danach werden alle Codierblöcke gesichert. Ist der Flash schon
   gleich dem Ziel, endet der Vorgang ohne Schreiben.
3. **Bestätigung.** Im Studio zwei Nachfragen (die zweite nennt die Zahl der abweichenden Bytes), in
   der CLI `FLASH` eintippen (oder `--yes`).
4. **Kernels laden.** `1C 30`, dann 21 × `07 F0` nach RAM `1800`/`1A00`; anschließend per `06`
   bytegenau zurückgelesen. Bei einer Abweichung wird **nicht** gelöscht.
5. **Löschen.** `1C 31` wechselt in den Boot-Loader, der die Anwendung löscht. Die Antwort kommt nach
   etwa 5 s (Zeitlimit 90 s). Dieser Schritt wird nie automatisch wiederholt.
6. **Programmieren.** `07 FF` mit 26-Byte-Paketen; reine `FF`-Pakete entfallen. Bei verlorener Antwort
   wird nur das identische Paket wiederholt.
7. **Abschließen.** `1C 32 <CRC>`: der Loader schreibt CRC und Marke und startet neu.
8. **Prüfen.** Ident (bis 40 s), Flash zurücklesen und Byte für Byte mit dem Ziel vergleichen.
   Bestanden heißt: richtige Teilenummer, 0 abweichende Bytes, CRC berechnet = gespeichert.

## Bench und In-Car

| | **Bench** | **In-Car** |
|---|---|---|
| Anschluss | serielles Interface (INPA/K-Line-Adapter) direkt am K-Bus des Verstärkers | Diagnosebuchse, DS2 über K-Line; das Kombi setzt auf den K-Bus um |
| Rahmen | `3F L 6A … XOR` (K-Bus) | `6A L … XOR` (DS2) |
| Flash lesen (Sicherung) | ≈ 9 min | ≈ 14 min |
| Programmieren (≈ 2080 Pakete) | ≈ 5 min | ≈ 6,3 min |
| Rücklesen | ≈ 9 min | ≈ 13 min |
| **Gesamt** | **≈ 24 min** | **≈ 34 min** |

Leitung: 9600 Baud, gerade Parität. Im Fahrzeug: Zündung an, Motor aus, Ladegerät an der Batterie.
INPA/Tool32 vorher schließen, damit der COM-Port frei ist.

## Im Studio

**Expert › Firmware**:

![Expert › Firmware](img/firmware.png)

| Knopf | Wirkung |
|---|---|
| Read ident | Ident und Firmwareerkennung (Profil) |
| Read fault memory | Fehlerspeicher (`04`), nur lesend |
| Read flash … | Flash lesen und als 2-MB-Abbild speichern, nur lesend – **das ist der Rückweg** |
| Build mod firmware … | Mod-Abbild aus dem eigenen Flash-Read bauen, offline ([Firmware](FIRMWARE.md#mod-firmware-erzeugen)) |
| Write firmware … | der Ablauf oben, mit *Connection* Bench oder In-Car |
| Recovery from loader … | für ein Gerät, das nach einem Abbruch im Loader steht |
| Keep device loader (crossflash) | siehe [Crossflash](#crossflash-und-loader-behalten) |

Bei *In-Car* fragt das Studio die Rahmenbedingungen eigens ab:

![Nachfrage In-Car](img/dialog-flash-incar.png)

Fortschritt im Reiter *Log*, Ergebnis in der Zeile unter den Knöpfen. Danach liest das Studio die
Firmware neu aus und passt die Ansichten an (z. B. erscheint nach der Mod der Reiter *Delay*).
Solange ein Vorgang läuft, warnt das Fenster beim Schließen.

## Kommandozeile

```powershell
dsp2 flash --port COM3 --in-car --image MOD.bin --verify-only   # nur lesen und vergleichen
dsp2 flash --port COM3 --in-car --image MOD.bin                 # vollständiger Ablauf
dsp2 flash --port COM3 --bench  --image ORIGINAL.bin            # zurück zum Original, am K-Bus
dsp2 flash --port COM3 --recovery --expect 9.125.751 --image ORIGINAL.bin
```

| Option | Bedeutung |
|---|---|
| `--image FILE` | Zielabbild (2 MB, BDM-Layout) |
| `--in-car` / `--bench` | Verbindungsart (sonst aus `appsettings.json`) |
| `--verify-only` | nur Ident und Flash lesen, mit dem Ziel vergleichen, nichts schreiben |
| `--other-image` | auch ein unbekanntes Abbild annehmen (CRC und Marke müssen stimmen) |
| `--keep-loader` | Loader und Vektoren des Geräts behalten (Crossflash) |
| `--expect PART` | erwartete Teilenummer (z. B. `9.125.751`); Pflicht bei `--recovery` |
| `--recovery` | Gerät steht im Loader: ohne Ident, ohne Sicherung, ohne Kernel-Rücklesen |
| `--force` | auch schreiben, wenn der Flash schon gleich ist |
| `--all-packets` | auch reine `FF`-Pakete senden |
| `--kernels FOLDER` | anderes Kernelpaar (Manifest + zwei `.bin`); Standard: eingebaut |
| `--yes` | Bestätigung überspringen (für Skripte) |

## Welche Abbilder angenommen werden

Ohne `--other-image` nur Abbilder, deren SHA-256 das Programm kennt:

| Abbild | SHA-256 (Anfang) |
|---|---|
| BMW 9.138.102 CI03 (Original) | `44ae09c5…` |
| BMW 9.125.751 CI02 (Original) | `9d020418…` |
| Mod 0.3 auf 9.138.102 | `a41ace1d…` |
| Mod 0.3 auf 9.125.751 | `7e5655cf…` |

Unabhängig davon prüft der Flasher immer: CRC, Marke, Größe und dass der Bereich außerhalb der
Anwendung zum Gerät passt. Ohne `--expect` darf sich die Teilenummer nicht ändern.

## Crossflash und Loader behalten

Die beiden BMW-Stände haben verschiedene Loader-Builds mit gleicher Kernel-Schnittstelle
(RAM `1800`/`1A00`, 310/212 Byte, CRC `8389`, Einsprünge `E000`/`E072`). Ein Abbild mit fremdem
Loader lehnt der Flasher ab. Mit **Keep device loader** (`--keep-loader`) schreibt er nur den
Anwendungsbereich und prüft danach gegen das zusammengesetzte Abbild (Anwendung des Ziels + Loader des
Geräts). Das geht nur für bekannte Loader.

Für die Mod ist das **nicht nötig**: Jede Basis hat ihren eigenen Patch, Loader und Ident bleiben gleich.
Crossflash ist im Simulator getestet; die Elektrik von HW 04 und HW 05 ist nicht verglichen.

## Fehlerfälle und Recovery

| Fall | Zustand | Weiter |
|---|---|---|
| falsche Ident, Lesefehler, Abweichung im Loader-Bereich | unverändert | Ursache klären |
| Kernel-Rücklesen weicht ab | unverändert (Kernels nur im RAM) | erneut starten |
| `1C 31` → `AF` | Loader aktiv; Flash unverändert, wenn die Vorprüfung abbrach | Klemme aus/ein: die Anwendung startet. Sonst Recovery |
| `1C 31` ohne Antwort | unbekannt | **nicht** wiederholen; Klemme aus/ein, dann `--verify-only` oder Recovery |
| Abbruch beim Programmieren | Anwendung teilweise geschrieben, Marke gelöscht | Klemme aus/ein, Recovery |
| `1C 32` → `D4` | Loader aktiv, Marke nicht gesetzt | Recovery |
| keine Ident nach dem Neustart | unbekannt | Klemme aus/ein, `--verify-only` |

Jede Fehlermeldung nennt den Gerätezustand, den nächsten Schritt und den Pfad des Protokolls.

**Recovery** (*Recovery from loader …* bzw. `--recovery --expect PART`): Der Loader kennt nur `07` und
`1C`, deshalb entfallen Ident, Sicherung und Kernel-Rücklesen; die Loader-CRC prüft die Kernels.
Recovery ist im Simulator getestet, **am Gerät nicht** (es trat bisher kein Abbruch auf). Scheitert sie,
bleibt BDM (z. B. XPROG) mit dem gesicherten Flash-Abbild.

## RAM-Kernels

Zwei kleine HCS12-Programme, die der Loader in den RAM lädt und aufruft
(Quelle: [`firmware/kernels/kline_ram_kernels_fprot.asm`](../firmware/kernels/kline_ram_kernels_fprot.asm)):

| Kernel | RAM | Größe | Aufgabe |
|---|---|---|---|
| Erase | `1800` | 310 Byte | Vorprüfung, Marken-Sektor zuerst ungültig machen, Anwendung sektorweise löschen und Leertest |
| Program | `1A00` | 212 Byte | Paket programmieren (gerade Adressen, Wortweise) |

Vorprüfung vor dem ersten Flashkommando: `FCLKDIV` geladen, `COPCTL = 45`, kein laufendes Kommando,
Schutz von Block 0 `FPROT = D7` (9.138.102) **oder `C7`** (9.125.751). Die frühere Variante verlangte
nur `D7` und brach am CI02-Gerät korrekt mit `AF` ab, ohne etwas zu löschen. Die Kernels schreiben
weder `FPROT`/`FSEC` noch das EEPROM. Beide sind in das Programm eingebettet und werden beim Laden gegen
Manifest (SHA-256) und Loader-CRC `8389` geprüft.

**Restrisiko (Hypothese):** Die Anwendung gibt XIRQ frei. Tritt während eines Flashkommandos in
Block 0 ein XIRQ auf, liest die CPU den Vektor aus dem beschäftigten Block. In keinem Lauf beobachtet.

## Protokolle und Sicherungen

Alles unter `Dokumente\DSP2-Studio\backups\flash\`:

| Datei | Inhalt |
|---|---|
| `flash_<Zeit>.log` / `.json` | Schritt-für-Schritt-Protokoll mit Ergebnis (`passed` / `failed` / `aborted`) |
| `flash_vorher_<Zeit>.bin` / `.json` | Flash vor dem Schreiben – **Rückweg** |
| `flash_nachher_<Zeit>.bin` / `.json` | Flash nach dem Schreiben (Rücklesen) |
| `codierung_vorher_<Zeit>.json/.epb/.bin` | Codierung vor dem Schreiben |

## Erprobung am Gerät

| Datum | Gerät | Weg | Lauf | Ergebnis |
|---|---|---|---|---|
| 02.12.2026 | 9.138.102 HW 05 | Bench (K-Bus) | Mod 0.1 → Original | bestanden, 0 Byte Abweichung, CRC `3DC3` |
| 03.12.2026 | 9.125.751 HW 04 | Bench | Original → Mod 0.2 | 1. Versuch: `AF` in der Kernel-Vorprüfung (FPROT `C7`), nichts gelöscht; 2. Versuch mit neuer Kernel-Variante bestanden, CRC `881A` |
| 04.12.2026 | 9.138.102 | Bench | Mod 0.2 → 0.3 | bestanden, CRC `1B6F` |
| 04.12.2026 | 9.138.102 | In-Car (über Kombi) | 0.3 → 0.2 → 0.3 | beide bestanden, je 34:23 min, 0 Wiederholungen |
| 05.12.2026 | 9.125.751 | In-Car (über Kombi) | Mod 0.2 → 0.3 | bestanden, CRC `52BF`, 34:22 min |

Gemessen über das Kombi (04.12.2026): Schreiben ≈ 181 ms je Paket statt 144 ms am K-Bus (+26 %),
Lesen etwa +52 %. Antworten des Loaders kommen über das Kombi unverändert zurück.

Automatische Tests: 19 Simulatortests treiben den Flasher gegen ein Gerätemodell, das die hochgeladenen
Kernel-Bytes in einem Instruktionsmodell ausführt (Normalablauf, Fremdantworten, Stromausfall und
Recovery, verlorene Antwort, falsches Gerät, verfälschter Upload, Abbruch, Crossflash, FPROT `C7`).
Nicht abgedeckt: echte Zeiten, Watchdog, XIRQ, Stromausfall am realen Gerät.
