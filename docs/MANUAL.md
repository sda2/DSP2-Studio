# DSP2-Studio – Manual

Version 1.0 · © 2026 sda2 · [Firmware](FIRMWARE.md) · [Flasher](FLASHER.md) · [Command line](CLI.md)

## Contents

- [Requirements](#requirements)
- [Installation](#installation)
- [Connection](#connection)
- [The user interface](#the-user-interface)
- [Overview](#overview)
- [Crossover](#crossover)
- [Filter chain and filter editor](#filter-chain-and-filter-editor)
- [Sum curve](#sum-curve)
- [Copy an output](#copy-an-output)
- [Delay](#delay)
- [Loudness](#loudness)
- [Expert views](#expert-views)
- [Saving and transfer](#saving-and-transfer)
- [Backups and files](#backups-and-files)
- [Settings](#settings)
- [Troubleshooting](#troubleshooting)

## Requirements

- Windows 10 or 11, 64 bit. No .NET installation is needed.
- BMW TOP-HiFi DSP2 amplifier (part number 9.138.102 or 9.125.751), e.g. from an E83, E85 or E86.
- Serial diagnostic interface with a COM port that supports 9600 baud with even parity
  (K-Line/INPA interface). Other part numbers can be read; the studio warns about them and the
  firmware functions are locked.

## Installation

**Installer:** run `DSP2-Studio-1.0.0-x64.msi`. It installs to `C:\Program Files\sda2\DSP2-Studio`,
adds Start menu entries (program, manual, uninstall), a desktop shortcut and puts `dsp2.exe` on the
`PATH`. To update, simply install the new version over the old one; a modified `appsettings.json` is kept.

**Portable:** unzip and start `DSP2-Studio.exe`.

Data (backups, logs, flash images) lives in `Documents\DSP2-Studio`. This folder is kept when the
program is uninstalled.

## Connection

| Connection | Wiring | Used for |
|---|---|---|
| **In-Car** | Diagnostic socket of the vehicle. DS2 over K-Line; the instrument cluster forwards to the amplifier K-Bus. | Normal use in the car, including firmware writes |
| **Bench** | Interface directly on the K-Bus of the removed amplifier (powered from a bench supply) | Workbench; faster firmware operations |

1. Close INPA, Tool32 and other diagnostic programs so that the COM port is free.
2. In the car: ignition on, engine off. Connect a battery charger for longer operations.
3. Choose **Connection** and **Port** (↻ rescans the ports), then **Identify**.

The header on the right then shows part number, HW, SW, DI, CI and the detected firmware.

## The user interface

![Overview (BMW firmware)](img/overview-bmw.png)

| Element | Function |
|---|---|
| **Read device** | reads all 154 coding blocks and saves a backup right away |
| **Load file …** | opens a backup (`.json`, `.epb`, `.txt`) – no device needed |
| **Save file …** ▾ | saves the edited state (arrow: choose a format or all three) |
| **Revert all** | discards all changes since loading |
| **Send live …** | sends the changes into the DSP RAM (audible at once, not stored) |
| **Live restore …** | sends the stored state live again |
| **Write to device …** | stores permanently in the EEPROM (with backup and read-back) |
| Status line | number of blocks, checksum of the filter bank (`CRC … OK`) |

Tabs: **Overview**, **Delay** (mod firmware only), **Loudness** and **Expert** (all detail views).
Almost every element has a tooltip with the firmware location and an explanation.

## Overview

One row per DSP output (0–11). The studio derives the names (woofer, midrange, tweeter, subwoofer …)
from the pass band of the filter chain and the side from the input.

| Column | Effect |
|---|---|
| **Input** FL FR RL RR BL BR | click selects the input of the output |
| **Mute** | mutes the output (numerator of its own filter stage = 0); a second click restores the old value |
| **Invert** (Ø) | turns the polarity by 180° (numerator of the last own stage negated, magnitude unchanged) |
| **Volume** | DAC attenuation 0 to −60 dB in 1 dB steps |
| **High-pass / Low-pass** | shows the detected crossover; click opens the [crossover dialog](#crossover) |
| **EQ** | number of EQ bands in the chain |
| **Delay** | mod firmware: fine delay of the output in ms. BMW firmware: fixed rear delay (3.02 ms) on/off |

If outputs have no filter stage of their own (e.g. both subwoofers on the shared bass path), the studio
offers to append a neutral stage from a free biquad for mute/invert.

## Crossover

![Crossover dialog](img/crossover.png)

Types: **Butterworth** (6–48 dB/oct), **Linkwitz-Riley** (12–48 dB/oct) and **Bessel** (12/24 dB/oct).
Every 12 dB/oct needs one biquad. The preview shows "now" (grey) against "new" (colour).

- Existing sections are recognised from the frequency response (match within 0.5 dB above −24 dB).
- Surplus biquads become free or, in the bass path, pass-through; missing ones are taken from free
  records. If there are not enough, nothing changes and a message explains why.
- Filters in the bass path apply to **both** subwoofer outputs.

## Filter chain and filter editor

Below the table is the chain of the selected output: input → filters → OUT.

- A filter can be dragged: into a gap in the chain, onto another output row (appended at the end) or onto
  **Remove** (becomes free).
- **+ EQ band** takes a free record as a neutral peak EQ (1 kHz, Q 1, 0 dB).
- **Free:** lists the free records. With the mod firmware bq36–39 are reserved for the delay and never
  appear as free.
- Double-click opens the **filter editor**: type, frequency, Q and gain or the five coefficients directly,
  with frequency response and checks for stability and Q3.21 representability.

![Filter editor](img/filter-editor.png)

Fixed are the six stages of the bass path (fixed places in the DSP program, "thru" = unused) and records
that feed several outputs.

## Sum curve

![Sum curve, left side](img/overview-sum.png)

Above the frequency response the **Sum:** row selects outputs (or *Left*, *Right*, *All*, *None*). The
dashed curve is the complex sum of filter chain × DAC level × delay. With **Delay** on it shows the
electrical sum; without delay it estimates the listening position if the delays compensate the distances
exactly. Assumptions: the same signal on all inputs, ideal speakers, no acoustics.

## Copy an output

**Copy to…** below the filter chain copies the filters (bit-exact, including mute and polarity), the level
and optionally the delay to another output. The default target is the stereo partner (0↔1, 2↔3 …);
**⇄ Swap** reverses the direction. The preview shows source, target now and target afterwards. The copy
is refused with a reason, e.g. when there are not enough free biquads or bass path and main channel would
be mixed.

![Copy an output](img/copy-output.png)

## Delay

Mod firmware only. Four **groups** (VL, VR, HL, HR) before the speaker filters, up to 61.88 ms each, and
twelve **fine values** per output after the filters, up to 11.34 ms in total. Resolution 22.676 µs
(1 sample).

![Delay](img/delay.png)

- **Apply** rounds to samples and takes the values into the loaded state.
- **Send live …** transfers at once; the converters are briefly muted.
- **Write …** stores permanently (no restart).
- **All zero** sets all values to 0.

Background: [Firmware › Two-stage delay](FIRMWARE.md#two-stage-delay).

## Loudness

![Loudness](img/loudness.png)

Threshold (volume step), slope (numerator/denominator) and corner frequency (50–400 Hz). The curve shows
the boost over the volume step: boost = (step − threshold) × numerator/denominator, at most 20.
The radio switches loudness on and off over the bus.

## Expert views

| View | Contents |
|---|---|
| **Signal flow** | block diagram input → routing → filter chain → output; click shows details, double-click opens the editor ([image](img/signal-flow.png)) |
| **Response** | frequency responses of all outputs, each can be shown or hidden ([image](img/response.png)) |
| **Surround** | BMW firmware only: surround of DSP 1 (line lengths, diffusers, presets, steps), read-only |
| **Outputs** | per output line/slot, role, pass band, speaker; mute per row |
| **Volumes** | DAC levels of all 12 channels |
| **Timing** | group delay and phase per output (table and curve), column **Polarity**; with BMW firmware the **Rear delay** ([image](img/timing.png)) |
| **Coding** | all parameters of the C02 coding file (blocks 45/46) with variants; the **E83 / E85 / E86** buttons set the complete BMW default including the filter bank ([image](img/coding.png)) |
| **Filter** | table of all 40 records with type, f0, Q, gain and coefficients; attenuation of single records |
| **Routing** | routing bytes and record sources, with a loop check |
| **Dynamics** | GAE map (boost over speed × level), GAL thresholds, compressor (DSP 1), sub limiter (DSP 2), bass/treble distribution ([image](img/dynamics.png)) |
| **Blocks** | all diagnostic blocks raw (hex), changes highlighted |
| **Firmware** | ident, fault memory, protection and runtime values, flash read, build mod, write firmware → [Flasher](FLASHER.md) |
| **Log** | log of all device accesses (also in `Documents\DSP2-Studio\backups\studio\studio_log_*.txt`) |

## Saving and transfer

| Path | Takes effect | Survives ignition off | Restart |
|---|---|---|---|
| **Send live …** | immediately in the DSP RAM | no | no |
| **Write to device …** | EEPROM, every block read back | yes | only if a changed part has no live path (then `1C 00`) |
| **Live restore …** | sends the stored state live | – | no |

Before every write the studio reads the device state, compares and writes only changed blocks (including
the CRC block). The confirmation dialog names the blocks and whether a restart follows. Before every live
transfer it checks that the device still holds the loaded bank and matches the detected firmware. Filters
with more than +12 dB gain or unstable filters are not sent live.

## Backups and files

| Folder (below `Documents\DSP2-Studio`) | Contents |
|---|---|
| `backups\studio\` | automatic backup on every read and before every write; studio log |
| `backups\flash\` | flash and coding backups of the flasher, flash logs |
| `backups\live_record_log.txt` | everything that was sent live |

Coding file formats: `.json` (readable, with ident), `.epb` and `.bin` (raw blocks). Flash images: `.bin`
with 2 MB in BDM layout plus a `.json` companion file. File names follow the scheme
`DSP2_<part number>_HW<hw>_SW<sw>_DI<di>_CI<ci>_Backup` or `_Flash`.

## Settings

`appsettings.json` next to the program (used by the studio and `dsp2.exe`). Command line options take
precedence.

| Key | Default | Meaning |
|---|---|---|
| `Connection.Port` | `COM3` | COM port |
| `Connection.Transport` | `InCar` | `InCar` or `Bench` |
| `Connection.Baud` / `Parity` | `9600` / `E` | line parameters |
| `Connection.TimeoutSeconds` / `GapSeconds` | `0.8` / `0.06` | answer window, pause between telegrams |
| `Paths.Root` | empty | empty = `Documents\DSP2-Studio`; relative paths refer to it |
| `Paths.Backups`, `FlashLogs`, `LiveLog` | `backups` … | storage |
| `Paths.OriginalImage` | empty | default firmware image (otherwise a file dialog) |
| `Paths.Kernels` | empty | empty = built-in flash kernels |
| `Files.SaveFormats` | `json, epb, bin` | formats when saving |

In the installed program the file is in `C:\Program Files\sda2\DSP2-Studio` and needs administrator
rights to change. `dsp2 config` shows all effective values.

## Troubleshooting

| Message / behaviour | Cause and remedy |
|---|---|
| "no answer" on Identify | wrong port or wrong *Connection*; ignition off; another diagnostic program holds the port |
| writing blocks 00–3F refused | the device has mod 0.2 (RX guard) → flash mod 0.3 ([Firmware](FIRMWARE.md#rx-guard-and-write37)) |
| live transfer refused | the device holds a different bank than the loaded file → **Read device** |
| "Unknown firmware" | unsupported version; coding works, delay and mod build do not |
| *Delay* tab missing | the device has BMW firmware; after flashing the mod, **Identify** |
| firmware write aborted | read the message (it names the state and the next step), see [Flasher › Error cases](FLASHER.md#error-cases-and-recovery) |
