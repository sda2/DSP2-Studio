# Firmware and special functions

This document describes the TOP-DSP2 firmware, how DSP2-Studio detects it and what the
**mod firmware 0.3** adds. How it gets onto the device is described in the [flasher](FLASHER.md).

Labels: **proven** = measured on the device or shown in the code, **hypothesis** = plausible, not measured.

## Contents

- [Amplifier hardware](#amplifier-hardware)
- [Supported firmware versions](#supported-firmware-versions)
- [Firmware detection](#firmware-detection)
- [Mod firmware 0.3](#mod-firmware-03)
- [Two-stage delay](#two-stage-delay)
- [RX guard and write37](#rx-guard-and-write37)
- [Live paths of the firmware](#live-paths-of-the-firmware)
- [Building the mod firmware](#building-the-mod-firmware)
- [Patch principle](#patch-principle)
- [Mod versions](#mod-versions)
- [Limits and open points](#limits-and-open-points)

## Amplifier hardware

| Part | Task |
|---|---|
| MCU Freescale MC9S12DG256 (HCS12) | Control, diagnostics (DS2/K-Bus), loads the DSP programs and parameters. 256 KB flash, stored as a 2 MB image in BDM layout (pages 38–3F). |
| DSP 1 (Motorola DSP56364) | Inputs, surround (BMW) or group delay (mod), compressor. 24 bit, 44.1 kHz. |
| DSP 2 (DSP56364) | Filter bank with 40 biquad records, routing to 12 outputs, bass path (sum), sub limiter, fine delay (mod). |
| Converters AD1836 / AD1833 | DAC channels 0–5 and 6–11. The volume per channel is the converter attenuation (0 to −60 dB). |
| EEPROMs | internal EEPROM 4 KB (blocks 00–3F) and SPI EEPROM M95160 (blocks 40–BE): coding, filter bank, maps. |

The coding consists of 154 diagnostic blocks. The filter bank (880 bytes, blocks 47–7D) holds a routing
header and 40 records with five coefficients each, b0, b1, b2, a1, a2 in Q3.21 format. The MCU loads the
filters into the DSPs at every start. A diagnostic write only changes the EEPROM; only a restart (`1C 00`)
or a live path brings the values into the DSP.

## Supported firmware versions

| Firmware | Part number | Ident | stored flash CRC | Mod patch |
|---|---|---|---|---|
| BMW original | 9.138.102 HW 05 | SW 02 DI 06 CI 03 | `3DC3` | ✔ (mod 0.3 → CRC `1B6F`) |
| BMW original | 9.125.751 HW 04 | SW 02 DI 06 CI 02 | `C02D` | ✔ (mod 0.3 → CRC `52BF`) |
| Mod 0.3 | as base | unchanged (NCS compatible) | `1B6F` / `52BF` | – |
| other versions | – | – | – | no; the studio warns, functions are limited |

The DSP programs of both BMW versions are byte-identical; in the CI02 version they sit 15 bytes lower in
the flash. That is why each base has its own patch with identical mod code.

## Firmware detection

The ident (command `00`) returns part number, HW, SW, DI and CI. A mod keeps SW/DI/CI so that NCS and
diagnostics still recognise the unit. DSP2-Studio therefore also reads, read-only, at every ident:

| Address | Length | Contents |
|---|---|---|
| `3F:DFFC` | 2 | stored flash CRC – fingerprint of the image |
| `3A:8000` | 32 | mod info block `T2MD` (page 3A is empty in all BMW images) |

Layout of the mod info block (32 bytes):

| Byte | Contents |
|---|---|
| 0–3 | tag `T2MD` |
| 4 | layout (1) |
| 5 | family (1 = two-stage delay) |
| 6–7 | version, e.g. `00 03` |
| 8–10 | SW, DI, CI of the base |
| 11 | schema |
| 12–15 | feature bits (see below) |
| 16–19 | part number of the base (BCD) |
| 20–23 | build date (BCD) |
| 24–29 | reserved (`FF`) |
| 30–31 | CRC-16/ARC over bytes 0–29 |

Feature bits: 0 `delay2`, 1 `raw_host`, 2 `live_bank`, 3 `surround`, 4 `rear_delay`, 5 `rx_guard`,
6 `write37`. Mod 0.3 sets `delay2 raw_host live_bank rx_guard write37` (`0x67`).

Ident, CRC and info block give a **profile**. It decides which views the studio shows and which write
paths it allows:

| Profile | Surround | Rear delay | Delay | Live bank | Write blocks 00–3F |
|---|---|---|---|---|---|
| BMW original | ✔ | ✔ | – | ✔ | ✔ |
| Mod 0.3 | – | – | ✔ | ✔ | ✔ |
| Mod 0.2 (older) | – | – | ✔ | ✔ | **locked** (RX guard, see below) |
| unknown | ✔ | ✔ | – | – | ✔, with warning |

Without a device the studio derives the profile from the loaded file (delay markers present → mod).
Live transfer is refused if the detected device does not match the loaded state.
Command line: `dsp2 fwid --port COM3`.

![Expert › Firmware](img/firmware.png)

## Mod firmware 0.3

The mod replaces the surround of the BMW firmware with a **two-stage delay** (time alignment per
output) and fixes a bug in the K-Bus receiver. Everything else stays as in the BMW firmware: filter bank,
routing, loudness, GAL/GAE, compressor, limiter, diagnostics, ident and coding index.

| Feature | Bit | Meaning |
|---|---|---|
| `delay2` | 0 | Two-stage delay: 4 groups in DSP 1, 12 fine values in DSP 2 |
| `raw_host` | 1 | Raw write path `1C 14 t <host packet>` into the X/Y memory of the DSPs (also BMW) – the studio uses it for the groups live |
| `live_bank` | 2 | Filter bank live into the DSP RAM (`1C 20/21/22/26/11/13`, also BMW) |
| `rx_guard` | 5 | Length check in the K-Bus receiver, protects RAM `$1AF` |
| `write37` | 6 | Exception in the guard: block write `09` with a 37-byte frame stays allowed |
| `surround`, `rear_delay` | 3, 4 | **not** set: surround and the BMW rear delay are dropped |

9 places in the application are changed, 4.2 KB in total:

| Place | Change |
|---|---|
| DSP 1 program (3D:8533, length 1258 words unchanged) | surround region P:$282–$362 replaced by the group delay routine; P:$257–$25A delivers L/R instead of zero |
| DSP 2 program | moved to 3D:AA2C and extended (1227 words, below the P-RAM limit of 1280); fine routine from P:$48B, called at P:$287; the main filter loop computes 36 instead of 40 records |
| DSP loader of the MCU | new address and word count for DSP 2 |
| K-Bus receiver | call of the RX guard (3A:8040) |
| page 3A | mod info block (3A:8000) and guard (3A:8040) |
| 3F:DFFC | new flash CRC |

Loader, vectors, EEPROM contents and ident stay unchanged. The special program at 3D:A192 and the old
DSP 2 program remain in the flash.

## Two-stage delay

![Delay view](img/delay.png)

| Stage | Location | Range | Memory |
|---|---|---|---|
| **Groups** VL, VR, HL, HR | DSP 1, **before** the speaker filters | 0–2729 samples each = 0–61.88 ms | four SRAM rings of 8190 bytes, 3 bytes per sample |
| **Fine values** output 0–11 | DSP 2, **after** the filters | at most 500 samples in total = 11.34 ms | X:$200–$3F3, indices X:$3F4–$3FF |

Resolution: 1 sample at 44.1 kHz = 22.676 µs; exactly one sample is possible too. Inputs in ms are
rounded half up to samples; the view shows the remaining budget and the values reached.

**Assignment.** The groups follow the input routing. With the E86 coding outputs 0/2/4 get group VL,
1/3/5 VR, 8 HL and 9 HR. The bass path (subwoofer sum) reads the undelayed slots 4/5; subwoofers can
additionally get a fine value.

**Storage.**

| Value | EEPROM | DSP |
|---|---|---|
| Groups | block 12, bytes 0–11 (4 × 24 bit) | Y:$AC–$AF |
| Group enable | signature `$444C59` ("DLY") from block 12 byte 30 to block 13 byte 1 | Y:$B6 |
| Fine values | records 36–39 of the filter bank, three values each in words 0–2 | records 36–39 in X memory |
| Fine enable | signature `$444C59` in the last word of record 39 | X:$1FF |

Without the signature the DSP passes the signal through unchanged. Invalid lengths or an exceeded budget
leave the affected output undelayed. Records 36–39 are therefore permanently **reserved**: they are not
filters, the studio never offers them as free biquads and rejects a bank that uses them.

**Transfer.**

- *Send live …*: groups via `1C 14 01 <host packet>` to Y:$AC–$AF, fine values via `1C 22` to records
  36–39. During the change the converters are muted (`1C 11`); afterwards the studio restores the stored
  levels.
- *Write …*: blocks 12/13 and the filter bank with read-back. Since every part has a live path, no
  restart follows; the live telegrams bring the DSP to the stored state.
- **Hypothesis:** after unmuting, the rings may briefly hold old samples (at most the length of the changed
  delay, ≤ 62 ms). A restart initialises them in any case.

**Proven:** runtime test on the bench unit (03.12.2026) passed. The sum curve of the overview includes the
delays (button *Delay*), see the [manual](MANUAL.md#sum-curve).

The delay parameters belong to the mod only. On BMW firmware the same bytes would be read as surround
parameters and filter coefficients; the studio prevents this through the profile.

## RX guard and write37

**Bug in the BMW firmware (proven, static analysis):** the K-Bus receiver copies a frame to RAM `$18A`
without checking its length. From 37 bytes on, RAM `$1AF` is overwritten.

**Mod 0.2** therefore introduced a guard (3A:8040): frames longer than 36 bytes are dropped. Proven on the
device: 36 bytes → answer, 37 bytes → no answer, then a normal ident.

Side effect: blocks 00–3F (internal EEPROM, including the delay blocks 12/13) are written as 37-byte
frames `3F 23 6A 09 n …` – in the car too, because the cluster converts the DS2 request into a K-Bus
frame. Under mod 0.2 these writes got no answer.

**Mod 0.3** (`write37`) lets a frame with `LEN $23` through if the command is `09`. `$1AF` is then
overwritten as in the original; the coding marker or a restart follows anyway. Proven on the bench:
blocks 12 and 47 written (A0, read-back equal), other 37-byte frames still dropped. DSP2-Studio checks
every frame against the profile before sending and refuses writes to 00–3F under mod 0.2 with an
explanation.

## Live paths of the firmware

The BMW firmware contains diagnostic commands that change the DSP RAM without storing. DSP2-Studio uses
them for *Send live …*:

| Command | Effect |
|---|---|
| `1C 20` / `1C 21` | routing 1 and 2 |
| `1C 22 i s …` | one filter record (source and five coefficients) |
| `1C 26 i …` / `1C 26 10 …` | biquads of the sum path / sub limiter |
| `1C 11` | DAC levels of all 12 channels (also mute) |
| `1C 13` | channel flags |
| `1C 14 t <host packet>` | raw write path into X/Y of a DSP (`raw_host`) |
| `1C 12 01` | reload the DSPs (without MCU reset) |
| `1C 00` | restart of the MCU (watchdog), loads everything from the EEPROM |

The firmware itself checks nothing. The studio does all the checks: the device still holds the loaded
bank, coefficients representable in Q3.21 and stable, at most +12 dB gain, no loops. Bank bytes 846–872
(including the bass path) have no live path; they take effect only after *Write to device* and a restart.

## Building the mod firmware

The mod is built **from your own flash backup**. In the studio:

1. **Expert › Firmware › Read flash …** reads the amplifier flash (read-only, about 10–15 min) and saves a
   2 MB image. *This file is your way back – keep it safe.*
2. **Build mod firmware …** selects this file. The studio checks the image by SHA-256 against the
   supported BMW versions, shows the matching patch and builds the mod image.

   ![Build mod firmware](img/dialog-build-mod.png)

3. Result: `…_Mod0.3_1B6F.bin` (9.138.102) or `…_Mod0.3_52BF.bin` (9.125.751). SHA-256 and flash CRC of
   the result are checked.
4. **Write firmware …** writes the image, see the [flasher](FLASHER.md).

Command line:

```powershell
dsp2 memread --port COM3 --flash --out original.bin
dsp2 mod-build --base original.bin
dsp2 flash --port COM3 --in-car --image original_Mod0.3_52BF.bin
```

`dsp2 mod-build --list` shows the built-in patches with base and result SHA-256.

**Way back:** `dsp2 flash --image original.bin` (or *Write firmware …* with the original read). The flasher
additionally backs up flash and coding before every write.

## Patch principle

A patch (`src/Dsp2.Core/Resources/Mods/*.json`, format `dsp2-patch/1`) contains:

- SHA-256 of base and result, result CRC, feature list;
- a list of operations: **`data`** (own mod code, 482 bytes) or **`copy`** (bytes that are already in the
  user's image, e.g. the relocated DSP 2 program: 3965 bytes as a reference).

So neither the repository nor the program contains manufacturer firmware. The patch is only applied to the
exact base; any other file is refused. The patches are generated with `tools/make_mod_patch.py` from a base
and the finished mod image.

Sources of the mod code: [`firmware/mod/delay_target1.asm`](../firmware/mod/delay_target1.asm) (groups,
DSP 1) and [`firmware/mod/delay_target2.asm`](../firmware/mod/delay_target2.asm) (fine values, DSP 2).

## Mod versions

| Version | New | Bench 9.138.102 | Vehicle 9.125.751 | in release |
|---|---|---|---|---|
| 0.1 | prototype two-stage delay | CRC `262A` | – | no |
| 0.2 | mod info block, RX guard | CRC `C1CA`, flashed 03.12.2026 | CRC `881A`, flashed 03.12.2026 | no |
| **0.3** | `write37` (block writes 00–3F possible again) | CRC `1B6F`, flashed 04.12.2026 | CRC `52BF`, flashed 05.12.2026 | **yes** |

If you still have 0.2, simply flash 0.3 over it (the flasher accepts both as known images).

## Limits and open points

- Only the two BMW versions above are supported. Other part numbers or coding indices need their own
  analysis.
- Surround (BMW) and the fixed BMW rear delay are not available with the mod; the delay replaces them.
- The electronics of HW 04 and HW 05 have not been compared. Each mod runs on its own base; a crossflash
  (foreign version) is possible but not necessary.
- The delay has not been measured acoustically (speaker delays in the car); the sum curve is an electrical
  calculation without acoustics.
- The mod is experimental and not approved by the manufacturer.
