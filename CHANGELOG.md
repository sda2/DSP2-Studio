# Changelog

## 1.0.0 – 2026-12-17

First public release of DSP2-Studio (author: sda2, licence GPL-3.0-or-later).

**User interface**
- Overview per output: input matrix, mute, polarity, DAC volume, high-/low-pass, EQ, delay.
- Crossover dialog (Butterworth, Linkwitz-Riley, Bessel) that recognises existing sections.
- Filter chain editor with drag & drop, biquad editor, "Copy to…" for outputs, sum curve including delays.
- Delay view for the mod firmware, loudness, dynamics (GAE, GAL, compressor, sub limiter).
- Expert views: signal flow, responses, surround, outputs, volumes, timing, coding (C02), filters,
  routing, blocks, firmware, log.

**Device**
- Read and write the coding with backup and read-back, live transfer into the DSP RAM.
- Firmware detection (ident, flash CRC, mod info block) with a matching menu profile.
- DS2 firmware flasher: bench (K-Bus) and in-car (through the instrument cluster), crossflash, recovery.
- New: **Build mod firmware** – mod 0.3 (two-stage delay, RX guard, write37) is built as a patch from
  your own flash read; the program contains no manufacturer firmware.

**Distribution**
- MSI installer (WiX 5) and portable ZIP, self-contained without a .NET installation.
- Data and backups in `Documents\DSP2-Studio`.
- Command line `dsp2.exe` with the new command `mod-build`.
