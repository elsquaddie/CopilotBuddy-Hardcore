"""Paced telemetry and simulated movement on pre-approved local C3 corridors."""
from collections import Counter
from copy import copy
from dataclasses import dataclass, replace
from itertools import pairwise
from math import ceil, dist
from threading import Lock
from time import sleep

from c1_space import Point
from c2_plan import Context
from c3_motion import Frame, Walk, ARRIVAL
from c4_loop import Sample, SECOND


@dataclass(frozen=True)
class Trial:
    signal: str = ''
    after: float = 0.
    slow: str = ''
    delay: float = 0.


@dataclass(frozen=True)
class Segment:
    origin: tuple
    end: tuple
    began: int
    due: int
    token: str
    index: int

    def position(self,stamp):
        if stamp>=self.due:
            return self.end
        t = max(0.,(stamp-self.began)/(self.due-self.began))
        return tuple(a+(b-a)*t for a,b in zip(self.origin,self.end))


@dataclass(frozen=True)
class Reading:
    stamp: int
    frame: Frame
    index: int


class Driver:
    def __init__(self,leg,trial=Trial()):
        self.leg,self.trial = leg,trial
        self.lock = Lock()
        self.segment = self.start = self.triggered = None
        self.events = Counter()
        self.wait_ms = []
        self.acknowledged = 0
        self.speed = leg.job.speed
        self.walk = Walk(leg.name,leg.job.map_id,leg.points,self.speed,leg.guard())
        # Catalog and terrain are read-only. Only the world worker owns session memory.
        self.memory = copy(leg.atlas)
        self.memory.recent = {}

    def _elapsed(self,stamp):
        return (stamp-self.start)/SECOND

    def _signal(self,stamp):
        if not self.triggered and self.trial.signal and self._elapsed(stamp)>=self.trial.after:
            self.triggered = stamp
            return self.trial.signal

    def read(self,stamp):
        if self.start is None:
            self.start = stamp
        signal = self._signal(stamp)
        with self.lock:
            segment = self.segment
        pos = segment.position(stamp) if segment else self.leg.points[0]
        clock = self.leg.depart+self._elapsed(stamp)
        frame = Frame(clock,self.leg.job.map_id,pos,True,segment.token if segment else None,
                      stop=signal=='stop',attacked=signal=='attack')
        raw = Reading(stamp,frame,segment.index if segment else 0)
        return Sample(raw,frame.attacked,frame.stop,bool(segment and stamp>=segment.due))

    def _stall(self,stage):
        if self.trial.slow==stage:
            sleep(self.trial.delay)

    def update(self,sample):
        self._stall('world')
        raw = sample.value
        f = raw.frame
        self.memory.observe(dict(Map=f.map_id,Time=f.time,Level=self.memory.level,Units=[]),self.leg.name)
        point = self.memory.at(Point(f.map_id,*f.pos),f.time,12)
        # Unknown height alone cannot grant passage. The C3 guard still requires
        # a complete support sweep, both at initial issue and at every join.
        frame = replace(f,grounded=point['walkable'] is not False,
                        threats=tuple(self.memory.recent.values()))
        return replace(raw,frame=frame)

    def strategy(self,view):
        self._stall('strategy')
        leg,f = self.leg,view.frame
        job = replace(leg.job,now=f.time)
        path = (f.pos,)+leg.points[view.index+1:]
        delay = 0.
        # This is a veto on a priced path, not a new sum of per-edge risks.
        # Preserve forecast time and pursuit identity while yielding between edges.
        for i,edge in enumerate(pairwise(path)):
            ctx = self._context(job,f,i==len(path)-2)
            cost = ctx.leg(dict(kind='direct',points=edge),delay,leg.returning)
            reasons = cost['blocks']+cost['motion']['blocks']
            if reasons:
                return reasons[0]
            delay += cost['seconds']
            sleep(0)

    def _context(self,job,f,final):
        leg = self.leg
        goal = leg.goal
        if not final and goal.work:
            goal = replace(goal,work=0.)
            if job.chasing and job.goals[0]==leg.goal:
                job = replace(job,goals=(goal,*job.goals[1:]))
        return Context(leg.atlas,job,goal,leg.observations+f.threats)

    def reflex(self,view,now):
        self._stall('reflex')
        if view.frame.ack and view.frame.ack==self.walk.token:
            self.acknowledged = max(self.acknowledged,view.index+1)
        return self.walk.step(view.frame,self.leg.depart+self._elapsed(now))

    def _move(self,event,now):
        prev = self.segment
        origin = prev.position(now) if prev else self.leg.points[0]
        index = prev.index+1 if prev else 0
        if event['action']=='extend':
            if not prev or dist(origin,prev.end)>ARRIVAL:
                raise ValueError('Missing motor arrival')
            self.wait_ms.append(max(0,now-prev.due)/1e6)
        end = event['end']
        due = now+ceil(dist(origin,end)*SECOND/self.speed)
        self.segment = Segment(origin,end,now,due,event['token'],index)
        return due

    def apply(self,event,now):
        action = event['action']
        self.events[action] += 1
        with self.lock:
            if action in ('start','extend'):
                return self._move(event,now)
            if action=='halt':
                self.segment = None
