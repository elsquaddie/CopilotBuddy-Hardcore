"""Define control membership from identities and geography before reading outcomes."""
from collections import defaultdict
from dataclasses import dataclass
from math import dist


@dataclass(frozen=True)
class Fold:
    train: frozenset
    test: frozenset


def _keys(row):
    yield 'hero', row.hero
    yield 'slot', row.slot
    yield 'plan', row.group
    yield 'seed', row.seed
    yield 'composition', tuple(sorted(row.pair))
    for zone in (row.zone, row.actual_zone):
        if zone:
            yield 'zone', zone


def _fold(starts, zone):
    test = [s for s in starts if s.zone == zone]
    reserved = {k for row in test for k in _keys(row)}
    places = {s.point for s in test}

    def distant(point):
        return all(point[0] != other[0] or dist(point[1:], other[1:]) > 1500 for other in places)

    train = frozenset(s.episode for s in starts if reserved.isdisjoint(_keys(s)) and distant(s.point))
    return Fold(train, frozenset(s.episode for s in test))


def holdouts(rows):
    starts = [s for s in rows if s.ms == 0]
    episodes = {s.episode for s in rows}
    if len(starts) != len(episodes) or {s.episode for s in starts} != episodes:
        raise ValueError('Expected one start per episode')
    return {z: _fold(starts, z) for z in sorted({s.zone for s in starts})}


def sequences(rows, at):
    windows = defaultdict(dict)
    for s in rows:
        if s.ms in windows[s.episode]:
            raise ValueError('Duplicate observation')
        windows[s.episode][s.ms] = s
    required = {0: (0,), 1000: (0, 1000), 3000: (0, 1000, 3000)}[at]
    return [tuple(items[t] for t in required) for _, items in sorted(windows.items())
            if items.keys() >= set(required)]


def refusal(novel, positives, negatives):
    if positives + negatives == 0:
        return 'no_labels'
    if min(positives, negatives) == 0:
        return 'one_class'
    if min(positives, negatives) < 3:
        return 'few_groups'
    return 'unfamiliar' if novel else None
