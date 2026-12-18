"""Estimate the cost of one verified C2 leg, in game seconds and recovery units.

The input geometry must already have been checked by Detour. A road texture
discounts effort only. No risk score can override a block.
"""
from dataclasses import dataclass, field
from math import atan2, ceil, dist, hypot
from c1_actors import TTL
from c1_space import FLOOR_GAP, Point, finite, priority
from c1_terrain import sample


# Transparent planning costs, not fitted survival probabilities. At the edge
# of aggro reserve eight seconds for evasion and a quarter recovery cycle.
MARGIN = 8.
INCIDENT = {'death':30., 'b_extra':12.}


def _mix(a,b,t):
    return tuple(x+(y-x)*t for x,y in zip(a,b))


def _limit(t):
    return max(0.,min(1.,t))


def _cuts(f,a,b):
    """Split where the closest point on a patrol segment switches to an endpoint."""
    if f.end is None:
        return []
    dx,dy = f.end[0]-f.x, f.end[1]-f.y
    change = dx*(b[0]-a[0])+dy*(b[1]-a[1])
    if not change:
        return []
    base = dx*(f.x-a[0])+dy*(f.y-a[1])
    return [(base+offset)/change for offset in (0,dx*dx+dy*dy)]


def _clearance(f,a,b):
    """On each linear piece minimize XY distance subject to the C1 floor test."""
    def relative(p):
        q = f.closest(Point(f.map_id,*p))
        return tuple(x-y for x,y in zip(p,q))
    x,y,z = relative(a)
    dx,dy,dz = (u-v for u,v in zip(relative(b),(x,y,z)))
    low,high = 0.,1.
    if dz:
        u,v = sorted(((-FLOOR_GAP-z)/dz,(FLOOR_GAP-z)/dz))
        low,high = max(0.,u),min(1.,v)
    elif abs(z)>FLOOR_GAP:
        return float('inf')
    if low>high:
        return float('inf')
    norm = dx*dx+dy*dy
    t = max(low,min(high,-(x*dx+y*dy)/norm)) if norm else low
    return hypot(x+t*dx,y+t*dy)-f.radius


def _still_relevant(f,t):
    return t<f.review or (f.layer=='aggro' and f.rank==2 and f.present)


def _windows(facts,a,b,start,seconds,due):
    # Slice at observed expiries, never peek at later frames in an archive.
    cuts = {0.,1.}
    if seconds:
        cuts.add(_limit((due-start)/seconds))
    for f in facts:
        cuts.update(map(_limit,_cuts(f,a,b)))
        if seconds:
            cuts.add(_limit((f.review-start)/seconds))
    parts = sorted(cuts)
    for lo,hi in zip(parts,parts[1:]+[1.]):
        eta = start+lo*seconds
        f = max((f for f in facts if _still_relevant(f,eta)),key=priority,default=None)
        if f and f.present:
            gap = _clearance(f,_mix(a,b,lo),_mix(a,b,hi))
            if gap<MARGIN:
                yield f,gap,eta,eta>=due


def _candidates(atlas,mid,span,now):
    # C1's spatial broad phase also covers long or wide segments. Contact and
    # height are decided analytically below rather than by the sampling stride.
    space = atlas.space
    for key in space._keys(mid,span/2+MARGIN):
        if key[1] in ('aggro','patrol','incident','passage'):
            facts = [f for f in space.history[key] if f.active(now,mid.heading)]
            if facts:
                yield facts
    for f in atlas.recent.values():
        if f.map_id==mid.map_id and f.active(now,mid.heading):
            yield [f]


def _exposure(level,value,gap):
    high = value.get('high',value.get('level',level))
    relative = min(2.,max(.5,1.+(high-level)*.1))
    if value.get('elite'):
        relative *= 2
    return relative*(1.-max(gap,0.)/MARGIN)


def _due(atlas,f,now):
    if f.layer not in ('aggro','patrol'):
        return float('inf')
    key = (f.map_id,'respawn',f.value.get('spawn') or f.key)
    timer = atlas.space.resolve(key,now)
    if timer and 'likely_at' in timer.value:
        return timer.value['likely_at']
    return float('inf')


@dataclass
class _Leg:
    atlas: object
    target: str | None
    chasing: bool
    tracked: frozenset
    blocks: set = field(default_factory=set)
    enemies: dict = field(default_factory=dict)
    incidents: dict = field(default_factory=dict)
    due: set = field(default_factory=set)

    def record(self,f,gap,eta,due):
        if f.layer=='incident':
            key = f"{f.source}:{f.value['serial']}"
            weight = INCIDENT.get(f.value['kind'],6.)*(1.-max(gap,0.)/MARGIN)
            self.incidents[key] = max(self.incidents.get(key,0.),weight)
        elif f.layer=='passage':
            if gap<=0 and not f.value['walkable']:
                self.blocks.add('blocked_observation')
        elif f.layer=='aggro' or f.value.get('hostile'):
            self.enemy(f,gap,eta,due)

    def enemy(self,f,gap,eta,due):
        key = f.value.get('spawn') or f.key
        if key in self.tracked:
            return
        pressure = _exposure(self.atlas.level,f.value,gap)
        self.enemies[key] = max(self.enemies.get(key,0.),pressure)
        if due and gap<=0:
            self.due.add(key)
        if gap>0 or key==self.target:
            return
        self.block(f,eta)

    def block(self,f,eta):
        if self.chasing:
            self.blocks.add('pursuit_group')
        elif eta>=f.review:
            self.blocks.add('stale_aggro')
        else:
            self.blocks.add('new_aggro' if f.layer=='aggro' else 'patrol_unresolved')

    def result(self,total,seconds,road,climb):
        pressure = sum(self.enemies.values())
        hazards = (['enemy:'+key for key in self.enemies]+['incident:'+key for key in self.incidents]
                   +['respawn:'+key for key in self.due])
        # One recovery unit per 200 off-road yards or 100 uphill yards.
        supplies = max(0.,total-road)/200+climb/100+pressure*.25
        risk = 8*pressure+sum(self.incidents.values())+4*len(self.due)
        return dict(seconds=seconds,distance=total,road=road,risk=risk,supplies=supplies,
                    blocks=sorted(self.blocks),hazards=sorted(hazards))


def _road(atlas,map_id,a,b,length,now):
    count = max(1,ceil(length/2))
    hits = 0
    for i in range(count):
        p = _mix(a,b,(i+.5)/count)
        layers = sample(atlas.root,map_id,*p,now,assets=atlas.assets)
        hits += any(f.layer=='road' for f in layers)
    return length*hits/count


def _check(atlas,map_id,points,now,depart,speed):
    if not all(map(finite,(now,depart,speed))) or speed<=0 or not atlas.last<=now<=depart:
        raise ValueError('Invalid C2 timeline')
    if not points:
        raise ValueError('No path')
    for xyz in points:
        if len(xyz)!=3:
            raise ValueError('Expected XYZ')
        Point(map_id,*xyz)


def assess(atlas,map_id,points,depart,speed,*,target=None,chasing=False,tracked=frozenset(),now=None):
    """Evaluate a single leg on the atlas known at now, including departure delays."""
    now = depart if now is None else now
    _check(atlas,map_id,points,now,depart,speed)
    leg = _Leg(atlas,target,chasing,tracked)
    total = road = climb = 0.
    for a,b in zip(points,points[1:] or points):
        length = dist(a,b)
        heading = atan2(b[1]-a[1],b[0]-a[0]) if length else None
        mid = Point(map_id,*_mix(a,b,.5),heading)
        for facts in _candidates(atlas,mid,length,now):
            due = _due(atlas,facts[0],now)
            for hit in _windows(facts,a,b,depart+total/speed,length/speed,due):
                leg.record(*hit)
        road += _road(atlas,map_id,a,b,length,now)
        total += length
        climb += max(0.,b[2]-a[2])
    if map_id not in atlas.loaded or depart+total/speed>=atlas.seen+TTL:
        leg.blocks.add('catalog_expired')
    return leg.result(total,total/speed,road,climb)
