"""Offline probability estimates from pre-pull observations, never live commands."""
from collections import defaultdict
from math import log

from mass_compare import ARMS, OUTCOMES


def observation(row):
    f = row['features']
    hero, mobs = f['hero'], f['initial_opponents']
    # The layout of an unobserved reinforcement and all post-pull events are excluded.
    hp_ratio = sum(m['hp'] for m in mobs) / max(1, hero['hp'])
    ready = hero['mana'] / max(1, hero['max_mana'])
    return (len(mobs), int('elite' in f), min(6, int(2 * hp_ratio)),
            int(row['assignment']['planned_composition'] in ('caster', 'mixed_pair', 'elite_caster')),
            max(m['level'] for m in mobs) - f['level'], int(mobs[0]['distance_yards'] >= 18),
            f['level'] // 5, f['build'], int(ready >= .9))


def prefixes(arm, obs):
    yield arm
    for width in (2, 4, 6, 9):
        yield '/'.join(map(str, (arm, *obs[:width])))


def fit(rows):
    table = defaultdict(lambda: [0] * len(OUTCOMES))
    for row in rows:
        outcome = OUTCOMES.index(row['outcome']['status'])
        for key in prefixes(row['assignment']['tactic'], observation(row)):
            table[key][outcome] += 1
    return dict(table)


def probabilities(table, keys):
    # An unseen state backs off to the parent distribution. Each finer level
    # receives the weight of eight observations from its parent.
    values = [1 / len(OUTCOMES)] * len(OUTCOMES)
    for i, key in enumerate(keys):
        if key not in table:
            break
        counts = table[key]
        weight = 3 if i == 0 else 8
        values = [(n + weight * p) / (sum(counts) + weight) for n, p in zip(counts, values)]
    return values


def score(table, row, detailed):
    arm = row['assignment']['tactic']
    keys = prefixes(arm, observation(row)) if detailed else [arm]
    p = probabilities(table, keys)
    y = OUTCOMES.index(row['outcome']['status'])
    return ((p[1] - int(y == 1)) ** 2, -log(p[y]))


def validate(rows):
    """No test primary appears anywhere in the corresponding training lineups."""
    folds = [[] for _ in range(5)]
    for r in rows:
        folds[r['features']['initial_opponents'][0]['template'] % len(folds)].append(r)
    if not all(folds):
        return None
    metrics = defaultdict(list)
    for test in folds:
        held = {r['features']['initial_opponents'][0]['template'] for r in test}
        training = [r for r in rows if not any(m['template'] in held for m in
                    r['features']['initial_opponents'] + r['evidence']['reinforcements'])]
        table = fit(training)
        if not all(arm in table for arm in ARMS):
            return None
        for row in test:
            for name, detailed in [('arm_only', False), ('state', True)]:
                metrics[name].append(score(table, row, detailed))
    return {name: dict(death_brier=round(sum(b for b, _ in values) / len(values), 5),
                       outcome_log_loss=round(sum(l for _, l in values) / len(values), 5))
            for name, values in metrics.items()}


def forecast(table, row):
    obs = observation(row)
    estimates = {}
    for arm in ARMS:
        keys = list(prefixes(arm, obs))
        support = sum(table.get(keys[2], ()))
        p = probabilities(table, keys)
        estimates[arm] = dict(zip(OUTCOMES, (round(v, 5) for v in p)), similar=support)
    # Only rank tactics backed by data for all three arms. No guessed price of a death.
    supported = all(v['similar'] >= 5 for v in estimates.values())
    return dict(run=row['run'], encounter_id=row['encounter_id'], estimates=estimates,
                lowest_risk=min(ARMS, key=lambda t: estimates[t]['died']) if supported else None,
                most_wins=max(ARMS, key=lambda t: estimates[t]['won']) if supported else None)
