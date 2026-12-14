"""Offline only. Run with a local training directory name. Never update installed weights."""
import argparse
from dataclasses import replace
from collections import Counter, defaultdict
from hashlib import sha256
import json
from pathlib import Path
from time import perf_counter_ns

import joblib
import numpy as np
import sklearn
from threadpoolctl import threadpool_limits

from a4_data import BASE, LIVE, TARGETS, dataset
from a4_trace import VISIBLE
from pursuit import network
from risk_train import DATA, candidate


SEED = 73
OUTPUT = DATA.parent / 'a4'


def rule_rates(rows, labels):
    bins = defaultdict(list)
    for row, y in zip(rows, labels, strict=True):
        bins[row.rule].append(y)
    return {key: float(np.mean(values)) for key, values in bins.items()}


def predict(train, test, target, model_path):
    x, labels = np.asarray([r.x for r in train]), np.array([r.target == target for r in train], int)
    query = np.asarray([r.x for r in test])
    rates, prior = rule_rates(train, labels), float(labels.mean())
    scores = dict(prior=np.full(len(test), prior), rule=np.array([rates.get(r.rule, prior) for r in test]))
    latency = {}
    if len(np.unique(labels)) == 1:
        return scores, latency
    for name, model in [('boost', candidate('boost')), ('mlp', network())]:
        model.fit(x, labels)
        scores[name] = model.predict_proba(query)[:, 1]
        joblib.dump(model, model_path.with_suffix('.' + name + '.joblib'), compress=3)
        latency[name] = inference(model, query)
    return scores, latency


def inference(model, query):
    values = []
    for i in range(32):
        sample = query[[i % len(query)]]
        start = perf_counter_ns()
        model.predict_proba(sample)
        values.append((perf_counter_ns() - start) / 1000)
    return values


def crossfit(rows, target, dest):
    table, timings, folds = defaultdict(dict), defaultdict(list), {}
    for holdout in sorted({r.group for r in rows}):
        train = [r for r in rows if r.group != holdout]
        test = [r for r in rows if r.group == holdout]
        path = dest / holdout
        path.mkdir(parents=True, exist_ok=True)
        if not train:
            raise ValueError('Only one group with eligible observations')
        scores, latency = predict(train, test, target, path / target)
        folds[holdout] = dict(train=len(train), test=len(test), events=sum(r.target == target for r in train),
                              predicted=list(scores))
        for method, estimates in scores.items():
            table[method].update({r.key: float(p) for r, p in zip(test, estimates, strict=True)})
        for method, values in latency.items():
            timings[method].extend(values)
    return table, timings, folds


def diagnostics(y, p):
    bins = []
    for start, stop in zip((0, .01, .05, .2, .5), (.01, .05, .2, .5, 1.01)):
        mask = (p >= start) & (p < stop)
        if mask.any():
            bins.append(dict(lower=start, n=int(mask.sum()), expected=float(p[mask].mean()),
                             observed=float(y[mask].mean())))
    low = {str(t): [int((p < t).sum()), int(y[p < t].sum())] for t in (.01, .05)}
    return dict(n=len(y), events=int(y.sum()), brier=float(np.mean((p - y) ** 2)), bins=bins, low=low)


def sensitivity(delta, ids):
    index = {}
    bins = np.array([index.setdefault(key, len(index)) for key in ids])
    counts, losses = np.bincount(bins), np.bincount(bins, weights=delta)
    if len(counts) < 2:
        return dict(n=len(counts))
    omitted = (delta.sum() - losses) / (len(delta) - counts)
    return dict(n=len(counts), min=float(omitted.min()), max=float(omitted.max()))


def uncertainty(delta, rows):
    ids = [r.group for r in rows]
    _, bins = np.unique(ids, return_inverse=True)
    counts, losses = np.bincount(bins), np.bincount(bins, weights=delta)
    draws = np.random.default_rng(SEED).integers(len(counts), size=(2000, len(counts)))
    differences = losses[draws].sum(axis=1) / counts[draws].sum(axis=1)
    return dict(delta=float(delta.mean()), ci95=np.percentile(differences, [2.5, 97.5]).tolist(),
                omit_area=sensitivity(delta, ids), omit_lineup=sensitivity(delta, [r.pair for r in rows]))


def detail(rows, target, forecasts, times):
    y = np.asarray([r.target == target for r in rows], int)
    p = {k: np.asarray([v[r.key] for r in rows]) for k, v in forecasts.items()}
    stats = {}
    for key, values in p.items():
        stats[key] = diagnostics(y, values)
        stats[key].update(uncertainty((values - y) ** 2 - (p['prior'] - y) ** 2, rows))
        stats[key]['misses_1pct'] = [r.key for r, miss in zip(rows, (values < .01) & y) if miss]
        if key in times:
            stats[key]['us_p50_p95_max'] = np.percentile(times[key], [50, 95, 100]).tolist()
    slices = defaultdict(list)
    for i, row in enumerate(rows):
        level = row.x[0]
        band = '6-9' if level < 10 else '10-19' if level < 20 else '20-30'
        for key in ('level/' + band, 'enemy/' + row.composition, 'arm/' + row.tactic, 'area/' + row.group):
            slices[key].append(i)
    return dict(metrics=stats, slices={k: {name: diagnostics(y[ix], v[ix]) for name, v in p.items()}
                                     for k, ix in slices.items()})


def evaluate(rows, dest):
    summary, forecasts = {}, {}
    for target in TARGETS:
        if not any(row.target == target for row in rows):
            summary[target] = {'unavailable': 'no events'}
            continue
        pred, timings, folds = crossfit(rows, target, dest)
        # A single positive area cannot support a paired learned score. Never report
        # an artificially good score on only the all-negative remaining areas.
        full = {name: values for name, values in pred.items() if len(values) == len(rows)}
        stats = detail(rows, target, full, timings)
        missed = {name: len(rows) - len(pred.get(name, {})) for name in ('boost', 'mlp')}
        summary[target] = dict(folds=folds, missed=missed, **stats)
        forecasts[target] = pred
    return summary, forecasts


def save(dest, name, data):
    with (dest / (name + '.json')).open('x', encoding='utf8') as stream:
        json.dump(data, stream, indent=2, allow_nan=False)


def columns(samples, self_only):
    names = {}
    for stage, examples in samples.items():
        keys = BASE if stage == 'start' else BASE + LIVE
        if len(examples[0].x) > len(keys):
            keys += VISIBLE
        if any(len(r.x) != len(keys) for r in examples):
            raise ValueError('Inconsistent columns')
        if self_only:
            own = BASE[:4] + LIVE
            indexes = [i for i, name in enumerate(keys) if name in own]
            samples[stage] = [replace(r, x=[r.x[i] for i in indexes]) for r in examples]
            keys = [keys[i] for i in indexes]
        names[stage] = list(keys)
    return names


def run(folder, dest, self_only):
    samples, manifest = dataset(folder)
    names = columns(samples, self_only)
    source = Path(__file__).parent
    dependencies = ('risk_train.py', 'pursuit.py', 'risk_eval.py', 'field_match.py', 'mass_compare.py')
    files = [*source.glob('a4*.py'), *(source / name for name in dependencies)]
    sources = {f.name: sha256(f.read_bytes()).hexdigest() for f in files}
    dest.mkdir(parents=True, exist_ok=False)
    save(dest, 'manifest', dict(run=folder.name, seed=SEED, sklearn=sklearn.__version__,
          numpy=np.__version__, columns=names, sources=sources, **manifest))
    for stage, rows in samples.items():
        groups = Counter(r.group for r in rows)
        print(stage, len(rows), groups, flush=True)
        if len(groups) < 2:
            save(dest, stage, {'unavailable': 'one group', 'n': len(rows)})
            continue
        result, predictions = evaluate(rows, dest / 'candidates' / stage)
        save(dest, stage, result)
        save(dest, stage + '-observations', [vars(row) for row in rows])
        save(dest, stage + '-predictions', predictions)
        for target, data in result.items():
            print(target, {name: round(v['brier'], 5) for name, v in data.get('metrics', {}).items()}, flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run')
    parser.add_argument('--tag', default='v1')
    parser.add_argument('--self-only', action='store_true', help='Sensitivity analysis without enemy signals')
    args = parser.parse_args()
    if not all(v.isascii() and v.replace('.', '').replace('-', '').replace('_', '').isalnum() for v in (args.run, args.tag)):
        parser.error('Pass local run and tag names only')
    with threadpool_limits(limits=1):
        run(DATA / args.run, OUTPUT / (args.run + '-' + args.tag), args.self_only)
