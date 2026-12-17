# Firmware flasher

DSP2-Studio writes the MCU flash over the normal diagnostic line, **without BDM and without opening the
unit**: directly on the amplifier K-Bus (*Bench*) or in the car through the diagnostic socket and the
instrument cluster (*In-Car*). The flasher uses the boot loader of the device and two small RAM programs of
its own (kernels) for erasing and programming.

> **Read before the first flash.** An abort after erasing leaves the amplifier in the boot loader: no sound
> until it is written again (recovery over the same line, BDM as a last resort). Stable power (battery
> charger or bench supply), laptop on mains power, no other diagnostic program, do not unplug the cable.

## Contents

- [What is written](#what-is-written)
- [Procedure](#procedure)
- [Bench and In-Car](#bench-and-in-car)
- [In the studio](#in-the-studio)
- [Command line](#command-line)
- [Which images are accepted](#which-images-are-accepted)
- [Crossflash and keeping the loader](#crossflash-and-keeping-the-loader)
- [Error cases and recovery](#error-cases-and-recovery)
- [RAM kernels](#ram-kernels)
- [Logs and backups](#logs-and-backups)
- [Proven on the device](#proven-on-the-device)

## What is written

| Area | Flash | Behaviour |
|---|---|---|
| Application | pages `38–3E:8000–BFFF` and `3F:8000–9FFF` | erased and programmed again |
| Flash CRC and valid mark | `3F:9FFC–9FFF` | written by the loader at the end (`1C 32`) |
| Boot loader, vectors, protection bytes | `3F:A000–FFFF` | **unchanged** (protected) |
| Internal EEPROM, SPI EEPROM | – | **unchanged** (coding, maps) |

The coding is therefore kept. It is backed up beforehand anyway.

## Procedure

```mermaid
flowchart TD
    A[Check image: 2 MB, known SHA-256, CRC and mark] --> B[Ident: part number, loader comparison]
    B --> C[Read and back up the whole flash<br/>back up the coding]
    C --> D{already equal?}
    D -- yes --> Z[nothing to do]
    D -- no --> E[Confirmation FLASH]
    E --> F[1C 30 + 21 × 07 F0: kernels into RAM<br/>read back via 06]
    F --> G[1C 31: loader erases the application]
    G --> H[07 FF: program about 2080 packets]
    H --> I[1C 32: CRC and mark, restart]
    I --> J[Ident, read back the flash, byte comparison]
    J --> K[PASSED: 0 differing bytes]
```

1. **Check without device access.** Image 2 MB in BDM layout, SHA-256 is a known image (see below), stored
   CRC = calculated CRC, mark `0000`. Kernel pair: sizes 310/212 bytes, SHA-256 per manifest, loader CRC
   `8389`.
2. **Check and back up the device.** Ident; the part number must not change (except with `--expect`). The
   whole flash is read (single pass, secured by the flash CRC; stricter only on a CRC error) and saved as a
   backup. The area outside the application (loader, vectors, protection bytes) must match the target. Then
   all coding blocks are backed up. If the flash already equals the target, the process ends without writing.
3. **Confirmation.** In the studio two prompts (the second names the number of differing bytes), on the
   command line type `FLASH` (or `--yes`).
4. **Load the kernels.** `1C 30`, then 21 × `07 F0` to RAM `1800`/`1A00`; then read back byte by byte via
   `06`. On any difference nothing is erased.
5. **Erase.** `1C 31` switches to the boot loader, which erases the application. The answer comes after
   about 5 s (time limit 90 s). This step is never repeated automatically.
6. **Program.** `07 FF` with 26-byte packets; packets that are all `FF` are skipped. If an answer is lost,
   only the identical packet is repeated.
7. **Close.** `1C 32 <CRC>`: the loader writes CRC and mark and restarts.
8. **Verify.** Ident (up to 40 s), read back the flash and compare it byte by byte with the target. Passed
   means: correct part number, 0 differing bytes, calculated CRC = stored CRC.

## Bench and In-Car

| | **Bench** | **In-Car** |
|---|---|---|
| Wiring | serial interface (INPA/K-Line adapter) directly on the amplifier K-Bus | diagnostic socket, DS2 over K-Line; the cluster converts to the K-Bus |
| Frames | `3F L 6A … XOR` (K-Bus) | `6A L … XOR` (DS2) |
| Read flash (backup) | ≈ 9 min | ≈ 14 min |
| Program (≈ 2080 packets) | ≈ 5 min | ≈ 6.3 min |
| Read back | ≈ 9 min | ≈ 13 min |
| **Total** | **≈ 24 min** | **≈ 34 min** |

Line: 9600 baud, even parity. In the car: ignition on, engine off, charger on the battery. Close
INPA/Tool32 beforehand so that the COM port is free.

## In the studio

**Expert › Firmware**:

![Expert › Firmware](img/firmware.png)

| Button | Effect |
|---|---|
| Read ident | ident and firmware detection (profile) |
| Read fault memory | fault memory (`04`), read-only |
| Read flash … | read the flash and save it as a 2 MB image, read-only – **this is your way back** |
| Build mod firmware … | build the mod image from your own flash read, offline ([Firmware](FIRMWARE.md#building-the-mod-firmware)) |
| Write firmware … | the procedure above, with *Connection* Bench or In-Car |
| Recovery from loader … | for a device that is left in the loader after an abort |
| Keep device loader (crossflash) | see [Crossflash](#crossflash-and-keeping-the-loader) |

With *In-Car* the studio asks about the conditions explicitly:

![In-Car prompt](img/dialog-flash-incar.png)

Progress is shown in the *Log* tab, the result in the line below the buttons. Afterwards the studio reads
the firmware again and adapts the views (e.g. the *Delay* tab appears after the mod). While a process is
running, the window warns when it is closed.

## Command line

```powershell
dsp2 flash --port COM3 --in-car --image MOD.bin --verify-only   # read and compare only
dsp2 flash --port COM3 --in-car --image MOD.bin                 # full procedure
dsp2 flash --port COM3 --bench  --image ORIGINAL.bin            # back to the original, on the K-Bus
dsp2 flash --port COM3 --recovery --expect 9.125.751 --image ORIGINAL.bin
```

| Option | Meaning |
|---|---|
| `--image FILE` | target image (2 MB, BDM layout) |
| `--in-car` / `--bench` | connection type (otherwise from `appsettings.json`) |
| `--verify-only` | only read ident and flash, compare with the target, write nothing |
| `--other-image` | accept an unknown image too (CRC and mark must be correct) |
| `--keep-loader` | keep loader and vectors of the device (crossflash) |
| `--expect PART` | expected part number (e.g. `9.125.751`); required with `--recovery` |
| `--recovery` | device is in the loader: no ident, no backup, no kernel read-back |
| `--force` | write even if the flash is already equal |
| `--all-packets` | also send packets that are all `FF` |
| `--kernels FOLDER` | other kernel pair (manifest + two `.bin`); default: built in |
| `--yes` | skip the confirmation (for scripts) |

## Which images are accepted

Without `--other-image` only images whose SHA-256 the program knows:

| Image | SHA-256 (start) |
|---|---|
| BMW 9.138.102 CI03 (original) | `44ae09c5…` |
| BMW 9.125.751 CI02 (original) | `9d020418…` |
| Mod 0.3 on 9.138.102 | `a41ace1d…` |
| Mod 0.3 on 9.125.751 | `7e5655cf…` |

Independently of that the flasher always checks CRC, mark, size and that the area outside the application
matches the device. Without `--expect` the part number must not change.

## Crossflash and keeping the loader

The two BMW versions have different loader builds with the same kernel interface (RAM `1800`/`1A00`,
310/212 bytes, CRC `8389`, entry points `E000`/`E072`). The flasher refuses an image with a foreign loader.
With **Keep device loader** (`--keep-loader`) it writes only the application area and then verifies against
the combined image (application of the target + loader of the device). This works only for known loaders.

For the mod this is **not needed**: each base has its own patch, loader and ident stay the same. Crossflash
is tested in the simulator; the electronics of HW 04 and HW 05 have not been compared.

## Error cases and recovery

| Case | State | Next |
|---|---|---|
| wrong ident, read error, difference in the loader area | unchanged | find the cause |
| kernel read-back differs | unchanged (kernels only in RAM) | start again |
| `1C 31` → `AF` | loader active; flash unchanged if the pre-check aborted | ignition off/on: the application starts. Otherwise recovery |
| no answer to `1C 31` | unknown | do **not** repeat; ignition off/on, then `--verify-only` or recovery |
| abort while programming | application partly written, mark erased | ignition off/on, recovery |
| `1C 32` → `D4` | loader active, mark not set | recovery |
| no ident after the restart | unknown | ignition off/on, `--verify-only` |

Every error message names the device state, the next step and the path of the log.

**Recovery** (*Recovery from loader …* or `--recovery --expect PART`): the loader only knows `07` and `1C`,
so ident, backup and kernel read-back are skipped; the loader CRC checks the kernels. Recovery is tested in
the simulator, **not on the device** (no abort has happened so far). If it fails, BDM (e.g. XPROG) with the
saved flash image remains.

## RAM kernels

Two small HCS12 programs that the loader loads into RAM and calls
(source: [`firmware/kernels/kline_ram_kernels_fprot.asm`](../firmware/kernels/kline_ram_kernels_fprot.asm)):

| Kernel | RAM | Size | Task |
|---|---|---|---|
| Erase | `1800` | 310 bytes | pre-check, invalidate the mark sector first, erase the application sector by sector and blank check |
| Program | `1A00` | 212 bytes | program one packet (even addresses, word by word) |

Pre-check before the first flash command: `FCLKDIV` loaded, `COPCTL = 45`, no command running, protection
of block 0 `FPROT = D7` (9.138.102) **or `C7`** (9.125.751). The earlier variant required `D7` only and
aborted correctly with `AF` on the CI02 unit without erasing anything. The kernels write neither
`FPROT`/`FSEC` nor the EEPROM. Both are embedded in the program and are checked against the manifest
(SHA-256) and the loader CRC `8389` when loaded.

**Residual risk (hypothesis):** the application enables XIRQ. If an XIRQ occurs during a flash command in
block 0, the CPU reads the vector from the busy block. Not observed in any run.

## Logs and backups

Everything is in `Documents\DSP2-Studio\backups\flash\`:

| File | Contents |
|---|---|
| `flash_<time>.log` / `.json` | step-by-step log with result (`passed` / `failed` / `aborted`) |
| `flash_vorher_<time>.bin` / `.json` | flash before writing – **way back** |
| `flash_nachher_<time>.bin` / `.json` | flash after writing (read back) |
| `codierung_vorher_<time>.json/.epb/.bin` | coding before writing |

## Proven on the device

| Date | Unit | Path | Run | Result |
|---|---|---|---|---|
| 02.12.2026 | 9.138.102 HW 05 | Bench (K-Bus) | mod 0.1 → original | passed, 0 differing bytes, CRC `3DC3` |
| 03.12.2026 | 9.125.751 HW 04 | Bench | original → mod 0.2 | 1st attempt: `AF` in the kernel pre-check (FPROT `C7`), nothing erased; 2nd attempt with the new kernel variant passed, CRC `881A` |
| 04.12.2026 | 9.138.102 | Bench | mod 0.2 → 0.3 | passed, CRC `1B6F` |
| 04.12.2026 | 9.138.102 | In-Car (through the cluster) | 0.3 → 0.2 → 0.3 | both passed, 34:23 min each, 0 repetitions |
| 05.12.2026 | 9.125.751 | In-Car (through the cluster) | mod 0.2 → 0.3 | passed, CRC `52BF`, 34:22 min |

Measured through the cluster (04.12.2026): writing ≈ 181 ms per packet instead of 144 ms on the K-Bus
(+26 %), reading about +52 %. Loader answers come back through the cluster unchanged.

Automated tests: 19 simulator tests drive the flasher against a device model that executes the uploaded
kernel bytes in an instruction model (normal run, foreign answers, power loss and recovery, lost answer,
wrong device, corrupted upload, abort, crossflash, FPROT `C7`). Not covered: real timing, watchdog, XIRQ,
power loss on the real device.
