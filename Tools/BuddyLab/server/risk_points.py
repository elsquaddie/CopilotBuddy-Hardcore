"""Observed decision times in the deferred protocol. No future opponents as features."""
from dataclasses import dataclass
from math import dist

from field_match import load as snapshots
from field_study import eligible
from mass_compare import load
from risk_eval import ARMS

OUTCOMES = ("died", "escaped", "won")


@dataclass(frozen=True)
class Point:
    run: str
    serial: int
    guid: int
    entries: frozenset
    arm: int
    stage: str
    inputs: tuple
    outcome: int


def live_enemies(snapshot):
    return [mob for mob in snapshot['opponents'] if not mob['killed']
            and mob.get('resources', [0])[0] > 0]


def features(snapshot, arm):
    mobs = live_enemies(snapshot)
    if arm not in (1, 2, 3) or not 1 <= len(mobs) <= 3:
        raise ValueError('Invalid tactic or number of opponents')
    hp, maximum, mana, cap = snapshot['resources'][:4]
    enemy_hp = sum(m['resources'][0] for m in mobs)
    enemy_max = sum(m['resources'][1] for m in mobs)
    nearest = min(dist(snapshot['position'][:3], m['position'][:3]) for m in mobs) / 100
    form, level = snapshot['form'], snapshot['level']
    mid = snapshot['event'] == 'critical'
    return (arm == 2, arm == 3, mid, level, hp / maximum, mana / max(1, cap), maximum,
            len(mobs), max(m['level'] for m in mobs) - level, enemy_hp / enemy_max,
            enemy_hp / maximum, min(40, nearest), min(30, snapshot['elapsed_ms'] / 1000) if mid else 0,
            form == 1, form == 3, form == 5, sum(m['los'] for m in mobs), snapshot['combat_state'][4])


def point(run, row, snap):
    arm = ARMS.index(row['assignment']['tactic']) + 1
    if (snap['guid'] != row['player_guid'] or snap['arm'] != arm or snap['mismatch']
            or snap['level'] != row['features']['level'] or not snap['deferred_decision']):
        raise ValueError(f"Snapshot mismatch in {run} #{snap['serial']}")
    entries = frozenset(m['entry'] for m in live_enemies(snap))
    return Point(run, snap['serial'], snap['guid'], entries, arm, snap['event'],
                 features(snap, arm), OUTCOMES.index(row['outcome']['status']))


def read_points(folder):
    rows = eligible(list(load(folder / 'mass_encounters.jsonl')))
    by_id = {r['encounter_id']: r for r in rows}
    points = [point(folder.name, by_id[s['serial']], s) for s in snapshots(folder)
              if s['event'] != 'rejected' and s['serial'] in by_id]
    if len(rows) != len(by_id) or sum(p.stage == 'start' for p in points) != len(rows):
        raise ValueError(f'Incomplete or duplicate starts in {folder}')
    return points
