"""Causal A4 benchmarks for B. First new aggro is independent of terminal status."""
from dataclasses import replace
from hashlib import sha256
from pathlib import Path

import a4
import a4_data


def risk_set(stage, rows, cases):
    """An enemy already attacking at the landmark is not a future incident."""
    at_risk = []
    for row in rows:
        case = cases[row.key]
        when = case['extra_ms']
        if case['extra'] and when is None:
            continue
        at = {'start': 0, 'fight_3s': 3000, 'critical_3s': (case['critical_ms'] or 0) + 3000}[stage]
        if when is None or when > at:
            at_risk.append(replace(row, target='extra_attacker' if when is not None else 'other'))
    return at_risk


def predict(rows, target, dest):
    events = sum(r.target == target for r in rows)
    if not events or len({r.group for r in rows}) < 2:
        return dict(unavailable='no events or fewer than two groups', n=len(rows), events=events), {}
    pred, timings, folds = a4.crossfit(rows, target, dest)
    full = {name: values for name, values in pred.items() if len(values) == len(rows)}
    stats = a4.detail(rows, target, full, timings)
    missed = {name: len(rows) - len(pred.get(name, {})) for name in ('boost', 'mlp')}
    return dict(folds=folds, missed=missed, **stats), pred


def stage_study(dest, stage, samples, cases):
    rows = [replace(row, tactic=cases[row.key]['policy']) for row in samples]
    risks = risk_set(stage, rows, cases)
    result, predictions = {}, {}
    for target in a4_data.TARGETS:
        subset = risks if target == 'extra_attacker' else rows
        stats, scores = predict(subset, target, dest / 'candidates' / stage)
        result[target] = stats
        predictions[target] = scores
        print(stage, target, len(subset), {name: round(v['brier'], 5)
              for name, v in stats.get('metrics', {}).items()}, flush=True)
    a4.save(dest, stage, result)
    a4.save(dest, stage + '-predictions', predictions)
    a4.save(dest, stage + '-observations', [vars(row) for row in rows])
    a4.save(dest, stage + '-first-extra', {r.key: r.target == 'extra_attacker' for r in risks})


def models(folder, dest, cases):
    samples, manifest = a4_data.dataset(folder)
    names = a4.columns(samples, False)
    dest.mkdir(parents=True, exist_ok=False)
    source = Path(__file__).parent
    files = [*source.glob('a4*.py'), *source.glob('b_*.py'), source/'b1_windows.py', source/'pursuit.py', source/'risk_train.py']
    sources = {f.name: sha256(f.read_bytes()).hexdigest() for f in files}
    a4.save(dest, 'manifest', dict(run=folder.name, seed=a4.SEED, sources=sources, columns=names, **manifest))
    index = {r['key']: r for r in cases}
    for stage, rows in samples.items():
        stage_study(dest, stage, rows, index)
