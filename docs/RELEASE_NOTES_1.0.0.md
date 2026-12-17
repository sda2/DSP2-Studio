# DSP2-Studio 1.0.0

First public release: coding, live tuning and firmware for the BMW TOP-DSP2 amplifier
(9.138.102 / 9.125.751, E83/E85/E86).

![Overview](https://raw.githubusercontent.com/sda2/DSP2-Studio/v1.0.0/docs/img/overview.png)

## Highlights

- **Overview like a DSP processor:** input, mute, polarity, level, crossover, EQ and delay per output,
  filter chain with drag & drop, sum curve.
- **Crossovers** Butterworth / Linkwitz-Riley / Bessel up to 48 dB/oct, distributed automatically over free biquads.
- **Mod firmware 0.3 with a two-stage delay** (4 groups up to 61.9 ms + 12 fine values, resolution 22.7 µs),
  built from your own flash read with *Build mod firmware*. [Firmware docs](https://github.com/sda2/DSP2-Studio/blob/v1.0.0/docs/FIRMWARE.md)
- **Firmware flasher without BDM**, on the K-Bus or in the car through the instrument cluster (about 34 min),
  with backup, byte-by-byte verification and recovery. [Flasher docs](https://github.com/sda2/DSP2-Studio/blob/v1.0.0/docs/FLASHER.md)
- Command line `dsp2.exe` for all functions.

## Files

| File | |
|---|---|
| `DSP2-Studio-1.0.0-x64.msi` | Installer (Windows 10/11 x64) |
| `DSP2-Studio-1.0.0-portable-win-x64.zip` | No installation needed |
| `SHA256SUMS.txt` | Checksums |

The installer is not signed (SmartScreen: "More info → Run anyway").

## Test status

Proven on the device: reading, firmware detection, flash read, firmware write on the bench and in the car
(5 runs, 0 differing bytes each), mod 0.3 on both part numbers, delay runtime test. Not yet tried on a
device: recovery from the loader, the dynamics view, coding write from the studio in the vehicle.

> Use at your own risk. The mod firmware is experimental. Independent project, not affiliated with BMW or Harman.
