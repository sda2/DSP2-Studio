"""Builds a DSP2-Studio firmware patch (dsp2-patch/1) from a base image and a mod image.

The patch holds no firmware of the manufacturer: changed byte runs are encoded as
COPY operations (offset + length into the user's own base image) wherever the bytes
already exist in the base (e.g. relocated DSP code), and as literal DATA only for the
new code written for the mod. DSP2-Studio applies the patch to the user's own flash
backup and checks the SHA-256 of base and result.

    python tools/make_mod_patch.py BASE.bin MOD.bin OUT.json --name "..." --version 0.3 --base-name "..."
"""
import argparse
import hashlib
import json
from pathlib import Path

MIN_COPY = 8


def runs(base: bytes, mod: bytes, gap: int = 8):
    """Changed byte ranges; equal stretches shorter than `gap` are merged into the run."""
    out, i, n = [], 0, len(base)
    while i < n:
        if base[i] == mod[i]:
            i += 1
            continue
        j = i
        while j < n and (base[j] != mod[j] or base[j:j + gap] != mod[j:j + gap]):
            j += 1
        out.append((i, j))
        i = j
    return out


def encode(base: bytes, seg: bytes, at: int):
    """Greedy split of one run into COPY (from base) and DATA operations."""
    ops, lit, i = [], bytearray(), 0
    lit_at = at

    def flush():
        nonlocal lit
        if lit:
            ops.append({'at': lit_at, 'data': lit.hex()})
            lit = bytearray()

    while i < len(seg):
        p = base.find(seg[i:i + MIN_COPY]) if len(seg) - i >= MIN_COPY else -1
        if p >= 0:
            # longest match among all occurrences of the seed
            best_p, best_k = p, 0
            while p >= 0:
                k = MIN_COPY
                while i + k < len(seg) and p + k < len(base) and base[p + k] == seg[i + k]:
                    k += 1
                if k > best_k:
                    best_p, best_k = p, k
                p = base.find(seg[i:i + MIN_COPY], p + 1)
                if best_k >= 256:
                    break
            flush()
            ops.append({'at': at + i, 'copy': best_p, 'len': best_k})
            i += best_k
            lit_at = at + i
        else:
            if not lit:
                lit_at = at + i
            lit.append(seg[i])
            i += 1
    flush()
    return ops


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('base', type=Path)
    ap.add_argument('mod', type=Path)
    ap.add_argument('out', type=Path)
    ap.add_argument('--id', required=True, help='e.g. mod-delay-0.3-ci03')
    ap.add_argument('--name', required=True)
    ap.add_argument('--version', required=True)
    ap.add_argument('--base-name', required=True)
    ap.add_argument('--features', default='')
    a = ap.parse_args()
    base, mod = a.base.read_bytes(), a.mod.read_bytes()
    assert len(base) == len(mod) == 2 * 1024 * 1024, 'both images must be 2 MiB (BDM layout)'
    ops = []
    for s, e in runs(base, mod):
        ops += encode(base, mod[s:e], s)
    # self check
    out = bytearray(base)
    for op in ops:
        if 'copy' in op:
            out[op['at']:op['at'] + op['len']] = base[op['copy']:op['copy'] + op['len']]
        else:
            d = bytes.fromhex(op['data'])
            out[op['at']:op['at'] + len(d)] = d
    assert bytes(out) == mod
    literal = sum(len(op['data']) // 2 for op in ops if 'data' in op)
    copied = sum(op['len'] for op in ops if 'copy' in op)
    doc = {
        'format': 'dsp2-patch/1',
        'id': a.id,
        'name': a.name,
        'version': a.version,
        'features': [f for f in a.features.split(',') if f],
        'base_name': a.base_name,
        'base_sha256': hashlib.sha256(base).hexdigest(),
        'result_sha256': hashlib.sha256(mod).hexdigest(),
        'result_crc': '%04X' % ((mod[0xF9FFC] << 8) | mod[0xF9FFD]),
        'literal_bytes': literal,
        'copied_bytes': copied,
        'ops': ops,
    }
    a.out.write_text(json.dumps(doc, indent=1) + '\n', encoding='utf-8')
    print(f'{a.out.name}: {len(ops)} ops, {literal} literal bytes, {copied} bytes copied from the base')


if __name__ == '__main__':
    main()
