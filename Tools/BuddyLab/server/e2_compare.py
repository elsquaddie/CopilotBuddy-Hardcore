"""Offline E2 comparison of frozen decisions with independently observed attempts."""
from collections import Counter, defaultdict
from math import fsum, isfinite, sqrt


METRICS = ('won', 'died', 'unsafe', 'min_hp', 'seconds', 'mana_spent', 'kills')
CENSORED = ('unknown', 'timeout')


def _identifier(value):
    if not isinstance(value, str) or not value.strip():
        raise ValueError('Expected a nonempty identifier')
    return value


def _validate_actions(p):
    allowed = p.get('allowed')
    if not isinstance(allowed, list) or len({_identifier(a) for a in allowed}) != len(allowed):
        raise ValueError('Expected a list of distinct action identifiers')
    if p.get('control') not in allowed or 'advice' not in p or (
            p['advice'] is not None and p['advice'] not in allowed):
        raise ValueError('Control and advice must belong to the frozen action set')


def _plans(rows):
    plans, streams = {}, set()
    for p in rows:
        case = _identifier(p.get('case'))
        _identifier(p.get('group'))
        stream = _identifier(p.get('initial')), _identifier(p.get('rng'))
        if case in plans or stream in streams:
            raise ValueError('Repeated case or replay stream')
        _validate_actions(p)
        plans[case] = p
        streams.add(stream)
    return plans


def _measurement(key, value):
    if type(value) not in (int, float) or not isfinite(value) or value < 0:
        raise ValueError('Invalid nonnegative measurement: ' + key)
    if (key == 'min_hp' and value > 100) or (key == 'kills' and type(value) is not int):
        raise ValueError('Invalid percentage or kill count')


def _validate_result(row):
    if type(row.get('confirmed')) is not bool or type(row.get('unsafe')) is not bool:
        raise ValueError('Expected explicit confirmation and safety flags')
    if row.get('outcome') not in ('won', 'escaped', 'died', *CENSORED):
        raise ValueError('Invalid observed outcome')
    for key in ('min_hp', 'seconds', 'mana_spent', 'kills'):
        value = row.get(key)
        if value is None and (not row['confirmed'] or row['outcome'] in CENSORED):
            continue
        _measurement(key, value)


def _observations(plans, rows):
    attempts, index = set(), {}
    for row in rows:
        case, action = _identifier(row.get('case')), _identifier(row.get('action'))
        attempt = _identifier(row.get('attempt'))
        if case not in plans or action not in plans[case]['allowed']:
            raise ValueError('Observation outside the frozen action set')
        if attempt in attempts or (case, action) in index:
            raise ValueError('Repeated attempt or ambiguous result for one action')
        _validate_result(row)
        attempts.add(attempt)
        index[case, action] = row
    return index


def _reasons(plan, row):
    if row is None:
        return ['missing']
    reasons = [k for k in ('initial', 'rng') if row.get(k) != plan[k]]
    if not row['confirmed']:
        reasons.append('unconfirmed')
    if row['outcome'] in CENSORED:
        reasons.append(row['outcome'])
    return reasons


def _value(row, key):
    if key in ('won', 'died'):
        return int(row['outcome'] == key)
    return int(row[key]) if key == 'unsafe' else row[key]


def _pair(p, index):
    case, advice, control = p['case'], p['advice'], p['control']
    decision = 'abstain' if advice is None else 'agree' if advice == control else 'switch'
    base = index.get((case, control))
    other = index.get((case, advice)) if decision == 'switch' else base
    reasons = ['control:' + r for r in _reasons(p, base)]
    if decision == 'switch':
        reasons.extend('advice:' + r for r in _reasons(p, other))
    deltas = None if reasons else {k: _value(other, k) - _value(base, k) for k in METRICS}
    return dict(case=case, group=p['group'], decision=decision, control=control,
                advice=advice, reasons=reasons, deltas=deltas)


def _metric(key, pairs, index):
    by_group = defaultdict(list)
    for pair in pairs:
        by_group[pair['group']].append(pair['deltas'][key])
    n, groups = len(pairs), len(by_group)
    total = fsum(fsum(values) for values in by_group.values())
    se = bounds = None
    if groups >= 2:
        omitted = [(total - fsum(values)) / (n - len(values)) for values in by_group.values()]
        center = fsum(omitted) / groups
        se = sqrt((groups - 1) / groups * fsum((d - center)**2 for d in omitted))
        bounds = [min(omitted), max(omitted)]

    def mean(arm):
        return fsum(_value(index[p['case'], p[arm] or p['control']], key) for p in pairs) / n if n else None

    return dict(control=mean('control'), advice=mean('advice'), delta=total / n if n else None,
                jackknife_se=se, leave_one_group_out=bounds)


def _summary(rows, index):
    pairs = [p for p in rows if not p['reasons']]
    wins = Counter(p['deltas']['won'] for p in pairs)
    return dict(planned=len(rows), paired=len(pairs), missing=len(rows) - len(pairs),
                coverage=len(pairs) / len(rows) if rows else None,
                groups=len({p['group'] for p in pairs}),
                wins_gained=wins[1], wins_lost=wins[-1], ties=wins[0],
                metrics={key: _metric(key, pairs, index) for key in METRICS})


def compare(plans, results):
    """Return descriptive evidence only. Every delta is advice minus control.

    The policy falls back to control on abstention, never on a missing rerun.
    Switches require two distinct attempts. Unselected legal attempts contribute
    to raw safety counts but never replace the chosen alternative. Exclusions
    count reasons independently, whereas missing counts each lost case once.
    """
    frozen = _plans(plans)
    index = _observations(frozen, results)
    pairs = [_pair(frozen[k], index) for k in sorted(frozen)]
    switches = [p for p in pairs if p['decision'] == 'switch']
    decisions = Counter(p['decision'] for p in pairs)
    outcomes = Counter(r['outcome'] for r in index.values())
    return dict(planned=len(pairs), attempts=len(index),
                safety=dict(died=outcomes['died'], unsafe=sum(r['unsafe'] for r in index.values()),
                            unconfirmed=sum(not r['confirmed'] for r in index.values()),
                            unknown=outcomes['unknown'], timeout=outcomes['timeout']),
                decisions={k: decisions[k] for k in ('switch', 'agree', 'abstain')},
                policy=_summary(pairs, index), switches=_summary(switches, index),
                exclusions=dict(Counter(r for p in pairs for r in p['reasons'])), pairs=pairs)
