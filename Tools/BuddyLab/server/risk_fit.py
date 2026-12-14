"""Fit the deferred decision model. Evaluate only on a later, untouched series."""
from hashlib import sha256
import json

import numpy as np
from sklearn.neural_network import MLPClassifier
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import StandardScaler

from risk_export import forest, network
from risk_points import read_points
from risk_train import DATA, HERE, candidate

TRAIN = ('20261213T203028Z.WND32bqG', '20261213T204950Z.FIELD503')
SELECT = '20261214T054555Z.LEARN511'


def arrays(points):
    return (np.array([p.inputs for p in points], dtype=float),
            np.array([p.outcome for p in points], dtype=int))


def fit(points, strength, max_iter=700):
    x, y = arrays(points)
    net = MLPClassifier(hidden_layer_sizes=(24, 12), alpha=strength, max_iter=max_iter,
                        random_state=73, n_iter_no_change=30)
    return make_pipeline(StandardScaler(), net).fit(x, y)


def temper(probabilities, temperature):
    soft = probabilities ** (1. / temperature)
    return soft / soft.sum(axis=1, keepdims=True)


def metrics(y, pred):
    errors = (pred[:, 0] - (y == 0)) ** 2
    loss = -np.log(np.clip(pred[np.arange(len(y)), y], 1e-12, 1))
    return dict(n=len(y), brier=float(errors.mean()), logloss=float(loss.mean()),
                expected=float(pred[:, 0].sum()), deaths=int(sum(y == 0)))


def evaluate(points, probabilities):
    _, y = arrays(points)
    mid = np.array([p.stage == 'critical' for p in points])
    stand = np.array([p.arm == 3 for p in points])
    masks = {'start': ~mid, 'critical': mid, 'critical_stand': mid & stand}
    return {k: metrics(y[m], probabilities[m]) for k, m in masks.items() if m.any()}


def prior(train, test):
    counts = np.ones((2, 3, 3))
    for pt in train:
        counts[int(pt.stage == 'critical'), pt.arm - 1, pt.outcome] += 1
    frequencies = counts / counts.sum(axis=2, keepdims=True)
    return np.array([frequencies[int(pt.stage == 'critical'), pt.arm - 1] for pt in test])


def objective(report):
    # Equal importance to both decision times. Penalize confidently wrong outcomes.
    return sum(report[s]['brier'] + .25 * report[s]['logloss'] for s in ('start', 'critical'))


def select(train, test):
    x, _ = arrays(test)
    report = {'prior': evaluate(test, prior(train, test))}
    booster = candidate('boost').fit(*arrays(train))
    report['boost'] = evaluate(test, booster.predict_proba(x))
    recipes = {}
    for strength in (.3, 1.5, 5.):
        raw = fit(train, strength).predict_proba(x)
        for temperature in (1., 1.25, 1.6):
            name = f'mlp_l2_{strength}_T_{temperature}'
            recipes[name] = strength, temperature
            report[name] = evaluate(test, temper(raw, temperature))
    best = min(recipes, key=lambda name: objective(report[name]))
    return best, recipes[best], report


def publish(points, recipe, selection):
    strength, temperature = recipe
    fitted = fit(points, strength)
    x, _ = arrays(points)
    predictions = temper(fitted.predict_proba(x), temperature)
    booster = candidate('boost').fit(*arrays(points))
    code = (network(fitted, 'risk_fit.py through ' + SELECT, temperature) + forest(booster)).encode()
    folder = DATA / 'risk-v2'
    folder.mkdir(exist_ok=True)
    selection.update(sha256=sha256(code).hexdigest(), points=len(points), runs=[*TRAIN, SELECT],
                     strength=strength, temperature=temperature)
    (folder / 'selection.json').write_text(json.dumps(selection, indent=2) + '\n')
    np.savetxt(folder / 'parity.tsv', np.column_stack((x, predictions, booster.predict_proba(x))), fmt='%.17g')
    (folder / 'RiskWeights.h').write_bytes(code)
    target = HERE / 'training' / 'RiskWeights.h'
    if target.read_bytes() != code:
        target.with_suffix('.next').write_bytes(code)
        target.with_suffix('.next').replace(target)
    print(selection['sha256'], len(points))


def main():
    train = [p for name in TRAIN for p in read_points(DATA / name)]
    seen = {p.guid for p in train}
    fresh = read_points(DATA / SELECT)
    test = [p for p in fresh if p.guid not in seen]
    best, recipe, report = select(train, test)
    print(json.dumps({k: report[k] for k in ('prior', 'boost', best)}))
    publish(train + fresh, recipe, dict(model=best, selection=report, excluded_shared=len(fresh)-len(test)))


if __name__ == '__main__':
    main()
