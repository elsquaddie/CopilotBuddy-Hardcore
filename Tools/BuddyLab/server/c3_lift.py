"""C3 vertical lifts, in game seconds and yards. Never attach or move a player."""
from collections import Counter
from dataclasses import dataclass
import json
from math import dist
from pathlib import Path
import struct

from c1_space import finite, location
from c1_world import verify


def _keys(path,entry):
    data = path.read_bytes()
    if len(data)<20:
        raise ValueError('Missing WDBC data')
    magic,n,fields,width,strings = struct.unpack_from('<4s4I',data)
    if (magic,fields,width)!=(b'WDBC',7,28) or len(data)!=20+n*28+strings:
        raise ValueError('Invalid transport animation')
    rows = struct.iter_unpack('<IIIfffI',data[20:20+n*28])
    keys = []
    for _,e,t,x,y,z,_ in rows:
        if e==entry:
            if not abs(x)+abs(y)<=.05 or not finite(z):
                raise ValueError('Not a vertical lift')
            keys.append((t/1000,z))
    return tuple(sorted(keys))


def _validate_cycle(keys):
    if len(keys)<3 or keys[0][0]!=0 or keys[-1][0]>180 or abs(keys[0][1]-keys[-1][1])>.06:
        raise ValueError('Invalid cycle')


def _limits(keys):
    _validate_cycle(keys)
    stops = []
    for (t,z),(u,h) in zip(keys,keys[1:]):
        if t>=u:
            raise ValueError('Duplicate animation key')
        if u-t>=.7 and abs(z-h)<=.06:
            stops.append(z)
    # Same sustained-stop and minimum travel criteria as LiftTrials.cs.
    if not stops or max(stops)-min(stops)<14:
        raise ValueError('No distinct sustained stops')
    return min(stops),max(stops)


@dataclass(frozen=True)
class Lift:
    map_id: int
    spawn: str
    entry: int
    origin: tuple
    keys: tuple
    stops: tuple  # bottom, top. Each consists of a safe rim and an exit on foot.

    def __post_init__(self):
        location(self.map_id,self.origin,None)
        for (rim,exit_point),offset in zip(self.stops,_limits(self.keys),strict=True):
            location(self.map_id,rim,None)
            location(self.map_id,exit_point,None)
            if not 1<=dist(rim[:2],self.origin[:2])<=10 or abs(self.origin[2]+offset-rim[2])>.95:
                raise ValueError('Foreign lift dock')
            if dist(rim,exit_point)<1:
                raise ValueError('No separate walk-out')

    @property
    def period(self):
        return self.keys[-1][0]

    def height(self,phase):
        p = phase%self.period
        for (t,z),(u,h) in zip(self.keys,self.keys[1:]):
            if p<u:
                return self.origin[2]+z+(h-z)*(p-t)/(u-t)
        raise ValueError('Invalid phase')

    def stable(self,phase,duration):
        # Include intervening keys. Matching endpoints alone can hide a departure.
        times = [(t-phase)%self.period for t,_ in self.keys]
        checks = [d for d in times if d<duration]+[duration]
        return all(abs(self.height(phase+d)-self.height(phase))<=.06 for d in checks)


def load(root,map_id,spawn,stops):
    verify(root,map_id)
    lines = (root/'c1'/f'transports-{map_id}.tsv').read_text('ascii').splitlines()
    matches = [line.split() for line in lines if line.split()[0]==spawn]
    if len(matches)!=1:
        raise ValueError('Unknown or ambiguous transport')
    _,entry,*xyz = matches[0]
    keys = _keys(root/'agent/TransportAnimation.dbc',int(entry))
    return Lift(map_id,spawn,int(entry),tuple(map(float,xyz)),keys,stops)


@dataclass(frozen=True)
class Frame:
    map_id: int
    spawn: str
    entry: int
    stamp: float
    phase: float  # measured cycle offset, never inferred from host time
    center: tuple
    feet: tuple
    attached: bool  # positive passenger binding to this exact spawn
    supported: bool
    crossing: bool  # current sweep to or from the platform, including the gap
    clear: bool     # approach, destination refuge and threats checked this frame
    stop: bool = False
    attacked: bool = False


def _valid(f,lift,now):
    if (f.map_id,f.spawn,f.entry)!=(lift.map_id,lift.spawn,lift.entry):
        return False
    if not all(map(finite,(f.stamp,f.phase,now))) or not 0<=now-f.stamp<=.25:
        return False
    if f.supported is not True or type(f.attached) is not bool:
        return False
    try:
        location(f.map_id,f.center,None)
        location(f.map_id,f.feet,None)
    except (TypeError,ValueError):
        return False
    expected = (*lift.origin[:2],lift.height(f.phase))
    return dist(f.center,expected)<=.12


class Ride:
    """One instance per attempt. Commands are edge-triggered, outcomes require later frames."""
    def __init__(self,lift,down):
        self.lift = lift
        self.start,self.finish = lift.stops[::-1] if down else lift.stops
        self.state = 'wait'
        self.last = self.offset = None

    def _change(self,state,event):
        self.state = state
        return event

    def abort(self):
        return self._change('abort','abort')

    def _continuous(self,f):
        dt = f.stamp-self.last.stamp
        period = self.lift.period
        error = (f.phase-self.last.phase-dt+period/2)%period-period/2
        return 0<dt<=.25 and abs(error)<=.05 and f.stamp<=self.deadline

    def step(self,f,now):
        if self.state in ('abort','arrived'):
            return self.state
        if not isinstance(f,Frame) or f.stop or f.attacked or not _valid(f,self.lift,now):
            return self.abort()
        if self.last==f:
            return 'hold'
        if self.last is None:
            self.deadline = f.stamp+3*self.lift.period
        elif not self._continuous(f):
            return self.abort()
        self.prev,self.last = self.last,f
        return getattr(self,'_'+self.state)(f)

    def _docked(self,f,dock):
        if self.prev is None or dist(self.prev.center,f.center)>.06:
            return False
        if f.crossing is not True or f.clear is not True:
            return False
        needed = dist(dock[0],f.center)/7+.25
        return abs(f.center[2]-dock[0][2])<=.95 and self.lift.stable(f.phase,needed)

    def _wait(self,f):
        if f.attached or dist(f.feet,self.start[0])>.35:
            return self.abort()
        if self._docked(f,self.start):
            self.issued = f.stamp
            return self._change('boarding','board')
        return 'wait'

    def _transfer(self,f,dock):
        return (f.clear is True and f.crossing is True and
                dist(f.feet,self.prev.feet)<=7*(f.stamp-self.prev.stamp)+.25 and
                abs(f.center[2]-dock[0][2])<=.95 and
                dist(self.prev.center,f.center)<=.06 and
                f.stamp-self.issued<=dist(dock[0],f.center)/7+.25)

    def _boarding(self,f):
        if not self._transfer(f,self.start):
            return self.abort()
        if not f.attached:
            return 'hold'
        if dist(f.feet,f.center)>.5:
            return self.abort()
        self.offset = tuple(a-b for a,b in zip(f.feet,f.center))
        return self._change('riding','boarded')

    def _riding(self,f):
        offset = tuple(a-b for a,b in zip(f.feet,f.center))
        if not f.attached or dist(offset,self.offset)>.25:
            return self.abort()
        if self._docked(f,self.finish):
            self.issued = f.stamp
            return self._change('leaving','leave')
        return 'ride'

    def _leaving(self,f):
        if not self._transfer(f,self.finish):
            return self.abort()
        if f.attached:
            return 'hold'
        if dist(f.feet,self.finish[0])>.25:
            return self.abort()
        return self._change('arrived','arrived')


def _toward(p,q):
    scale = min(1.,.35/max(.001,dist(p,q)))
    return tuple(a+scale*(b-a) for a,b in zip(p,q))


def simulate(lift,down,*,observe=None):
    """Drive the DBC animation in 50 ms ticks. Passenger and sweep facts are simulated."""
    ride,events = Ride(lift,down),Counter()
    feet,attached = ride.start[0],False
    for i in range(int(60*lift.period)+2):
        t = i/20
        center = (*lift.origin[:2],lift.height(t))
        if ride.state=='boarding':
            feet = _toward(feet,center)
            attached = dist(feet,center)<.01
        elif ride.state=='riding':
            feet = center
        elif ride.state=='leaving':
            feet = _toward(feet,ride.finish[0])
            attached = dist(feet,ride.finish[0])>.01
        f = Frame(lift.map_id,lift.spawn,lift.entry,t,t%lift.period,center,feet,
                  attached,True,True,True)
        event = ride.step(observe(ride.state,f) if observe else f,t)
        events[event]+=1
        if event in ('arrived','abort'):
            break
    return dict(events,state=ride.state,seconds=t)


def _aprons(lifts):
    from c1 import segments
    from c3_footing import check
    paths = [dict(name=lift.spawn,map=lift.map_id,points=dock) for lift in lifts for dock in lift.stops]
    edges = [e for _,_,e in segments(paths,0)]
    if len(edges)!=2*len(paths) or any(e['walkable'] is not True for e in edges):
        raise ValueError('Unconfirmed dock geometry')
    jobs = [dict(map_id=p['map'],start=p['points'][i],end=p['points'][1-i])
            for p in paths for i in (0,1)]
    support = check(jobs)
    if len(support)!=len(edges) or not all(item['ok'] for item in support):
        raise ValueError('Insufficient approach support')
    return support


def demo(root):
    from dataclasses import replace
    cases = json.loads(Path(__file__).with_name('training').joinpath('c3-lift.json').read_bytes())
    lifts = [load(root,c['map'],c['spawn'],c['stops']) for c in cases]
    edges = _aprons(lifts)
    def lose(state,f):
        return replace(f,attached=False) if state=='riding' else f
    def obstruction(state,f):
        return replace(f,crossing=False) if state=='leaving' else f
    records = []
    for lift in lifts:
        runs = [simulate(lift,down) for down in (True,False,True)]
        records.append(dict(map_id=lift.map_id,spawn=lift.spawn,period=lift.period,runs=runs,
                            lost_support=simulate(lift,False,observe=lose)['state'],
                            blocked_exit=simulate(lift,True,observe=obstruction)['state']))
    return dict(simulated=True,ground_edges=len(edges),lifts=records,
                min_clearance=min(item['clearance'] for item in edges))
