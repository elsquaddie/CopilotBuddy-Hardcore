"""Two-stage local evaluation. No model file or external command interface."""
import argparse
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import re
import sys

import sklearn

from e2_compare import compare
import e2_rank


def digest(path):
    with path.open('rb') as stream:
        h = sha256()
        for block in iter(lambda: stream.read(1 << 20), b''):
            h.update(block)
        return h.hexdigest()


def rows(folder, name):
    with (folder/(name+'.jsonl')).open(encoding='utf8') as stream:
        return [json.loads(line) for line in stream]


def write(folder, name, data):
    with (folder/name).open('x', encoding='utf8', newline='\n') as out:
        for row in data:
            print(json.dumps(row, sort_keys=True, allow_nan=False), file=out)


def metadata(folder, name):
    return json.loads((folder/(name+'.json')).read_text(encoding='utf8'))


def check(folder, seal, names):
    for name in names:
        path = folder/(name+'.jsonl')
        if path.resolve() != path.absolute() or digest(path) != seal['plan' if name == 'plans' else name]:
            raise ValueError('Changed or linked input '+name)


def version():
    return dict(python=sys.version.split()[0], sklearn=sklearn.__version__,
                sources={p.name: digest(p) for p in Path(__file__).parent.glob('e2*.py')
                         if not p.name.endswith('_test.py')})


def plan(folder):
    if any((folder/name).exists() for name in ('results.jsonl', 'replay.json')):
        raise ValueError('Cannot fit after replay')
    inputs = metadata(folder, 'catalog')
    check(folder, inputs, ['catalog', 'train'])
    training = rows(folder, 'train')
    plans, fit = e2_rank.recommend(rows(folder, 'catalog'), training)
    if len(training) != inputs['attempts']:
        raise ValueError('Training size mismatch')
    write(folder, 'plans.jsonl', plans)
    seal = dict(inputs, plan=digest(folder/'plans.jsonl'), version=version(), fit=fit)
    write(folder, 'plan.json', [seal])
    return dict(fit=fit, decisions=Counter(p['reason'] for p in plans), plan=seal['plan'])


def evaluate(plans, results):
    summary = compare(plans, results)
    if len(results) != sum(len(p['allowed']) for p in plans):
        raise ValueError('Incomplete replay')
    summary['audit'] = e2_rank.audit(plans, results)
    summary['reasons'] = Counter(p['reason'] for p in plans)
    # Keep aborted casts and movements in the denominators for the assigned branch.
    for arm in ('control', 'advice'):
        ids = {(p['case'], p[arm] or p['control']) for p in plans}
        runs = [r for r in results if (r['case'], r['action']) in ids]
        summary[arm] = dict(outcomes=Counter(r['outcome'] for r in runs),
                            unsafe=sum(r['unsafe'] for r in runs),
                            unconfirmed=sum(not r['confirmed'] for r in runs))
    return summary


def score(folder):
    seal = metadata(folder, 'plan')
    replay = metadata(folder, 'replay')
    check(folder, seal, ['catalog', 'train', 'plans'])
    check(folder, replay, ['catalog', 'train', 'plans', 'results'])
    if seal['version'] != version():
        raise ValueError('Evaluation code or environment changed')
    plans = rows(folder, 'plans')
    expected, _ = e2_rank.recommend(rows(folder, 'catalog'), rows(folder, 'train'))
    if plans != expected:
        raise ValueError('Frozen choices cannot be reproduced')
    results = rows(folder, 'results')
    if len(results) != replay['attempts']:
        raise ValueError('Replay size mismatch')
    summary = evaluate(plans, results)
    summary.update(model=seal, replay=replay)
    write(folder, 'summary.json', [summary])
    return summary


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('phase', choices=['plan', 'score'])
    parser.add_argument('--tag', required=True)
    args = parser.parse_args()
    folder = Path(__file__).resolve().parents[1]/'datasets'/'e2'/args.tag
    if not re.fullmatch('[a-z0-9][a-z0-9_-]{0,63}', args.tag) or folder.resolve() != folder.absolute():
        raise ValueError('Invalid local series')
    summary = plan(folder) if args.phase == 'plan' else score(folder)
    print(json.dumps({k: v for k, v in summary.items() if k not in ('pairs', 'model')}))


if __name__ == '__main__':
    main()
