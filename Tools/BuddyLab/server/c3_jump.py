"""One local jump attempt. Input distances are yards and times are game seconds.

A fresh sweep describes the whole shoulder-width corridor, in the direction
from the current position to end. Height, minimum ceiling and nine support
samples (three rows across three lanes) are relative to takeoff. Landing_at
is the centre of the measured landing strip. Launch velocity is an input,
not an inferred property of a map tile. No game controls are invoked.
"""
from dataclasses import dataclass
import json
from math import dist, hypot, sqrt

from c1_space import finite, location


GRAVITY = 19.29110527038574  # AzerothCore Movement/Spline/MovementUtil.cpp
RADIUS = .55  # bridge lateral sweep
GAP = .35     # maximum accepted break between observations


def _require(ok, reason):
    if not ok:
        raise ValueError(reason)


def _axes(p, finish):
    dx,dy = finish[0]-p[0],finish[1]-p[1]
    length = hypot(dx,dy)
    _require(6 <= length <= 13.5 and abs(p[2]-finish[2]) <= .95,'runway')
    return length, (dx/length, dy/length)


def _project(direction, a, b):
    x,y = b[0]-a[0], b[1]-a[1]
    dx,dy = direction
    return x*dx+y*dy, abs(x*dy-y*dx)


def _sweep(p,t):
    _require(p and p.get('seen')==t and p.get('clear') is True,'unknown_sweep')
    names = ('near','far','height','launch','ceiling','landing_at')
    _require(all(finite(p.get(k)) for k in names),'unknown_geometry')
    near,far = p['near'],p['far']
    _require(.9 <= near < far <= 8.5 and far-near <= 1.6,'obstacle_width')
    _require(0 < p['height'] < 1.15,'obstacle_height')
    lane = p['landing']
    _require(len(lane)==9 and all(map(finite,lane)),'landing_unknown')
    _require(max(map(abs,lane))<=.6 and max(lane)-min(lane)<=.4,'landing_surface')


@dataclass(frozen=True)
class _Flight:
    origin: tuple
    direction: tuple
    issued: float
    seconds: float
    reach: float
    floor: float


def _launch(p,xyz,t,speed):
    length,direction = _axes(xyz,p['end'])
    v, floor = p['launch'],p['landing'][4]
    _require(v>0 and v*v>2*GRAVITY*floor,'launch_velocity')
    seconds = (v+sqrt(v*v-2*GRAVITY*floor))/GRAVITY
    reach = speed*seconds
    _require(abs(reach-p['landing_at'])<=.2 and reach+RADIUS<=length,'landing_strip')
    _require(reach>p['far']+RADIUS+.4,'short_arc')
    # Minimum foot clearance of a concave arc is at one of the inflated lips.
    for x in (p['near']-RADIUS,p['far']+RADIUS):
        dt = x/speed
        _require(v*dt-.5*GRAVITY*dt*dt>p['height']+.1,'foot_clearance')
    _require(v*v/(2*GRAVITY)+2.1 < p['ceiling'],'head_clearance')
    return _Flight(xyz,direction,t,seconds,reach,xyz[2]+floor)


def _run(start,xyz,t,direction):
    origin,began = start
    forward,side = _project(direction,origin,xyz)
    _require(forward>=0 and side<=.3 and abs(xyz[2]-origin[2])<=.6,'lost_heading')
    _require(t-began<=2.,'runup_timeout')
    if forward<1. or t==began:
        return None
    speed = forward/(t-began)
    _require(4<=speed<=8 and forward>=.96*hypot(forward,side),'runup_speed')
    return speed


def _stride(samples,xyz,t,direction):
    # A long approach followed by a stop must not authorize a standing jump.
    # _run already verified a yard of motion at <=8 yards/s, so a sample exists.
    at,previous = next(pair for pair in reversed(samples) if t-pair[0]>=.09)
    dt = t-at
    ahead,side = _project(direction,previous,xyz)
    _require(4*dt<=ahead<=8*dt and ahead>=.96*hypot(ahead,side),'lost_stride')


def _contact(f,xyz,t,support):
    forward,side = _project(f.direction,f.origin,xyz)
    _require(abs(t-f.issued-f.seconds)<=.25,'landing_time')
    _require(abs(forward-f.reach)<=.55 and side<=.45,'landing_position')
    _require(finite(support) and abs(support-f.floor)<=.25 and abs(support-xyz[2])<=.15,
             'landing_unverified')


class Jump:
    """Use a new instance only for a new attempt. One attempt can emit jump once."""
    def __init__(self):
        self.phase = 'approach'
        self.last = self.start = self.flight = self.map_id = self.end = None
        self.reason = None
        self.samples = []

    def step(self,frame,probe=None):
        action = 'none'
        if self.phase not in ('landed','rejected'):
            try:
                action = self._next(frame,probe)
            except (KeyError,TypeError,ValueError) as e:
                self.reason = str(e) if type(e) is ValueError else 'missing_input'
                self.phase = 'rejected'
        return dict(phase=self.phase,action=action,reason=self.reason)

    def _next(self,f,p):
        xyz,t = tuple(f['pos']),f['time']
        location(f['map_id'],xyz,None)
        _require(finite(t) and type(f['grounded']) is bool,'unknown_frame')
        _require(f['safe'] is True,'unsafe')
        if self.last is not None:
            _require(f['map_id']==self.map_id and 0<=t-self.last<=GAP,'lost_frame')
            if t==self.last:
                return 'none'
        self.map_id,self.last = f['map_id'],t
        if self.flight:
            self._observe(f,xyz,t)
            return 'none'
        return self._approach(f,p,xyz,t)

    def _approach(self,f,p,xyz,t):
        _require(f['grounded'],'no_runway')
        _sweep(p,t)
        end = tuple(p['end'])
        location(self.map_id,end,None)
        if self.start is None:
            self.start,self.end = (xyz,t),end
        _require(dist(self.end,end)<.1,'changed_goal')
        _,direction = _axes(xyz,end)
        speed = _run(self.start,xyz,t,direction)
        if p['far']>3.1 or not speed:
            self.samples.append((t,xyz))
            _require(p['near']>=1.9,'insufficient_runup')
            return 'prepare' if t==self.start[1] else 'none'
        _stride(self.samples,xyz,t,direction)
        self.flight = _launch(p,xyz,t,speed)
        self.phase = 'requested'
        return 'jump'

    def _observe(self,frame,xyz,t):
        f = self.flight
        dt = t-f.issued
        _require(dt<=f.seconds+.25,'flight_timeout')
        if not frame['grounded']:
            if self.phase=='requested':
                forward,side = _project(f.direction,f.origin,xyz)
                _require(xyz[2]>f.origin[2]+.05 and forward>0 and side<=.45,'no_rise')
                self.phase = 'airborne'
        elif self.phase=='requested':
            _require(dt<=.25,'no_takeoff')
        else:
            _contact(f,xyz,t,frame.get('support'))
            self.phase = 'landed'


class Bypass:
    """Try a measured low obstacle before asking for a new ground route.

    replan takes the current grounded observation. It must reprice both
    directions. A previous walking permit is invalid after the run-up.
    """
    def __init__(self,replan):
        self.jump = Jump()
        self.replan = replan

    def _cancel(self,reason):
        self.jump.phase,self.jump.reason = 'rejected',reason
        return dict(phase='rejected',action='none',reason=reason)

    def step(self,frame,probe,now):
        j = self.jump
        if j.phase in ('landed','rejected'):
            return j.step(frame)
        if frame.get('stop') or frame.get('attacked'):
            return self._cancel('interrupted')
        t = frame.get('time')
        if not finite(t) or not finite(now) or not 0<=now-t<=.25:
            return self._cancel('stale_frame')
        result = j.step(frame,probe)
        if self._can_replan(frame,t):
            result['fallback'] = self.replan(frame)
        return result

    def _can_replan(self,f,t):
        j = self.jump
        return (j.phase=='rejected' and not j.flight and j.last==t and f.get('grounded') is True
                and f.get('safe') is True and j.map_id==f.get('map_id'))


def _tag(result,item,xyz,t,effect):
    a,began = item
    flat = dist(xyz[:2],a[:2])
    rise = xyz[2]-a[2]
    if effect=='jump-airborne':
        result['air_frames']+=1
        result['peak'] = max(result['peak'],round(rise,3))
        if result['peak']>.05 and flat>0:
            result['phase']='airborne'
    elif effect=='jump-landed' and result['phase']=='airborne' and flat>3.2:
        result.update(phase='reported_landing',elapsed=round(t-began,4),distance=round(flat,3))


def _adjacent(stamp,scope,t,previous):
    return stamp==scope and previous<t<=previous+GAP


def replay(path):
    """Historical effect labels lack independent landing support or the full sweep."""
    rows = []
    request = None
    with path.open('rb') as stream:
        for index,raw in enumerate(stream,1):
            r = json.loads(raw)
            f,e = r['frame'],r.get('effect')
            stamp = (r['session'],f['Map'])
            t = f['Time']
            xyz = tuple(f['Pos'][axis] for axis in 'XYZ')
            if request and not _adjacent(stamp,scope,t,previous):
                request = None
            scope,previous = stamp,t
            if e in ('jump','jump-approach'):
                phase = 'requested' if e=='jump' else 'approach'
                rows.append(dict(row=index,phase=phase,peak=0.,air_frames=0,confirmed=False))
                request = (xyz,t) if e=='jump' else None
            elif request:
                _tag(rows[-1],request,xyz,t,e)
                if e=='jump-landed':
                    request = None
    return rows


def demo():
    """Controlled local geometry, independent of any named game object."""
    def attempt(ceiling):
        controller = Bypass(lambda f: dict(action='request_ground_plan',start=f['pos']))
        rows = []
        samples = [(0.,-1.4,0.,True),(.2,0.,0.,True),(.4,1.4,1.37,False),
                   (.7,3.5,1.98,False),(.95,5.25,1.17,False),(1.12,6.4,0.,True)]
        for t,x,z,on in samples:
            frame = dict(map_id=1,time=t,pos=(x,0,z),grounded=on,safe=True,support=0.)
            p = dict(seen=t,end=(10,0,0),near=1.8-x,far=2.8-x,height=.5,ceiling=ceiling,
                     clear=True,launch=8.8,landing_at=6.4,landing=[0.]*9)
            rows.append(controller.step(frame,p,t))
            if rows[-1]['phase']=='rejected':
                break
        return rows
    return dict(low=attempt(4.7),low_ceiling=attempt(3.9))
