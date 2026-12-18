"""Offline E1. Read closed local archives, save evidence, never export a controller."""
import argparse
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import platform
import re
from time import perf_counter

import numpy
import scipy
import sklearn
from threadpoolctl import threadpool_limits

import e1_data
import e1_demos
import e1_metrics
import e1_model
import e1_split


ROOT = Path(__file__).resolve().parents[1]


def reserve(root, tag):
    if not re.fullmatch('[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}', tag):
        raise ValueError('Expected a new local evaluation tag')
    path = root.resolve() / 'datasets' / 'e1' / tag
    if path.resolve() != path.absolute():
        raise ValueError('Redirected evidence directory')
    path.mkdir(parents=True, exist_ok=False)
    return path


def explain(row):
    if row['y'] is None:
        return 'censored'
    if row['p'] is None:
        return 'no_prediction'
    correct = (row['p'] >= .5) == row['y']
    rule = (row['rule'] >= .5) == row['y']
    if correct == rule:
        return 'both_correct' if correct else 'both_wrong'
    return 'model_only_correct' if correct else 'rule_only_correct'


def _observed(row, result, target):
    item = dict(key=row.episode, group=row.group, zone=row.zone, kind=row.kind,
                tactic=row.tactic, outcome=row.target, y=row.labels[target], **result)
    if item.get('driver'):
        item['driver']['feature'] = e1_data.FEATURES[item['driver']['index']]
    item['comparison'] = explain(item)
    item['context'] = e1_model.context(row)
    return item


def _paired(rows, name):
    # Compare every alternative on the very same rows as the primary model.
    common = [dict(r, p=r[name]) for r in rows if r['p'] is not None and r[name] is not None]
    return e1_metrics.summarize(common)['all']['scored']


def study(windows, folds, target):
    predictions, runs, zones = [], {}, {}
    for zone, fold in folds.items():
        train = [w for w in windows if w[-1].episode in fold.train]
        test = [w for w in windows if w[-1].episode in fold.test]
        result = e1_model.evaluate(train, test, target)
        rows = [_observed(w[-1], p, target) for w, p in zip(test, result.pop('predictions'), strict=True)]
        zones[str(zone)] = e1_metrics.summarize(rows)['all']
        runs[str(zone)] = result
        predictions.extend(rows)
    if len(predictions) != len(windows):
        raise ValueError('Incomplete control coverage')
    metrics = e1_metrics.summarize(predictions)
    comparison = {key: _paired(predictions, key) for key in ('rule', 'start', 'gru')
                  if any(p[key] is not None for p in predictions)}
    return dict(**metrics, comparison=comparison, zones=zones, folds=runs,
                disagreement=dict(Counter(p['comparison'] for p in predictions))), predictions


def _digest(path):
    return sha256(path.read_bytes()).hexdigest()


def _weights(root):
    return {name: _digest(root / 'server' / 'training' / name)
            for name in ('DecisionWeights.h', 'RiskWeights.h')}


def _json(data):
    return json.dumps(data, allow_nan=False, sort_keys=True, separators=(',', ':'))


def _version():
    here = Path(__file__).parent
    scripts = sorted(p for p in here.glob('e1*.py') if not p.name.endswith('_test.py'))
    return dict(python=platform.python_version(), sklearn=sklearn.__version__, scipy=scipy.__version__,
                numpy=numpy.__version__, seed=73, files={p.name: _digest(p) for p in scripts})


def _partition(rows, folds):
    starts = [s for s in rows if s.ms == 0]
    return dict(heroes=len({s.hero for s in starts}), slots=len({s.slot for s in starts}),
                outcomes=dict(Counter(s.target for s in starts)),
                sources=dict(Counter(s.kind for s in starts)),
                controls={str(z): dict(train=len(f.train), test=len(f.test),
                                       excluded=len(starts) - len(f.train) - len(f.test),
                                       digest=sha256(_json([sorted(f.train), sorted(f.test)]).encode()).hexdigest())
                          for z, f in folds.items()})


def _score(rows, dest):
    folds = e1_split.holdouts(rows)
    report = dict(split=_partition(rows, folds), results={})
    for at in e1_data.TIMES:
        windows = e1_split.sequences(rows, at)
        if not windows:
            raise ValueError('No causal windows')
        print(f'{at} ms, {len(windows)} windows', flush=True)
        series = report['results'][str(at)] = {}
        for target in e1_data.TARGETS:
            series[target], predictions = study(windows, folds, target)
            path = dest / f'{at}-{target}.jsonl'
            with path.open('x', encoding='utf8', newline='\n') as stream:
                for prediction in predictions:
                    stream.write(_json(prediction) + '\n')
            series[target]['sha256'] = _digest(path)
    return report


def run(root, tag):
    dest = reserve(root, tag)
    start = perf_counter()
    before, version = _weights(root), _version()
    print('E1 read-only archive evaluation', dest, flush=True)
    samples, meta = e1_data.load(root)
    with threadpool_limits(limits=1):
        report = _score(samples, dest)
    demos = e1_demos.analyze(root)
    if before != _weights(root) or version != _version():
        raise ValueError('Runtime weights or observer changed during evaluation')
    report.update(version=version, archives=meta, demonstrations=demos, installed=before,
                  seconds=round(perf_counter() - start, 3), mode='observer_only')
    # Summary exists only after every horizon, outcome and safety check completed.
    temporary = dest / 'summary.partial'
    temporary.write_text(_json(report) + '\n', encoding='utf8', newline='\n')
    temporary.rename(dest / 'summary.json')
    print(f"Verified {meta['episodes']} archived episodes in {report['seconds']} s")
    return report


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--tag', required=True)
    run(ROOT, parser.parse_args().tag)
