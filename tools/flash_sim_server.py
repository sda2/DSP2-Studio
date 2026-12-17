"""Bridge: simulated DSP2 device (analysis/flash_device_sim.FakeDSP, research data, not published)
over stdin/stdout.

The C# suite uses it to test the flasher against the same device model as the Python tests,
including execution of the uploaded kernels in the instruction model. One line per command,
fields separated by tabs (paths may contain spaces):

    NEW <flash.bin> [<ident hex without spaces> | -] [NOISY]
    XOR <offset> <mask>                 change a flash byte (before the test)
    SET power_fail_after|corrupt_upload <int|none>
    SET drop_reply <i,j,...>
    T <frame hex>                       -> OK <answer hex> | NEG <code hex> <frame hex> | TIMEOUT <text> | ERR <text>
    POWER                               reset (the mark decides application/loader)
    STATE                               -> JSON: mode, sha256, commands, reads
    DUMP <path>                         write the flash
"""
import hashlib
import json
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path.insert(0, os.path.join(ROOT, 'analysis'))
import project_paths  # noqa: E402,F401  (setzt dsp_flasher in den Pfad)
from flash_device_sim import FakeDSP, IDENT  # noqa: E402

NEG = re.compile(r'Negative K-Bus-Antwort: ((?:[0-9a-f]{2} ?)+)')


class Noisy(FakeDSP):
    """Valid frames with foreign content, as in test_foreign_answers_single_read."""
    foreign = bytes.fromhex('10 40 FE FE 00 00 00 01 08 A4') + bytes(22)

    def __init__(self, *a, **k):
        super().__init__(*a, **k)
        self.hits = {(0x3A, 0xA3A0): 1, (0x38, 0x8000): 1}
        self.reads = 0

    def app(self, p):
        if p[0] == 0x06:
            self.reads += 1
            key = (p[2], (p[3] << 8) | p[4])
            if self.hits.get(key) and (key != (0x38, 0x8000) or self.flash_writes):
                self.hits[key] -= 1
                return self.foreign
        return super().app(p)


def main():
    dev = None
    out = sys.stdout
    for line in sys.stdin:
        parts = [x for x in line.rstrip('\r\n').split('\t') if x]
        if not parts:
            continue
        cmd = parts[0]
        try:
            if cmd == 'NEW':
                ident = bytes.fromhex(parts[2]) if len(parts) > 2 and parts[2] != '-' else IDENT
                cls = Noisy if 'NOISY' in parts[3:] else FakeDSP
                dev = cls(open(parts[1], 'rb').read(), ident=ident)
                reply = 'OK'
            elif cmd == 'XOR':
                dev.flash[int(parts[1])] ^= int(parts[2])
                reply = 'OK'
            elif cmd == 'SET':
                name, val = parts[1], parts[2]
                if name == 'drop_reply':
                    dev.drop_reply = {int(x) for x in val.split(',') if x}
                else:
                    setattr(dev, name, None if val == 'none' else int(val))
                reply = 'OK'
            elif cmd == 'T':
                try:
                    reply = 'OK ' + dev.transact(bytes.fromhex(parts[1])).hex()
                except TimeoutError as e:
                    reply = f'TIMEOUT {e}'
                except ValueError as e:
                    m = NEG.search(str(e))
                    if not m:
                        raise
                    frame = bytes.fromhex(m.group(1))
                    reply = f'NEG {frame[4]:02x} {frame.hex()}'
            elif cmd == 'POWER':
                dev.power_cycle()
                reply = 'OK'
            elif cmd == 'STATE':
                reply = json.dumps({'mode': dev.mode, 'sha256': hashlib.sha256(bytes(dev.flash)).hexdigest(),
                                    'commands': [[m, c] for m, c in dev.commands],
                                    'reads': getattr(dev, 'reads', 0)})
            elif cmd == 'DUMP':
                with open(parts[1], 'wb') as f:
                    f.write(bytes(dev.flash))
                reply = 'OK'
            else:
                reply = f'ERR unknown command {cmd}'
        except Exception as e:  # noqa: BLE001 - Fehler zum Test durchreichen
            reply = f'ERR {type(e).__name__}: {e}'
        out.write(reply.replace('\n', ' ') + '\n')
        out.flush()


if __name__ == '__main__':
    main()
