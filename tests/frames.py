"""Summary of a VL_SKIA_FRAME_LOG csv: python3 tests/frames.py frames.csv [more.csv ...]"""
import csv, statistics as st, sys

def num(r, k):
    v = r.get(k, '')
    return float(v) if v not in ('', 'NaN') else None

for path in sys.argv[1:]:
    rows = list(csv.DictReader(l for l in open(path) if not l.startswith('#')))
    n = len(rows)
    if n < 2:
        print(f'== {path}: {n} frames, too short for a summary')
        continue
    dur = num(rows[-1], 'start') / 1000
    iv = [num(r, 'interval') for r in rows[1:]]
    steady = rows[10:] or rows  # a short log: all frames
    fps = f'{(n - 1) / dur:.2f} fps' if dur > 0 else 'no time'
    print(f'== {path}: {n} frames in {dur:.1f} s = {fps}, interval mean {st.mean(iv):.3f} ms')
    print('  first frames (update/render ms):', [(r['frame'], r['update'], r['render']) for r in rows[:3]])
    print('  intervals >20 ms:', sum(x > 20 for x in iv), ' >33 ms:', sum(x > 33 for x in iv),
          [(i + 1, round(x, 1)) for i, x in enumerate(iv) if x > 20])
    stalls = [(r['frame'], round(num(r, 'start') / 1000, 1), r['update'], r['render']) for r in steady if num(r, 'render') > 10 or num(r, 'update') > 12]
    print('  long frames after start-up (frame, s, update, render):', stalls)
    if 'pump' in rows[0]:  # where a frame over 5 ms spent its time (logs since 2026-11-29)
        print('  frames over 5 ms (frame, s, update, pump, pacing, drawable, layer, flush, present):',
              [(r['frame'], round(num(r, 'start') / 1000, 1), r['update'], r['pump'], r['pacing'], r['drawable'], r['layer'], r['flush'], r['present'])
               for r in steady if num(r, 'update') > 5])
    pi = [(r['frame'], num(r, 'presentedInterval')) for r in steady if num(r, 'presentedInterval') is not None]
    print('  shown twice (a vsync late):', [f for f, x in pi if 20 < x < 40], ' gaps >40 ms:', [(f, x) for f, x in pi if x >= 40])
    print('  skipped:', sum(r['paced'] == '2' for r in rows), ' drawable waits >1 ms:', sum(num(r, 'drawable') > 1 for r in rows[1:]))
    lat = [num(r, 'latency') for r in steady if num(r, 'latency') is not None]
    if lat:  # Linux has no presentation times
        print(f'  latency mean {st.mean(lat):.1f} p99 {sorted(lat)[int(.99*len(lat))]:.1f} max {max(lat):.1f} ms')
    for k in ('update', 'render', 'present'):
        v = [num(r, k) for r in steady]
        print(f'  {k} mean {st.mean(v):.2f} p99 {sorted(v)[int(.99*len(v))]:.2f} max {max(v):.2f} ms')
    print('  GC gen0/1/2 during run:', [int(rows[-1][g]) - int(rows[0][g]) for g in ('gc0', 'gc1', 'gc2')])
