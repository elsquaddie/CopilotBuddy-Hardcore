"""C1. One local spatial index per clock domain and hero profile, in game yards/seconds."""
from dataclasses import dataclass, field
from math import cos, floor, hypot, isfinite
from typing import Iterable


CELL = 32
FLOOR_GAP = 4.0
LAYERS = frozenset(('aggro', 'patrol', 'respawn', 'service', 'guard', 'rest', 'passage',
                    'height', 'road', 'incident', 'transport'))


def finite(v):
    return type(v) in (float, int) and isfinite(v)


def location(map_id, xyz, heading):
    if type(map_id) is not int or map_id < 0:
        raise ValueError('Invalid map')
    if len(xyz) != 3 or not all(finite(v) and abs(v) <= 100000 for v in xyz):
        raise ValueError('Expected finite game coordinates')
    if heading is not None and not finite(heading):
        raise ValueError('Invalid approach')


@dataclass(frozen=True, slots=True)
class Point:
    map_id: int
    x: float
    y: float
    z: float
    heading: float | None = None

    def __post_init__(self):
        location(self.map_id, (self.x, self.y, self.z), self.heading)


@dataclass(frozen=True, slots=True)
class Fact:
    layer: str
    key: str
    map_id: int
    x: float
    y: float
    z: float
    source: str
    seen: float
    ttl: float
    radius: float = 0.
    heading: float | None = None
    value: dict = field(default_factory=dict)
    end: tuple[float, float, float] | None = None
    rank: int = 0
    present: bool = True

    def __post_init__(self):
        location(self.map_id, (self.x, self.y, self.z), self.heading)
        if self.end is not None:
            location(self.map_id, self.end, None)
        self._check_content()
        self._check_scope()

    def _check_content(self):
        if not all(isinstance(s, str) and s.strip() for s in (self.key, self.source)):
            raise ValueError('Missing identity or provenance')
        if self.layer not in LAYERS or not isinstance(self.value, dict):
            raise ValueError('Unknown layer or missing metadata')
        if self.layer == 'passage' and type(self.value.get('walkable')) is not bool:
            raise ValueError('Passage needs explicit evidence')

    def _check_scope(self):
        if not all(map(finite, (self.seen, self.ttl, self.radius))) or self.ttl <= 0 or self.radius < 0:
            raise ValueError('Invalid spatial or temporal extent')
        if not finite(self.review):
            raise ValueError('Invalid expiry')
        if type(self.rank) is not int or self.rank not in range(3) or type(self.present) is not bool:
            raise ValueError('Invalid observation kind')

    @property
    def identity(self):
        return self.map_id, self.layer, self.key

    @property
    def review(self):
        return self.seen + self.ttl

    def active(self, now, heading):
        if not self.seen <= now < self.review:
            return False
        # Threats and incidents are relevant on the return too. Only passage is directional.
        if self.layer != 'passage' or self.heading is None:
            return True
        return heading is not None and cos(self.heading - heading) >= .5

    def closest(self, p):
        if self.end is None:
            return self.x, self.y, self.z
        dx, dy, dz = self.end[0]-self.x, self.end[1]-self.y, self.end[2]-self.z
        scale = dx*dx + dy*dy
        dot = (p.x-self.x)*dx + (p.y-self.y)*dy
        t = min(1., max(0., dot/scale)) if scale else 0.
        return self.x + t*dx, self.y + t*dy, self.z + t*dz

    def overlaps(self, point, reach):
        x,y,z = self.closest(point)
        return (abs(point.z-z) <= FLOOR_GAP and
                hypot(point.x-x, point.y-y) <= self.radius + reach)


def cells(a, b, pad):
    return range(floor((min(a,b)-pad)/CELL), floor((max(a,b)+pad)/CELL)+1)


def priority(fact):
    # Equal-time disagreements keep danger visible and don't grant passage.
    conservative = (not fact.value.get('walkable', False) if fact.layer == 'passage'
                    else fact.present == (fact.layer in ('aggro','incident','patrol','transport')))
    return fact.rank, fact.seen, conservative, fact.source, fact.x, fact.y, fact.z


class Space:
    """Cells point to identities. Resolve observations globally before testing distance.

    An actor observed in another cell must not leave a ghost at its catalog position.
    Each polyline segment or independent incident has its own stable key.
    """
    def __init__(self, facts: Iterable[Fact] = ()):
        self.history = {}
        self.grid = {}
        self.wide = {}
        for fact in facts:
            self.add(fact)

    def add(self, f):
        key = f.identity
        self.history.setdefault(key, []).append(f)
        x,y,_ = f.end or (f.x,f.y,f.z)
        xs, ys = cells(f.x,x,f.radius), cells(f.y,y,f.radius)
        if len(xs)*len(ys) > 256:
            self.wide.setdefault(f.map_id, set()).add(key)
            return
        for i in xs:
            for j in ys:
                self.grid.setdefault((f.map_id,i,j),set()).add(key)

    def resolve(self, key, now, heading=None):
        active = (f for f in self.history.get(key,()) if f.active(now,heading))
        return max(active, key=priority, default=None)

    def _keys(self, point, reach):
        keys = set(self.wide.get(point.map_id, ()))
        for i in cells(point.x,point.x,reach):
            for j in cells(point.y,point.y,reach):
                keys.update(self.grid.get((point.map_id,i,j),()))
        return sorted(keys)

    def near(self, point, now, reach=0.):
        if not finite(now) or not finite(reach) or not 0 <= reach <= 256:
            raise ValueError('Invalid time or search range')
        result = []
        for key in self._keys(point,reach):
            f = self.resolve(key, now, point.heading)
            if f and f.present and f.overlaps(point,reach):
                result.append(f)
        return result
