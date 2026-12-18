"""Audit frozen shadow predictions on a separate run, including native/Python parity."""
import argparse
from hashlib import sha256
import json
from pathlib import Path

import numpy as np

from risk_eval import ARMS, forecasts, score, upper_bound
from risk_fit import DATA, TRAIN, SELECT, arrays, candidate, evaluate, fit, prior, temper
from risk_points import read_points
from field_study import eligible
from mass_compare import load


def observed(folder, points, model, predict):
    groups = {s: forecasts(folder, s == 'critical', model)[0] for s in ('start', 'critical')}
    x, _ = arrays(points)
    result = np.zeros((len(points), 3))
    delta = 0.
    for i, arm in enumerate(ARMS, 1):
        x[:, :2] = [i == 2, i == 3]
        logged = [groups[p.stage][p.serial][arm] for p in points]
        actual = np.array([[d, 1 - d - w, w] for d, w in logged])
        delta = max(delta, float(np.max(np.abs(actual - predict(x)))))
        chosen = np.array([p.arm == i for p in points])
        result[chosen] = actual[chosen]
    if delta > .00000101:
        raise ValueError(f'Native {model} prediction mismatch {delta:.8f}')
    return result, delta


def population(train, test, pred):
    seen = {p.guid for p in train}
    templates = set().union(*(p.entries for p in train))
    clean = np.array([p.guid not in seen for p in test])
    novel = np.array([p.entries.isdisjoint(templates) for p in test])
    return {key: evaluate([p for p, keep in zip(test, mask) if keep], pred[mask])
            for key, mask in (('new_hero', clean), ('new_hero_and_templates', clean & novel))
            if mask.any()}


def agreement(folder, mid):
    """Measure support for a low-risk label on the assigned arm only."""
    neural, _ = forecasts(folder, mid)
    trees, _ = forecasts(folder, mid, 'boost')
    if neural.keys() != trees.keys():
        raise ValueError('The experts did not see identical encounters')
    rows = list(load(folder / 'mass_encounters.jsonl'))
    usable = {row['encounter_id'] for row in eligible(rows)}
    bins = {arm: [] for arm in ARMS}
    for row in rows:
        serial, arm = row['encounter_id'], row['assignment']['tactic']
        if serial in neural:
            risk = max(neural[serial][arm][0], trees[serial][arm][0])
            if risk < .05:
                bins[arm].append((row, serial in usable))
    return {k: support(v) for k, v in bins.items()}


def support(pairs):
    observed_rows = [r for r, ok in pairs if ok]
    heroes = {r['player_guid'] for r in observed_rows}
    deaths = [r for r in observed_rows if r['outcome']['status'] == 'died']
    return dict(confirmed=len(observed_rows), heroes=len(heroes), excluded=len(pairs)-len(observed_rows),
                deaths=len(deaths), death_ids=[r['encounter_id'] for r in deaths],
                upper=upper_bound(len(deaths), len(observed_rows)))


def legacy_start(folder):
    """Reproduce the previous frozen model on the same pre-contact examples."""
    from risk_train import OUTCOMES, archive, features, benchmark
    from risk_export import network

    def legacy_arrays(rows):
        return (np.array([features(r) for r in rows], dtype=float),
                np.array([OUTCOMES.index(r['outcome']['status']) for r in rows]))

    model = candidate('mlp').fit(*legacy_arrays(archive()))
    old = network(model, 'risk_train.py from field trials through 20261213T184932Z')
    if sha256(old.encode()).hexdigest() != 'd3655f04306564d4c97f94554aacfcf149046f5015ff470818e60e9e7f24308c':
        raise ValueError('Legacy model weights changed')
    x, y = legacy_arrays(eligible(list(load(folder / 'mass_encounters.jsonl'))))
    return benchmark(x[:, 0], y, model.predict_proba(x))


def audit(folder):
    if folder.name <= SELECT:
        raise ValueError('Use an independent, later trial')
    train = [p for run in (*TRAIN, SELECT) for p in read_points(DATA / run)]
    test = read_points(folder)
    config = json.loads((DATA / 'risk-v2' / 'selection.json').read_text())
    net = fit(train, config['strength'])
    x, _ = arrays(test)
    actual, delta = observed(folder, test, 'risk',
                             lambda inputs: temper(net.predict_proba(inputs), config['temperature']))
    booster = candidate('boost').fit(*arrays(train))
    report = dict(run=folder.name, max_difference=delta, legacy_start=legacy_start(folder),
                native=evaluate(test, actual), frequency=evaluate(test, prior(train, test)),
                boost_replay=evaluate(test, booster.predict_proba(x)), novelty=population(train, test, actual),
                start=score(folder), critical=score(folder, True))
    if forecasts(folder, False, 'boost')[0]:
        logged, error = observed(folder, test, 'boost', booster.predict_proba)
        report.update(boost=evaluate(test, logged), boost_difference=error,
                      boost_start=score(folder, False, 'boost'), boost_critical=score(folder, True, 'boost'),
                      low_start=agreement(folder, False), low_critical=agreement(folder, True),
                      boost_novelty=population(train, test, logged))
    return report


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('run', type=Path)
    print(json.dumps(audit(parser.parse_args().run), indent=2))
