"""Offline B5 curriculum. The server owns spawn geometry, hero state and RNG."""
import argparse
from collections import Counter, defaultdict
from hashlib import sha256
import json
from math import dist
from pathlib import Path
import re

from a1_trace import records
from b_compare import require_closed


SERVER = Path(__file__).resolve().parent
DATA = SERVER.parent / 'datasets'
LEVELS = range(6, 31)
PRIORITY = ('supported', 'alternative', 'partial_gain', 'suspicion', 'partial', 'early')


def catalog():
    result = {}
    for elite, name in enumerate(('mass-opponents.tsv', 'mass-elites.tsv')):
        for line in (SERVER / 'training' / name).read_text(encoding='utf8').splitlines():
            level, kind, entry, low, high, spell = map(int, line.split())
            if low <= level <= high and (kind != 2 or spell):
                result[elite, level, entry] = kind
    return result


def check(row, models):
    level, layout, enemies = row['level'], row['layout'], row['opponents']
    expected = 1 if layout < 3 or layout >= 7 else 2 if layout < 5 else 3
    if (level not in LEVELS or layout not in range(1, 9) or row['ranged'] not in (0, 1)
            or not 0 < row['source'] < 2**32 or len(enemies) != expected):
        raise ValueError('Invalid FieldReplay scenario')
    for entry, npc_level in enemies:
        kind = models.get((layout >= 7, npc_level, entry))
        if (not kind or npc_level not in LEVELS
                or layout >= 7 and (npc_level != level or (kind == 2) != (layout == 8))):
            raise ValueError(f'Incompatible model {entry} at level {npc_level}')


def read(folder, name):
    return json.loads((folder / f'{name}.json').read_bytes())


def labels(folder):
    reasons = defaultdict(set)
    findings = read(folder, 'findings')
    for pair in findings['alternatives']:
        reasons[pair['exit']].add('supported' if pair['supported'] else 'alternative')
    for pair in findings.get('partial_gains', []):
        reasons[pair['exit']].add('partial_gain')
    for key in findings['suspicion_only']:
        reasons[key].add('suspicion')
    for early in read(folder, 'early-review')['replay']:
        reasons[early['key']].add('early')
    return reasons


def replay(run, start, case, reasons):
    enemies = start['opponents']
    distances = [dist(start['position'][:2], op['planned_position'][:2]) for op in enemies]
    serial = start['serial']
    return dict(kind='replay', source=serial, source_run=run, serial=serial,
                seed=start['plan_seed'], source_cohort=start['cohort'], level=start['level'],
                policy=case['policy'], status=case['status'], kills=case['kills'],
                reasons=[key for key in PRIORITY if key in reasons],
                layout=start['layout'], layout_changed=False, ranged=int(distances[0] >= 1800),
                source_mirrored=len(distances) == 2 and distances[0] > distances[1],
                opponents=[[op['entry'], op['level']] for op in enemies])


def candidates(run, suffix):
    if suffix == '-b5':
        from b5_cycle import candidates as feedback
        yield from feedback(run)
        return
    archive, report = DATA / 'training' / run, DATA / 'b4' / (run + suffix)
    require_closed(archive)
    manifest = read(report, 'manifest')
    files = sorted(archive.glob('field-match-*.jsonl'))
    if manifest['run'] != run or not files:
        raise ValueError('Missing or mismatched B4 archive')
    for path in [archive / 'mass_encounters.jsonl', *files]:
        if manifest['sha256'].get(path.name) != sha256(path.read_bytes()).hexdigest():
            raise ValueError(f'Stale B4 manifest for {path}')
    cases = {case['key']: case for case in read(report, 'cases')}
    signals = labels(report)
    pending = set(cases)
    for file in files:
        for start in records(file):
            if start['event'] != 'start':
                continue
            key = str(start['serial'])
            case = cases.get(key)
            if (key not in pending or case['plan'] != start['plan_seed']
                    or case['level'] != start['level']):
                raise ValueError(f'Unmatched start {run}/{key}')
            pending.remove(key)
            reasons = signals[key]
            if case.get('partial'):
                reasons.add('partial')
            if reasons and case['quality'] and case['status'] != 'won':
                yield replay(run, start, case, reasons)
    if pending:
        raise ValueError('Incomplete field-match data')


def proven_solos(runs):
    accepted = {}
    for run in runs:
        for row in records(DATA / 'training' / run / 'mass_encounters.jsonl'):
            foes = row['features']['initial_opponents']
            level = row['assignment']['level']
            if (row['quality']['usable_for_binary_win'] and len(foes) == 1
                    and row['assignment']['planned_composition'] in ('melee', 'caster')
                    and foes[0]['level'] == level):
                accepted[level, foes[0]['template']] = dict(
                    run=run, serial=row['encounter_id'], ranged=int(foes[0]['distance_yards'] >= 18))
    return accepted


def rotation_history(*plans):
    history = []
    for previous in plans:
        history.extend(previous.get('rotation', {}).get('history', []))
        history.extend(row['opponents'][0] for row in previous['rows'] if row['kind'] == 'solo')
    return dict(previous=[p['sha256'] for p in plans], history=history)


def rotate(level, models, history, proven):
    # Balance exposure across plans; do not recycle a small caster pool while
    # unseen melee templates remain. Both server melee kinds are eligible.
    seen = Counter(entry for entry, lvl in history if lvl == level)
    pool = {entry: 2 if kind == 2 else 1 for (elite, lvl, entry), kind in models.items()
            if not elite and lvl == level and kind in (1, 2, 3)}
    def key(entry):
        return seen[entry], (level, entry) not in proven, entry
    order = sorted(pool, key=key)
    layout = pool[order[0]]
    while order:
        choice = next((x for x in order if pool[x] == layout and seen[x] == seen[order[0]]), order[0])
        order.remove(choice)
        yield pool[choice], choice
        layout = 3 - pool[choice]


def schedule(level, replays, models, rotation=None, proven=None):
    pools = {k: sorted(entry for (elite, lvl, entry), kind in models.items()
                       if lvl == level and not elite and kind == k) for k in (1, 2)}
    rotated = rotate(level, models, rotation['history'], proven) if rotation else None
    rows = []
    # Original plans pad short lists to four pairs. Ranked plans never recycle.
    count = len(replays) if replays and 'priority' in replays[0] else max(4, len(replays))
    for i in range(count):
        if rotated:
            layout, entry = next(rotated)
            source = 3_100_000_000 + level * 1_000_000 + entry
        else:
            layout = 1 + (level + i) % 2
            choices = pools[layout]
            entry = choices[(level + i // 2) % len(choices)]
            source = 3_000_000_000 + level * 10000 + i
        rows.append(dict(kind='solo', level=level, cohort=len(rows), source=source,
                         source_run=None, serial=None, seed=None, layout=layout,
                         ranged=(i // 2) % 2, opponents=[[entry, level]], reasons=[]))
        if rotated:
            accepted = proven.get((level, entry))
            rows[-1]['accepted_solo'] = accepted
            if accepted:
                rows[-1]['ranged'] = accepted['ranged']
        if replays:
            rows.append({**replays[i % len(replays)], 'cohort': len(rows)})
    return rows


def ranks(report, runs):
    if (report.get('scope') != 'offline_replay_only' or report.get('install') is not False
            or not set(report['archives']).issubset(runs)):
        raise ValueError('Expected a local offline queue for these runs')
    order = {}
    for item in sorted(report['replay'], key=lambda r: -r['estimate']['lower']):
        key = item['run'], item['key']
        est = item['estimate']
        if (key in order or key[0] not in report['archives'] or est['support'] < 1
                or not 0 <= est['lower'] <= 1):
            raise ValueError('Invalid model priority')
        order[key] = dict(rank=len(order) + 1, lower=est['lower'], support=est['support'])
    return order


def ranking(row):
    if 'supported' in row['reasons']:
        return 0, 0
    if row.get('priority'):
        return 1, row['priority']['rank']
    return 2, PRIORITY.index(row['reasons'][0])


def ordered(rows):
    # Repeated arms and archived reruns can describe the same spawn.
    unique = {}
    for row in sorted(rows, key=ranking):
        mirror = row['source_mirrored'] if 'priority' not in row else None
        key = (row['layout'], row['ranged'], mirror, tuple(map(tuple, row['opponents'])))
        chosen = unique.setdefault(key, row)
        if 'priority' in row and row is not chosen:
            chosen.setdefault('duplicates', []).append({field: row[field] for field in
                                                       ('source_run', 'serial', 'reasons', 'priority')})
    return list(unique.values())


def build(runs, priority=None, frozen=None, rotation=None):
    if (not runs or runs != sorted(set(runs))
            or any(not re.fullmatch(r'[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]+', r) for r in runs)):
        raise ValueError('Expected distinct chronological run IDs')
    by_level = defaultdict(list)
    models = catalog()
    reports = {}
    queue = ranks(priority, runs) if priority is not None else {}
    for run in reversed(runs):
        proof = DATA / 'b4' / (run + '-control-proof')
        suffix = '-control-proof' if priority is not None and proof.is_dir() else '-final'
        if (DATA / 'training' / run / 'field-b5-run').is_file():
            suffix = '-b5'
        if frozen is not None:
            if frozen[run] not in (run + '-control-proof', run + '-final', run + '-b5'):
                raise ValueError('Unexpected B4 source')
            suffix = frozen[run][len(run):]
        reports[run] = run + suffix
        for row in candidates(run, suffix):
            check(row, models)
            if priority is not None:
                row['priority'] = queue.pop((run, str(row['serial'])), None)
                if row['priority'] and 'early' not in row['reasons']:
                    raise ValueError('Model references a non-early case')
            by_level[row['level']].append(row)
    if queue:
        raise ValueError('Model references an unknown early case')
    proven = proven_solos(runs) if rotation else None
    rows = [row for level in LEVELS
            for row in schedule(level, ordered(by_level[level]), models, rotation, proven)]
    lines = [runs[-1]]
    for row in rows:
        check(row, models)
        fields = [row[key] for key in ('level', 'source', 'layout', 'ranged')]
        fields.append(len(row['opponents']))
        fields.extend(x for pair in row['opponents'] for x in pair)
        lines.append('\t'.join(map(str, fields)))
    payload = ('\n'.join(lines) + '\n').encode('ascii')
    plan = dict(schema=1, sources=runs, sha256=sha256(payload).hexdigest(),
                preserved=['level', 'layout', 'opponents', 'ranged'],
                resampled=['seed', 'mirror', 'position', 'hero_state', 'native_rng'],
                rows=rows)
    if priority is not None:
        plan.update(reports=reports, priority_sha256=sha256(encode(priority)).hexdigest())
    if rotation:
        plan['rotation'] = rotation
    return plan, payload


def encode(data):
    return (json.dumps(data, indent=2, allow_nan=False) + '\n').encode()


def validate(folder):
    folder = Path(folder)
    plan = read(folder, 'plan')
    priority = read(folder, 'priority') if 'priority_sha256' in plan else None
    expected, payload = build(plan['sources'], priority, plan.get('reports'), plan.get('rotation'))
    if plan != expected or (folder / 'field-trials').read_bytes() != payload:
        raise ValueError('B5 plan differs from its sources')
    return plan


def write(tag, runs, priority_file=None, rotate_from=None):
    if not re.fullmatch('[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}', tag):
        raise ValueError('Invalid B5 tag')
    priority = json.loads(Path(priority_file).read_bytes()) if priority_file else None
    parents = rotate_from if isinstance(rotate_from, list) else [rotate_from]
    rotation = rotation_history(*(validate(path) for path in parents)) if rotate_from else None
    plan, payload = build(runs, priority, rotation=rotation)
    return persist(tag, plan, payload, priority)


def persist(tag, plan, payload, priority):
    if not re.fullmatch('[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}', tag):
        raise ValueError('Invalid B5 tag')
    folder = DATA / 'b5' / tag
    folder.mkdir(parents=True)
    (folder / 'field-trials').write_bytes(payload)
    (folder / 'plan.json').write_bytes(encode(plan))
    if priority is not None:
        (folder / 'priority.json').write_bytes(encode(priority))
    return folder


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--tag', required=True)
    parser.add_argument('--priority', type=Path)
    parser.add_argument('--rotate-from', type=Path, action='append')
    parser.add_argument('runs', nargs='+')
    args = parser.parse_args()
    destination = write(args.tag, args.runs, args.priority, args.rotate_from)
    result = validate(destination)
    print(destination, len(result['rows']), result['sha256'])
