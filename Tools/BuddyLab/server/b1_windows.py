"""Retrospective audit of local B1. A control window never crosses a reapplication."""
import argparse
from collections import Counter, defaultdict
import json
from math import dist
from pathlib import Path

import a1_trace
import a3_pairs
import a3_positions

SLEEP = {2637, 18657, 18658}
END = {'b1_expired', 'b1_broken', 'b1_target_change', 'b1_confirmed'}
SWIPE_MAUL = {779, 780, 769, 9754, 6807, 6808, 6809, 8972}


def windows(events):
    prep = next((e['after'] for e in events if e['event'] == 'a3_contact_request'), 0)
    for i, event in enumerate(events):
        if event['event'] == 'a3_root_confirmed':
            start = event['after'] - prep
            yield event, start, start + event['hostiles'], None
        elif event['event'] == 'b1_confirmed':
            start = event['after']
            stop = next((k for k in range(i + 1, len(events)) if events[k]['event'] in END), len(events))
            limit = start + event['hostiles']
            if stop < len(events):
                limit = min(limit, events[stop]['after'])
            yield event, start, limit, events[i + 1:stop]


def controlled(frame, event):
    enemy = next((u for u in frame['enemies'] if u['planned'] and u['counter'] == event['target_guid']), None)
    if not enemy or not enemy['hp']:
        return None
    return enemy if event['before'] in SLEEP or enemy['root'] else None


def sustained(trace, event, start, stop):
    for frame in trace:
        if frame['ms'] < start:
            continue
        enemy = controlled(frame, event)
        if frame['ms'] >= stop or not enemy:
            break
        yield frame, enemy


def damage(rows):
    amounts = Counter()
    for (a, u), (b, v) in zip(rows, rows[1:]):
        if b['ms'] <= a['ms'] or u['id'] != v['id']:
            continue
        delta = v['damage'] - u['damage']
        if delta < 0:
            raise ValueError('Enemy damage counter regressed')
        location = 'inside' if u['in_reach'] and v['in_reach'] else 'outside'
        if u['in_reach'] != v['in_reach']:
            location = 'crossing'
        amounts['total'] += delta
        amounts[location] += delta
        other = a3_positions.hp_drop(a3_positions.focus(a, u), a3_positions.focus(b, v))
        amounts['decrease_' + location] += other
    return amounts


def describe(trace, window):
    event, start, stop, history = window
    held = list(sustained(trace, event, start, stop))
    free = [f['ms'] for f, u in held if not u['in_reach']]
    return dict(serial=event['id'], counter=event['target_guid'], spell=event['before'],
                effect='sleep' if event['before'] in SLEEP else 'root',
                start_ms=start, limit_ms=stop, samples=len(held), outside_ms=free[0] if free else None,
                first_distance=held[0][1]['distance'] if held else None,
                first_reach=held[0][1]['reach'] if held else None,
                damage=damage(held), area_or_maul=None if history is None else [e['id'] for e in history
                                                 if e['event'] == 'training_cast' and e['id'] in SWIPE_MAUL])


def pull_frames(trace, first):
    additional = changed = False
    for frame in trace:
        for unit in frame['enemies']:
            if unit['id'] != first['id']:
                additional |= bool(unit['attacking'])
            elif frame['ms'] > 0 and unit['hp'] < first['hp']:
                changed = True
    return additional, changed


def verified(count, chosen, kills, additional):
    return bool(count['b1_single_contact'] and count['b1_single_verified'] and chosen in kills
                and not additional and not count['b1_neighbor_joined'])


def hits(events, chosen):
    sent = [e for e in events if e['event'] == 'b1_pull_sent' and e['target_guid'] == chosen]
    if len(sent) != 1:
        return False
    command, = sent
    # Instant casts can notify synchronously, before CastSpell returns.
    return any(e['event'] == 'b1_pull_hit' and e['target_guid'] == chosen
               and e['before'] == command['before'] and 0 <= e['after'] - command['after'] <= 5000
               for e in events)


def pull_evidence(trace, events, chosen, count):
    first = next(e for e in trace[0]['enemies'] if e['counter'] == chosen)
    kills = {e['target_guid'] for e in events if e['event'] == 'mass_kill'}
    end = next((e['after'] for e in events if e['event'] == 'b1_single_verified'), trace[-1]['ms'])
    additional, changed = pull_frames((f for f in trace if f['ms'] <= end), first)
    alone = verified(count, chosen, kills, additional)
    return alone, changed, additional or bool(count['b1_neighbor_joined'])


def resumed_contact(trace, events):
    order = next((e for e in events if e['event'] == 'b3_resume_sent'), None)
    if not order:
        return None
    start = order['after']
    for frame in trace:
        if start <= frame['ms'] <= start + 5000:
            for foe in frame['enemies']:
                if foe['planned'] and foe['counter'] == order['target_guid'] and foe['attacking']:
                    return frame['ms'] - start
    return None


def clearance(point, direction):
    dot = sum(x * y for x, y in zip(point, direction))
    squared = sum(v * v for v in direction)
    fraction = min(1., max(0., dot / max(.01, squared)))
    return dist(point, [fraction * v for v in direction])


def geometry(start, stamp):
    # These are the two measured segment distances before subtracting the
    # neighbor's detection radius or accounting for movement and caster type.
    first, second = (u for u in start['enemies'] if u['planned'])
    a, b = ([u[k] for k in ('dx', 'dy', 'dz')] for u in (first, second))
    selection = [first['counter'], second['counter']].index(stamp['target_guid'])
    return dict(slot=selection, first_distance=first['distance'], second_distance=second['distance'],
                gap_first_minus_second=clearance(b, a) - clearance(a, b),
                moving=bool(first['moving'] or second['moving']),
                both_visible=bool(first['los'] and second['los']))


def policy(events, stamp):
    assigned, = (e for e in events if e['event'] == 'b_assignment')
    if assigned['id'] != stamp['id'] or stamp['before'] != (assigned['before'] & 1):
        raise ValueError('Mismatched positioning assignment')
    return f"{assigned['before']}/{assigned['after']}"


def verify_lure(trace, events):
    count = Counter(e['event'] for e in events)
    stamp, = (e for e in events if e['event'] == 'b1_natural')
    chosen = stamp['target_guid']
    alone, changed, joined = pull_evidence(trace, events, chosen, count)
    sent = bool(count['b1_pull_sent'])
    confirmed = hits(events, chosen)
    return dict(serial=stamp['id'], selection='ray' if stamp['before'] else 'first',
                policy=policy(events, stamp), mirrored=bool(count['b1_mirrored']),
                outcome=a3_pairs.status(events), target=chosen, sent=sent,
                contact=bool(count['b1_single_contact']), joined=joined,
                verified=alone, target_hp_drop=changed, after_request=alone and sent and changed,
                hit=confirmed, isolated=alone and confirmed and changed,
                resume_sent=bool(count['b3_resume_sent']), resume_confirmed=bool(count['b3_resume_confirmed']),
                resume_contact_ms=resumed_contact(trace, events), geometry=geometry(trace[0], stamp))


def summarize(rows):
    damage_keys = ('total', 'inside', 'outside', 'crossing', 'decrease_inside', 'decrease_outside')
    return dict(confirmed=len(rows), sampled=sum(bool(r['samples']) for r in rows),
                beyond=sum(r['outside_ms'] is not None for r in rows),
                windows_with_change={k: sum(bool(r['damage'][k]) for r in rows) for k in damage_keys},
                risky_casts=sum(len(r['area_or_maul']) for r in rows) if rows[0]['area_or_maul'] is not None else None)


def analyze(folder):
    counts, source = a1_trace.signals(folder)
    frames = a1_trace.timeline(folder)
    if not source or counts['open'] or source.keys() != frames.keys():
        raise ValueError('A closed trace archive is required')
    grouped, all_rows, natural = defaultdict(list), [], []
    names = Counter()
    for key, events in source.items():
        trace = frames[key]
        a1_trace.verify(trace, dict(server_code=events[-1]['before'], elapsed_game_ms=events[-1]['after']))
        names.update(e['event'] for e in events if e['event'].startswith('b1_'))
        if any(e['event'] == 'b1_natural' for e in events):
            natural.append(verify_lure(trace, events))
        for window in windows(events):
            row = describe(trace, window)
            grouped[row['effect']].append(row)
            all_rows.append(row)
    return dict(run=folder.name, episodes=counts, events=names, groups={k: summarize(v) for k, v in grouped.items()},
                natural=natural, windows=all_rows)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder', type=Path)
    args = parser.parse_args()
    print(json.dumps(analyze(args.folder), separators=(',', ':')))
