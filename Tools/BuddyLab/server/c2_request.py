"""Local C2 planning inputs. All positions are XYZ on a single map and game clock."""
from dataclasses import dataclass
from math import ceil, dist

from c1_space import Point, finite, location


@dataclass(frozen=True)
class Goal:
    name: str
    pos: tuple
    spawn: str | None = None
    work: float = 0.
    supplies: float = 0.

    def validate(self,map_id):
        location(map_id,self.pos,None)
        if not isinstance(self.name,str) or not self.name.strip():
            raise ValueError('Unnamed objective')
        if self.spawn is not None and not (isinstance(self.spawn,str) and self.spawn.strip()):
            raise ValueError('Expected a spawn identity, never a template ID')
        if not all(finite(v) and v>=0 for v in (self.work,self.supplies)):
            raise ValueError('Invalid service or resource cost')


@dataclass(frozen=True)
class Mission:
    map_id: int
    start: tuple
    goals: tuple[Goal,...]
    now: float
    speed: float = 7.
    home: tuple | None = None
    stock: float | None = None
    committed: bool = True
    chasing: bool = False

    def validate(self,atlas):
        location(self.map_id,self.start,None)
        if self.home is not None:
            location(self.map_id,self.home,None)
        if not finite(self.now) or self.now < atlas.last or not finite(self.speed) or self.speed<=0:
            raise ValueError('Invalid planning clock or speed')
        for goal in self.goals:
            goal.validate(self.map_id)
        self._objectives()

    def _objectives(self):
        if self.stock is not None:
            check_stock(self.stock)
        if not self.goals or len({g.name for g in self.goals})!=len(self.goals):
            raise ValueError('Expected distinct goals')
        if type(self.committed) is not bool or type(self.chasing) is not bool:
            raise ValueError('Invalid objective mode')
        if self.chasing and not self.goals[0].spawn:
            raise ValueError('Pursuit requires a bound target')


def check_stock(stock):
    if not finite(stock) or stock<0:
        raise ValueError('Invalid recovery reserve')


def _near_chord(atlas,job,start,end):
    # Broad phase only. The cost evaluator checks exact segment contact on every route.
    count = max(1,ceil(dist(start,end)/16))
    for i in range(count):
        xyz = [a+(b-a)*(i+.5)/count for a,b in zip(start,end)]
        p = Point(job.map_id,*xyz)
        for key in atlas.space._keys(p,12):
            if key[1] in ('aggro','patrol','incident','passage'):
                f = atlas.space.resolve(key,job.now)
                if f and f.present:
                    yield f,p


def _circle(f,p,target):
    if (f.value.get('spawn') or f.key)==target:
        return None
    if f.layer=='patrol' and not f.value.get('hostile'):
        return None
    if f.layer=='passage' and f.value['walkable']:
        return None
    return (*f.closest(p),max(.5,f.radius))


def _request(atlas,job,goal,start,end,observations):
    circles = {_circle(f,p,goal.spawn) for f,p in _near_chord(atlas,job,start,end)}
    for f in observations:
        if f.key!=goal.spawn and f.active(job.now,None):
            circles.add((f.x,f.y,f.z,f.radius))
    circles.discard(None)
    return dict(map_id=job.map_id,start=start,end=end,avoid=sorted(circles))


def prepare(atlas,job,observations):
    job.validate(atlas)
    latest = {}
    for f in (*observations,*atlas.recent.values()):
        if f.layer!='aggro' or f.map_id!=job.map_id:
            continue
        if f.seen>job.now:
            raise ValueError('Observation from the future')
        latest[f.key,f.seen] = f
    rows = list(latest.values())
    requests = []
    for goal in job.goals:
        requests.append(_request(atlas,job,goal,job.start,goal.pos,rows))
        requests.append(_request(atlas,job,goal,goal.pos,job.home or job.start,rows))
    return rows,requests
