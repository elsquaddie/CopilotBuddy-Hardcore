"""The v2 timeline is combat-relative. Preparation time stays outside this clock."""
from collections import defaultdict
from math import dist
import json

VISIBLE = tuple(f'visible{i}_{key}' for i in range(3)
                for key in ('present', 'yards', 'speed_known', 'radial_yards_per_s'))
PLANS = ('standard', 'split', 'rejuvenate', 'regrow', 'both', 'split_hot', 'legacy')


def verified(e, row, run):
    if (e['schema_version'] != 2 or e['run'] != run or int(e['player_guid']) != row['player_guid']
            or e['slot'] != row['slot'] or e['ms'] < 0):
        raise ValueError('Wrong version, run, hero, slot or time in v2 trace')


def trace_views(folder, rows):
    zones, trace = {}, defaultdict(list)
    paths = sorted(folder.glob('trace-*.jsonl'))
    for path in paths:
        with path.open('rb') as stream:
            for line in stream:
                e = json.loads(line)
                serial = int(e['encounter_id'])
                if serial not in rows:
                    continue
                verified(e, rows[serial], folder.name)
                if e['event'] == 'start':
                    zones[serial] = e.get('zone_id')
                if e['event'] in ('start', 'frame', 'critical', 'progress', 'withdrawal'):
                    trace[serial].append(e)
    if paths and zones.keys() != rows.keys():
        raise ValueError('Unmatched v2 starts')
    return zones, trace


def eligible(unit):
    return unit.get('los') and unit.get('visible') and unit['hp'] > 0 and unit.get('distance') is not None


def visible(rows, at):
    """No minimum over hidden units. Compare a unit only with its own preceding observation."""
    known, previous = {}, {}
    for row in rows:
        if not 0 <= at - row['ms'] <= 2250:
            continue
        known = {}
        for unit in filter(eligible, row['enemies']):
            uid, yards = unit['id'], unit['distance']
            then, before = previous.get(uid, (row['ms'], yards))
            elapsed = (row['ms'] - then) / 1000
            speed = (yards - before) / elapsed if elapsed else 0
            known[uid] = (yards, bool(elapsed), speed)
            previous[uid] = row['ms'], yards
    values = [v for triple in sorted(known.values())[:3] for v in (1, *triple)]
    return values + [0] * (len(VISIBLE) - len(values))


def trace_start(start, trace):
    if not trace or trace[0]['event'] != 'start':
        raise ValueError('Missing initial trace')
    live = [e for e in trace[0]['enemies'] if e['planned']]
    opponents = [e for e in start['opponents'] if 'resources' in e]
    allowed = []
    for e, observed in zip(opponents, live, strict=True):
        if e['entry'] != observed['entry']:
            raise ValueError('Opponent mismatch at start')
        if eligible(observed):
            allowed.append(e)
    return dict(start, opponents=allowed)


def trajectory(base, start, rows, at):
    latest = next((r for r in reversed(rows) if r['ms'] <= at), None)
    if not latest or at - latest['ms'] > 500 or not latest['hp']:
        return None
    hp = latest['hp'] / latest['max_hp']
    mana = latest['mana'] / max(1, latest['max_mana'])
    moved = dist(latest['pos'], [v / 100 for v in start['position'][:3]])
    fleeing = bool(latest['withdrawal'])
    x = base + [at - latest['ms'], hp, mana, latest['form'], hp - base[1], mana - base[2],
                moved, int(fleeing)] + visible(rows, at)
    return x, (hp <= .35, fleeing)


def trace_times(base, start, end, critical, rows, missing):
    for stage in ('fight_3s', 'critical_3s'):
        if stage == 'critical_3s' and not critical:
            missing[stage]['no_critical'] += 1
            continue
        at = 3000 + (critical['elapsed_ms'] if stage == 'critical_3s' else 0)
        result = trajectory(base, start, rows, at) if end > at else None
        if result is None:
            missing[stage]['ended' if end <= at else 'missing_or_stale'] += 1
            continue
        yield stage, *result
