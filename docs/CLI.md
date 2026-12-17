# Command line `dsp2.exe`

`dsp2.exe` contains the same library as DSP2-Studio and is meant for scripts, backups and the flasher.
The installer puts it on the `PATH`; in the portable version it sits next to `DSP2-Studio.exe`.

```text
dsp2 <command> [options]        dsp2 <command> -h  shows the options
```

Common options of the device commands: `--port COMx --baud 9600 --parity E --gap 0.06`.
A missing option is taken from `appsettings.json` (see [Manual › Settings](MANUAL.md#settings)).
The connection type (*InCar*/*Bench*) comes from the settings; `flash` also accepts
`--in-car` / `--bench`.

## Reading (no change on the device)

| Command | Options | Purpose |
|---|---|---|
| `read` | `[--port COMx \| --replay TRACE] [--out BASE] [--blocks 0x00-0x1A,0x40-0xBE] [--all] [--retries 2] [--quiet]` | read coding blocks (`08`) and save them as `.json/.epb/.bin` |
| `memread` | `[--addr HEX --len 16 --page 0] [--flash [--pages 38,…,3F] [--out FILE.bin]]` | MCU memory via `06`; `--flash` reads the whole flash as a 2 MB image |
| `fwid` | `[--port COMx]` | ident, flash CRC and mod info block → firmware profile |
| `info` | `[--what all\|sw\|protection\|values\|level]` | software ident, protection values, runtime values, level calculation |
| `faults` | `[--port COMx \| --eeprom IMAGE \| --in BACKUP]` | fault memory (`04`) from the device or from a backup |
| `decode` | `--in FILE` | decode the filter bank of a file (type, f0, Q, gain per record) |

## Editing (offline)

| Command | Options | Purpose |
|---|---|---|
| `patch` | `--in FILE --out BASE [--attenuate SRC]… [--attenuate-output K]… [--invert K]… [--dac-db K=DB]… [--rear-delay-ms MS] [--db -20]` | edit a file: attenuate, polarity, DAC attenuation (`K=DB`, 0–60 dB), BMW rear delay; the CRC is updated |
| `testset` | `--in FILE --out FOLDER [--mode solo\|binaer\|quelle] [--vehicle E85]` | create channel test files (per output solo, binary coded or per source) |
| `mod-build` | `--base FLASH.bin [--out MOD.bin] \| --list` | build the mod firmware from your own flash read ([Firmware](FIRMWARE.md#building-the-mod-firmware)) |

## Writing

| Command | Options | Purpose |
|---|---|---|
| `write` | `--in FILE (--port COMx \| --dry-run) [--blocks SPEC] [--no-crc] [--no-readback] [--yes]` | write changed coding blocks (`09`), read back, marker, restart `1C 00` |
| `live-record` | `--in FILE --record N [--coeff b0,b1,b2,a1,a2 \| --from FILE] (--dry-run \| --port COMx --yes)` | one filter record live into the DSP RAM (`1C 22`) |
| `live-bank` | `--in FILE (--from FILE \| --restore [--before FILE]) [--limiter] (--dry-run \| --port COMx --yes)` | whole bank live; `--restore` restores the stored state |
| `flash` | see [Flasher › Command line](FLASHER.md#command-line) | write the MCU flash |

Live commands check first: the device holds the bank from `--in`, coefficients are stable and representable,
at most `--max-gain-db` (default 12 dB) gain. `--dry-run` shows the telegrams without sending.

## Settings

| Command | Purpose |
|---|---|
| `config` | shows the settings and paths in use |
| `config --init` | writes a default `appsettings.json` next to the program |

## Examples

```powershell
# back up the coding
dsp2 read --port COM3 --out before

# invert outputs 8 and 9, DAC channel 10 to 6 dB attenuation, then write
dsp2 patch --in before.json --out after --invert 8 --invert 9 --dac-db 10=6
dsp2 write --in after.json --port COM3

# firmware: read, build the mod, flash
dsp2 memread --port COM3 --flash --out original.bin
dsp2 mod-build --base original.bin
dsp2 flash --port COM3 --in-car --image original_Mod0.3_52BF.bin
```

Exit codes: `0` success, `1` error (message on stderr), `2` wrong arguments.
