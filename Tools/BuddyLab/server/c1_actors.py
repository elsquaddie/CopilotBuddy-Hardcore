"""Tauren druid catalog hints. The world index owns eligibility, SQL adds spawn metadata."""
from collections import Counter, defaultdict
from dataclasses import dataclass, replace
import json
from math import dist
from pathlib import Path
from typing import Iterable

from c1_space import Fact


# Same mask as Observation.cs (FACTION_MASK_PLAYER | FACTION_MASK_HORDE).
GROUPS = 1 | 4
GUARD = 0x8000  # CreatureData.h
SERVICES = {2: 'quest', 16: 'trainer', 128: 'vendor', 4096: 'repair', 8192: 'flight',
            65536: 'inn', 131072: 'bank', 2097152: 'auction', 4194304: 'stable'}
TTL = 86400
POINT_LIMIT = 100
HEIGHT_LIMIT = 20


@dataclass(frozen=True)
class Actor:
    key: str
    flags: int = 0
    extra: int = 0
    motion: int = 0
    wander: float = 0.
    path: int = 0
    faction: int | None = None
    detection: float = 20.


def _rows(path):
    if path.is_file():
        with path.open(encoding='utf-8-sig') as file:
            for row in file:
                yield row.rstrip('\r\n').split('\t')


def _actors(path):
    # Never transfer a spawn ID to a different position or bind an ambiguous duplicate.
    records = {}
    for row in _rows(path):
        guid, entry, x, y, z, flags, extra, motion, wander, route, faction, detect = row
        key = int(entry), float(x), float(y), float(z)
        records[key] = None if key in records else Actor(
            str(int(guid)), int(flags), int(extra), int(motion), float(wander),
            int(route), int(faction), float(detect))
    return records


def _paths(path):
    points = defaultdict(list)
    for route, seq, x, y, z in _rows(path):
        points[int(route)].append((int(seq), (float(x), float(y), float(z))))
    for path_points in points.values():
        path_points.sort()
    return points


def _segments(points):
    # A sparse jump may be a transport or script. Never close a loop by assumption.
    for (i, a), (j, b) in zip(points, points[1:]):
        if j == i + 1 and 0 < dist(a,b) <= POINT_LIMIT and abs(a[2]-b[2]) <= HEIGHT_LIMIT:
            yield i, a, b


def _patrol(actor, paths, base, value, radius):
    if actor.motion == 1 and 0 < actor.wander <= POINT_LIMIT:
        yield replace(base, layer='patrol', radius=radius + actor.wander,
                      value=dict(value, movement='wander', wander=actor.wander))
    elif actor.motion == 2 and actor.path:
        source = f'{base.source}+c1/paths-{base.map_id}.tsv'
        for seq, (x,y,z), end in _segments(paths.get(actor.path, ())):
            yield replace(base, layer='patrol', key=f'{actor.key}:{actor.path}:{seq}',
                          x=x, y=y, z=z, end=end, source=source, radius=radius,
                          value=dict(value, movement='waypoint', path=actor.path, point=seq))


def _radius(actor, level, high):
    # Creature::GetAggroRange at the high end of the template level range.
    # Rate 1, without auras, LOS, reputation or scripted modifiers.
    if actor.detection < 1:
        return 0.
    return min(45., max(5., actor.detection + min(25, high-level)))


def _friendly(actor, base):
    if actor.extra & GUARD:
        yield replace(base, layer='guard')
    services = [name for mask, name in SERVICES.items() if actor.flags & mask]
    if services:
        yield replace(base, layer='service', value=dict(base.value, services=services))
    if 'inn' in services:
        yield replace(base, layer='rest', value=dict(base.value, kind='innkeeper'))


def _layers(base, actor, paths, row, level):
    if row['Respawn'] > 0:
        yield replace(base, layer='respawn', value=dict(base.value, delay=row['Respawn']))
    hostile = base.value['hostile']
    radius = _radius(actor, level, row['High']) if hostile else 0.
    if radius:
        yield replace(base, layer='aggro', radius=radius)
    if not hostile:
        yield from _friendly(actor, base)
    if radius or actor.extra & GUARD:
        yield from _patrol(actor, paths, base, base.value, radius)


def _locations(rows, actors):
    def key(row):
        return (row['Entry'], *(row['Pos'][axis] for axis in 'XYZ'))
    occurrences = Counter(key(row) for row in rows)
    for row in rows:
        if row['Entry'] <= 0:
            continue
        pos = key(row)
        if occurrences[pos] > 1:
            actors.pop(pos, None)
        actor = actors.get(pos)
        if actor is None:
            actor = Actor('catalog:' + ':'.join(map(str, (*pos, occurrences[pos]))))
        occurrences[pos] -= 1
        yield row, pos[1:], actor


def facts(root: Path, map_id: int, seen: float, level: int) -> Iterable[Fact]:
    if not 1 <= level <= 80:
        raise ValueError('Expected player level 1..80')
    source = f'world-index/map-{map_id}.json'
    if not (root / source).is_file():
        return
    extra = f'c1/actors-{map_id}.tsv'
    actors = _actors(root / extra)
    paths = _paths(root / 'c1' / f'paths-{map_id}.tsv')
    rows = json.loads((root / source).read_bytes())
    for row, xyz, actor in _locations(rows, actors):
        origin = source + '+' + extra if actor.faction is not None else source
        value = dict(entry=row['Entry'], low=row['Low'], high=row['High'], elite=row['Elite'],
                     optional=row['Optional'], enemy_groups=row['EnemyGroups'], confirmed=False,
                     hostile=bool(row['EnemyGroups'] & GROUPS),
                     faction=actor.faction, spawn=actor.key if actor.faction is not None else None,
                     level=level, detection=actor.detection)
        base = Fact('aggro', actor.key, map_id, *xyz, origin, seen, TTL, value=value)
        yield from _layers(base, actor, paths, row, level)


def respawn_after(timer: Fact, dead_at: float) -> Fact:
    """Only for a confirmed death of this exact spawn on the same game clock."""
    if timer.layer != 'respawn' or timer.rank != 0 or not timer.value.get('spawn'):
        raise ValueError('Expected a bound catalog timer')
    if not timer.seen <= dead_at < timer.seen + timer.ttl:
        raise ValueError('Death outside timer validity')
    delay = timer.value['delay']
    return replace(timer, seen=dead_at, ttl=min(delay, timer.seen + timer.ttl - dead_at),
                   source=timer.source + '+death', rank=1,
                   value=dict(timer.value, likely_at=dead_at + delay))
