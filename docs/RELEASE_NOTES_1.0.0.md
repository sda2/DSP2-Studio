# DSP2-Studio 1.0.0

Erste öffentliche Version: Codierung, Live-Abstimmung und Firmware für den BMW-Verstärker TOP-DSP2
(9.138.102 / 9.125.751, E83/E85/E86).

![Übersicht](https://raw.githubusercontent.com/sda2/DSP2-Studio/v1.0.0/docs/img/overview.png)

## Highlights

- **Übersicht wie bei einem DSP-Prozessor:** Eingang, Mute, Polarität, Pegel, Weiche, EQ und Delay je Ausgang,
  Filterkette per Drag & Drop, Summenkurve.
- **Frequenzweichen** Butterworth / Linkwitz-Riley / Bessel bis 48 dB/Okt, automatisch auf freie Biquads verteilt.
- **Mod-Firmware 0.3 mit zweistufigem Delay** (4 Gruppen bis 61,9 ms + 12 Feinwerte, Raster 22,7 µs) –
  gebaut aus dem eigenen Flash-Read per *Build mod firmware*. [Firmware-Doku](https://github.com/sda2/DSP2-Studio/blob/v1.0.0/docs/FIRMWARE.md)
- **Firmware-Flasher ohne BDM**, am K-Bus oder im Fahrzeug über das Kombi (≈ 34 min), mit Sicherung,
  Byte-Vergleich und Recovery. [Flasher-Doku](https://github.com/sda2/DSP2-Studio/blob/v1.0.0/docs/FLASHER.md)
- Kommandozeile `dsp2.exe` für alle Funktionen.

## Dateien

| Datei | |
|---|---|
| `DSP2-Studio-1.0.0-x64.msi` | Installer (Windows 10/11 x64) |
| `DSP2-Studio-1.0.0-portable-win-x64.zip` | ohne Installation |
| `SHA256SUMS.txt` | Prüfsummen |

Der Installer ist nicht signiert (SmartScreen: „Weitere Informationen → Trotzdem ausführen“).

## Teststand

Am Gerät belegt: Lesen, Firmwareerkennung, Flash lesen, Firmware schreiben Bench und In-Car (5 Läufe,
je 0 Byte Abweichung), Mod 0.3 auf beiden Teilenummern, Delay-Laufzeittest. Nicht am Gerät erprobt:
Recovery aus dem Loader, Dynamik-Ansicht, Codier-Schreiben aus dem Studio im Fahrzeug.

> Benutzung auf eigene Gefahr. Die Mod-Firmware ist experimentell. Unabhängiges Projekt, keine Verbindung zu BMW oder Harman.
