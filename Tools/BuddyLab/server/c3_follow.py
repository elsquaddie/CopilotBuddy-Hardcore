"""Local C3 actuation boundary and deterministic, constant-speed replay of C2 legs."""
from collections import Counter
from dataclasses import replace
from math import dist, floor

from c1_space import finite
from c2_plan import Context, attacked
from c2_patrol import MAX_GAP
from c3_motion import ARRIVAL, Frame, Walk


class Guard:
    """Refresh support and C2 safety both before a seam and when committing it."""
    def __init__(self,atlas,probe,job,goal,returning,observations=()):
        self.atlas,self.probe = atlas,probe
        self.job,self.goal,self.returning = job,goal,returning
        self.observations = tuple(observations)
        self.checks = 0
        self.clearance = None

    def _update(self,frame):
        # Keep the last sighting of every contact even when absent on a later frame.
        # C2 needs recent history too, to bound velocity. Never infer disappearance.
        if frame.threats:
            rows = {(f.key,f.seen):f for f in (*self.observations,*frame.threats)}
            newest = {}
            for key,t in rows:
                newest[key] = max(t,newest.get(key,t))
            self.observations = tuple(f for (k,t),f in rows.items() if newest[k]-t<=MAX_GAP)
        return self.observations

    def __call__(self,frame,start,end,delay):
        self.checks += 1
        rows = self._update(frame)
        if attacked(rows,frame.time):
            return 'attacked'
        support, = self.probe.check([dict(map_id=frame.map_id,start=start,end=end)])
        if not support['ok']:
            return support['reason']
        width = support['clearance']
        self.clearance = width if self.clearance is None else min(self.clearance,width)
        job = replace(self.job,now=frame.time)
        at_goal = not self.returning and dist(end,self.goal.pos)<1e-6
        goal = self.goal if at_goal else replace(self.goal,work=0)
        ctx = Context(self.atlas,job,goal,rows)
        cost = ctx.leg(dict(kind='direct',points=[start,end]),delay,self.returning)
        blocks = cost['blocks']+cost['motion']['blocks']
        return blocks[0] if blocks else None


def _sample(pos,end,speed,now,poll):
    # Keep the global sampling clock. A validated continuation spends the
    # remaining fraction of the same tick, even on a very short segment.
    remaining = dist(pos,end)
    travel = (poll-now)*speed
    if remaining<=travel+ARRIVAL:
        return end, now+remaining/speed
    return tuple(x+(y-x)*travel/remaining for x,y in zip(pos,end)),poll


def _next_tick(t,start,period):
    return start+(floor((t-start)/period+1e-8)+1)*period


def simulate(owner,points,start,guard,*,period=.05,preload=True):
    """No game commands. Ground and acknowledgement frames come from a simulated motor."""
    if not finite(period) or not 0<period<=.25:
        raise ValueError('Invalid observation cadence')
    job = guard.job
    walk = Walk(owner,job.map_id,points,job.speed,guard,preload=preload)
    pos = walk.points[0]
    now,travel,paused = start,0.,0.
    counts = Counter()
    ack = end = None
    while True:
        frame = Frame(now,job.map_id,pos,True,ack)
        event = walk.step(frame,now)
        action = event['action']
        counts[action] += 1
        if action in ('halt','arrived'):
            break
        poll = _next_tick(now,start,period)
        if action=='pause':
            paused += poll-now
            now,ack,end = poll,None,None
            continue
        if action in ('start','extend'):
            ack,end = event['token'],event['end']
        after,t = _sample(pos,end,job.speed,now,poll)
        travel += dist(pos,after)
        now,pos = t,after
    return dict(state=action,reason=event['reason'],distance=travel,elapsed=now-start,
                pauses=counts['pause'],paused_seconds=paused,starts=counts['start'],
                extensions=counts['extend'],kept=counts['keep'],checks=guard.checks,
                clearance=guard.clearance)
