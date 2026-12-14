"""C1 local atlas. No commands or writes to a running simulation."""
from dataclasses import replace
from hashlib import sha256
from pathlib import Path

import c1_actors
from c1_space import Fact, Point, Space, finite, priority
from c1_terrain import sample

LOCAL = frozenset(('road','height','passage'))


def verify(root, map_id):
    folder = root/'c1'
    lines = (folder/'catalog.sha256').read_text('ascii').splitlines()
    for group in ('actors','paths','transports'):
        path = folder/f'{group}-{map_id}.tsv'
        digest = sha256(path.read_bytes()).hexdigest()
        if lines.count(digest+'  '+path.name) != 1:
            raise ValueError('Unverified spatial catalog: '+path.name)


def transports(root, map_id, seen):
    source = f'c1/transports-{map_id}.tsv'
    for line in (root/source).read_text('ascii').splitlines():
        guid,entry,x,y,z = line.split('\t')
        # Type 11 also includes doors. An anchor does not prove a platform is present.
        yield Fact('transport',guid,map_id,float(x),float(y),float(z),source,seen,86400,
                   value=dict(entry=int(entry),platform=None),radius=4)


def catalog(root, map_id, seen, level):
    if not (root/f'world-index/map-{map_id}.json').is_file():
        raise ValueError('Missing world index')
    verify(root,map_id)
    facts = list(c1_actors.facts(root,map_id,seen,level))
    facts.extend(transports(root,map_id,seen))
    verify(root,map_id)
    return facts


def describe(f, point):
    return dict(key=f.key, map_id=f.map_id, xyz=(f.x,f.y,f.z), end=f.end,
                heading=f.heading, radius=f.radius, here=f.overlaps(point,0),
                source=f.source, rank=f.rank, seen=f.seen, review=f.review,
                value=dict(f.value))


def combine(point, facts):
    layers = {}
    for f in facts:
        if f.layer in LOCAL and not f.overlaps(point,0):
            continue
        layers.setdefault(f.layer,[]).append(f)
    # Mesh, previously measured passage and a fresh blockage may use different keys.
    passage = max(layers.get('passage',()),key=priority,default=None)
    height = max(layers.get('height',()),key=priority,default=None)
    return dict(map_id=point.map_id, xyz=(point.x,point.y,point.z), heading=point.heading,
                walkable=passage.value['walkable'] if passage else None,
                height=height.z if height else None,
                layers={k:[describe(f,point) for f in rows] for k,rows in layers.items()})


class Atlas:
    """Keep independent games, player levels and replay clocks in separate instances."""
    def __init__(self, root: Path, level: int, seen: float, *, assets=None):
        if type(level) is not int or not 1 <= level <= 80 or not finite(seen):
            raise ValueError('Invalid atlas profile')
        self.root, self.level, self.seen = root,level,seen
        self.assets = assets
        self.space = Space()
        self.loaded = set()
        self.clock = None
        self.recent = {}
        self.last = seen

    def load(self, map_id):
        if map_id in self.loaded:
            return
        for f in catalog(self.root,map_id,self.seen,self.level):
            self.space.add(f)
        self.loaded.add(map_id)

    def replay(self, run):
        import c1_memory
        observations = c1_memory.facts(self.root,run,self.seen)
        self.bind(('training',run))
        for f in observations:
            self.space.add(f)
        return len(observations)

    def bind(self, clock):
        if self.clock is not None and self.clock != clock:
            raise ValueError('Use a separate atlas for each replay clock')
        self.clock = clock

    def observe(self, frame, session):
        import c1_frame
        if frame['Level'] != self.level:
            raise ValueError('Rebuild the atlas for the new level')
        facts = list(c1_frame.facts(frame,session))
        now = frame['Time']
        if now < self.last:
            raise ValueError('Out of order observation')
        self.bind(('frame',session))
        self.last = now
        # Keep at most the latest position per actor, for the lifetime of one observation.
        self.recent = {k:f for k,f in self.recent.items()
                       if f.review > now and f.map_id == frame['Map']}
        self.recent.update((f.identity,f) for f in facts)
        return len(facts)

    def death(self, map_id, spawn, entry, when):
        # Only a confirmed local spawn ID may start a timer, never a template match.
        key = (map_id,'respawn',spawn)
        timers = [f for f in self.space.history.get(key,()) if f.rank == 0]
        if len(timers) != 1 or timers[0].value['entry'] != entry:
            raise ValueError('Unbound spawn')
        timer = c1_actors.respawn_after(timers[0],when)
        self.space.add(timer)
        # No guaranteed absence throughout the nominal respawn interval.
        for layer in ('aggro','guard','rest','service'):
            self.space.add(replace(timer,layer=layer,rank=2,ttl=min(timer.ttl,1.),present=False))

    def at(self, point: Point, now: float, reach=0.):
        found = self.space.near(point,now,reach)
        if now < self.last:
            raise ValueError('Query predates latest snapshot')
        found.extend(f for f in self.recent.values() if f.map_id == point.map_id
                     and f.active(now,point.heading) and f.overlaps(point,reach))
        mesh = sample(self.root,point.map_id,point.x,point.y,point.z,now,assets=self.assets)
        return dict(time=now, level=self.level, catalog=point.map_id in self.loaded
                    and self.seen <= now < self.seen+c1_actors.TTL,
                    **combine(point,found+mesh))
