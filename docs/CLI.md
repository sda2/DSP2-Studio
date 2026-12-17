# Kommandozeile `dsp2.exe`

`dsp2.exe` enthält dieselbe Bibliothek wie DSP2-Studio und eignet sich für Skripte, Sicherungen und
den Flasher. Der Installer legt sie in den `PATH`; in der portablen Fassung liegt sie neben
`DSP2-Studio.exe`.

```text
dsp2 <command> [options]        dsp2 <command> -h  zeigt die Optionen
```

Gemeinsame Optionen der Gerätebefehle: `--port COMx --baud 9600 --parity E --gap 0.06`.
Fehlt eine Option, gilt `appsettings.json` (siehe [Handbuch › Einstellungen](HANDBUCH.md#einstellungen)).
Die Verbindungsart (*InCar*/*Bench*) kommt aus den Einstellungen; `flash` kennt zusätzlich
`--in-car` / `--bench`.

## Lesen (ohne Änderung am Gerät)

| Befehl | Optionen | Zweck |
|---|---|---|
| `read` | `[--port COMx \| --replay TRACE] [--out BASE] [--blocks 0x00-0x1A,0x40-0xBE] [--all] [--retries 2] [--quiet]` | Codierblöcke lesen (`08`) und als `.json/.epb/.bin` speichern |
| `memread` | `[--addr HEX --len 16 --page 0] [--flash [--pages 38,…,3F] [--out FILE.bin]]` | MCU-Speicher per `06`; `--flash` liest den ganzen Flash als 2-MB-Abbild |
| `fwid` | `[--port COMx]` | Ident, Flash-CRC und Mod-Infoblock → Firmwareprofil |
| `info` | `[--what all\|sw\|protection\|values\|level]` | Software-Ident, Schutzwerte, Laufzeitwerte, Pegelrechnung |
| `faults` | `[--port COMx \| --eeprom IMAGE \| --in BACKUP]` | Fehlerspeicher (`04`) vom Gerät oder aus einer Sicherung |
| `decode` | `--in FILE` | Filterbank einer Datei dekodieren (Typ, f0, Q, Verstärkung je Record) |

## Bearbeiten (offline)

| Befehl | Optionen | Zweck |
|---|---|---|
| `patch` | `--in FILE --out BASE [--attenuate SRC]… [--attenuate-output K]… [--invert K]… [--dac-db K=DB]… [--rear-delay-ms MS] [--db -20]` | Datei bearbeiten: dämpfen, Polarität, DAC-Dämpfung (`K=DB`, 0–60 dB), BMW-Heckdelay; CRC wird nachgeführt |
| `testset` | `--in FILE --out FOLDER [--mode solo\|binaer\|quelle] [--vehicle E85]` | Kanaltest-Dateien erzeugen (je Ausgang solo, binär codiert oder je Quelle) |
| `mod-build` | `--base FLASH.bin [--out MOD.bin] \| --list` | Mod-Firmware aus dem eigenen Flash-Read bauen ([Firmware](FIRMWARE.md#mod-firmware-erzeugen)) |

## Schreiben

| Befehl | Optionen | Zweck |
|---|---|---|
| `write` | `--in FILE (--port COMx \| --dry-run) [--blocks SPEC] [--no-crc] [--no-readback] [--yes]` | geänderte Codierblöcke schreiben (`09`), Rücklesen, Marker, Neustart `1C 00` |
| `live-record` | `--in FILE --record N [--coeff b0,b1,b2,a1,a2 \| --from FILE] (--dry-run \| --port COMx --yes)` | einen Filter-Record live in den DSP-RAM (`1C 22`) |
| `live-bank` | `--in FILE (--from FILE \| --restore [--before FILE]) [--limiter] (--dry-run \| --port COMx --yes)` | ganze Bank live; `--restore` stellt den gespeicherten Stand wieder her |
| `flash` | siehe [Flasher › Kommandozeile](FLASHER.md#kommandozeile) | MCU-Flash schreiben |

Live-Befehle prüfen vorher: Gerät hält die Bank aus `--in`, Koeffizienten stabil und darstellbar,
höchstens `--max-gain-db` (Standard 12 dB) Verstärkung. `--dry-run` zeigt die Telegramme ohne zu senden.

## Einstellungen

| Befehl | Zweck |
|---|---|
| `config` | zeigt die verwendeten Einstellungen und Pfade |
| `config --init` | schreibt eine Standard-`appsettings.json` neben das Programm |

## Beispiele

```powershell
# Sicherung der Codierung
dsp2 read --port COM3 --out vorher

# Ausgang 8 und 9 um 180° drehen, DAC-Kanal 10 auf 6 dB Dämpfung, dann schreiben
dsp2 patch --in vorher.json --out nachher --invert 8 --invert 9 --dac-db 10=6
dsp2 write --in nachher.json --port COM3

# Firmware: lesen, Mod bauen, flashen
dsp2 memread --port COM3 --flash --out original.bin
dsp2 mod-build --base original.bin
dsp2 flash --port COM3 --in-car --image original_Mod0.3_52BF.bin
```

Exitcodes: `0` erfolgreich, `1` Fehler (Meldung auf stderr), `2` falsche Aufrufparameter.
