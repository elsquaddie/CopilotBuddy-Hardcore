"""Read-only verification of historical studies and export of attributable demonstrations."""
import argparse
from collections import Counter
from hashlib import sha256
import json

import numpy as np
from threadpoolctl import threadpool_limits

import field_match
import pursuit
import risk_context as context
from a4_data import demonstration
from a4 import DATA, OUTPUT, save
from mass_compare import load

CHASE = '20261214T064957Z.CHASE531'
BLIND = '20261214T063509Z.BLIND522'


def review53():
    folder = DATA / CHASE
    rows = list(pursuit.read(folder))
    result, _ = pursuit.fit(rows)
    data = list(load(folder / 'mass_encounters.jsonl'))
    players = {s['encounter_id']: s['player_guid'] for s in data}
    blocked = Counter(r[5] for r in rows if r[-1][0].exits == 0)
    return dict(heroes=len(set(players.values())), slots=len({r['slot'] for r in data}),
                heroes_special=len({players[r[0]] for r in rows}), summary=pursuit.summary(rows),
                blocked=blocked, fit=result)


def blend(folder, excluded):
    test, groups, _, native = context.dataset(folder, excluded)
    assigned = np.asarray(native).reshape(len(test), 3, 4)[np.arange(len(test)), [p.arm - 1 for p in test]]
    x, _ = context.arrays(test)
    pred = .5 * x[:, -2] + .25 * (assigned[:, 0] + assigned[:, 2])
    return [(r.serial, float(p)) for r, p in zip(test, pred) if r.stage == 'critical'], len(groups)


def review52():
    folder = DATA / BLIND
    training, excluded, _, _ = context.dataset(DATA / context.TRAIN)
    predictions, n = blend(folder, excluded)
    rows = {r['encounter_id']: r for r in load(folder / 'mass_encounters.jsonl')}
    snapshots = {s['serial']: s for s in field_match.load(folder) if s['event'] == 'critical'}
    failed = {serial for serial, p in predictions if p < .01 and rows[serial]['outcome']['status'] == 'died'}
    def cohort(serial):
        s = snapshots[serial]
        return s['slot'], s['cohort'], s['plan_seed']
    groups = {cohort(i) for i in failed}
    incidents = []
    for serial, p in predictions:
        if cohort(serial) not in groups:
            continue
        snap, row = snapshots[serial], rows[serial]
        incidents.append(dict(id=serial, group=cohort(serial), p=p, tactic=row['assignment']['tactic'],
                              ms=snap['elapsed_ms'], hp=snap['resources'][:2],
                              opponents=[mob['entry'] for mob in snap['opponents']],
                              exits=snap['context_v1'][11], casts=snap['context_v1'][4],
                              outcome=row['outcome']['status'], end=row['outcome']['elapsed_game_ms'],
                              control=row['evidence']['confirmed_control_effects']))
    similar = Counter((context.ARMS[r.arm - 1], r.outcome) for r in training
                      if r.stage == 'critical' and r.inputs[7] > 1 and r.inputs[22] > 0)
    return dict(groups=n, n=len(predictions), below_1=sum(p < .01 for _, p in predictions),
                deaths=len(failed), incidents=incidents,
                similar_train={str(key): v for key, v in similar.items()})


def demonstrations(path, counts):
    """Responses are policy intentions, not human actions or proof of execution."""
    with path.open('rb') as stream:
        yield from parse(stream, path.name, counts)


def parse(stream, name, counts):
    frames, emitted = {}, set()
    for line in stream:
        row = json.loads(line)
        answer, current = row.get('answer'), row.get('frame')
        if not current:
            counts['no_frame'] += 1
            continue
        episode = sha256((name + '/' + row['session']).encode()).hexdigest()[:16]
        frames[episode, current['Seq']] = current
        if not answer:
            counts['no_answer'] += 1
            continue
        key = episode, answer['Seq']
        if key not in frames or key in emitted:
            counts['no_matching_frame_or_duplicate'] += 1
            continue
        frame = frames[key]
        view = {k: frame.get(k) for k in ('Level', 'Hp', 'Mana', 'Combat', 'Moving', 'Casting')}
        demo = demonstration(episode, round(frame['Time'] * 1000), view, answer['Action']['Op'], 'policy_intent')
        if demo:
            emitted.add(key)
            counts['paired_intent'] += 1
            yield dict(demo, seq=answer['Seq'], mode=row['mode'])


def export(dest):
    counts, hashes = Counter(), {}
    with (dest / 'demonstrations.jsonl').open('x', encoding='utf8') as out:
        for path in sorted((DATA.parent / 'agent').glob('field-*.jsonl')):
            with path.open('rb') as stream:
                hashes[path.name] = sha256(stream.read()).hexdigest()
            for demo in demonstrations(path, counts):
                out.write(json.dumps(demo, allow_nan=False) + '\n')
    return dict(counts=counts, files=hashes)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--tag', default='archive')
    args = parser.parse_args()
    if not args.tag.isalnum():
        parser.error('alphanumeric tag required')
    folder = OUTPUT / args.tag
    folder.mkdir(parents=True, exist_ok=False)
    with threadpool_limits(limits=1):
        for name, fn in (('history52', review52), ('history53', review53), ('examples', lambda: export(folder))):
            report = fn()
            save(folder, name, report)
            print(report.get('counts', report), flush=True)
