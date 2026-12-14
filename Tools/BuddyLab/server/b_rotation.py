"""Re-evaluate a closed local series before allocating any further trial slots."""
import json
from pathlib import Path
import re
import sys

import a4_data
import b_select
import b_trials

DATA = Path(__file__).resolve().parents[1] / 'datasets'
RUN = re.compile(r'[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8}')


def allocation(report, computed, source):
    if (report.get('sources') != [source] or report.get('frozen') is not None
            or computed.get('schema') != 1 or computed.get('scope') != 'local_trial_only'
            or computed.get('install') is not False or any(report.get(k) != v for k, v in computed.items())):
        raise ValueError('Unverifiable rotation recommendation')
    if computed['status'] == 'abstain':
        return '0-0'
    key = computed['arm'], computed['variant']
    if computed['status'] != 'trial_candidate' or key not in b_trials.POLICIES - {(0, 0)}:
        raise ValueError('Not a local trial candidate')
    return f'{key[0]}-{key[1]}'


def select(source):
    if not RUN.fullmatch(source):
        raise ValueError('Expected a local training run')
    folder = DATA / 'training' / source
    dest = DATA / 'b4' / (source + '-final')
    manifest = json.loads((dest / 'manifest.json').read_bytes())
    if manifest['run'] != source or manifest['sha256'] != a4_data.archive(folder):
        raise ValueError('The training archive changed')
    report = json.loads((dest / 'recommendation.json').read_bytes())
    cases, starts, keys = b_trials.read(folder)
    if report['keys'] != json.loads(json.dumps(keys)):
        raise ValueError('Different holdout groups')
    return allocation(report, b_select.select(list(b_select.pair_rows(cases, starts)), cases), source)


if __name__ == '__main__':
    print(select(sys.argv[1]))
