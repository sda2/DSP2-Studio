# Änderungen

## 1.0.0 – 17.12.2026

Erste öffentliche Version von DSP2-Studio (Urheber: sda2, Lizenz GPL-3.0-or-later).

**Oberfläche**
- Übersicht je Ausgang: Eingangsmatrix, Mute, Polarität, DAC-Lautstärke, Hoch-/Tiefpass, EQ, Delay.
- Weichen-Dialog (Butterworth, Linkwitz-Riley, Bessel) mit Erkennung vorhandener Sektionen.
- Filterketten-Editor mit Drag & Drop, Biquad-Editor, „Ausgang kopieren“, Summenkurve mit Laufzeiten.
- Delay-Ansicht für die Mod-Firmware, Loudness, Dynamik (GAE, GAL, Kompressor, Sub-Limiter).
- Expert-Ansichten: Signalfluss, Frequenzgänge, Surround, Ausgänge, Pegel, Timing, Codierung (C02),
  Filter, Routing, Blöcke, Firmware, Log.

**Gerät**
- Lesen und Schreiben der Codierung mit Sicherung und Rücklesen, Live-Übertragung in den DSP-RAM.
- Firmwareerkennung (Ident, Flash-CRC, Mod-Infoblock) mit passendem Menüprofil.
- Firmware-Flasher über DS2: Bench (K-Bus) und In-Car (über das Kombi), Crossflash, Recovery.
- Neu: **Build mod firmware** – Mod 0.3 (zweistufiges Delay, RX-Wächter, write37) wird als Patch aus
  dem eigenen Flash-Read gebaut; das Programm enthält keine Herstellerfirmware.

**Verteilung**
- MSI-Installer (WiX 5) und portable ZIP, eigenständig ohne .NET-Installation.
- Daten und Sicherungen in `Dokumente\DSP2-Studio`.
- Kommandozeile `dsp2.exe` mit neuem Befehl `mod-build`.
