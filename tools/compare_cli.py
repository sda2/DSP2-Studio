"""Vergleicht die Offline-Befehle von dsp_tool.py (Python) und dsp2.exe (C#).

Jeder Befehl laeuft in beiden Versionen; verglichen werden Ausgabe (stdout+stderr, Exit-Code)
und alle geschriebenen Dateien byte-genau. Keine Hardware, nichts wird gesendet.

    python dotnet/tools/compare_cli.py [Pfad/zu/dsp2.exe]
"""
import glob
import hashlib
import os
import shutil
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
TOOL = os.path.join(ROOT, 'dsp_flasher', 'dsp_tool.py')
EXE = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
    ROOT, 'dotnet', 'src', 'Dsp2.Cli', 'bin', 'Debug', 'net10.0', 'dsp2.exe')


def datasets():
    p = sorted(glob.glob(os.path.join(ROOT, 'data', 'device_backup', '*.json')))
    p += [os.path.join(ROOT, 'data', 'DSP_hw04sw02_heckdelay_e83.epb')]
    p += sorted(glob.glob(os.path.join(ROOT, 'data', 'device_backup', 'delay_tests', '*.json')))[-2:]
    return p


def run(cmd, cwd):
    r = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True, encoding='utf-8', errors='replace')
    return r.returncode, r.stdout, r.stderr


def norm(text, work):
    t = text.replace('\r\n', '\n').replace(work, '<W>').replace(work.replace('\\', '/'), '<W>')
    t = t.replace('python dsp_flasher/dsp_tool.py', 'dsp2')
    return t


def snapshot(d):
    out = {}
    for base, _, files in os.walk(d):
        for f in files:
            p = os.path.join(base, f)
            out[os.path.relpath(p, d)] = hashlib.sha256(open(p, 'rb').read()).hexdigest()
    return out


STATS = {'files': 0, 'errors': 0}


def compare(name, args):
    """args: list with '{W}' for the per-run work folder."""
    res = []
    for tag, prefix in (('py', [sys.executable, TOOL]), ('cs', [EXE])):
        work = tempfile.mkdtemp(prefix=f'cmp_{tag}_')
        a = [x.replace('{W}', work) for x in args]
        code, out, err = run(prefix + a, ROOT)
        res.append((code, norm(out, work), norm(err, work), snapshot(work)))
        shutil.rmtree(work, ignore_errors=True)
    (c1, o1, e1, f1), (c2, o2, e2, f2) = res
    problems = []
    if c1 != c2:
        problems.append(f'exit {c1} vs {c2}')
    if o1 != o2:
        a, b = o1.split('\n'), o2.split('\n')
        for i in range(max(len(a), len(b))):
            x = a[i] if i < len(a) else '<end>'
            y = b[i] if i < len(b) else '<end>'
            if x != y:
                problems.append(f'stdout line {i + 1}:\n      py: {x}\n      cs: {y}')
                break
    # stderr: Python tracebacks/argparse texts differ in wording; compare the last line only
    l1 = e1.strip().split('\n')[-1] if e1.strip() else ''
    l2 = e2.strip().split('\n')[-1] if e2.strip() else ''
    if l1 != l2:
        problems.append(f'stderr last line:\n      py: {l1}\n      cs: {l2}')
    if f1 != f2:
        for k in sorted(set(f1) | set(f2)):
            if f1.get(k) != f2.get(k):
                problems.append(f'file {k}: {"missing" if k not in f1 else f1[k][:12]} vs '
                                f'{"missing" if k not in f2 else f2[k][:12]}')
    STATS['files'] += bool(f1)
    STATS['errors'] += c1 != 0
    print(('OK   ' if not problems else 'DIFF ') + name + ('' if c1 == 0 else f'  (both exit {c1})' if c1 == c2 else ''))
    for p in problems:
        print('    ' + p)
    return not problems


def main():
    if not os.path.exists(EXE):
        sys.exit(f'{EXE} missing; build first (dotnet build dotnet/src/Dsp2.Cli).')
    ok = True
    ok &= compare('info --dry-run', ['info', '--dry-run'])
    ok &= compare('info --dry-run --what values', ['info', '--dry-run', '--what', 'values'])
    ok &= compare('faults --dry-run', ['faults', '--dry-run'])
    eeprom = sorted(glob.glob(os.path.join(ROOT, 'firmware', '*EEPROM*.bin')))
    for e in eeprom[:2]:
        ok &= compare(f'faults --eeprom {os.path.basename(e)}', ['faults', '--eeprom', e])
    for ds in datasets():
        n = os.path.relpath(ds, ROOT)
        ok &= compare(f'decode {n}', ['decode', '--in', ds])
        ok &= compare(f'faults --in {n}', ['faults', '--in', ds])
        ok &= compare(f'write --dry-run {n}', ['write', '--in', ds, '--dry-run'])
        ok &= compare(f'write --dry-run --blocks 47-7D {n}',
                      ['write', '--in', ds, '--dry-run', '--blocks', '0x47-0x7D', '--no-readback'])
        ok &= compare(f'live-record --dry-run r3 {n}', ['live-record', '--in', ds, '--record', '3', '--dry-run'])
        ok &= compare(f'live-record --coeff {n}', ['live-record', '--in', ds, '--record', '5', '--dry-run',
                                                   '--coeff', '1.02,-1.9,0.89,-1.9,0.91'])
        ok &= compare(f'live-bank --restore {n}', ['live-bank', '--in', ds, '--restore', '--dry-run'])
        ok &= compare(f'patch {n}', ['patch', '--in', ds, '--out', '{W}/p', '--attenuate-output', '2',
                                     '--invert', '3', '--dac-db', '4=6', '--rear-delay-ms', '2.0'])
        ok &= compare(f'patch --attenuate 0C {n}', ['patch', '--in', ds, '--out', '{W}/q', '--attenuate', '0C', '--db', '-12'])
        ok &= compare(f'testset solo {n}', ['testset', '--in', ds, '--out', '{W}/t'])
        ok &= compare(f'testset binaer {n}', ['testset', '--in', ds, '--out', '{W}/b', '--mode', 'binaer'])
    # live transfer against an edited bank (made with the Python patch)
    base = os.path.join(ROOT, 'data', 'device_backup', 'DSP2_9138102_HW05_SW02_DI06_CI03_Backup_VL1.json')
    tmp = tempfile.mkdtemp(prefix='cmp_mod_')
    run([sys.executable, TOOL, 'patch', '--in', base, '--out', os.path.join(tmp, 'mod'),
         '--attenuate-output', '1', '--invert', '2', '--dac-db', '0=3'], ROOT)
    mod = os.path.join(tmp, 'mod.json')
    ok &= compare('live-bank --from', ['live-bank', '--in', base, '--from', mod, '--dry-run'])
    ok &= compare('live-bank --from --limiter', ['live-bank', '--in', base, '--from', mod, '--dry-run', '--limiter'])
    ok &= compare('live-bank --restore --before', ['live-bank', '--in', base, '--restore', '--before', mod, '--dry-run'])
    ok &= compare('live-record --from', ['live-record', '--in', base, '--record', '1', '--from', mod, '--dry-run'])
    ok &= compare('live-record no --yes', ['live-record', '--in', base, '--record', '1', '--port', 'COM99'])
    ok &= compare('decode edited', ['decode', '--in', mod])
    shutil.rmtree(tmp, ignore_errors=True)
    print(f"\n{STATS['files']} cases wrote files, {STATS['errors']} cases ended with an error (in both versions)")
    print('ALL EQUAL' if ok else 'DIFFERENCES FOUND')
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
