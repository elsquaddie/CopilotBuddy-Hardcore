"""Measure post-decision pressure in closed training runs and check archived quest returns separately."""
import argparse
from collections import Counter, defaultdict
from hashlib import sha256
import json
from pathlib import Path

from a1_trace import signals, timeline, records, verify

ACTIONS = {1: 'withdraw', 2: 'probe', 3: 'finish', 4: 'press', 5: 'isolate'}
HORIZONS = (0, 1000, 3000, 6000, 10000, 30000)


def sample(trace, moment):
    if moment > trace[-1]['ms']:
        return 'ended'
    frame = next((f for f in reversed(trace) if f['ms'] <= moment), None)
    if frame is None or moment - frame['ms'] > 250:
        return 'unknown'
    enemies = [e for e in frame['enemies'] if e['attacking']]
    return dict(ms=frame['ms'], hp=frame['hp'], maximum=frame['max_hp'], mana=frame['mana'],
                form=frame['form'], count=len(enemies), in_reach=sum(e['in_reach'] for e in enemies),
                nearest=min((e['distance'] for e in enemies), default=None))


def episode(key, trace, events):
    end = events[-1]
    verify(trace, dict(elapsed_game_ms=end['after'], server_code=end['before']))
    stamp, = [e for e in events if e['event'] == 'b_assignment']
    if stamp['id'] != key[0] or end['id'] != key[0]:
        raise ValueError('Unmatched trial')
    counts = Counter(e['event'] for e in events)
    decisions = []
    for e in events:
        if e['event'] != 'b3_choice':
            continue
        decisions.append(dict(choice=ACTIONS[e['before']], ms=e['after'], target=e.get('target_guid'),
                              horizon={t: sample(trace, e['after'] + t) for t in HORIZONS}))
    return dict(serial=key[0], guid=key[1], policy=[stamp['before'], stamp['after']], outcome=end['before'],
                kills=counts['mass_kill'], decisions=decisions, extra=counts['b_extra'],
                reaggro=counts['mass_field_reaggro'], verified_one=counts['b1_single_verified'],
                forms=sorted({f['form'] for f in trace}), start=events[0]['world'], end=end['world'])


def training(folder):
    counts, source = signals(folder)
    frames = timeline(folder)
    if counts['open'] or source.keys() != frames.keys():
        raise ValueError('Incomplete series')
    rows = [episode(k, frames[k], ev) for k, ev in source.items()]
    previous = {}
    for row in sorted(rows, key=lambda r: (r['start'], r['serial'])):
        last = previous.get(row['guid'])
        if last and row['start'] >= last['end']:
            last['next_start_s'] = row['start'] - last['end']
        previous[row['guid']] = row
    supplies = defaultdict(Counter)
    for e in records(folder / 'events.jsonl'):
        if e['event'] in ('elite_supply_effect', 'field_brew_created', 'field_craft_equipped', 'field_heal_observed',
                          'potion', 'field_rotation_interrupt_confirmed', 'druid_aura', 'grasp_root', 'field_action_active'):
            supplies[e['event']][e['id']] += 1
    totals = Counter()
    for r in rows:
        totals['full_wins'] += r['outcome'] == 1
        totals['partial_kills'] += r['kills'] if r['outcome'] != 1 else 0
        totals['isolated_with_exit'] += bool(r['verified_one'] and r['outcome'] == 3)
        totals['exit'] += r['outcome'] == 3
        totals['exit_then_same_hero_training'] += r['outcome'] == 3 and 'next_start_s' in r
    return dict(run=folder.name, totals=totals, supplies=supplies, rows=rows)


def archived_tasks(path):
    # EscapeWatch in Workshop.h records the active quest and a later status bitmask.
    pending, result = {}, Counter()
    for e in records(path):
        if e.get('class') != 11:
            continue
        key = e['guid'], e['id']
        if e['event'] == 'escape_observation':
            pending[key] = e
        if e['event'] not in ('escape_30s', 'escape_separation_unconfirmed', 'escape_observation_ended'):
            continue
        start = pending.pop(key, None)
        if not start or not start['before'] or start['world'] > e['world']:
            continue
        result[e['event']] += 1
        if e['event'] == 'escape_30s':
            for name, mask in [('alive', 1), ('safe', 2), ('separated', 4), ('reaggro', 8), ('same_task', 32)]:
                result[name] += bool(e['before'] & mask)
    return dict(source='archived_campaign_only', sha256=sha256(path.read_bytes()).hexdigest(), counts=result)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('path', type=Path)
    parser.add_argument('--archived-tasks', action='store_true')
    args = parser.parse_args()
    print(json.dumps(archived_tasks(args.path) if args.archived_tasks else training(args.path)))
