# DSP2-Studio

**Coding, live tuning and firmware for the BMW TOP-DSP2 amplifier (E83/E85/E86)**

DSP2-Studio is a Windows tool for the BMW TOP-HiFi DSP2 amplifier (part numbers 9.125.751 and
9.138.102). It reads, edits and writes the amplifier coding (filters, crossovers, routing, levels,
loudness, dynamics) and sends changes live into the DSP RAM. It also contains a DS2 firmware flasher
and a mod firmware with a two-stage delay for time alignment.

![DSP2-Studio – overview with mod firmware](docs/img/overview.png)

> **Warning:** DSP2-Studio writes coding data and firmware to a vehicle control unit. An aborted
> firmware write can leave the amplifier unusable until it is restored (loader recovery or BDM).
> Use at your own risk, see the [licence](LICENSE) (no warranty). The mod firmware is experimental
> and not approved by the vehicle manufacturer.

## Features

| Area | What DSP2-Studio does |
|---|---|
| **Overview** | One row per output (12 channels): input matrix, mute, polarity, DAC volume, high-/low-pass, EQ bands and delay. Below it the filter chain editor (drag & drop) and the frequency response with a sum curve. |
| **Crossovers** | Butterworth (6–48 dB/oct), Linkwitz-Riley (12–48) and Bessel (12/24) with a "now/new" preview. Existing sections are recognised and free biquads are allocated automatically. |
| **Filters** | Biquad editor (high-/low-pass, peak EQ, shelf …), copy an output (filters, level and delay to the stereo partner), Q3.21 quantisation exactly as in the DSP. |
| **Delay (mod firmware)** | Two stages: 4 groups before the speaker filters (up to 61.9 ms each) and 12 fine values per output (up to 11.3 ms in total), resolution 1 sample = 22.7 µs. → [Firmware](docs/FIRMWARE.md) |
| **Loudness, dynamics** | Loudness curve, GAE map (speed-dependent boost), GAL thresholds, compressor (DSP 1), sub limiter (DSP 2), bass/treble distribution. |
| **Coding** | All parameters of the C02 coding file (blocks 45/46) with their variants, vehicle defaults E83/E85/E86, raw blocks with CRC. |
| **Transfer** | *Send live* (DSP RAM only), *Write to device* (EEPROM with read-back and backup), *Live restore*. Every read is stored as a backup. |
| **Firmware** | Ident and firmware detection, fault memory, flash read (2 MB), **build the mod firmware from your own backup**, **write firmware** (bench or in the car through the instrument cluster), recovery from the loader. → [Flasher](docs/FLASHER.md) |
| **Command line** | `dsp2.exe` with all functions for scripts, e.g. `read`, `write`, `decode`, `patch`, `live-bank`, `fwid`, `mod-build`, `flash`. → [CLI](docs/CLI.md) |

## Download and installation

From the [releases page](https://github.com/sda2/DSP2-Studio/releases/latest):

| File | Contents |
|---|---|
| `DSP2-Studio-1.0.0-x64.msi` | Installer for Windows 10/11 x64. Installs to `C:\Program Files\sda2\DSP2-Studio`, adds Start menu and desktop shortcuts and puts `dsp2.exe` on the `PATH`. |
| `DSP2-Studio-1.0.0-portable-win-x64.zip` | The same programs without installation (unzip and start `DSP2-Studio.exe`). |
| `SHA256SUMS.txt` | Checksums. |

Both programs are self-contained; no .NET installation is needed. Data, backups and logs go to
`Documents\DSP2-Studio`. Settings are in `appsettings.json` next to the program (port, connection
type, paths).

The installer is not signed, so Windows SmartScreen asks on first start
("More info → Run anyway").

## Quick start

1. Connect the adapter (K-Line/INPA interface, see [Manual › Connection](docs/MANUAL.md#connection))
   and close INPA/Tool32.
2. Start DSP2-Studio, choose the **Connection** (*In-Car* = diagnostic socket, *Bench* = directly on
   the amplifier K-Bus) and the **Port**.
3. **Identify** shows part number, HW/SW/CI and the detected firmware (BMW or mod).
4. **Read device** reads all coding blocks and saves a backup right away.
5. Edit, listen with **Send live …**, store permanently with **Write to device …**.

Without a device: **Load file …** opens a backup (`.json`, `.epb`, `.txt`) to view and edit.

## Documentation

| Document | Contents |
|---|---|
| [Manual](docs/MANUAL.md) | Connection, user interface, all views, saving and live transfer, settings |
| [Firmware and special functions](docs/FIRMWARE.md) | BMW firmware, mod firmware 0.3 (delay, RX guard, write37), detection, patch principle |
| [Firmware flasher](docs/FLASHER.md) | Procedure, bench and in-car, crossflash, recovery, error cases, kernels, measurements |
| [Command line](docs/CLI.md) | All `dsp2.exe` commands |
| [Changelog](CHANGELOG.md) | Version history |

## Test status 1.0

| Function | Status |
|---|---|
| Reading, firmware detection, flash read | proven on the device (bench and vehicle) |
| Firmware write, bench (K-Bus) | proven on the device (02.12. and 04.12.2026, 0 differing bytes each) |
| Firmware write, in-car through the cluster | proven on the device (04.12. and 05.12.2026, 0 differing bytes each) |
| Mod 0.3 on 9.138.102 CI03 and 9.125.751 CI02 | flashed and detected; delay runtime test on the bench passed |
| Mod patch ("Build mod firmware") | yields the flashed images byte for byte (SHA-256, automated test) |
| Coding write | block writes (e.g. blocks 12 and 47) with mod 0.3 proven on the bench; writing from the studio in the vehicle and the dynamics view not yet tried on a device |
| Recovery from the loader | tested in the simulator only |
| Polarity, sum curve | calculation tested, not measured acoustically |

98 automated tests (reference values, flasher simulator that executes the RAM kernels, mixer,
crossovers, dynamics, mod patch). Most of them need private device and firmware data that is not in
the repository; in a public checkout the others run and the rest are skipped.

## Building from source

Requirement: [.NET SDK 10](https://dotnet.microsoft.com/download), Windows.

```powershell
dotnet test DSP2-Studio.slnx
powershell -ExecutionPolicy Bypass -File build-release.ps1      # programs, MSI, ZIP, checksums
```

Single projects: `dotnet publish src/Dsp2.Studio -c Release -r win-x64 -o artifacts/publish`
(likewise `src/Dsp2.Cli`). The installer uses WiX Toolset 5 (loaded as a NuGet SDK).

| Folder | Contents |
|---|---|
| `src/Dsp2.Core` | Library: DS2/K-Bus, coding data, filter bank, filter design, mixer, crossovers, dynamics, live, flash read/write, firmware detection, mod patch |
| `src/Dsp2.Studio` | WPF user interface `DSP2-Studio.exe` |
| `src/Dsp2.Cli` | Command line `dsp2.exe` |
| `tests/Dsp2.Tests` | xUnit tests; tests that need private device data are skipped without `DSP2_RESEARCH` |
| `firmware/` | Sources of the RAM flash kernels and the delay routines (DSP56300 assembler) |
| `installer/` | WiX project, bitmaps, licence text |
| `tools/` | Patch generator, doc converter, icon, screenshots, Python bridge for the flash simulator |

## Legal

Copyright © 2026 **sda2**. Licence: [GNU GPL v3.0 or later](LICENSE).

DSP2-Studio is an independent project and is not affiliated with BMW AG or Harman. BMW is a trademark
of BMW AG and is used here only to describe compatibility. The repository contains **no firmware of the
manufacturer**: the mod firmware ships as a patch that contains only the mod code and references into
the image the user has read from their own device ([patch principle](docs/FIRMWARE.md#patch-principle)).
