"""C3 follower. Only an observed, acknowledged arrival can consume an edge."""
from dataclasses import dataclass
from math import dist

from c1_space import finite, location
from c2_plan import attacked


FRESH = .25
STALL = .78
DRIFT = .35
ARRIVAL = .025


@dataclass(frozen=True)
class Frame:
    time: float
    map_id: int
    pos: tuple
    grounded: bool
    ack: str | None = None
    stop: bool = False
    attacked: bool = False
    revision: int = 0
    threats: tuple = ()

    def __post_init__(self):
        location(self.map_id,self.pos,None)
        if type(self.revision) is not int or self.revision<0:
            raise ValueError('Invalid world revision')
        if not finite(self.time):
            raise ValueError('Invalid frame timestamp')


def _interrupt(f,now,map_id):
    if f.stop:
        return 'manual_stop'
    if f.attacked or attacked(f.threats,f.time):
        return 'attacked'
    if not finite(now) or not 0 <= now-f.time <= FRESH:
        return 'stale_frame'
    if f.map_id!=map_id:
        return 'map_changed'
    if f.grounded is not True:
        return 'no_support'


def _deviation(p,a,b):
    v = [y-x for x,y in zip(a,b)]
    along = sum((x-y)*d for x,y,d in zip(p,a,v))/sum(d*d for d in v)
    t = min(1.,max(0.,along))
    return dist(p,[x+d*t for x,d in zip(a,v)])


def _points(map_id,points):
    result = []
    for p in points:
        location(map_id,p,None)
        if not result or tuple(p)!=result[-1]:
            result.append(tuple(p))
    if len(result)<2:
        raise ValueError('Nonempty verified movement required')
    return tuple(result)


class Walk:
    """A single directed traversal. Repeated observations keep the current command.

    verify(frame,start,end,departure_delay) returns a blocking reason or None.
    A future check never grants movement on its own.
    """
    def __init__(self,owner,map_id,points,speed,verify,*,preload=True):
        if not owner or not finite(speed) or speed<=0:
            raise ValueError('Missing movement owner or positive speed')
        self.owner,self.map_id,self.speed = owner,map_id,speed
        self.points = _points(map_id,points)
        self.verify,self.preload = verify,preload
        self.index = 0
        self.token = self.last = self.terminal = None
        self.prepared = None
        self.progress = None
        self.pending = False

    def _finish(self,action,reason):
        self.token = self.prepared = None
        self.terminal = dict(action=action,reason=reason)
        return self.terminal

    def _issue(self,f,action):
        end = self.points[self.index+1]
        reason = self.verify(f,f.pos,end,0.)
        if reason:
            return self._finish('halt',reason)
        self.token = f'{self.owner}/{self.index}'
        self.last = f
        self.origin = f.pos
        self.progress = (f.time,dist(f.pos,end))
        self.prepared = None
        self.pending = False
        self._prepare(f)
        return dict(action=action,token=self.token,end=end)

    def _prepare(self,f):
        i = self.index+1
        if not self.preload or i+1>=len(self.points) or self.prepared==f.revision:
            return
        a,b = self.points[i:i+2]
        delay = dist(f.pos,a)/self.speed
        reason = self.verify(f,a,b,delay)
        if not reason:
            self.prepared = f.revision

    def _progress(self,f):
        a,b = self.points[self.index:self.index+2]
        seconds = f.time-self.last.time
        if dist(f.pos,self.last.pos)>seconds*self.speed+DRIFT:
            return 'position_jump'
        if _deviation(f.pos,a,b)>DRIFT:
            return 'off_route'
        last,remaining = self.progress
        left = dist(f.pos,b)
        if remaining-left>.05:
            self.progress = f.time,left
        elif f.time-last>STALL:
            return 'stalled'
        if seconds>FRESH*2:
            return 'observation_gap'

    def _arrive(self,f):
        self.index += 1
        if self.index+1==len(self.points):
            return self._finish('arrived','position_confirmed')
        if self.prepared==f.revision:
            return self._issue(f,'extend')
        # No validated continuation. Stop at the seam, then request a fresh check.
        self.pending,self.token,self.last = True,None,f
        return dict(action='pause',reason='continuation_unverified')

    def _unconfirmed(self,f):
        if dist(f.pos,self.last.pos)>.05 or f.time-self.last.time>STALL:
            return self._finish('halt','unconfirmed')
        return dict(action='keep',reason='awaiting_ack')

    def _active(self,f):
        if f.ack!=self.token:
            return self._unconfirmed(f)
        reason = self._progress(f)
        if reason:
            return self._finish('halt',reason)
        end = self.points[self.index+1]
        if dist(f.pos,end)<=ARRIVAL and dist(f.pos,end)<dist(self.origin,end):
            return self._arrive(f)
        if f.revision!=self.last.revision or f.threats:
            reason = self.verify(f,f.pos,end,0.)
            if reason:
                return self._finish('halt',reason)
        self.last = f
        self._prepare(f)
        return dict(action='keep',token=self.token)

    def _fresh(self,f):
        if f.revision<self.last.revision or f.time<self.last.time:
            return 'stale_frame'
        if f.time==self.last.time and f.pos!=self.last.pos:
            return 'stale_frame'

    def step(self,f,now):
        if self.terminal:
            return self.terminal
        reason = _interrupt(f,now,self.map_id)
        if reason:
            return self._finish('halt',reason)
        if self.last:
            reason = self._fresh(f)
            if reason:
                return self._finish('halt',reason)
        if self.token:
            return self._active(f)
        if dist(f.pos,self.points[self.index])>DRIFT:
            return self._finish('halt','off_route')
        if self.pending and f.time<=self.last.time:
            return dict(action='pause',reason='awaiting_frame')
        return self._issue(f,'start')
