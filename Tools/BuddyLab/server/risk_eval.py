"""Score forecasts separately before contact and at the first critical decision."""
import argparse
from collections import Counter
import json
import math
from pathlib import Path

from field_study import eligible
from mass_compare import load

ARMS = ('usual', 'active_control', 'stand')
EVENTS = ('risk_usual', 'risk_control', 'risk_stand')


def records(folder):
    with (folder / 'events.jsonl').open('rb') as stream:
        for line in stream:
            if not line.endswith(b'\n'):
                break
            yield json.loads(line)


def prediction_events(folder, mid, model):
    slots = {}
    prefix = model + ('_mid_' if mid else '_')
    tags = {prefix + name: 'risk_' + name for name in ('usual', 'control', 'stand', 'shadow')}
    for event in records(folder):
        kind, serial, guid = event['event'], event['id'], event['guid']
        if kind == 'mass_begin':
            slots[guid] = (serial, False)
        elif kind == 'mass_end':
            slots.pop(guid, None)
        elif kind == 'mass_field_critical' and slots.get(guid) == (serial, False):
            slots[guid] = (serial, True)
        elif kind in tags:
            if slots.get(guid) != (serial, mid):
                raise ValueError(f'Wrong battle or prediction stage for {serial}')
            event['event'] = tags[kind]
            yield event


def forecasts(folder, mid=False, model='risk'):
    estimates, advice = {}, {}
    for event in prediction_events(folder, mid, model):
        collect(event, estimates, advice)
    if estimates.keys() != advice.keys():
        raise ValueError('Incomplete risk event group')
    return estimates, advice


def collect(event, estimates, advice):
    serial, kind = event['id'], event['event']
    if kind == 'risk_shadow':
        if serial in advice or set(estimates.get(serial, {})) != set(ARMS):
            raise ValueError(f'Invalid set of forecasts for {serial}')
        advice[serial] = event['before'], event['after']
        return
    arm = ARMS[EVENTS.index(kind)]
    if arm in estimates.setdefault(serial, {}):
        raise ValueError(f'Duplicate prediction {serial} {arm}')
    estimates[serial][arm] = event['before'] / 1e6, event['after'] / 1e6


def upper_bound(failures, n):
    """One-sided Wilson 95% upper estimate, descriptive for correlated trials."""
    if not n:
        return None
    z = 1.644854
    rate = failures / n
    margin = z * math.sqrt(rate * (1 - rate) / n + z*z / (4*n*n))
    return round((rate + z*z / (2*n) + margin) / (1 + z*z / n), 6)


def measures(rows):
    if not rows:
        return {'n': 0}
    low = [y for y, p, _ in rows if p < .05]
    return dict(n=len(rows), outcomes=dict(Counter(y for y, _, _ in rows)),
                expected_deaths=round(sum(p for _, p, _ in rows), 3),
                low_risk=len(low), low_deaths=low.count('died'),
                low_upper=upper_bound(low.count('died'), len(low)),
                death_brier=round(sum((p - (y == 'died'))**2 for y, p, _ in rows) / len(rows), 6),
                win_brier=round(sum((p - (y == 'won'))**2 for y, _, p in rows) / len(rows), 6))


def score(folder, mid=False, model='risk'):
    estimates, advice = forecasts(folder, mid, model)
    closed = list(load(folder / 'mass_encounters.jsonl'))
    if mid:
        from field_match import load as snapshots
        expected = {x['serial'] for x in snapshots(folder) if x['event'] == 'critical'
                    and x['deferred_decision']}
        closed = [x for x in closed if x['encounter_id'] in expected]
    rows = eligible(closed)
    groups = {key: [] for key in ARMS}
    for row in rows:
        serial, arm = row['encounter_id'], row['assignment']['tactic']
        if serial not in advice or advice[serial][0] != ARMS.index(arm) + 1:
            raise ValueError(f'Missing or mismatched prediction {serial}')
        groups[arm].append((row['outcome']['status'], *estimates[serial][arm]))
    return dict(run=folder.name, stage='critical' if mid else 'start',
                predictions=len(advice), closed=len(closed),
                unmatched=sum(x['encounter_id'] not in advice for x in closed),
                outcomes=Counter(x['outcome']['status'] for x in closed),
                usable=len(rows), per_arm={k: measures(v) for k, v in groups.items()},
                shadow_suggestions=Counter(a for _, a in advice.values()))


if __name__ == '__main__':
    cli = argparse.ArgumentParser()
    cli.add_argument('run', type=Path)
    cli.add_argument('--critical', action='store_true')
    cli.add_argument('--model', choices=('risk', 'boost'), default='risk')
    args = cli.parse_args()
    print(json.dumps(score(args.run, args.critical, args.model), indent=2))
