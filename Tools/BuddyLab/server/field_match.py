"""Compare the starts and critical checkpoints recorded by local Field trials."""

import argparse
from collections import defaultdict
from itertools import combinations
import json
from pathlib import Path


FIELDS = ('preparation', 'deferred_decision', 'layout', 'map', 'phase', 'level', 'build', 'form', 'expected_form',
          'position', 'resources', 'combat_state', 'stats', 'auras', 'opponents', 'patrols', 'plan_seed')
MISMATCH = {1: 'busy', 2: 'position', 4: 'form', 8: 'resources', 16: 'global_cooldown', 32: 'opponent'}


def load(folder):
    observations = []
    seen = set()
    # Initial instrumented build stored the build only in the battle log.
    builds = {}
    archive = folder / 'mass_encounters.jsonl'
    if archive.is_file():
        with archive.open(encoding='utf-8') as stream:
            for line in stream:
                data = json.loads(line)
                builds[data['encounter_id']] = data['assignment']['build']
    for path in sorted(folder.glob('field-match-*.jsonl')):
        with path.open(encoding='utf-8') as stream:
            for line in stream:
                row = json.loads(line)
                row.setdefault('build', builds.get(row['serial']))
                if row.get('schema_version') != 1 or row['event'] not in ('start', 'critical', 'rejected'):
                    raise ValueError(f'Unsupported trial snapshot in {path}')
                key = row['event'], row['serial']
                if row['event'] != 'rejected' and key in seen:
                    raise ValueError(f'Duplicate trial snapshot {key} in {folder}')
                seen.add(key)
                observations.append(row)
    return observations


def fields(row):
    values = {key: row[key] for key in FIELDS}
    values['context_v1'] = row.get('context_v1')
    values['equipment'] = [item for item in row['items'] if 0xFF00 <= item[0] < 0xFF13]
    values['inventory'] = [item for item in row['items'] if not 0xFF00 <= item[0] < 0xFF13]
    values['spell_ranks'] = [ability[0] for ability in row['abilities']]
    values['spell_cooldowns'] = [ability for ability in row['abilities'] if any(ability[1:])]
    if row['event'] == 'critical':
        values['elapsed_ms'] = row['elapsed_ms']
    return values


def compare(left, right):
    first, second = fields(left), fields(right)
    equal = [key for key in first if first[key] == second[key]]
    differences = [key for key in first if key not in equal]
    intentional = ['form', 'expected_form'] if left['expected_form'] != right['expected_form'] else []
    if 'preparation' in differences:
        intentional.append('preparation')
    return dict(serials=[left['serial'], right['serial']], arms=[left['arm'], right['arm']],
                event=left['event'], equal=equal, differences=differences, intentional=intentional,
                same_measured_state=not differences and first['build'] is not None,
                native_rng=[left['native_rng'], right['native_rng']])


def local_pairs(rows):
    groups = defaultdict(list)
    for row in rows:
        if row['event'] != 'rejected':
            groups[row['event'], row['slot'], row['cohort']].append(row)
    for group in groups.values():
        yield from combinations(sorted(group, key=lambda row: row['arm']), 2)


def between_runs(rows, other):
    def key(row):
        return row['event'], row['slot'], row['cohort'], row['arm']

    index = {key(row): row for row in other if row['event'] != 'rejected'}
    for row in rows:
        if row['event'] != 'rejected' and key(row) in index:
            yield row, index[key(row)]


def report(rows, other=None):
    pairs = list(local_pairs(rows) if other is None else between_runs(rows, other))
    compared = {id(row) for pair in pairs for row in pair}
    recorded = rows if other is None else [*rows, *other]
    return dict(
        comparisons=[compare(left, right) for left, right in pairs],
        unpaired=[(row['event'], row['serial'], row['arm']) for row in recorded
                  if row['event'] != 'rejected' and id(row) not in compared],
        rejected=[dict(serial=row['serial'], causes=[name for flag, name in MISMATCH.items()
                                                   if row['mismatch'] & flag])
                  for row in recorded if row['event'] == 'rejected'],
        critical_mode='observed_checkpoints',
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run', type=Path, help='directory containing field-match-*.jsonl')
    parser.add_argument('--against', type=Path, help='compare the same arm in a separate Field run')
    args = parser.parse_args()
    rows = load(args.run)
    other = load(args.against) if args.against else None
    if not rows or other == []:
        parser.error('trial snapshots are missing')
    result = dict(runs=[str(args.run)] + ([str(args.against)] if args.against else []), **report(rows, other))
    print(json.dumps(result, indent=2))


if __name__ == '__main__':
    main()
