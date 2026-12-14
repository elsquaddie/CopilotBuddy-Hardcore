"""Local study of failure to resolve an encounter. Never authorizes a game action."""
import argparse
from collections import Counter, defaultdict
from dataclasses import dataclass
import json

import numpy as np
from sklearn.model_selection import GroupKFold
from sklearn.neural_network import MLPClassifier
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import StandardScaler

from mass_compare import load
from risk_eval import ARMS, records
from risk_train import DATA, candidate


@dataclass(frozen=True)
class Frame:
    ms: int
    gap: float
    hp: float
    attackers: int
    passable: int
    exits: int
    bystanders: int
    casts: int
    moving_away: bool
    alive: int


def decode(events):
    gap, exits, casts = events
    if [e['event'] for e in events] != ['pursuit_gap', 'pursuit_exits', 'pursuit_casts']:
        raise ValueError('Incomplete pursuit observation')
    if not 0 <= exits['after'] <= exits['before'] <= 8:
        raise ValueError('Impossible corridor counts')
    return Frame(gap['before'], gap['after'] / 100, gap['hp'] / gap['max_hp'], gap['hostiles'],
                 exits['before'], exits['after'], exits['hostiles'], casts['before'],
                 bool(casts['after']), casts['hostiles'])


def telemetry(folder):
    layouts, traces = {}, defaultdict(list)
    for e in records(folder):
        if not e['event'].startswith('pursuit_'):
            continue
        key = e['id'], e['guid']
        if e['event'] == 'pursuit_layout':
            if key in layouts:
                raise ValueError('Duplicate layout')
            layouts[key] = (e['before'], e['after'])
        elif key not in layouts:
            raise ValueError('Unmatched observation')
        else:
            traces[key].append(e)
    return layouts, traces


def frames(events):
    if len(events) % 3:
        raise ValueError('Truncated observation')
    seq = [decode(events[i:i+3]) for i in range(0, len(events), 3)]
    if seq and (seq[0].ms or any(a.ms >= b.ms for a, b in zip(seq, seq[1:]))):
        raise ValueError('Invalid time order')
    return seq


def read(folder):
    layouts, traces = telemetry(folder)
    seen = set()
    for r in load(folder / 'mass_encounters.jsonl'):
        key = r['encounter_id'], r['player_guid']
        if key not in layouts:
            continue
        if key in seen:
            raise ValueError('Duplicate outcome')
        if r['quality']['issues'] or any(e['slot'] != key[0] // 1000000 for e in traces[key]):
            raise ValueError('Inconsistent battle evidence')
        seen.add(key)
        geometry, layout = layouts[key]
        outcome = r['outcome']
        yield (key[0], geometry, layout, r['assignment']['level'], r['assignment']['tactic'],
               outcome.get('reason') or outcome['status'], frames(traces[key]))
    if not seen or seen != layouts.keys():
        raise ValueError('No completed study or unclosed encounters')


# All inputs are available at the landmark. Never backfill early deaths with future data.
BASE = ['level', 'active_control', 'stand', 'opposite', 'mixed', 'initial_hp', 'initial_gap',
        'initial_casts', 'initial_exits', 'initial_attackers']
LIVE = ['hp', 'gap', 'attackers', 'passable', 'exits', 'nearby', 'casts', 'withdrawal_seen',
        'alive_enemies', 'gap_change_per_sec', 'hp_change_per_sec']
FAILURES = {'died', 'no_separation', 'extra_attacker', 'timeout'}


def inputs(row, now):
    _, angle, layout, level, arm, _, seq = row
    first = seq[0]
    seconds = now.ms / 1000
    return [level, arm == ARMS[1], arm == ARMS[2], angle == 2, layout == 4,
            first.hp, first.gap, first.casts, first.exits, first.attackers, now.hp, now.gap,
            now.attackers, now.passable, now.exits, now.bystanders, now.casts, now.moving_away,
            now.alive, (now.gap - first.gap) / seconds, (now.hp - first.hp) / seconds]


def landmarks(rows):
    for row in rows:
        if row[5] not in FAILURES | {'won', 'escaped'}:
            continue
        now = next((s for s in row[-1] if 3000 <= s.ms <= 3250), None)
        if now:
            yield row, inputs(row, now)


def network():
    return make_pipeline(StandardScaler(), MLPClassifier(hidden_layer_sizes=(12, 6), alpha=2.,
                         max_iter=1800, random_state=73, n_iter_no_change=35))


def compare(x, y, slots):
    predictions = defaultdict(lambda: np.zeros(len(y)))
    for train, test in GroupKFold(5).split(x, y, slots):
        predictions['prior'][test] = y[train].mean()
        for name, model in [('mlp', network()), ('trees', candidate('boost'))]:
            for mode, width in [('initial', len(BASE)), ('updated', x.shape[1])]:
                model.fit(x[train, :width], y[train])
                predictions[name + '_' + mode][test] = model.predict_proba(x[test, :width])[:, 1]
    return {k: dict(brier=float(np.mean((p - y) ** 2)), expected=float(p.sum()),
                    low_n=int(sum(p < .05)), low_failures=int(y[p < .05].sum()))
            for k, p in predictions.items()}


def fit(rows):
    eligible, values = zip(*landmarks(rows))
    x = np.asarray(values, dtype=float)
    y = np.array([r[5] in FAILURES for r in eligible], dtype=int)
    slots = np.array([r[0] // 1000000 for r in eligible])
    scores = compare(x, y, slots)
    fitted = network().fit(x, y)
    normal, net = fitted[0], fitted[1]
    weights = dict(features=BASE + LIVE, mean=normal.mean_.tolist(), scale=normal.scale_.tolist(),
                   weights=[v.tolist() for v in net.coefs_], bias=[v.tolist() for v in net.intercepts_],
                   hidden='relu', output='logistic', target=sorted(FAILURES), iterations=net.n_iter_)
    delta = np.max(np.abs(predict(json.loads(json.dumps(weights)), x) - fitted.predict_proba(x)[:, 1]))
    if not np.isfinite(delta) or delta > 1e-10:
        raise ValueError('Pursuit export mismatch')
    return dict(n=len(y), slots=len(set(slots)), failures=int(y.sum()), scores=scores, parity=float(delta),
                labels=Counter(r[5] for r in eligible)), weights


def predict(weights, x):
    layer = (x - weights['mean']) / weights['scale']
    for i, (w, b) in enumerate(zip(weights['weights'], weights['bias'])):
        layer = layer @ w + b
        if i + 1 < len(weights['weights']):
            layer = np.maximum(layer, 0.)
    return 1 / (1 + np.exp(-layer[:, 0]))


def summary(rows):
    counts = Counter()
    for *_, seq in rows:
        for seconds in (0, 1, 3, 6, 10, 20, 30):
            if any(0 <= s.ms - seconds * 1000 <= 250 for s in seq):
                counts[seconds] += 1
    return dict(n=len(rows), outcomes=Counter(r[5] for r in rows), snapshots=sum(len(r[-1]) for r in rows),
                observed_at=counts, with_cast=sum(any(f.casts for f in r[-1]) for r in rows),
                blocked=sum(any(f.exits == 0 for f in r[-1]) for r in rows),
                no_ground=sum(any(f.passable == 0 for f in r[-1]) for r in rows),
                nearby=sum(any(f.bystanders for f in r[-1]) for r in rows))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run')
    folder = DATA / parser.parse_args().run
    rows = list(read(folder))
    result, weights = fit(rows)
    slices = dict(all=rows, mixed=[r for r in rows if r[2] == 4], opposite=[r for r in rows if r[1] == 2],
                  blocked=[r for r in rows if any(f.exits == 0 for f in r[-1])])
    report = dict(run=folder.name, study={k: summary(v) for k, v in slices.items()}, validation=result)
    for name, data in [('pursuit-report', report), ('pursuit-mlp', weights)]:
        (folder / (name + '.json')).write_text(json.dumps(data, indent=2, allow_nan=False) + '\n')
    print(json.dumps(report['study']['all']))
    print(json.dumps(result))


if __name__ == '__main__':
    main()
