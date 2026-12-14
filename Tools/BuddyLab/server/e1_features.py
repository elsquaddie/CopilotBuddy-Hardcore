"""E1 causal observations. No identities, tactical assignments or outcomes in x."""
from math import isfinite

import a4_data
import a4_trace

UNIT = ('level_delta', 'hp', 'attacking', 'in_reach', 'root', 'stun', 'cast_known', 'casting_ms')
FEATURES = (a4_data.BASE + a4_data.LIVE + a4_trace.VISIBLE
            + ('visible_now', 'attackers_now', 'hp_rate', 'mana_rate', 'rate_known')
            + tuple(f'visible{i}_{name}' for i in range(3) for name in UNIT))
OBSERVATIONS = frozenset(('start', 'frame', 'critical', 'progress', 'withdrawal'))


def prefix(frames, at):
    """Keep one observation per time. Never sample the consequence of a decision at the landmark."""
    by_time = {}
    for frame in frames:
        ms = frame['ms']
        if ms > at or ms == at and frame['event'] in ('intent', 'sent', 'withdrawal'):
            break
        if frame['event'] in OBSERVATIONS and (ms > 0 or frame['event'] == 'start'):
            by_time[ms] = frame
    return list(by_time.values())


def motion(unit, prior, now):
    for frame in reversed(prior):
        elapsed = (now - frame['ms']) / 1000
        if elapsed > 2.25:
            break
        for old in filter(a4_trace.eligible, frame['enemies']):
            if old['id'] == unit['id']:
                return 1, (unit['distance'] - old['distance']) / elapsed
    return 0, 0


def attributes(unit, level):
    cast = unit['casting_ms']
    return (unit['level'] - level, unit['hp'], unit['attacking'], unit['in_reach'],
            unit['root'], unit['stun'], int(cast is not None), cast or 0)


def threats(prefix_frames, level):
    now = prefix_frames[-1]
    units = sorted(filter(a4_trace.eligible, now['enemies']), key=lambda e: e['distance'])
    movement, context = [], []
    for unit in units[:3]:
        movement.extend((1, unit['distance'], *motion(unit, prefix_frames[:-1], now['ms'])))
        context.extend(attributes(unit, level))
    movement.extend([0] * (len(a4_trace.VISIBLE) - len(movement)))
    context.extend([0] * (3 * len(UNIT) - len(context)))
    return movement, [len(units), sum(e['attacking'] for e in units)], context


def rates(frames, hp, mana):
    now = frames[-1]['ms']
    old = next((row for row in frames if now - 1000 <= row['ms'] < now), None)
    if old is None:
        return [0, 0, 0]
    span = (now - old['ms']) / 1000
    return [(hp - old['hp'] / old['max_hp']) / span,
            (mana - old['mana'] / max(1, old['max_mana'])) / span, 1]


def observe(start, frames, at):
    views = prefix(frames, at)
    base = a4_data.features(a4_trace.trace_start(start, views))
    result = a4_trace.trajectory(base, start, views, at)
    if result is None:
        return None
    dynamic, rule = result
    movement, totals, context = threats(views, start['level'])
    live = dynamic[len(base):-len(a4_trace.VISIBLE)]
    trend = rates(views, live[1], live[2])
    x = tuple(base + live + movement + totals + trend + context)
    if len(x) != len(FEATURES) or not all(map(isfinite, x)):
        raise ValueError('Invalid feature vector')
    return x, rule
