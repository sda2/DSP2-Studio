"""Reference values from the Python version for the C# tests (dotnet/tests/reference/*.json).

    python dotnet/tools/export_reference.py

Every dataset (coding backups in data/) goes through the decoders and every editing function;
the C# port must reproduce bytes exactly and floating point values to 1e-9 relative.
Infinite and NaN values are written as the strings "inf", "-inf", "nan".
"""
import glob
import hashlib
import json
import math
import os
import shutil
import sys
import tempfile

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
sys.path.insert(0, os.path.join(ROOT, 'dsp_flasher'))
import dsp_tool as d          # noqa: E402
import dsp_delay as dl        # noqa: E402
import dsp_firmware as fw     # noqa: E402
import dsp_transfer as tr     # noqa: E402

OUT = os.path.join(ROOT, 'dotnet', 'tests', 'reference')
FREQS = [20.0, 31.5, 50.0, 80.0, 125.0, 200.0, 315.0, 500.0, 800.0, 1250.0, 2000.0, 3150.0,
         5000.0, 8000.0, 12500.0, 20000.0]


def num(v):
    if v is None:
        return None
    if isinstance(v, bool):
        return v
    if isinstance(v, int):
        return v
    if isinstance(v, float):
        if math.isnan(v):
            return 'nan'
        if math.isinf(v):
            return 'inf' if v > 0 else '-inf'
        return v
    if isinstance(v, (list, tuple)):
        return [num(x) for x in v]
    if isinstance(v, dict):
        return {str(k): num(x) for k, x in v.items()}
    if isinstance(v, (bytes, bytearray)):
        return v.hex(' ')
    if isinstance(v, (set, frozenset)):
        return sorted(v)
    return v


def blocks_hex(blocks):
    return {f'{n:02X}': blocks[n].hex(' ') for n in sorted(blocks)}


def diff(before, after):
    """Changed blocks of an edit: {block: hex} (also new or removed blocks)."""
    out = {}
    for n in sorted(set(before) | set(after)):
        if before.get(n) != after.get(n):
            out[f'{n:02X}'] = after[n].hex(' ') if n in after else None
    return out


def attempt(fn):
    """Run an edit; return ('ok', result) or ('error', message)."""
    try:
        return {'ok': num(fn())}
    except (ValueError, ArithmeticError, AssertionError, KeyError, IndexError) as exc:
        return {'error': str(exc)}


def edit(blocks, fn, baseline=True):
    """Apply fn(copy, baseline) to a copy; returns result + changed blocks."""
    work = dict(blocks)
    base = dict(blocks)
    try:
        res = fn(work, base) if baseline else fn(work)
    except (ValueError, ArithmeticError, AssertionError, KeyError, IndexError) as exc:
        return {'error': str(exc)}
    return {'ok': num(res), 'diff': diff(blocks, work)}


def record_dict(f):
    return {'n': f['n'], 'off': f['off'], 'tag': list(f['tag']) if f['tag'] else None,
            'coeff': num(f['coeff']), 'src': f['src'], 'outputs': f['outputs'],
            'eeprom': f['eeprom'], 'typ': f['typ'], 'f0': num(f['f0']), 'Q': num(f['Q']),
            'gain': num(f['gain']), 'dc': num(f.get('dc')), 'ny': num(f.get('ny')),
            'stable': f['stable'], 'rolle': f.get('rolle')}


def dataset(path):
    blocks, info = d.load_blocks(path)
    r = {'file': os.path.relpath(path, ROOT).replace('\\', '/'), 'info': info,
         'blocks': blocks_hex(blocks)}
    have = d.filterbank_stream(blocks) is not None
    crc = d.check_crc(blocks)
    r['crc'] = list(crc) if crc else None
    r['variant'] = d.detect_variant(blocks)
    r['vehicle'] = d.vehicle_from_coding(blocks)
    r['offline_profile'] = fw.offline_profile(blocks)['id']
    r['delay_state'] = num(dl.state(blocks))
    r['faults_blocks'] = num(d.faults_from_blocks(blocks))
    r['coding_values'] = [{k: num(v) for k, v in c.items() if k not in ('detail', 'meaning')}
                          for c in d.coding_values(blocks)]
    r['loudness'] = num(d.loudness_params(blocks))
    lp = d.loudness_params(blocks)
    r['loudness_boost'] = [num(d.loudness_boost(lp, s)) for s in range(0, 40, 3)]
    r['target1'] = num(d.target1_params(blocks))
    r['rear_delay'] = num(d.rear_delay(blocks))
    if not have:
        return r
    r['filters'] = [record_dict(f) for f in d.decode_filters(blocks)]
    r['tail'] = [record_dict(f) for f in d.decode_tail_filters(blocks)]
    r['bass'] = num(d.bass_path(blocks))
    r['graph'] = [{'output': o['output'], 'line': o['line'], 'slot': o['slot'], 'source': o['source'],
                   'chain': o['chain'], 'lag': o['lag']} for o in d.signal_graph(blocks)]
    r['routing_report'] = num(d.routing_report(blocks))
    r['active'] = d.active_outputs(blocks)
    r['roles'] = num([{'output': x['output'], 'role': x['role'], 'band': x['band'], 'source': x['source']}
                      for x in d.output_roles(blocks)])
    r['flags'] = num(d.channel_flags(blocks))
    r['dac'] = num(d.dac_levels(blocks))
    r['coding_labels'] = [{'output': x['output'], 'speaker': x['speaker'],
                           'display': d.display(x['speaker'])} for x in d.coding_labels(blocks)]
    r['heckdelay_outputs'] = [d.output_heckdelay(blocks, k) for k in range(d.N_OUT)]
    r['mute_record'] = [d.mute_record_for(blocks, k) for k in range(d.N_OUT)]
    r['free'] = d.free_records(blocks)
    r['cycles'] = d.routing_cycles(blocks)
    r['test_plan'] = {m: num(d.test_plan(blocks, m)) for m in d.TEST_MODES}
    r['response'] = {}
    for k in range(d.N_OUT):
        h = [d.output_response(blocks, k, f) for f in FREQS]
        r['response'][str(k)] = {
            'mag_db': num([20 * math.log10(abs(x)) if abs(x) > 0 else -math.inf for x in h]),
            'phase': num(d.output_phase_deg(blocks, k, FREQS)),
            'phase_rel0': num(d.output_phase_deg(blocks, k, FREQS, ref=0)),
            'gd_ms': num(d.output_group_delay_ms(blocks, k, FREQS)),
            'gd_ms_nohd': num(d.output_group_delay_ms(blocks, k, FREQS, heckdelay=False)),
            'chain_db': num(d.chain_response_db(d.output_chain_coeffs(blocks, k), FREQS)),
            'extra': d.output_extra_samples(blocks, k),
        }
    # --- edits
    e = r['edits'] = {}
    for k in range(d.N_OUT):
        e[f'attenuate_out_{k}'] = edit(blocks, lambda w, b, k=k: d.attenuate_output(w, k, -6.0, b))
        e[f'invert_{k}'] = edit(blocks, lambda w, b, k=k: d.invert_output(w, k, b, True))
        e[f'invert_back_{k}'] = edit(blocks, lambda w, b, k=k: (d.invert_output(w, k, b, True),
                                                                 d.invert_output(w, k, b, False)))
        e[f'mute_{k}'] = edit(blocks, lambda w, b, k=k: d.mute_output(w, k))
        e[f'hd_on_{k}'] = edit(blocks, lambda w, b, k=k: d.set_output_heckdelay(w, k, True))
        e[f'hd_off_{k}'] = edit(blocks, lambda w, b, k=k: d.set_output_heckdelay(w, k, False))
        e[f'dac_{k}'] = edit(blocks, lambda w, b, k=k: d.set_dac_attenuation(w, k, 7 + k))
    for n in (0, 5, 17, 39):
        e[f'atten_rec_{n}'] = edit(blocks, lambda w, b, n=n: d.set_filter_attenuation(w, n, -3.5, b))
        e[f'bypass_{n}'] = edit(blocks, lambda w, b, n=n: d.bypass_record(w, n))
        e[f'unhook_{n}'] = edit(blocks, lambda w, b, n=n: d.unhook_record(w, n))
        e[f'readers_{n}'] = attempt(lambda n=n: d.record_readers(blocks, n))
    for n, p in ((3, 52), (10, 12 + 10), (20, 12 + 21), (30, 58), (1, 99)):
        e[f'source_{n}_{p}'] = edit(blocks, lambda w, b, n=n, p=p: d.set_record_source(w, n, p))
    for k, n in ((0, 39), (5, 38), (11, 37)):
        e[f'append_{k}_{n}'] = edit(blocks, lambda w, b, k=k, n=n: d.append_record(w, k, n))
    e['out_source_4_53'] = edit(blocks, lambda w, b: d.set_output_source(w, 4, 53))
    for typ in d.DESIGN_TYPES:
        e[f'design_7_{typ}'] = edit(blocks, lambda w, b, typ=typ: d.set_filter_coefficients(
            w, 7, d.design_biquad(typ, 640.0, 1.3, 4.5)))
    e['design_tail_42'] = edit(blocks, lambda w, b: d.set_filter_coefficients(
        w, 42, d.design_biquad('Low-Shelf', 120.0, 0.8, -3.0)))
    for ms in (0, 0.5, 1.0, 2.9):
        e[f'heckdelay_{ms}'] = edit(blocks, lambda w, b, ms=ms: d.set_heckdelay(w, ms))
    e['level_pair_2'] = edit(blocks, lambda w, b: d.set_level_pair(w, 2, 1234, None))
    e['loudness'] = edit(blocks, lambda w, b: d.set_loudness(w, 10, 3, 4, 150))
    for v in d.C02_VARIANTS:
        e[f'reset_{v}'] = edit(blocks, lambda w, b, v=v: d.reset_coding(w, v))
    for name, raw in (('E85', b'\x00'), ('HECKDELAY', b'\x10'), ('GAE_TABELLE', b'\x02'),
                      ('ECKFREQUENZ_LOUDNESS', b'\x00\x96')):
        e[f'coding_{name}'] = edit(blocks, lambda w, b, name=name, raw=raw: d.set_coding_value(w, name, raw))
    e['fix_crc'] = edit(blocks, lambda w, b: d.fix_crc(w))
    for mode in d.TEST_MODES:
        plan = d.test_plan(blocks, mode)
        e[f'testbank_{mode}'] = [edit(blocks, lambda w, b, a=a: w.update(d.make_test_bank(w, a)))
                                 for _, a, _ in plan[:3]]
    # live bank plans: attenuate + invert + dac change vs stored
    target = dict(blocks)
    base = dict(blocks)
    plans = r['live_plans'] = {}
    try:
        d.attenuate_output(target, 0, -6.0, base)
    except ValueError:
        pass
    try:
        d.invert_output(target, 2, base, True)
    except ValueError:
        pass
    d.set_dac_attenuation(target, 3, 12)
    d.fix_crc(target)
    r['live_target'] = diff(blocks, target)
    for name, kw in (('default', {}), ('full', {'full': True}), ('skip', {'skip': (36, 37, 38, 39)}),
                     ('gain3', {'max_gain_db': 3.0})):
        try:
            p = d.live_bank_plan(base, target, **kw)
            plans[name] = {'steps': [[t, f.hex(' ')] for t, f in p['steps']], 'notes': p['notes']}
        except ValueError as exc:
            plans[name] = {'error': str(exc)}
    try:
        p = d.live_bank_plan(base, base, target, full=False)
        plans['restore'] = {'steps': [[t, f.hex(' ')] for t, f in p['steps']], 'notes': p['notes']}
    except ValueError as exc:
        plans['restore'] = {'error': str(exc)}
    # transfer plans
    tp = r['transfer'] = {}
    for fname, feats in (('bmw', fw.BMW_FEATURES), ('delay', fw.DELAY_FEATURES), ('none', frozenset())):
        try:
            p = tr.plan(feats, base, target)
            tp[fname] = {'live': [[t, f.hex(' ')] for t, f in p['live']], 'notes': p['notes'],
                         'blocks': p['blocks'], 'restart': p['restart'], 'live_error': p['live_error']}
        except ValueError as exc:
            tp[fname] = {'error': str(exc)}
    # delay mod
    dm = r['delay'] = {}
    groups, fine = [0, 44, 441, 2729], [0, 1, 2, 3, 40, 50, 60, 70, 80, 90, 100, 4]
    try:
        conf = dl.configure(blocks, groups, fine)
        dm['configure'] = diff(blocks, conf)
        dm['state'] = num(dl.state(conf))
        dm['validate'] = attempt(lambda: dl.validate(conf))
        dm['frames'] = [[t, f.hex(' ')] for t, f in dl.delay_frames({}, dl.state(conf), [0] * 12)]
        p = tr.plan(fw.DELAY_FEATURES, blocks, conf)
        dm['transfer'] = {'live': [[t, f.hex(' ')] for t, f in p['live']], 'notes': p['notes'],
                          'blocks': p['blocks'], 'restart': p['restart'], 'live_error': p['live_error']}
    except ValueError as exc:
        dm['configure_error'] = str(exc)
    dm['conflicts'] = attempt(lambda: dl.reserved_conflicts(blocks))
    # files
    tmp = tempfile.mkdtemp()
    try:
        files = d.save_blocks(os.path.join(tmp, 'x'), blocks, info)
        r['files'] = {os.path.splitext(f)[1]: hashlib.sha256(open(f, 'rb').read()).hexdigest() for f in files}
    finally:
        shutil.rmtree(tmp)
    # live record frames
    r['live_record'] = []
    for n in (0, 12, 39):
        i, src, coeff = d.live_record_data(blocks, n)
        r['live_record'].append({'n': n, 'src': src, 'frame': d.live_record_frame(i, src, coeff).hex(' '),
                                 'packet': d.live_record_packet(i, src, coeff).hex(' '),
                                 'check': attempt(lambda: d.live_record_check(d.filter_coeffs(blocks, n))),
                                 'blocks': d.record_blocks(n)})
    return r


def general():
    g = {}
    g['design'] = []
    for typ in d.DESIGN_TYPES:
        for f0, q, gain in ((30.0, 0.5, 0.0), (640.0, 1.3, 4.5), (1000.0, 0.7071, -6.0),
                            (12000.0, 2.0, 9.0), (21000.0, 0.3, -12.0)):
            entry = {'typ': typ, 'f0': f0, 'q': q, 'gain': gain}
            try:
                c = d.design_biquad(typ, f0, q, gain)
                entry['coeff'] = num(c)
                entry['analyse'] = num(d.analyse_biquad(*c))
                entry['quantize'] = attempt(lambda: d.quantize_coeffs(c))
                entry['live_check'] = attempt(lambda: d.live_record_check(c))
            except ValueError as exc:
                entry['error'] = str(exc)
            g['design'].append(entry)
    g['design_errors'] = [attempt(lambda a=a: d.design_biquad(*a)) for a in
                          (('Peak/EQ', 0.0), ('Peak/EQ', 30000.0), ('Peak/EQ', 100.0, 0.0), ('Foo', 100.0))]
    g['quantize_errors'] = [attempt(lambda c=c: d.quantize_coeffs(c)) for c in
                            ([5.0, 0, 0, 0, 0], [1, 0, 0, 0, 1.0], [1, 0, 0, -2.5, 0.99])]
    g['max_transfer_error'] = []
    for o, c, s in (([1, -1.8, 0.81, -1.6, 0.64], [0.5, -0.9, 0.405, -1.6, 0.64], 0.5),
                    ([0.2, 0.4, 0.2, -0.5, 0.1], [0.1, 0.2, 0.1, -0.5, 0.1], 0.5),
                    ([0.9, -1.7, 0.85, -1.7, 0.75], [-0.9, 1.7, -0.85, -1.7, 0.75], -1.0)):
        g['max_transfer_error'].append({'o': o, 'c': c, 's': s,
                                        'r': num(d.max_transfer_error(o, c, s))})
    g['heckdelay_value'] = [attempt(lambda ms=ms: d.heckdelay_value(ms)) for ms in
                            (0, 0.01, 0.0227, 0.0453, 0.05, 1.0, 1.5, 3.0, 3.016, 3.03, 5.0, -1)]
    g['heckdelay_samples'] = [d.heckdelay_samples(v) for v in (0, 1, 2, 0x83, 0x84, 0x85, 0xFF)]
    g['delay_samples'] = [attempt(lambda s=s: dl.samples(s)) for s in
                          ('0', '1', '1,5', '0.0113378', '0.011337868', '61.882', '2.5', '', '-1', 'x')]
    g['classify'] = [[lo, hi, d.classify_band(lo, hi)] for lo, hi in
                     ((10, 60), (20, 300), (40, 300), (3000, 20000), (100, 16000), (300, 16000),
                      (100, 2500), (200, 5000))]
    g['log_freqs'] = num(d.log_freqs(7, 10.0, 1000.0))
    info = fw.build_mod_info(1, 0, 2, (2, 6, 3), ('delay2', 'raw_host', 'live_bank', 'rx_guard'), 9138102, 20261203)
    g['mod_info'] = {'raw': info.hex(' '), 'parsed': num(fw.parse_mod_info(info))}
    g['c02'] = [{'block': p['block'], 'start': p['start'], 'length': p['length'], 'mask': p['mask'],
                 'name': p['name'], 'values': [[k, v.hex(' ')] for k, v in p['values'].items()]}
                for p in d.c02_all()]
    g['ident'] = d.identify(d.DryLink())
    g['display'] = {t: d.display(t) for t in ('Hochpass', 'Summenpfad 3', 'Tief-/Mittelton Vorne Links',
                                              'hochton vorne', 'Basszweig', 'xyz', '', 'Mittelton Hinten Rechts')}
    g['frames'] = {
        'ident': d.build(d.CMD_IDENT).hex(' '),
        'read_45': d.build(d.CMD_READ_BLOCK, [0x45]).hex(' '),
        'mem': d.build(d.CMD_READ_MEM, bytes([1, 0x3E, 0x40, 0x05, 3])).hex(' '),
        'group': dl.group_frame([1, 2, 3, 2729]).hex(' '),
        'fine': [f.hex(' ') for f in dl.fine_frames(list(range(12)))],
        'host_x': dl.host_packet('X', 7, 2, [5, 6]).hex(' '),
    }
    g['faults_decode'] = num(d.decode_faults(bytes([3, 0x04, 0x21, 0x09, 0x02, 0x55, 0x3F])))
    g['protection'] = [num(d.decode_protection(bytes(x))) for x in
                       ([0x90, 0xA0, 0xB0, 0x10, 0x80, 0x90, 0x20], [0x90, 0xA0, 0xB0, 0xC3, 0x80, 0x90, 0x20],
                        [0x90, 0xA0, 0xB0, 0xB5, 0x80, 0x90, 0x20], [0x90, 0xA0, 0xB0, 0xA5, 0x80, 0x90, 0x20],
                        [0x90, 0xA0, 0xB0, 0x10, 0x80, 0x90, 0x95])]
    lvl = [bytes(range(21)), bytes(range(100, 121)), bytes((200 + i) % 256 for i in range(21))]
    g['level'] = {'decoded': num(d.decode_level(lvl)), 'text': d.level_text(d.decode_level(lvl))}
    g['images'] = []
    for p in sorted(glob.glob(os.path.join(ROOT, 'firmware', '*FLASH*.bin')) +
                    glob.glob(os.path.join(ROOT, 'firmware', '*_Flash.bin'))):
        img = open(p, 'rb').read()
        if len(img) != 0x200000:
            continue
        prof = fw.image_profile(img)
        g['images'].append({'file': os.path.relpath(p, ROOT).replace('\\', '/'),
                            'crc': d.flash_crc(img), 'stored': d._stored_crc(img),
                            'ident': list(d.flash_ident(img)), 'profile': prof['id'],
                            'summary': fw.summary(prof)})
    return g


def main():
    os.makedirs(OUT, exist_ok=True)
    paths = sorted(glob.glob(os.path.join(ROOT, 'data', 'device_backup', '*.json')))
    paths += [os.path.join(ROOT, 'data', 'DSP_hw04sw02_heckdelay_e83.epb')]
    paths += sorted(glob.glob(os.path.join(ROOT, 'data', 'device_backup', 'delay_tests', '*.json')))[-2:]
    index = []
    for p in paths:
        name = os.path.splitext(os.path.basename(p))[0]
        data = dataset(p)
        with open(os.path.join(OUT, f'ds_{name}.json'), 'w', encoding='utf-8') as f:
            json.dump(data, f, indent=1, ensure_ascii=False)
        index.append(f'ds_{name}.json')
        print('dataset', name, 'filters' in data)
    with open(os.path.join(OUT, 'general.json'), 'w', encoding='utf-8') as f:
        json.dump(general(), f, indent=1, ensure_ascii=False)
    with open(os.path.join(OUT, 'index.json'), 'w', encoding='utf-8') as f:
        json.dump(index, f, indent=1)
    print('written to', OUT)


if __name__ == '__main__':
    main()
