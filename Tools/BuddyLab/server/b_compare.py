"""Analyze local repeats, generate a review queue and freeze an offline trial recommendation."""
import argparse
from collections import Counter
import json
from pathlib import Path

import a4
import a4_data
from b_select import compare, independence, select
from b_summary import slices, changes, probes
from b_models import models
from b_review import replay
from b_trials import read


def validate(frozen, keys, run):
    if not frozen:
        return None
    report = json.loads(frozen.read_bytes())
    if (report['schema'] != 1 or report['status'] != 'trial_candidate' or report['install'] is not False
            or report['scope'] != 'local_trial_only' or report['sources'][-1] >= run):
        raise ValueError('Only a prior frozen local trial candidate is eligible')
    if not independence(report['keys'], keys):
        raise ValueError('A new holdout needs separate heroes, seeds, opponents and areas')
    return f"{report['arm']}/{report['variant']}"


def require_closed(folder):
    run = json.loads((folder / 'mass_run.json').read_bytes())['run']
    if run != folder.name or (folder / 'mass_open.jsonl').stat().st_size:
        raise ValueError('Mismatched or unfinished training archive')
    summary = (folder / 'summary.md').read_text(encoding='utf-8')
    if not any(line.startswith('Процесс мира завершён.') for line in summary.splitlines()):
        raise ValueError('Wait for the final training export')


def analysis(folder, dest, frozen=None):
    require_closed(folder)
    if (folder / 'field-b5-run').exists():
        raise ValueError('Use b5_search for factorial rotations')
    cases, starts, keys = read(folder)
    selected = validate(frozen, keys, folder.name)
    pairs, findings = compare(cases, starts)
    metrics = slices(cases)
    recommendation = select(pairs, cases, selected)
    recommendation.update(keys=keys, sources=[folder.name], frozen=selected)
    hypotheses = changes(cases, findings['alternatives'])
    dest.mkdir(parents=True, exist_ok=False)
    a4.save(dest, 'findings', dict(hypotheses=hypotheses, probes=probes(cases), **findings))
    a4.save(dest, 'outcomes', metrics)
    a4.save(dest, 'cases', cases)
    a4.save(dest, 'manifest', dict(run=folder.name, sha256=a4_data.archive(folder),
                                   heroes=len(keys['hero']), groups=Counter(r['group'] for r in cases)))
    a4.save(dest, 'recommendation', recommendation)
    print(folder.name, len(cases), len(keys['hero']), metrics['all']['outcomes'], flush=True)
    print(findings['grades'], 'opportunities', findings['unique_exits'],
          'other signals', len(findings['suspicion_only']), recommendation['status'], flush=True)
    return cases


def run():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run')
    parser.add_argument('--tag', default='v1')
    parser.add_argument('--validate', type=Path, help='frozen recommendation.json from an earlier local series')
    parser.add_argument('--models', action='store_true')
    args = parser.parse_args()
    if not all(v.isascii() and v.replace('.', '').replace('-', '').replace('_', '').isalnum()
               for v in (args.run, args.tag)):
        parser.error('Use local run and tag names')
    folder = a4.DATA / args.run
    dest = a4.DATA.parent / 'b4' / (args.run + '-' + args.tag)
    cases = analysis(folder, dest, args.validate)
    replay(folder, dest)
    if args.models:
        with a4.threadpool_limits(limits=1):
            models(folder, dest / 'models', cases)


if __name__ == '__main__':
    run()
