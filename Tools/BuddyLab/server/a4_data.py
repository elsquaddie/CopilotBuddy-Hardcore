"""Causal views and grouping for offline local experiments. No inference in the game loop."""
from collections import Counter, defaultdict
from dataclasses import dataclass
from hashlib import sha256
from itertools import combinations
from math import dist
import json

from a4_trace import PLANS, trace_start, trace_times, trace_views
import field_match
import pursuit
from mass_compare import load
from risk_eval import records

TARGETS = ('died', 'won', 'escaped', 'extra_attacker', 'no_separation', 'timeout')
STAGES = ('start', 'fight_3s', 'critical_3s')
BASE = ('level', 'hp', 'mana', 'form', 'visible') + tuple(
    f'enemy{i}_{key}' for i in range(3) for key in ('level_delta', 'hp', 'yards'))
LIVE = ('age_ms', 'hp_now', 'mana_now', 'form_now', 'hp_delta', 'mana_delta', 'moved_yards', 'withdrawal')


@dataclass(frozen=True)
class Link:
    key: str
    hero: int
    slot: int
    seed: int
    point: tuple
    pair: tuple
    replay: str = ''
    zone: int = 0
    actual_zone: int = 0

    def keys(self):
        yield 'hero', self.hero
        yield 'slot', self.slot
        yield 'seed', self.seed
        yield 'point', self.point
        if len(self.pair) > 1:
            yield 'pair', self.pair
        if self.replay:
            yield 'replay', self.replay
        if self.zone:
            yield 'zone', self.zone
        if self.actual_zone:
            yield 'zone', self.actual_zone


def audit_split(links, groups):
    seen = {}
    for row in links:
        for key in row.keys():
            if seen.setdefault(key, groups[row.key]) != groups[row.key]:
                raise ValueError(f'Holdout overlap: {key}')
    for a, b in combinations({s.point for s in links}, 2):
        if a[0] == b[0] and dist(a[1:], b[1:]) <= 1500 and seen['point', a] != seen['point', b]:
            raise ValueError('Geographic overlap')


def components(links):
    owner, parent = {}, {s.key: s.key for s in links}
    if len(parent) != len(links):
        raise ValueError('Duplicate episode')

    def find(i):
        while i != parent[i]:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i

    def join(a, b):
        x, y = sorted((find(a), find(b)))
        parent[y] = x

    for row in links:
        for key in row.keys():
            join(row.key, owner.setdefault(key, row.key))
    for a, b in combinations({s.point for s in links}, 2):
        if a[0] == b[0] and dist(a[1:], b[1:]) <= 1500:
            join(owner['point', a], owner['point', b])
    groups = {key: find(key) for key in parent}
    if len(set(groups.values())) < 2:
        raise ValueError('Need another independent area, hero and plan')
    audit_split(links, groups)
    return groups


def label(outcome):
    code = outcome.get('reason') or outcome['status']
    return code if code in TARGETS else None


def landmark(seq, origin, end, at=3000):
    """Time relative to encounter start. No look-ahead, including skipped ticks."""
    frame = next((s for s in reversed(seq) if origin + s.ms <= at), None)
    if end <= at or frame is None:
        return None
    age = at - origin - frame.ms
    return (frame, age) if age <= 2250 else None


def features(start):
    hp, maximum, mana, cap = start['resources'][:4]
    visible = []
    for mob in start['opponents']:
        if not mob.get('los') or mob['killed']:
            continue
        yards = dist(start['position'][:3], mob['position'][:3]) / 100
        health, full = mob['resources'][:2]
        visible.append((yards, mob['level'] - start['level'], health / full))
    vector = [start['level'], hp / maximum, mana / max(1, cap), start['form'], len(visible)]
    for yards, delta, fraction in sorted(visible):
        vector.extend([delta, fraction, yards])
    return vector + [0] * (len(BASE) - len(vector))


def demonstration(episode, ms, observations, action, source):
    if not action:
        return None
    return dict(schema=1, episode=episode, ms=ms, source=source, x=observations, action=action)


@dataclass(frozen=True)
class Sample:
    key: str
    group: str
    pair: tuple
    tactic: str
    composition: str
    target: str
    rule: tuple
    x: list


def dynamic(base, frame, age, event, start):
    mana = event['mana'] / max(event['max_mana'], 1)
    position = [event[k] for k in ('x', 'y', 'z')]
    moved = dist(position, [v / 100 for v in start['position'][:3]])
    return base + [age, frame.hp, mana, event['form'], frame.hp - base[1], mana - base[2],
                   moved, int(frame.moving_away)]


def times(start, end, critical, seq, events, missing, trace):
    base = features(trace_start(start, trace) if trace else start)
    yield 'start', base, (base[1] <= .35, False)
    if trace:
        yield from trace_times(base, start, end, critical, trace, missing)
        return
    for stage in STAGES[1:]:
        if critical is None or not seq:
            missing[stage]['no_trace'] += 1
            continue
        origin = critical['elapsed_ms']
        at = 3000 if stage == 'fight_3s' else origin + 3000
        observation = landmark(seq, origin, end, at)
        if observation is None:
            missing[stage]['ended' if end <= at else 'missing_or_stale'] += 1
            continue
        frame, age = observation
        event = events[frame.ms]
        yield stage, dynamic(base, frame, age, event, start), (frame.hp <= .35, frame.moving_away)


def archive(folder):
    paths = [folder / name for name in ('mass_encounters.jsonl', 'events.jsonl', 'field-trials', 'profiles.json')]
    paths.extend(sorted(folder.glob('field-match-*.jsonl')))
    paths.extend(sorted(folder.glob('trace-*.jsonl')))
    hashes = {}
    for path in paths:
        blob = path.read_bytes()
        if path.suffix == '.jsonl' and not blob.endswith(b'\n'):
            raise ValueError(f'Empty or incomplete {path.name}')
        hashes[path.name] = sha256(blob).hexdigest()
    return hashes


def inputs(folder):
    rows = {s['encounter_id']: s for s in load(folder / 'mass_encounters.jsonl')}
    starts = {(r['serial'], r['event']): r for r in field_match.load(folder) if r['event'] != 'rejected'}
    replay, plans, events = {}, {}, defaultdict(dict)
    for e in records(folder):
        if e['event'] == 'a3_assignment':
            plans[e['id']] = PLANS[e['before']]
        if e['event'] == 'field_replay':
            replay[e['before']] = str(e['id'])
        if e['event'] == 'pursuit_gap':
            events[e['id']][e['before']] = e
    use_legacy = events and not any(folder.glob('trace-*.jsonl'))
    seq = {r[0]: r[-1] for r in pursuit.read(folder)} if use_legacy else {}
    return rows, starts, replay, events, seq, plans


def links_for(rows, starts, replay, zones, profiles):
    for serial, row in rows.items():
        start = starts[serial, 'start']
        if start['guid'] != row['player_guid'] or start['mismatch'] or start['elapsed_ms'] != 0:
            raise ValueError(f'Invalid or mismatched start {serial}')
        profile = profiles[start['slot'] - 1]
        if profile['level'] != start['level']:
            raise ValueError('Profile mismatch')
        point = (start['map'], *(x / 100 for x in start['position'][:2]))
        pair = tuple(sorted(o['entry'] for o in start['opponents']))
        yield Link(str(serial), start['guid'], start['slot'], start['plan_seed'], point, pair,
                   replay.get(serial, ''), profile['zone'], zones.get(serial, 0))


def dataset(folder):
    hashes = archive(folder)
    rows, snapshots, replay, events, seq, plans = inputs(folder)
    profiles = json.loads((folder / 'profiles.json').read_bytes())
    zones, trace = trace_views(folder, rows)
    links = list(links_for(rows, snapshots, replay, zones, profiles))
    groups = components(links)
    missing = {s: Counter() for s in STAGES}
    samples = defaultdict(list)
    for link in links:
        serial = int(link.key)
        row = rows[serial]
        outcome = row['outcome']
        target = label(outcome)
        if target is None or row['quality']['issues']:
            for stage in STAGES:
                missing[stage]['issues' if target else outcome.get('reason') or outcome['status']] += 1
            continue
        a = row['assignment']
        tactic = a['tactic'] + ('/' + plans[serial] if serial in plans else '')
        for stage, x, rule in times(snapshots[serial, 'start'], outcome['elapsed_game_ms'],
                                    snapshots.get((serial, 'critical')), seq.get(serial), events[serial], missing, trace.get(serial)):
            samples[stage].append(Sample(link.key, groups[link.key], link.pair, tactic,
                                         a['planned_composition'], target, rule, x))
    return samples, dict(sha256=hashes, split=groups, links=[vars(s) for s in links], missing=missing)
