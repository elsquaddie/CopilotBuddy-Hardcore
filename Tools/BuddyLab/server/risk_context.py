"""Fit once on the instrumented study, score later native forecasts without refitting on outcomes."""
import argparse
from collections import Counter
from dataclasses import replace
from hashlib import sha256
import json

import numpy as np

import field_match
from mass_compare import load as encounters
from risk_eval import ARMS, forecasts, upper_bound
from risk_export import forest, network
from risk_fit import arrays, evaluate, fit
from risk_points import read_points
from risk_train import DATA, HERE, candidate

TRAIN = '20261214T062346Z.TEACH521'
OUTPUT = DATA / 'risk-v3'
HEADER = HERE / 'training' / 'DecisionWeights.h'
SIGNALS = ('heal_ready', 'heal_reserve', 'roots_ready', 'stun_ready', 'casts', 'potion_ready',
           'rooted', 'hot', 'incoming', 'outgoing', 'passable', 'clear', 'gain', 'nearby', 'weakest')


def instruments(folder):
    return {(stage, method): forecasts(folder, stage == 'critical', method)
            for stage in ('start', 'critical') for method in ('risk', 'boost')}


def expand(point, snapshot, predictions, arm):
    extra = snapshot.get('context_v1', ())
    if len(extra) != len(SIGNALS) or not np.isfinite(extra).all():
        raise ValueError(f'Incomplete context at {point.serial} / {point.stage}')
    extra = list(extra)
    extra[1] = min(20., extra[1])
    values = [arm == 2, arm == 3, *point.inputs[2:], *extra]
    for method in ('risk', 'boost'):
        by_id, assignment = predictions[point.stage, method]
        if assignment[point.serial][0] != point.arm:
            raise ValueError(f'Wrong assigned tactic at {point.serial}')
        values.extend(by_id[point.serial][ARMS[arm - 1]])
    return replace(point, arm=arm, inputs=tuple(values))


def dataset(folder, exclude=()):
    predictions = instruments(folder)
    snapshots = {(s['serial'], s['event']): s for s in field_match.load(folder)}
    observed, seeds, all_arms, native = [], set(), [], []
    for pt in read_points(folder):
        s = snapshots[pt.serial, pt.stage]
        key = s['slot'], s['cohort'], s['plan_seed']
        if key in exclude:
            continue
        seeds.add(key)
        observed.append(expand(pt, s, predictions, pt.arm))
        if folder.name != TRAIN:
            all_arms.extend(expand(pt, s, predictions, i) for i in (1, 2, 3))
            native.extend(s['context_predictions_v1'])
    if not observed or not np.isfinite(arrays(observed)[0]).all():
        raise ValueError('Missing or nonfinite observations')
    return observed, seeds, all_arms, native


def save(name, report):
    OUTPUT.mkdir(exist_ok=True)
    (OUTPUT / name).write_text(json.dumps(report, indent=2, allow_nan=False) + '\n', encoding='utf8')


def train():
    points, seeds, _, _ = dataset(DATA / TRAIN)
    x, y = arrays(points)
    net = fit(points, 1.5, max_iter=1800)
    # No random extrapolation along dimensions never varied in training.
    net[-1].coefs_[0][net[0].var_ == 0] = 0
    trees = candidate('boost').fit(x, y)
    code = network(net, 'risk_context.py on ' + TRAIN) + forest(trees)
    blob = code.replace('namespace RiskWeights', 'namespace DecisionWeights').encode()
    info = dict(train=TRAIN, sha256=sha256(blob).hexdigest(), signals=SIGNALS,
                teachers=sha256(HEADER.with_name('RiskWeights.h').read_bytes()).hexdigest(),
                rows=len(points), groups=len(seeds), stages=Counter(p.stage for p in points),
                iterations=net[-1].n_iter_, fixed_inputs=np.flatnonzero(net[0].var_ == 0).tolist(),
                sample_sha256=sha256(x.tobytes() + y.tobytes()).hexdigest())
    return points, seeds, net, trees, blob, info


def verify_native(net, trees, all_arms, native):
    x, _ = arrays(all_arms)
    expected = np.column_stack([model.predict_proba(x)[:, [0, 2]] for model in (net, trees)])
    actual = np.asarray(native, dtype=float)
    if expected.shape != actual.shape or not np.allclose(expected, actual, rtol=0, atol=1e-9):
        raise ValueError('Native prediction mismatch')
    return float(np.max(np.abs(actual - expected)))


def distribution(pairs):
    death, win = pairs.T
    return np.column_stack([death, np.maximum(0., 1 - death - win), win])


def summarize(points, probabilities):
    results = evaluate(points, probabilities)
    for stage in ('start', 'critical'):
        low = [p for p, row in zip(points, probabilities) if p.stage == stage and row[0] < .01]
        deaths = sum(p.outcome == 0 for p in low)
        if low:
            results[stage]['below_1pct'] = dict(n=len(low), deaths=deaths, upper95=upper_bound(deaths, len(low)))
    return results


def paired_errors(points, models):
    """Paired Brier differences, resampling whole trials with all tactics together."""
    died = arrays(points)[1] == 0
    errors = {k: (v[:, 0] - died) ** 2 for k, v in models.items()}
    cohorts = [(p.serial // 1000000, (p.serial % 1000000 - 1) // 3) for p in points]
    rng = np.random.default_rng(73)
    result = {}
    for stage in ('start', 'critical'):
        mask = np.array([p.stage == stage for p in points])
        if not mask.any():
            continue
        _, index, size = np.unique(np.array(cohorts)[mask], axis=0, return_inverse=True, return_counts=True)
        draws = rng.integers(len(size), size=(2000, len(size)))
        totals = size[draws].sum(axis=1)
        result[stage] = {}
        for name, ref in (('mlp', 'old_mlp'), ('boost', 'old_boost'), ('blend', 'old_boost')):
            delta = errors[name][mask] - errors[ref][mask]
            samples = np.bincount(index, weights=delta)[draws].sum(axis=1) / totals
            result[stage][name] = dict(reference=ref, delta=float(delta.mean()),
                                       interval=np.quantile(samples, [.025, .975]).tolist())
    return result


def without_signals(points):
    return [replace(p, inputs=p.inputs[:18] + p.inputs[-4:]) for p in points]


def ablation(training, test):
    """Control for retraining on more recent battles with the same two teachers."""
    train_base, test_base = without_signals(training), without_signals(test)
    x, _ = arrays(test_base)
    controls = {'mlp': fit(train_base, 1.5, max_iter=1800), 'boost': candidate('boost').fit(*arrays(train_base))}
    return {k: evaluate(test_base, v.predict_proba(x)) for k, v in controls.items()}


def segments(training, test, x):
    seen = set().union(*(p.entries for p in training))
    heroes = {p.guid for p in training}
    critical = x[:, 2] == 1
    return dict(all=np.ones(len(test), dtype=bool),
                unseen_npcs=np.array([p.entries.isdisjoint(seen) for p in test]),
                new_hero=np.array([p.guid not in heroes for p in test]),
                no_exit=x[:, 29] == 0, instant=critical & (x[:, 12] <= .1),
                later=critical & (x[:, 12] > .1), multiple=x[:, 7] > 1,
                **{name: np.array([p.arm == i for p in test]) for i, name in enumerate(ARMS, 1)})


def outcomes(folder):
    counts = {arm: Counter() for arm in ARMS}
    for row in encounters(folder / 'mass_encounters.jsonl'):
        outcome = row['outcome']
        counts[row['assignment']['tactic']][outcome.get('reason') or outcome['status']] += 1
    return counts


def audit(folder):
    training, seeds, net, trees, blob, info = train()
    manifest = json.loads((OUTPUT / 'selection.json').read_text(encoding='utf8'))
    if (folder.name <= TRAIN or HEADER.read_bytes() != blob
            or any(manifest[k] != info[k] for k in ('sha256', 'teachers', 'sample_sha256'))):
        raise ValueError('Use a later study and frozen native weights')
    test, groups, arms, native = dataset(folder, seeds)
    error = verify_native(net, trees, arms, native)
    x, _ = arrays(test)
    assigned = np.asarray(native).reshape(len(test), 3, 4)[np.arange(len(test)), [p.arm - 1 for p in test]]
    models = dict(old_mlp=distribution(x[:, -4:-2]), old_boost=distribution(x[:, -2:]),
                  mlp=distribution(assigned[:, :2]), boost=distribution(assigned[:, 2:]))
    models['blend'] = .5 * models['old_boost'] + .25 * (models['mlp'] + models['boost'])
    results = {}
    for label, mask in segments(training, test, x).items():
        subset = [p for p, keep in zip(test, mask) if keep]
        results[label] = {k: summarize(subset, v[mask]) for k, v in models.items()} if subset else {}
    return dict(holdout=folder.name, weights=info['sha256'], groups=len(groups),
                excluded_rows=len(read_points(folder)) - len(test), parity_max=error,
                predictions=len(arms) * 4, metrics=results, paired=paired_errors(test, models),
                without_signals=ablation(training, test), raw=outcomes(folder))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=('fit', 'audit'))
    parser.add_argument('run', nargs='?')
    args = parser.parse_args()
    if (args.action == 'audit') != bool(args.run):
        parser.error('Only audit requires a later study name')
    if args.action == 'fit':
        *_, blob, info = train()
        HEADER.write_bytes(blob)
        save('selection.json', info)
        print(info)
    else:
        report = audit(DATA / args.run)
        save(args.run + '.json', report)
        print(report['predictions'], report['parity_max'])
        for name, metrics in report['metrics']['all'].items():
            print(name, {k: (v['n'], round(v['brier'], 5), round(v['logloss'], 5)) for k, v in metrics.items()})


if __name__ == '__main__':
    main()
