"""Compare matched equal-level tactics and estimate stand-ground risk on unseen primary NPCs."""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path


ARMS = ('usual', 'active_control', 'stand')
OUTCOMES = ('won', 'died', 'escaped')


def load(path):
    seen = set()
    with path.open('rb') as stream:
        for line in stream:
            if not line.endswith(b'\n'):
                break
            row = json.loads(line)
            key = row['run'], row['encounter_id']
            if key in seen:
                raise ValueError(f'Duplicate encounter {key}')
            seen.add(key)
            yield row


def prepared(row):
    if row['assignment']['planned_composition'] not in ('elite', 'elite_caster'):
        return True
    elite = row['features'].get('elite', {})
    enemies = elite.get('opponents', [])
    if len(enemies) != 1 or enemies[0].get('rank') != 1 or enemies[0].get('level') != row['assignment']['level']:
        return False
    before = row['evidence'].get('elite_supplies', {}).get('before_pull', [])
    ready = [s for s in before if s['event'] == 'elite_supply_ready']
    if not ready or not ready[-1].get('potion_count') or ready[-1].get('buff_groups') != 4:
        return False
    active = {s['observed_aura'] for s in before if s['event'] == 'elite_supply_active'}
    spells = {s['spell'] for s in elite.get('active_auras', []) if s['remaining_ms'] >= 30000}
    return len(active) == 4 and active <= spells


def match_key(row):
    assignment = row['assignment']
    enemies = row['features']['initial_opponents'] + row['evidence']['reinforcements']
    if not enemies or any(x['level'] != assignment['level'] for x in enemies):
        return None
    layout = assignment['planned_composition']
    if layout == 'reinforcement' and not row['evidence']['reinforcements']:
        return None
    if assignment.get('cohort') is None:
        return None
    return (row['run'], row['slot'], assignment['cohort'], assignment['level'], assignment['build'],
            layout, tuple((x['template'], x['level']) for x in enemies))


def matched(rows):
    groups = defaultdict(list)
    for row in rows:
        key = match_key(row)
        if key is not None:
            groups[key].append(row)
    for key, group in groups.items():
        arms = {r['assignment']['tactic']: r['outcome']['status'] for r in group}
        if len(group) == len(ARMS) and set(arms) == set(ARMS):
            yield key[-2], arms


def counts(series):
    totals = Counter(series)
    return {s: totals[s] for s in OUTCOMES}


def risk_examples(rows):
    # Only pre-pull data. Do not use actual reinforcements, spells or ending HP.
    for row in rows:
        if row['assignment']['planned_composition'] in ('elite', 'elite_caster'):
            continue
        if row['assignment']['tactic'] != 'stand' or row['outcome']['status'] not in ('won', 'died'):
            continue
        enemies = row['features']['initial_opponents']
        if enemies and all(n['level'] == row['features']['level'] for n in enemies):
            yield tuple(n['template'] for n in enemies), int(row['outcome']['status'] == 'died')


def risk_baseline(rows):
    """Five-fold Brier scores. Exclude held-out primaries from every training opponent slot."""
    samples = list(risk_examples(rows))
    errors = Counter()
    sizes = []
    for fold in range(5):
        test = [(ids, y) for ids, y in samples if ids[0] % 5 == fold]
        held = {ids[0] for ids, _ in test}
        train = [(ids, y) for ids, y in samples if held.isdisjoint(ids)]
        if not train or not test:
            return None
        sizes.append(len(test))
        mean = sum(y for _, y in train) / len(train)
        deaths = Counter(len(ids) for ids, y in train if y)
        totals = Counter(len(ids) for ids, _ in train)
        for ids, y in test:
            size = len(ids)
            estimate = (deaths[size] + 2 * mean) / (totals[size] + 2)
            errors['constant'] += (mean - y) ** 2
            errors['by_initial_count'] += (estimate - y) ** 2
    return {'fold_sizes': sizes, 'primary_templates': len({ids[0] for ids, _ in samples}),
            'brier': {k: round(v / len(samples), 4) for k, v in errors.items()}}


def compare(rows):
    eligible = [r for r in rows if r['quality']['usable_for_binary_win']]
    usable = [r for r in eligible if prepared(r)]
    groups = defaultdict(list)
    for layout, arms in matched(usable):
        groups[layout].append(arms)
    tables = {}
    for layout, group in sorted(groups.items()):
        tables[layout] = {arm: counts(g[arm] for g in group) for arm in ARMS}
        tables[layout]['stand_when_usual_escaped'] = counts(g['stand'] for g in group if g['usual'] == 'escaped')
    return {'closed': len(rows), 'usable': len(usable), 'elite_preparation_unverified': len(eligible) - len(usable),
            'observed': counts(r['outcome']['status'] for r in usable),
            'triplets': sum(map(len, groups.values())), 'matched': tables, 'stand_risk': risk_baseline(usable)}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run', type=Path, help='Directory containing mass_encounters.jsonl')
    args = parser.parse_args()
    print(json.dumps(compare(list(load(args.run / 'mass_encounters.jsonl'))), indent=2))
