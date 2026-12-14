"""Offline paired evaluation of a pre-pull choice, with no commands sent to a player."""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path

from field_model import fit, forecast, validate
from field_study import checked_trace, eligible, field_events, load


def grouping(row):
    group = row['assignment']
    enemies = tuple((m['template'], m['level'], m['distance_yards'] >= 18)
                    for m in row['features']['initial_opponents'])
    return (row['run'], row['slot'], group['cohort'], group['build'], group['level'],
            group['planned_composition'], enemies)


def matched_choices(rows):
    grouped = defaultdict(list)
    for row in rows:
        arm = row['assignment']['tactic']
        if arm in ('active_control', 'stand') and row['assignment'].get('cohort') is not None:
            grouped[grouping(row)].append(row)
    for group in grouped.values():
        arms = {row['assignment']['tactic']: row for row in group}
        if len(arms) == len(group) == 2:
            yield arms['active_control'], arms['stand']


def prim(row):
    return row['features']['initial_opponents'][0]['template']


def unseen(row, held, players):
    mobs = row['features']['initial_opponents'] + row['evidence']['reinforcements']
    return row['player_guid'] not in players and all(m['template'] not in held for m in mobs)


def held_out(rows, pairs):
    for fold in range(5):
        test = [pair for pair in pairs if prim(pair[0]) % 5 == fold]
        # A secondary caster or later add can also identify a scenario.
        # Exclude them from training, never expose later adds to inference.
        held = {mob['template'] for pair in test for row in pair
                for mob in row['features']['initial_opponents'] + row['evidence']['reinforcements']}
        players = {r['player_guid'] for pair in test for r in pair}
        table = fit([r for r in rows if unseen(r, held, players)])
        for active, stand in test:
            yield active, stand, forecast(table, active)['estimates']


def research_choice(estimates):
    # A research probe only. The thresholds are not live hardcore risk limits.
    hold, active = estimates['stand'], estimates['active_control']
    if min(hold['similar'], active['similar']) < 10:
        return 'abstain'
    if hold['died'] <= .05 and hold['won'] >= active['won'] + .20:
        return 'stand'
    return 'active_control'


def suggest(estimates):
    choice = research_choice(estimates)
    if choice != 'stand':
        return choice
    # A relative advantage in wins cannot offset additional predicted deaths.
    # This is an offline veto, not permission to disable in-fight withdrawal.
    if estimates['stand']['died'] > estimates['active_control']['died']:
        return 'active_control'
    return choice


def choices(rows):
    pairs = list(matched_choices(rows))
    recommendations = Counter()
    switches = defaultdict(Counter)
    rejected = defaultdict(Counter)
    alternatives = defaultdict(Counter)
    for active, stand, estimates in held_out(rows, pairs):
        choice = suggest(estimates)
        recommendations[choice] += 1
        base = active['outcome']['status']
        other = stand['outcome']['status']
        if choice == 'stand':
            switches[base][other] += 1
        elif research_choice(estimates) == 'stand':
            rejected[base][other] += 1
        if base == 'escaped':
            alternatives[active['assignment']['planned_composition']][other] += 1
    return dict(paired=len(pairs), suggestions=recommendations, switches=switches, higher_risk_vetoes=rejected,
                stand_when_control_escaped=alternatives)


def episodes(rows, traces):
    recovery = defaultdict(Counter)
    deaths = defaultdict(Counter)
    for row in rows:
        arm = row['assignment']['tactic']
        trace = checked_trace(row, traces)
        seen = {event['event'] for event in trace}
        if row['outcome']['status'] == 'died':
            deaths[arm][row['assignment']['planned_composition']] += 1
            recovery[arm]['deaths'] += 1
            recovery[arm]['potion_before_death'] += 'potion' in seen
        if 'mass_field_withdrawal' in seen:
            recovery[arm]['started'] += 1
            if 'mass_field_progress' in seen:
                recovery[arm]['displaced'] += 1
            recovery[arm]['reengaged'] += 'mass_field_reaggro' in seen
            recovery[arm][row['outcome']['status']] += 1
    return dict(deaths=deaths, recovery=recovery)


def evaluate(folder):
    if not (folder / 'field-trials').is_file():
        raise ValueError('Requires a field trial run')
    closed = list(load(folder / 'mass_encounters.jsonl'))
    traces = field_events(folder)
    clean = eligible(closed)
    return dict(run=folder.name, closed=len(closed), usable=len(clean),
                statuses=Counter(r['outcome']['status'] for r in closed),
                interrupted=Counter(r['outcome'].get('reason') for r in closed if r['outcome']['status'] == 'interrupted'),
                forecast=validate(clean), **episodes(closed, traces), **choices(clean))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder', type=Path)
    print(json.dumps(evaluate(parser.parse_args().folder), ensure_ascii=False, indent=2))
