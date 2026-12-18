"""Bounded frame audit of the first confirmed root per A3 intervention."""
from collections import defaultdict
import json


def root_window(events):
    start = next((e for e in events if e['event'] == 'a3_root_confirmed'), None)
    if not start:
        return None
    prep = next((e['after'] for e in events if e['event'] == 'a3_contact_request'), 0)
    ms = start['after'] - prep
    return start['target_guid'], ms, ms + start['hostiles']


def first_root(frames, window):
    counter, start, cap = window
    for frame in frames:
        if frame['ms'] < start:
            continue
        root = next((e for e in frame['enemies'] if e['counter'] == counter and e['planned']), None)
        if frame['ms'] >= cap or not root or not root['root'] or not root['hp']:
            return
        yield frame, root


def focus(frame, root):
    return next((e for e in frame['enemies']
                 if e['id'] == frame['victim'] and e['id'] != root['id'] and e['planned']), None)


def hp_drop(before, after):
    if not before or not after or before['id'] != after['id']:
        return 0
    return max(0, before['hp'] - after['hp'])


def focus_damage(held):
    changes = []
    for (a, u), (b, v) in zip(held, held[1:]):
        if u['in_reach'] or v['in_reach'] or a['ms'] >= b['ms']:
            continue
        drop = hp_drop(focus(a, u), focus(b, v))
        if drop:
            changes.append([a['ms'], b['ms'], drop])
    return changes


def cleared(frame, enemy):
    unit = next((u for u in frame['enemies'] if u['id'] == enemy['id']), None)
    return unit and unit['hp'] and not unit['root']


def early_release(frames, held, cap):
    """An observed change, not attribution to damage or an interrupt."""
    if not held:
        return None
    last, enemy = held[-1]
    after = next((f for f in frames if f['ms'] > last['ms']), None)
    if not after or after['ms'] + 500 >= cap or after.get('event') == 'end':
        return None
    return after['ms'] if cleared(after, enemy) else None


def proof(frames, window):
    held = list(first_root(frames, window))
    outside = [(f, root) for f, root in held if not root['in_reach']]
    selected = [f for f, root in outside if focus(f, root)]
    changes = focus_damage(held)
    return dict(start_ms=window[1], released_early_ms=early_release(frames, held, window[2]),
                root_frames=len(held), outside_frames=len(outside),
                other_victim_frames=len(selected), other_hp_drops=changes,
                first_free=outside[0][0]['ms'] if outside else None,
                last_root=held[-1][0]['ms'] if held else None)


def analyze(folder, episodes):
    windows = {k: w for k, events in episodes.items() if (w := root_window(events))}
    if not windows:
        return {}
    frames = defaultdict(list)
    for path in folder.glob('trace-*.jsonl'):
        with path.open('rb') as stream:
            for line in stream:
                row = json.loads(line)
                key = int(row['encounter_id'])
                if key in windows:
                    frames[key].append(row)
    return {k: proof(frames[k], w) for k, w in windows.items()}
