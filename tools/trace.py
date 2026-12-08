#!/usr/bin/env python3
"""Expand a coop-trace record (Logs/coop-trace/*.txt or .txt.gz) into a full timeline.

  python tools/trace.py <file>                      all lines: wall-clock time (as in the Winch log),
                                                    each sample with all fields at that moment
  python tools/trace.py <file> --fill               also unchanged samples — every 0.25 s
  python tools/trace.py <file> --fields s2,v2,move2 only these fields
  python tools/trace.py <file> --from 15:07:20 --to 15:07:40
  python tools/trace.py <file> --notes culling      only notes of these categories (comma-separated)
  python tools/trace.py <file> --csv                CSV table (samples), for Excel

The record format is described in src/DredgeSplitScreen/CoopTrace.cs.
"""
import argparse, csv, datetime, gzip, io, sys


def open_text(path):
    raw = open(path, 'rb').read()
    if raw[:2] == b'\x1f\x8b':
        raw = gzip.decompress(raw)
    return io.StringIO(raw.decode('utf-8', 'replace'))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('file')
    ap.add_argument('--fill', action='store_true')
    ap.add_argument('--fields')
    ap.add_argument('--notes')
    ap.add_argument('--from', dest='frm')
    ap.add_argument('--to')
    ap.add_argument('--csv', action='store_true')
    a = ap.parse_args()
    sys.stdout.reconfigure(encoding='utf-8')

    start, every = None, 0.25
    state, order = {}, []
    want = a.fields.split(',') if a.fields else None
    cats = set(a.notes.split(',')) if a.notes else None
    rows = []          # (t, kind, payload)
    last_t = 0.0

    def clock(t):
        return (start + datetime.timedelta(seconds=t)).strftime('%H:%M:%S.%f')[:-4] if start else f'{t:.2f}'

    def in_range(t):
        c = clock(t)[:8]
        return (not a.frm or c >= a.frm) and (not a.to or c <= a.to)

    def emit_sample(t):
        if cats is not None or not in_range(t):
            return
        keys = want or order
        rows.append((t, 'S', {k: state.get(k, '') for k in keys}))

    for line in open_text(a.file):
        line = line.rstrip('\n')
        if line.startswith('# coop-trace'):
            for part in line.split()[2:]:
                k, _, v = part.partition('=')
                if k == 'start':
                    start = datetime.datetime.fromisoformat(v)
                elif k == 'every':
                    every = float(v)
            rows.append((0.0, '#', line))
            continue
        if line.startswith('#'):
            rows.append((last_t, '#', line))
            continue
        kind, _, rest = line.partition(' ')
        ts, _, rest = rest.partition(' ')
        try:
            t = float(ts)
        except ValueError:
            continue
        if kind == 'S':
            if a.fill and order:
                tt = last_t + every
                while tt < t - every / 2:
                    emit_sample(tt)
                    tt += every
            for part in rest.split(' '):
                k, _, v = part.partition('=')
                if not k:
                    continue
                if k not in state:
                    order.append(k)
                state[k] = v
            emit_sample(t)
            last_t = t
        elif kind in ('N', 'R'):
            cat, _, text = rest.partition(' ')
            if (cats is None or cat in cats) and in_range(t):
                rows.append((t, kind, (cat, text)))

    if a.csv:
        keys = want or order
        w = csv.writer(sys.stdout)
        w.writerow(['time'] + keys)
        for t, kind, p in rows:
            if kind == 'S':
                w.writerow([clock(t)] + [p.get(k, '') for k in keys])
        return
    for t, kind, p in rows:
        if kind == 'S':
            print(clock(t), 'S', ' '.join(f'{k}={v}' for k, v in p.items() if v not in ('', '-')))
        elif kind == 'N':
            print(clock(t), 'N', p[0], p[1])
        elif kind == 'R':
            print(clock(t), 'R', p[0], f'(repeated {p[1]} more times)')
        else:
            print(p)


if __name__ == '__main__':
    main()
