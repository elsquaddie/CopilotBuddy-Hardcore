"""Pairwise opening preferences. The estimator sees only the two visible options."""
from collections import defaultdict
from math import fsum
from time import perf_counter

from sklearn.ensemble import ExtraTreesRegressor

from e2_compare import compare


def value(row):
    return (int(row['outcome'] == 'won') + .003*row['min_hp'] - .001*row['seconds']
            - 3*int(row['outcome'] == 'died') - 3*int(row['unsafe']))


def _validate_catalog(rows):
    for key in ('case', 'initial', 'rng'):
        if len({r[key] for r in rows}) != len(rows):
            raise ValueError('Repeated '+key)
    for row in rows:
        ids = [a['id'] for a in row['candidates']] or ['rules']
        if ids != row['allowed'] or row['control'] not in ids or len(set(ids)) != len(ids):
            raise ValueError('Inconsistent option set')


def split(rows):
    train = [r for r in rows if r['split'] == 'train']
    test = [r for r in rows if r['split'] == 'test']
    if not train or not test or len(train)+len(test) != len(rows):
        raise ValueError('Expected both splits')
    if {r['group'] for r in train} & {r['group'] for r in test}:
        raise ValueError('Group leakage')
    _validate_catalog(rows)
    return train, test


def observed(p, r):
    return (r is not None and r['confirmed'] and r['outcome'] in ('won', 'escaped', 'died')
            and p['initial'] == r['initial'] and p['rng'] == r['rng'])


def contrasts(p):
    options = {o['id']: o for o in p['candidates']}
    for key, other in options.items():
        if key != p['control']:
            base = options[p['control']]
            support = (base['count'], base['spell'], other['spell'],
                       other['step'] is not None, base['target'] != other['target'])
            yield key, support, base['x'] + other['x']


def fit(train, results):
    check = compare([dict(p, advice=None) for p in train], results)
    if check['attempts'] != sum(len(p['allowed']) for p in train):
        raise ValueError('Incomplete training branches')
    runs = {(r['case'], r['action']): r for r in results}
    groups = defaultdict(set)
    x, y = [], []
    for p in train:
        base = runs[p['case'], p['control']]
        for key, kind, features in contrasts(p):
            other = runs[p['case'], key]
            if observed(p, base) and observed(p, other):
                groups[kind].add(p['group'])
                x.append(features)
                y.append(value(other)-value(base))
    model = ExtraTreesRegressor(n_estimators=128, min_samples_leaf=5, random_state=73, n_jobs=1)
    if x:
        model.fit(x, y)
    return model, groups, dict(pairs=len(x), attempts=len(results), safety=check['safety'])


def choose(p, scores):
    order = sorted(scores, key=lambda item: -item['gain'])
    if len(p['allowed']) < 2:
        reason = 'rules'
    elif len(order) != len(p['allowed']):
        reason = 'unsupported'
    elif order[0]['gain'] - order[1]['gain'] < .005:
        reason = 'margin'
    else:
        reason = 'ranked'
    return dict(p, ranking=order, reason=reason, advice=order[0]['id'] if reason == 'ranked' else None)


def recommend(rows, train_results):
    train, test = split(rows)
    model, groups, info = fit(train, train_results)
    start = perf_counter()
    by_case = {p['case']: [dict(id=p['control'], gain=0.)] for p in test}
    batch = [(p['case'], key, features) for p in test for key, kind, features in contrasts(p)
             if len(groups[kind]) >= 3]
    if batch:
        scores = model.predict([x for _, _, x in batch])
        for (case, key, _), score in zip(batch, scores, strict=True):
            by_case[case].append(dict(id=key, gain=float(score)))
    plans = [choose(p, by_case[p['case']]) for p in test]
    info['inference_ms'] = 1000*(perf_counter()-start)
    return plans, info


def missed_wins(plans, runs):
    missed, switched = [], []
    for p in plans:
        case = p['case']
        choice = p['advice'] or p['control']
        chosen = runs.get((case, choice))
        if not observed(p, chosen) or chosen['outcome'] == 'won':
            continue
        for key in p['allowed']:
            other = runs.get((case, key))
            if observed(p, other) and other['outcome'] == 'won':
                missed.append(case)
                if choice != p['control']:
                    switched.append(case)
                break
    return dict(missed_wins=sorted(missed), missed_after_switch=sorted(switched))


def audit(plans, results):
    """Compare each supported prediction to the independent run, including unchosen actions."""
    runs = {(r['case'], r['action']): r for r in results}
    errors, positive, correct, predicted = [], 0, 0, 0
    for p in plans:
        base = runs.get((p['case'], p['control']))
        if not observed(p, base):
            continue
        for item in p['ranking']:
            other = runs.get((p['case'], item['id']))
            if item['id'] == p['control'] or not observed(p, other):
                continue
            gain = value(other)-value(base)
            errors.append(abs(gain-item['gain']))
            positive += gain > 0
            predicted += item['gain'] > 0
            correct += (gain > 0) == (item['gain'] > 0)
    return dict(checked=len(errors), mae=fsum(errors)/len(errors) if errors else None,
                improved=positive, predicted_positive=predicted, correct_direction=correct,
                **missed_wins(plans, runs))
