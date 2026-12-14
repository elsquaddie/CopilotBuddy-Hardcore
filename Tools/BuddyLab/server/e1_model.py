"""Fit shadow observers from past features only. No runtime export or action API."""
from collections import defaultdict
from hashlib import sha256
import pickle
from time import perf_counter

import numpy as np

from e1_split import refusal
from risk_train import candidate


def context(row):
    # A4 base view. An invisible enemy has no measured level difference.
    level, _, _, _, count = row.x[:5]
    strength = max(row.x[5:5 + int(count) * 3:3], default=None)
    band = 0 if level < 10 else 1 if level < 20 else 2
    return band, int(count), None if strength is None else int(np.sign(strength)), bool(row.rule[1])


def _drivers(model, matrix, width):
    """Attribute each change from parent to child on the actual prediction paths."""
    contribution = np.zeros_like(matrix)
    root = np.log(model.init_.class_prior_[1] / model.init_.class_prior_[0])
    for estimator in model.estimators_[:, 0]:
        tree = estimator.tree_
        values = tree.value[:, 0, 0]
        root += model.learning_rate * values[0]
        node = np.zeros(len(matrix), dtype=int)
        for _ in range(tree.max_depth):
            rows = np.flatnonzero(tree.children_left[node] != -1)
            current = node[rows]
            column = tree.feature[current]
            left = matrix[rows, column].astype(np.float32) <= tree.threshold[current]
            child = np.where(left, tree.children_left[current], tree.children_right[current])
            contribution[rows, column] += model.learning_rate * (values[child] - values[current])
            node[rows] = child
    if not np.allclose(root + contribution.sum(axis=1), model.decision_function(matrix)):
        raise ValueError('Tree contributions must reproduce the prediction')
    indices = np.argmax(np.abs(contribution), axis=1)
    return [dict(ms=(0, 1000, 3000)[int(i) // width], index=int(i) % width,
                 value=float(matrix[j, i]), log_odds=float(contribution[j, i]))
            if contribution[j, i] else None for j, i in enumerate(indices)]


def _fit(x, y, query, scores, digests):
    for key, history in [('p', True), ('start', False)]:
        if not history and x.shape[1] == 1:
            scores[key] = scores['p']
            continue
        features = x.reshape(len(x), -1) if history else x[:, 0]
        test = query.reshape(len(query), -1) if history else query[:, 0]
        model = candidate('boost').fit(features, y)
        digests[key] = sha256(pickle.dumps(model, protocol=5)).hexdigest()
        stamp = perf_counter()
        scores[key] = model.predict_proba(test)[:, 1]
        if history:
            inference = (perf_counter() - stamp) * 1000
            drivers = _drivers(model, test, x.shape[2])
    if x.shape[1] == 3:
        import e1_gru
        gru = e1_gru.fit(x, y)
        digests['gru'] = gru.digest()
        scores['gru'] = gru.predict(query)
    return drivers, inference


def _matrix(rows):
    values = np.asarray([[s.x for s in window] for window in rows], dtype=float)
    if not np.isfinite(values).all():
        raise ValueError('Nonfinite input')
    return values


def _prediction(row, rates, seen, support, prior, probabilities):
    novel = context(row) not in seen
    risk = rates.get(row.rule)
    return dict(baseline=prior, rule=float(np.mean(risk)) if risk else prior, novel=novel,
                reason=refusal(novel, *support),
                **{key: None if p is None else float(p) for key, p in probabilities.items()})


def evaluate(train, test, target):
    # Do not inspect even the presence of a label in the control partition.
    start = perf_counter()
    eligible = sorted((w for w in train if w[-1].labels[target] is not None), key=lambda w: w[-1].episode)
    rates, groups, seen = defaultdict(list), [set(), set()], set()
    labels = []
    for window in eligible:
        row = window[-1]
        y = row.labels[target]
        labels.append(y)
        groups[y].add(row.group)
        rates[row.rule].append(y)
        seen.add(context(row))
    prior = sum(labels) / len(labels) if labels else None
    support = list(map(len, groups))
    digests = {}
    scores = {k: [None] * len(test) for k in ('p', 'start', 'gru')}
    drivers, inference = [None] * len(test), None
    if min(support) and test:
        drivers, inference = _fit(_matrix(eligible), np.asarray(labels, int), _matrix(test), scores, digests)
    predictions = [_prediction(w[-1], rates, seen, support, prior,
                               {k: seq[i] for k, seq in scores.items()}) for i, w in enumerate(test)]
    for row, driver in zip(predictions, drivers, strict=True):
        row['driver'] = driver
    return dict(predictions=predictions, train=len(labels), events=sum(labels), support=support,
                batch_ms=inference,
                elapsed_ms=round(1000 * (perf_counter() - start), 2), digests=digests)
