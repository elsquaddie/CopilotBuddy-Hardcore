"""Offline B5. Estimate observed resolution and win given resolution, never install."""
import argparse
from collections import Counter, defaultdict
from dataclasses import dataclass
import json
from math import exp
from pathlib import Path

import a4_data
import a4_trace
import b_review

ROOT = Path(__file__).resolve().parents[1] / 'datasets'
RUNS = ('20261214T102815Z.6G6Kamny', '20261214T110040Z.wdyYFtyX',
        '20261214T111002Z.xGSYiZNx', '20261214T151904Z.UBHjQnfs',
        '20261214T152746Z.3G7OjYNW', '20261214T153500Z.XP5muJje')
# A4 BASE: level, resource fractions, form (categorical), count, visible enemy triples.
SCALE = (10, .25, .3, 1, 1) + (3, .4, 12) * 3
KNOWN = ('won', 'died')


@dataclass(frozen=True)
class Row:
    key: str
    group: str
    x: tuple
    y: str | None
    replay: bool


def outcome(status, quality, end, departure):
    """Continue for 3s or to a terminal outcome, whichever comes first."""
    if departure is not None and departure <= 3000:
        return None
    if quality and status in KNOWN:
        return status
    return 'unknown' if end >= 3000 else None


def episode(link, group, start, record, frames):
    initial = a4_trace.trace_start(start, frames)
    if frames[0]['ms'] != 0:
        raise ValueError('Expected a pre-decision start')
    x = tuple(a4_data.features(initial))
    first = next((f for f in frames if f['event'] == 'withdrawal'), None)
    result = record['outcome']
    status = result.get('reason') or result['status']
    y = outcome(status, not record['quality']['issues'], result['elapsed_game_ms'],
                first['ms'] if first else None)
    revisit = False
    if first and status == 'escaped':
        seen = any(e['damage'] for f in frames if f['seq'] < first['seq'] for e in f['enemies'])
        decision = b_review.withdrawal(first, seen)
        revisit = decision['early'] and decision['reserve']
    return Row(link.key, group, x, y, revisit)


def archive(run):
    folder = ROOT / 'training' / run
    final = ROOT / 'b4' / (run + '-final')
    factorial = (folder / 'field-b5-run').is_file()
    source = ROOT / 'b5' / run / 'report.json' if factorial else final / 'manifest.json'
    manifest = json.loads(source.read_bytes())
    digests = a4_data.archive(folder)
    if factorial:
        for name in ('field-b5-run', 'field-b5.json'):
            digests[name] = a4_data.sha256((folder / name).read_bytes()).hexdigest()
    if manifest['run'] != run or digests != manifest['sha256']:
        raise ValueError('Changed archive')
    records, starts, replay, *_ = a4_data.inputs(folder)
    zones, frames = a4_trace.trace_views(folder, records)
    profiles = json.loads((folder / 'profiles.json').read_bytes())
    links = list(a4_data.links_for(records, starts, replay, zones, profiles))
    groups = a4_data.components(links)
    rows = [episode(link, groups[link.key], starts[i, 'start'], records[i], frames[i])
            for link in links for i in [int(link.key)]]
    if factorial:
        return rows
    queue = json.loads((final / 'early-review.json').read_bytes())['replay']
    if {r.key for r in rows if r.replay} != {item['key'] for item in queue}:
        raise ValueError('B4 replay keys differ')
    return rows


def weight(a, b):
    distance = sum(((u-v) / s)**2 if i != 3 else float(u != v)
                   for i, (u, v, s) in enumerate(zip(a, b, SCALE, strict=True)))
    return exp(-.5 * distance)


def local(train, x):
    """Kernel frequency estimator. Unknown mass can be allocated to either outcome."""
    counts = Counter()
    for row in train:
        counts[row.y] += weight(row.x, x)
    total = sum(counts.values())
    if total < 1e-12:
        return None
    wins, deaths = counts['won'], counts['died']
    conditional = wins / (wins + deaths) if min(wins, deaths) > 0 else None
    return dict(lower=wins/total, upper=1-deaths/total, resolved_win=conditional,
                resolution=(wins+deaths)/total, support=total)


def estimate(train, test):
    if {r.group for r in train} & {r.group for r in test}:
        raise ValueError('Training and evaluation overlap')
    if any(r.y not in (*KNOWN, 'unknown') for r in train):
        raise ValueError('Excluded record in training')
    return [local(train, r.x) for r in test]


def crossfit(rows):
    if len({r.key for r in rows}) != len(rows):
        raise ValueError('Repeated episode')
    scores = {}
    for group in sorted({r.group for r in rows}):
        train = [r for r in rows if r.group != group and r.y is not None]
        test = [r for r in rows if r.group == group]
        counts = Counter(r.y for r in train)
        for row, value in zip(test, estimate(train, test), strict=True):
            if value:
                known = counts['won'] + counts['died']
                value.update(resolution_base=known/len(train),
                             resolved_win_base=counts['won']/known if known else None)
            scores[row.key] = value
    return scores


def metrics(pairs):
    if not pairs:
        return {'n': 0}
    bins = defaultdict(list)
    for p, y in pairs:
        bins[min(int(p*5), 4)].append((p, y))
    summary = [dict(index=i, n=len(items), predicted=sum(p for p, _ in items)/len(items),
                    observed=sum(y for _, y in items)/len(items)) for i, items in sorted(bins.items())]
    return dict(n=len(pairs), events=sum(y for _, y in pairs), bins=summary,
                brier=sum((p-y)**2 for p, y in pairs)/len(pairs),
                ece=sum(b['n'] * abs(b['observed']-b['predicted']) for b in summary)/len(pairs))


def collect(rows, scores, results):
    for row in rows:
        value = scores[row.key]
        if row.y is None or value is None:
            continue
        known = row.y in KNOWN
        for name, target in [('resolution', known), ('resolved_win', row.y == 'won')]:
            if name == 'resolved_win' and not known:
                continue
            if value[name] is not None:
                results[name].append((value[name], int(target)))
                results[name+'_base'].append((value[name+'_base'], int(target)))


def study(runs, limit):
    results, summaries, queue = defaultdict(list), {}, []
    for run in runs:
        rows = archive(run)
        scores = crossfit(rows)
        collect(rows, scores, results)
        summaries[run] = dict(n=len(rows), groups=len({r.group for r in rows}),
                              labels=Counter(r.y or 'excluded' for r in rows),
                              replay=sum(r.replay for r in rows))
        for row in rows:
            if row.replay:
                queue.append(dict(run=run, key=row.key, group=row.group, estimate=scores[row.key]))
    # Queue for additional experiments, never an action. Require one equivalent observation.
    eligible = [r for r in queue if r['estimate'] and r['estimate']['support'] >= 1]
    eligible.sort(key=lambda r: -r['estimate']['lower'])
    return dict(install=False, scope='offline_replay_only', archives=summaries,
                eligible_wins=sum(s['labels']['won'] for s in summaries.values()),
                eligible_deaths=sum(s['labels']['died'] for s in summaries.values()),
                metrics={k: metrics(results[k]) for k in
                         ('resolution', 'resolution_base', 'resolved_win', 'resolved_win_base')},
                queued=len(queue), supported=len(eligible), replay=eligible[:limit])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--run', choices=RUNS)
    parser.add_argument('--limit', type=int, default=10)
    args = parser.parse_args()
    print(json.dumps(study([args.run] if args.run else RUNS, max(0, args.limit)), allow_nan=False))
