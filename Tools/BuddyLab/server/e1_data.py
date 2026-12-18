"""Read only closed B1–B5 archives. No scoring, policy changes or game adapter."""
from collections import Counter, defaultdict
from dataclasses import dataclass, replace
from hashlib import sha256
import json
from pathlib import Path

import a1_trace
import a4_data
from a4_data import Link, TARGETS
import a4_trace
import b5_model
import b_trials
from e1_features import FEATURES, observe
import field_match
from mass_compare import load as encounters
from trial_archive import IDS, require_closed

RUNS = (*b5_model.RUNS, '20261214T155736Z.q1U3g4Hi', '20261214T160458Z.fTJpCS7C')
TIMES = (0, 1000, 3000)
RESOLVED = ('died', 'won', 'escaped')
FAILURES = ('no_separation', 'timeout')


@dataclass(frozen=True)
class Sample:
    episode: str
    run: str
    group: str
    hero: int
    slot: int
    seed: int
    point: tuple
    pair: tuple
    replay: str
    zone: int
    actual_zone: int
    tactic: str
    composition: str
    kind: str
    ms: int
    x: tuple
    target: str
    rule: tuple
    labels: dict[str, int | None]


def labels(status, at, extra_ms):
    """An interrupted battle does not reveal whether the hero would win or die."""
    known = status in RESOLVED
    closed = known or status in FAILURES
    y = dict.fromkeys(TARGETS)
    if known:
        y.update({name: int(status == name) for name in RESOLVED})
    if closed:
        y.update({name: int(status == name) for name in FAILURES})
    # First new aggression is a separate event. Never count an incident
    # already observed at decision time as a future negative.
    if extra_ms is None and closed:
        y['extra_attacker'] = 0
    elif extra_ms is not None and extra_ms > at:
        y['extra_attacker'] = 1
    return y


def groups(links):
    """Join all arms by plan seed and transitive links to original trials."""
    parent, seeds, episodes = {}, {}, set()

    def find(node):
        while parent.setdefault(node, node) != node:
            node = parent[node]
        return node

    def join(a, b):
        first, last = sorted((find(a), find(b)))
        parent[last] = first

    for link in links:
        if link.key in episodes:
            raise ValueError('Duplicate E1 episode')
        episodes.add(link.key)
        join(link.key, seeds.setdefault(link.seed, link.key))
        if link.replay:
            join(link.key, link.replay)
    return {episode: find(episode) for episode in sorted(episodes)}


def verify_archive(path, run, hashes):
    manifest = json.loads(path.read_bytes())
    if manifest['run'] != run or hashes != manifest['sha256']:
        raise ValueError('Changed archive or mismatched run')
    return sha256(path.read_bytes()).hexdigest()


def source(data, run):
    if not IDS.fullmatch(run):
        raise ValueError('Invalid E1 archive identifier')
    folder = data / 'training' / run
    require_closed(folder)
    hashes = a4_data.archive(folder)
    path = data / 'b4' / (run + '-final') / 'manifest.json'
    plans = defaultdict(list)
    if (folder / 'field-b5-run').is_file():
        path = data / 'b5' / run / 'report.json'
        for name in ('field-b5-run', 'field-b5.json'):
            hashes[name] = sha256((folder / name).read_bytes()).hexdigest()
        for row in json.loads((folder / 'field-b5.json').read_bytes())['rows']:
            plans[row['level']].append(row)
    digest = verify_archive(path, run, hashes)
    return folder, plans, dict(manifest=digest, sha256=hashes)


def identity(start, plans, parent, events):
    replay = [e for e in events if e['event'] == 'field_replay']
    if not replay:
        if plans:
            raise ValueError('Missing B5 replay')
        return 'field', ''
    event, = replay
    if event['before'] != start['serial']:
        raise ValueError('Replay for wrong encounter')
    source_id = event['id']
    if not plans:
        return 'replay', f'{parent}:{source_id}'
    candidates = plans[start['level']]
    spec = candidates[start['cohort'] % len(candidates)]
    actual = [[unit['entry'], unit['level']] for unit in start['opponents']]
    if (source_id, start['layout'], actual) != (spec['source'], spec['layout'], spec['opponents']):
        raise ValueError('Mismatched B5 lineage')
    return spec['kind'], f"{spec['source_run'] or 'solo'}:{source_id}"


def tactic(events, serial):
    stamp, = (e for e in events if e['event'] == 'b_assignment')
    if stamp['id'] != serial:
        raise ValueError('Wrong E1 tactical assignment')
    rotations = [e for e in events if e['event'] == 'b5_assignment']
    if rotations:
        arm, = rotations
        if arm['id'] != serial:
            raise ValueError('Wrong B5 assignment')
        return f"B5/{arm['before']}"
    return f"B/{stamp['before']}/{stamp['after']}"


def histories(folder):
    rows = {r['encounter_id']: r for r in encounters(folder / 'mass_encounters.jsonl')}
    starts = {(s['serial'], 'start'): s for s in field_match.load(folder) if s['event'] == 'start'}
    counts, events = a1_trace.signals(folder)
    timelines = a1_trace.timeline(folder)
    expected = {a1_trace.key(r) for r in rows.values()}
    if counts['open'] or events.keys() != expected or timelines.keys() != expected or len(starts) != len(rows):
        raise ValueError('Incomplete E1 trial ledger')
    zones = {i: frames[0]['zone_id'] for (i, _), frames in timelines.items()}
    profiles = json.loads((folder / 'profiles.json').read_bytes())
    for link in a4_data.links_for(rows, starts, {}, zones, profiles):
        serial = int(link.key)
        row = rows[serial]
        frames = timelines[serial, link.hero]
        if row['run'] != folder.name or frames[0]['ms'] != 0:
            raise ValueError('Unverified E1 start')
        a4_trace.verified(frames[0], row, folder.name)
        a1_trace.verify(frames, row['outcome'])
        yield link, row, starts[serial, 'start'], events[serial, link.hero], frames


def landmarks(row, start, frames, coverage):
    for at in TIMES:
        counts = coverage[str(at)]
        if row['quality']['issues']:
            counts['issues'] += 1
        elif row['outcome']['elapsed_game_ms'] <= at:
            counts['ended'] += 1
        else:
            observation = observe(start, frames, at)
            if observation is None:
                counts['missing_or_stale'] += 1
            else:
                counts['usable'] += 1
                yield at, *observation


def archive(data, run, links, coverage, archives):
    folder, plans, archives[run] = source(data, run)
    parent = (folder / 'field-trials').read_text(encoding='utf8').splitlines()[0]
    seeds = {}
    for raw, row, start, events, frames in histories(folder):
        kind, replay = identity(start, plans, parent, events)
        link = replace(raw, key=f'{run}:{raw.key}', replay=replay)
        if seeds.setdefault((link.slot, start['cohort']), link.seed) != link.seed:
            raise ValueError('Different seeds in experimental arms')
        links.append(link)
        outcome = row['outcome']
        target = outcome.get('reason') or outcome['status']
        extra = b_trials.first_extra(events, frames, target)
        arm = tactic(events, int(raw.key))
        for at, x, rule in landmarks(row, start, frames, coverage):
            yield Sample(link.key, run, '', link.hero, link.slot, link.seed, link.point, link.pair, replay,
                         link.zone, link.actual_zone, arm, row['assignment']['planned_composition'],
                         kind, at, x, target, rule, labels(target, at, extra))
    archives[run]['plans'] = len(seeds)


def load(root: Path, runs=RUNS):
    links, archives = [], {}
    coverage = {str(ms): Counter() for ms in TIMES}
    rows = [r for run in runs for r in archive(root / 'datasets', run, links, coverage, archives)]
    lineage = groups(links)
    if not rows:
        raise ValueError('Empty E1 sample')
    meta = dict(archives=archives, episodes=len(links), groups=len(set(lineage.values())),
                coverage=coverage, features=FEATURES)
    return [replace(r, group=lineage[r.episode]) for r in rows], meta
