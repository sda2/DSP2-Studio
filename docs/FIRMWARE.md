# Firmware und Sonderfunktionen

Dieses Dokument beschreibt die Firmware des TOP-DSP2, wie DSP2-Studio sie erkennt und was die
**Mod-Firmware 0.3** zusätzlich kann. Wie sie auf das Gerät kommt, steht im [Flasher](FLASHER.md).

Kennzeichnung: **belegt** = am Gerät gemessen oder im Code nachgewiesen, **Hypothese** = plausibel,
nicht gemessen.

## Inhalt

- [Aufbau des Verstärkers](#aufbau-des-verstärkers)
- [Unterstützte Firmwarestände](#unterstützte-firmwarestände)
- [Firmwareerkennung](#firmwareerkennung)
- [Mod-Firmware 0.3](#mod-firmware-03)
- [Zweistufiges Delay](#zweistufiges-delay)
- [RX-Wächter und write37](#rx-wächter-und-write37)
- [Live-Wege der Firmware](#live-wege-der-firmware)
- [Mod-Firmware erzeugen](#mod-firmware-erzeugen)
- [Patch-Prinzip](#patch-prinzip)
- [Versionen der Mod](#versionen-der-mod)
- [Grenzen und offene Punkte](#grenzen-und-offene-punkte)

## Aufbau des Verstärkers

| Baustein | Aufgabe |
|---|---|
| MCU Freescale MC9S12DG256 (HCS12) | Steuerung, Diagnose (DS2/K-Bus), lädt die DSP-Programme und Parameter. Flash 256 KB, als 2-MB-Abbild im BDM-Layout gespeichert (Seiten 38–3F). |
| DSP 1 (Motorola DSP56364) | Eingänge, Raumklang (BMW) bzw. Gruppen-Delay (Mod), Kompressor. 24 Bit, 44,1 kHz. |
| DSP 2 (DSP56364) | Filterbank mit 40 Biquad-Records, Routing auf 12 Ausgänge, Basszweig (Summe), Sub-Limiter, Fein-Delay (Mod). |
| Wandler AD1836 / AD1833 | DAC-Kanäle 0–5 bzw. 6–11. Die Lautstärke je Kanal ist die Wandlerdämpfung (0 bis −60 dB). |
| EEPROMs | internes EEPROM 4 KB (Blöcke 00–3F) und SPI-EEPROM M95160 (Blöcke 40–BE): Codierung, Filterbank, Kennfelder. |

Die Codierung besteht aus 154 Diagnoseblöcken. Die Filterbank (880 Byte, Blöcke 47–7D) enthält
Routing-Kopf und 40 Records mit je fünf Koeffizienten b0, b1, b2, a1, a2 im Format Q3.21. Die MCU lädt
die Filter bei jedem Start in die DSPs. Diagnose-Schreiben ändert nur das EEPROM; erst ein Neustart
(`1C 00`) oder ein Live-Weg bringt die Werte in den DSP.

## Unterstützte Firmwarestände

| Firmware | Teilenummer | Ident | gespeicherte Flash-CRC | Mod-Patch |
|---|---|---|---|---|
| BMW-Original | 9.138.102 HW 05 | SW 02 DI 06 CI 03 | `3DC3` | ✔ (Mod 0.3 → CRC `1B6F`) |
| BMW-Original | 9.125.751 HW 04 | SW 02 DI 06 CI 02 | `C02D` | ✔ (Mod 0.3 → CRC `52BF`) |
| Mod 0.3 | wie Basis | unverändert (NCS-tauglich) | `1B6F` / `52BF` | – |
| andere Stände | – | – | – | nein; Studio warnt, Funktionen eingeschränkt |

Die DSP-Programme beider BMW-Stände sind bytegleich; die CI02-Fassung liegt 15 Byte tiefer im Flash.
Deshalb gibt es je Basis einen eigenen Patch mit identischem Mod-Code.

## Firmwareerkennung

Die Ident (Befehl `00`) liefert Teilenummer, HW, SW, DI und CI. Eine Mod behält SW/DI/CI, damit NCS
und Diagnose das Gerät weiter kennen. DSP2-Studio liest deshalb bei jeder Ident zusätzlich, nur lesend:

| Adresse | Länge | Inhalt |
|---|---|---|
| `3F:DFFC` | 2 | gespeicherte Flash-CRC – Fingerabdruck des Abbilds |
| `3A:8000` | 32 | Mod-Infoblock `T2MD` (Seite 3A ist in allen BMW-Abbildern leer) |

Aufbau des Mod-Infoblocks (32 Byte):

| Byte | Inhalt |
|---|---|
| 0–3 | Kennung `T2MD` |
| 4 | Layout (1) |
| 5 | Familie (1 = zweistufiges Delay) |
| 6–7 | Version, z. B. `00 03` |
| 8–10 | SW, DI, CI der Basis |
| 11 | Schema |
| 12–15 | Funktionsbits (siehe unten) |
| 16–19 | Teilenummer der Basis (BCD) |
| 20–23 | Builddatum (BCD) |
| 24–29 | reserviert (`FF`) |
| 30–31 | CRC-16/ARC über Byte 0–29 |

Funktionsbits: 0 `delay2`, 1 `raw_host`, 2 `live_bank`, 3 `surround`, 4 `rear_delay`, 5 `rx_guard`,
6 `write37`. Mod 0.3 setzt `delay2 raw_host live_bank rx_guard write37` (`0x67`).

Aus Ident, CRC und Infoblock entsteht ein **Profil**. Es bestimmt, welche Ansichten das Studio zeigt
und welche Schreibwege es erlaubt:

| Profil | Surround | Rear delay | Delay | Live-Bank | Blöcke 00–3F schreiben |
|---|---|---|---|---|---|
| BMW-Original | ✔ | ✔ | – | ✔ | ✔ |
| Mod 0.3 | – | – | ✔ | ✔ | ✔ |
| Mod 0.2 (älter) | – | – | ✔ | ✔ | **gesperrt** (RX-Wächter, siehe unten) |
| unbekannt | ✔ | ✔ | – | – | ✔, mit Warnung |

Ohne Gerät leitet das Studio das Profil aus der geladenen Datei ab (Delay-Marker vorhanden → Mod).
Live-Senden wird verweigert, wenn das erkannte Gerät nicht zum geladenen Stand passt.
Kommandozeile: `dsp2 fwid --port COM3`.

![Expert › Firmware](img/firmware.png)

## Mod-Firmware 0.3

Die Mod ersetzt den Raumklang der BMW-Firmware durch ein **zweistufiges Delay** (Laufzeitkorrektur je
Ausgang) und behebt einen Fehler im K-Bus-Empfang. Alles andere bleibt wie bei BMW: Filterbank,
Routing, Loudness, GAL/GAE, Kompressor, Limiter, Diagnose, Ident und Codierindex.

| Funktion | Bit | Bedeutung |
|---|---|---|
| `delay2` | 0 | Zweistufiges Delay: 4 Gruppen in DSP 1, 12 Feinwerte in DSP 2 |
| `raw_host` | 1 | Roher Schreibweg `1C 14 t <Hostpaket>` in X/Y-Speicher der DSPs (auch BMW) – nutzt das Studio für die Gruppen live |
| `live_bank` | 2 | Filterbank live in den DSP-RAM (`1C 20/21/22/26/11/13`, auch BMW) |
| `rx_guard` | 5 | Längenprüfung im K-Bus-Empfang, schützt RAM `$1AF` |
| `write37` | 6 | Ausnahme im Wächter: Blockschreiben `09` mit 37-Byte-Rahmen bleibt erlaubt |
| `surround`, `rear_delay` | 3, 4 | **nicht** gesetzt: Raumklang und BMW-Heckdelay entfallen |

Geändert werden 9 Stellen der Anwendung mit 4,2 KB:

| Stelle | Änderung |
|---|---|
| DSP-1-Programm (3D:8533, Länge 1258 Worte unverändert) | Raumklangregion P:$282–$362 durch die Gruppen-Delay-Routine ersetzt; P:$257–$25A liefert L/R statt Null |
| DSP-2-Programm | nach 3D:AA2C verlegt und erweitert (1227 Worte, unter der P-RAM-Grenze von 1280); Feinroutine ab P:$48B, Aufruf bei P:$287; Hauptfilterschleife rechnet 36 statt 40 Records |
| DSP-Lader der MCU | neue Adresse und Wortzahl für DSP 2 |
| K-Bus-Empfang | Aufruf des RX-Wächters (3A:8040) |
| Seite 3A | Mod-Infoblock (3A:8000) und Wächter (3A:8040) |
| 3F:DFFC | neue Flash-CRC |

Loader, Vektoren, EEPROM-Inhalte und Ident bleiben unverändert. Das Sonderprogramm 3D:A192 und das
alte DSP-2-Programm bleiben im Flash stehen.

## Zweistufiges Delay

![Delay-Ansicht](img/delay.png)

| Stufe | Ort | Bereich | Speicher |
|---|---|---|---|
| **Gruppen** VL, VR, HL, HR | DSP 1, **vor** den Lautsprecherfiltern | je 0–2729 Samples = 0–61,88 ms | vier SRAM-Ringe zu 8190 Byte, 3 Byte je Sample |
| **Feinwerte** Ausgang 0–11 | DSP 2, **nach** den Filtern | zusammen höchstens 500 Samples = 11,34 ms | X:$200–$3F3, Indizes X:$3F4–$3FF |

Raster: 1 Sample bei 44,1 kHz = 22,676 µs; auch genau ein Sample ist möglich. Eingaben in ms werden
kaufmännisch auf Samples gerundet; Restbudget und erreichte Werte zeigt die Ansicht.

**Zuordnung.** Die Gruppen folgen dem Eingangsrouting. Bei der E86-Codierung erhalten die Ausgänge
0/2/4 die Gruppe VL, 1/3/5 VR, 8 HL und 9 HR. Der Basszweig (Subwoofer-Summe) liest die
unverzögerten Slots 4/5; Subwoofer können zusätzlich einen Feinwert bekommen.

**Speicherorte.**

| Wert | EEPROM | DSP |
|---|---|---|
| Gruppen | Block 12, Byte 0–11 (4 × 24 Bit) | Y:$AC–$AF |
| Gruppen-Freigabe | Kennung `$444C59` („DLY“) in Block 12 Byte 30 bis Block 13 Byte 1 | Y:$B6 |
| Feinwerte | Records 36–39 der Filterbank, je drei Werte in den Worten 0–2 | Records 36–39 im X-Speicher |
| Fein-Freigabe | Kennung `$444C59` im letzten Wort von Record 39 | X:$1FF |

Ohne Kennung reicht der DSP ungeändert durch. Ungültige Längen oder ein überzogenes Budget lassen den
betroffenen Ausgang unverzögert. Die Records 36–39 sind deshalb dauerhaft **reserviert**: Sie sind keine
Filter, das Studio bietet sie nie als freie Biquads an und lehnt eine Bank ab, die sie benutzt.

**Übertragung.**

- *Send live …*: Gruppen über `1C 14 01 <Hostpaket>` nach Y:$AC–$AF, Feinwerte über `1C 22` auf die
  Records 36–39. Während der Änderung sind die Wandler stumm (`1C 11`), danach stellt das Studio die
  gespeicherten Pegel wieder her.
- *Write …*: Blöcke 12/13 und Filterbank mit Rücklesen. Weil jeder Teil einen Live-Weg hat, folgt
  kein Neustart; die Live-Telegramme bringen den DSP auf den gespeicherten Stand.
- **Hypothese:** Nach dem Entstummen können die Ringe kurz alte Samples enthalten (höchstens die Länge
  der geänderten Verzögerung, ≤ 62 ms). Ein Neustart initialisiert sie in jedem Fall neu.

**Belegt:** Laufzeittest am Bench-Gerät (03.12.2026) bestanden. Die Summenkurve der Übersicht rechnet
die Delays mit ein (Knopf *Delay*), siehe [Handbuch](HANDBUCH.md#summenkurve).

Die Delay-Parameter gehören ausschließlich zur Mod. Auf BMW-Firmware würden dieselben Bytes als
Raumklangparameter und Filterkoeffizienten gelesen; das Studio verhindert das über das Profil.

## RX-Wächter und write37

**Fehler der BMW-Firmware (belegt, statisch):** Der K-Bus-Empfang kopiert einen Rahmen nach RAM
`$18A`, ohne die Länge zu prüfen. Ab 37 Byte wird RAM `$1AF` überschrieben.

**Mod 0.2** führte deshalb einen Wächter ein (3A:8040): Rahmen mit mehr als 36 Byte werden verworfen.
Am Gerät belegt: 36 Byte → Antwort, 37 Byte → keine Antwort, danach normale Ident.

Nebenwirkung: Die Blöcke 00–3F (internes EEPROM, u. a. die Delay-Blöcke 12/13) werden als
37-Byte-Rahmen `3F 23 6A 09 n …` geschrieben – auch im Fahrzeug, weil das Kombi die DS2-Anfrage in
einen K-Bus-Rahmen umsetzt. Unter Mod 0.2 blieb dieses Schreiben ohne Antwort.

**Mod 0.3** (`write37`) lässt einen Rahmen mit `LEN $23` durch, wenn der Befehl `09` ist. `$1AF` wird
dann wie im Original überschrieben; danach folgt ohnehin der Codiermarker bzw. ein Neustart.
Am Bench belegt: Blöcke 12 und 47 geschrieben (A0, Rücklesen gleich), andere 37-Byte-Rahmen weiter
verworfen. DSP2-Studio prüft vor dem Senden jeden Rahmen gegen das Profil und lehnt unter Mod 0.2
Schreibvorgänge auf 00–3F mit einer Erklärung ab.

## Live-Wege der Firmware

Die BMW-Firmware enthält Diagnosebefehle, mit denen sich der DSP-RAM ohne Speichern ändern lässt.
DSP2-Studio nutzt sie für *Send live …*:

| Befehl | Wirkung |
|---|---|
| `1C 20` / `1C 21` | Routing 1 und 2 |
| `1C 22 i s …` | ein Filter-Record (Quelle und fünf Koeffizienten) |
| `1C 26 i …` / `1C 26 10 …` | Biquads des Summenpfads bzw. Sub-Limiter |
| `1C 11` | DAC-Pegel aller 12 Kanäle (auch Stummschaltung) |
| `1C 13` | Kanal-Flags |
| `1C 14 t <Hostpaket>` | roher Schreibweg in X/Y eines DSP (`raw_host`) |
| `1C 12 01` | DSP neu laden (ohne MCU-Reset) |
| `1C 00` | Neustart der MCU (Watchdog), lädt alles aus dem EEPROM |

Die Firmware selbst prüft dabei nichts. Alle Prüfungen macht das Studio: Gerät hält noch die
geladene Bank, Koeffizienten in Q3.21 darstellbar und stabil, höchstens +12 dB Verstärkung, keine
Schleifen. Ohne Live-Weg bleiben die Bankbytes 846–872 (u. a. Basszweig); sie wirken erst nach
*Write to device* und Neustart.

## Mod-Firmware erzeugen

Die Mod wird **aus der eigenen Flash-Sicherung** gebaut. So geht es im Studio:

1. **Expert › Firmware › Read flash …** liest den Flash des Verstärkers (nur lesend, etwa 10–15 min)
   und speichert ein 2-MB-Abbild. *Diese Datei ist der Rückweg – gut aufbewahren.*
2. **Build mod firmware …** wählt diese Datei. Das Studio prüft das Abbild per SHA-256 gegen die
   unterstützten BMW-Stände, zeigt den passenden Patch und baut das Mod-Abbild.

   ![Build mod firmware](img/dialog-build-mod.png)

3. Ergebnis: `…_Mod0.3_1B6F.bin` (9.138.102) bzw. `…_Mod0.3_52BF.bin` (9.125.751). SHA-256 und
   Flash-CRC des Ergebnisses werden geprüft.
4. **Write firmware …** schreibt das Abbild, siehe [Flasher](FLASHER.md).

Kommandozeile:

```powershell
dsp2 memread --port COM3 --flash --out original.bin
dsp2 mod-build --base original.bin
dsp2 flash --port COM3 --in-car --image original_Mod0.3_52BF.bin
```

`dsp2 mod-build --list` zeigt die eingebauten Patches mit Basis- und Ergebnis-SHA-256.

**Rückweg:** `dsp2 flash --image original.bin` (bzw. *Write firmware …* mit dem Original-Read).
Der Flasher sichert vor jedem Schreiben zusätzlich Flash und Codierung.

## Patch-Prinzip

Ein Patch (`src/Dsp2.Core/Resources/Mods/*.json`, Format `dsp2-patch/1`) enthält:

- SHA-256 der Basis und des Ergebnisses, Ergebnis-CRC, Funktionsliste;
- eine Liste von Operationen: **`data`** (eigener Mod-Code, 482 Byte) oder **`copy`** (Bytes, die schon
  im Abbild des Nutzers stehen, z. B. das verlegte DSP-2-Programm: 3965 Byte als Verweis).

Damit enthält weder das Repository noch das Programm Firmware des Herstellers. Angewendet wird nur auf
die exakte Basis; jede andere Datei lehnt das Programm ab. Erzeugt werden die Patches mit
`tools/make_mod_patch.py` aus Basis und fertigem Mod-Abbild.

Quellen des Mod-Codes: [`firmware/mod/delay_target1.asm`](../firmware/mod/delay_target1.asm) (Gruppen,
DSP 1) und [`firmware/mod/delay_target2.asm`](../firmware/mod/delay_target2.asm) (Feinwerte, DSP 2).

## Versionen der Mod

| Version | Neu | Bench 9.138.102 | Fahrzeug 9.125.751 | im Release |
|---|---|---|---|---|
| 0.1 | Prototyp zweistufiges Delay | CRC `262A` | – | nein |
| 0.2 | Mod-Infoblock, RX-Wächter | CRC `C1CA`, geflasht 03.12.2026 | CRC `881A`, geflasht 03.12.2026 | nein |
| **0.3** | `write37` (Blockschreiben 00–3F wieder möglich) | CRC `1B6F`, geflasht 04.12.2026 | CRC `52BF`, geflasht 05.12.2026 | **ja** |

Wer noch 0.2 hat, flasht 0.3 einfach darüber (der Flasher akzeptiert beide als bekannte Abbilder).

## Grenzen und offene Punkte

- Nur die zwei genannten BMW-Stände sind unterstützt. Andere Teilenummern oder Codierindizes brauchen
  eine eigene Analyse.
- Raumklang (BMW-Surround) und das feste BMW-Heckdelay gibt es mit der Mod nicht; das Delay ersetzt sie.
- Die Elektrik von HW 04 und HW 05 ist nicht verglichen. Jede Mod läuft auf ihrer eigenen Basis; ein
  Crossflash (fremder Stand) ist möglich, aber nicht nötig.
- Akustisch vermessen (Lautsprecherlaufzeiten im Fahrzeug) ist das Delay nicht; die Summenkurve ist
  eine elektrische Rechnung ohne Akustik.
- Die Mod ist experimentell und nicht vom Hersteller freigegeben.
