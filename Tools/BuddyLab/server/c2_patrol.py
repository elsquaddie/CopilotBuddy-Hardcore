"""Local C2 threat forecast. Distances in yards, game-clock seconds. No commands."""
from collections import defaultdict
from dataclasses import dataclass
from math import dist, hypot

from c1_space import FLOOR_GAP, Fact, finite, location


# Same short extrapolation limits as agent/PatrolModel.cs. A wait requests new
# evidence before moving. Reaching a deadline is never evidence of departure.
HORIZON = 1.35
MAX_DRIFT = 6.
MAX_GAP = .65
BUFFER = .25


@dataclass(frozen=True)
class Track:
    last: Fact
    velocity: tuple = (0.,0.)
    horizon: float = 0.


def _track(history, now):
    ordered = sorted(history, key=lambda f: f.seen, reverse=True)
    last = ordered[0]
    if last.seen != now or not _valid(last):
        return Track(last)
    for earlier in ordered[1:]:
        dt = now - earlier.seen
        if dt > MAX_GAP or not _valid(earlier) or earlier.source != last.source:
            break
        if dt >= .10:
            return _motion(last,earlier,dt)
    return Track(last)


def _valid(f):
    return f.rank == 2 and f.present and not any(
        f.value.get(k) for k in ("rooted","stunned","dead"))


def _motion(last,earlier,dt):
    dx,dy = last.x-earlier.x,last.y-earlier.y
    d = hypot(dx,dy)
    if abs(last.z-earlier.z)>5 or not .08 <= d <= dt*15+.45:
        return Track(last)
    return Track(last,(dx/dt,dy/dt),min(HORIZON, MAX_DRIFT*dt/d, last.ttl))


def _tracks(observations,map_id,now):
    grouped = defaultdict(list)
    for f in observations:
        if f.map_id != map_id or f.layer != "aggro":
            continue
        if f.seen > now or f.radius <= 0:
            raise ValueError("Invalid aggro observation")
        grouped[f.key].append(f)
    return [_track(grouped[key],now) for key in sorted(grouped)]


def _interval(z,dz,begin,end):
    """Clip relative motion to the time during which both actors share a floor."""
    if dz == 0:
        return (begin,end) if abs(z) <= FLOOR_GAP else None
    enter,leave = sorted(((-FLOOR_GAP-z)/dz,(FLOOR_GAP-z)/dz))
    lo,hi = max(begin,enter),min(end,leave)
    return (lo,hi) if lo <= hi else None


def _hit(r,v,window,radius):
    """Continuous relative closest approach, including both endpoints."""
    lo,hi = window
    x,y = r
    dx,dy = v
    norm = dx*dx+dy*dy
    t = max(lo,min(hi,-(x*dx+y*dy)/norm)) if norm else lo
    return hypot(x+dx*t,y+dy*t) <= radius


def _contact(track, a, b, start, duration):
    f = track.last
    dx,dy,dz = ((y-x)/duration if duration else 0 for x,y in zip(a,b))
    window = _interval(a[2]-f.z,dz,0.,duration)
    if not window:
        return None
    lo,hi = window
    x,y = a[0]-f.x,a[1]-f.y
    vx,vy = track.velocity
    cap = track.horizon-start
    radius = f.radius+BUFFER
    if track.horizon and lo <= cap:
        relative = (x-vx*start,y-vy*start)
        if _hit(relative,(dx-vx,dy-vy),(lo,min(hi,cap)),radius):
            return "patrol_crossing"
    # No schedule beyond the verified horizon. Keep the whole uncertainty
    # envelope around the observed position, including where it was last seen.
    if not track.horizon or hi >= cap:
        if _hit((x,y),(dx,dy),(max(lo,cap),hi),radius+MAX_DRIFT):
            return "unresolved_motion"
    return None


def _conflicts(tracks,legs,delay):
    blocked = {}
    for track in tracks:
        f = track.last
        if f.value.get("attacker"):
            blocked[f.key] = "attacker"
            continue
        for a,b,start,duration in legs:
            reason = _contact(track,a,b,start+delay,duration)
            if reason:
                blocked[f.key] = reason
                break
    return blocked


def _wait(tracks,legs,now,blocked):
    if set(blocked.values()) != {"patrol_crossing"}:
        return None
    start = legs[0][0]
    review = min(t.last.review for t in tracks if t.last.key in blocked)
    for count in range(1,7):
        lag = count/10
        if now+lag >= review or _conflicts(tracks,[(start,start,0.,lag)],0.):
            break
        if not _conflicts(tracks,legs,lag):
            return dict(reason="patrol_crossing",until=now+lag,event="fresh_patrol_update",
                        keys=sorted(blocked),review=review)
    return None


def _legs(points,speed,map_id,dwell):
    for p in points:
        location(map_id,p,None)
    result = []
    elapsed = 0.
    for a,b in zip(points,points[1:]):
        duration = dist(a,b)/speed
        result.append((a,b,elapsed,duration))
        elapsed += duration
    if dwell or not result:
        result.append((points[-1],points[-1],elapsed,dwell))
    return result


def forecast(observations,map_id,points,now,speed,*,delay=0.,dwell=0.):
    """Evaluate a directed polyline. No blocks means no known dynamic conflict.

    Catalog patrol corridors and geometry still require independent checks.
    Missing or expired tracks never authorize a timed crossing.
    """
    if not points or not all(map(finite,(speed,now,delay))) or speed<=0 or delay<0:
        raise ValueError("Expected a path, positive speed and nonnegative delay")
    if not finite(dwell) or dwell < 0:
        raise ValueError("Invalid dwell interval")
    legs = _legs(points,speed,map_id,dwell)
    tracks = _tracks(observations,map_id,now)
    blocked = _conflicts(tracks,legs,delay)
    wait = None if delay else _wait(tracks,legs,now,blocked)
    return dict(blocks=sorted(set(blocked.values())),hazards=sorted(blocked),wait=wait)
