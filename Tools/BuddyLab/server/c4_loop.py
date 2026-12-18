"""Monotonic local runner. Only the calling thread owns the simulated actuator."""
from dataclasses import dataclass
from threading import Condition, Thread
from time import monotonic_ns

from c1_space import finite
from c3_motion import FRESH
from c4_stats import Clocked, latency, summary

SECOND = 10**9
AGE = int(FRESH*SECOND)


@dataclass(frozen=True)
class Sample:
    value: object
    attacked: bool = False
    stop: bool = False
    boundary: bool = False


@dataclass(frozen=True)
class View:
    stamp: int
    ready: int
    value: object
    boundary: bool


class Loop:
    """Four independent workers, latest observations, one decision awaiting commit.

    read returns a new sample or None. apply is a short, nonblocking handoff
    to the local motor. A returned arrival time requests a boundary sample.
    Stop, attack, fault and veto bypass all queued work and never auto-resume.
    """
    def __init__(self,driver,hz,slow):
        self.driver = driver
        self.hz,self.slow = hz,slow
        self.cv = Condition()
        self.raw = self.view = self.proposal = self.alarm = None
        self.boundary = self.error = self.terminal = None
        self.used = self.committed = self.skipped = self.overwritten = 0
        self.captured = self.extra = self.reflex_extra = 0
        self.commands,self.decisions,self.updates = [],[],[]

    def _signal(self,reason,stamp):
        if not self.alarm or reason=='manual_stop':
            self.alarm = reason,stamp
        self.cv.notify_all()

    def _worker(self,work):
        try:
            work()
        except Exception as exc:
            with self.cv:
                if not self.terminal:
                    self.error = exc
                    self._signal('worker_error',monotonic_ns())

    def _sleep(self,until):
        left = until-monotonic_ns()
        if left<=0:
            return False
        self.cv.wait(left/SECOND)
        return True

    def _next_read(self):
        due = self.camera.due_ns
        return min(due,self.boundary) if self.boundary else due

    def _capture(self):
        while True:
            with self.cv:
                if self.terminal:
                    return
                if self._sleep(self._next_read()):
                    continue
                stamp = monotonic_ns()
                if not self.camera.tick(stamp):
                    self.extra += 1
                if self.boundary and stamp>=self.boundary:
                    self.boundary = None
            sample = self.driver.read(stamp)
            if sample is not None:
                self._publish(stamp,sample)

    def _publish(self,stamp,sample):
        with self.cv:
            if self.terminal:
                return
            self.captured += 1
            if sample.stop or sample.attacked:
                self._signal('manual_stop' if sample.stop else 'attacked',stamp)
            if self.raw:
                self.overwritten += 1
            self.raw = stamp,sample
            self.cv.notify_all()

    def _world(self):
        while True:
            with self.cv:
                self.cv.wait_for(lambda:self.terminal or self.raw)
                if self.terminal:
                    return
                (stamp,sample),self.raw = self.raw,None
            data = self.driver.update(sample)
            with self.cv:
                if self.terminal:
                    return
                ready = monotonic_ns()
                self.updates.append((stamp,ready))
                if self.view and self.view.stamp>self.used:
                    self.skipped += 1
                self.view = View(stamp,ready,data,sample.boundary)
                self.cv.notify_all()

    def _strategy(self):
        while True:
            with self.cv:
                self.cv.wait_for(lambda:self.terminal or self.view)
                if self.terminal:
                    return
                if self._sleep(self.planner.due_ns):
                    continue
                self.planner.tick(monotonic_ns())
                v = self.view
            veto = self.driver.strategy(v.value)
            if veto:
                with self.cv:
                    self._signal(veto,v.stamp)
                return

    def _new_view(self):
        return self.view and self.view.stamp>max(self.used,self.committed)

    def _urgent(self):
        return self._new_view() and self.view.boundary

    def _next_view(self):
        with self.cv:
            while not self.terminal:
                if not self._urgent() and self._sleep(self.fast.due_ns):
                    continue
                now = monotonic_ns()
                if not self.fast.tick(now):
                    self.reflex_extra += 1
                v = self.view
                if self._new_view():
                    self.used = v.stamp
                    return v,now
            return None

    def _reflex(self):
        while pair:=self._next_view():
            v,now = pair
            event = self.driver.reflex(v.value,now)
            with self.cv:
                if self.terminal:
                    return
                self.proposal = v,event
                self.cv.notify_all()
                self.cv.wait_for(lambda:self.terminal or self.proposal is None)

    def _accept(self,v,event,now):
        row = v.stamp,v.ready,now
        self.decisions.append(row)
        action = event['action']
        if action=='keep':
            return
        self.boundary = self.driver.apply(event,now)
        self.committed = now
        if action!='arrived':
            self.commands.append(row)
        if action in ('arrived','halt'):
            self.terminal = event

    def _expiry(self):
        return (self.view.stamp if self.view else self.start)+AGE

    def _check(self,now):
        if self.alarm:
            return self.alarm[0]
        if now>=self.end:
            return 'deadline'
        if now>=self._expiry():
            return 'stale_frame'
        if self.proposal and now-self.proposal[0].stamp>=AGE:
            return 'stale_decision'

    def _dispatch(self):
        with self.cv:
            while not self.terminal:
                now = monotonic_ns()
                reason = self._check(now)
                if reason:
                    self.terminal = dict(action='halt',reason=reason)
                    self.driver.apply(self.terminal,now)
                    self.interrupt = now
                elif self.proposal:
                    self._accept(*self.proposal,now)
                    self.proposal = None
                else:
                    self._sleep(min(self.end,self._expiry()))
                    continue
                self.cv.notify_all()

    def run(self,seconds):
        if self.terminal or not finite(seconds) or not 0<seconds<=600:
            raise ValueError('Expected a fresh finite run')
        self.start = monotonic_ns()
        self.end = self.start+int(seconds*SECOND)
        self.camera = Clocked(self.hz,self.start)
        self.fast = Clocked(self.hz,self.start+SECOND//(3*self.hz))
        self.planner = Clocked(self.slow,self.start)
        work = (self._world,self._strategy,self._reflex,self._capture)
        threads = [Thread(target=self._worker,args=(job,),daemon=True) for job in work]
        for t in threads:
            t.start()
        try:
            self._dispatch()
        finally:
            with self.cv:
                self.terminal = self.terminal or dict(action='halt',reason='exception')
                self.cv.notify_all()
            for t in threads:
                t.join(2.)
                if t.is_alive():
                    raise TimeoutError('C4 worker did not stop')
        if self.error:
            raise self.error
        return self._report()

    def _report(self):
        reaction = None
        if self.alarm and hasattr(self,'interrupt'):
            reaction = (self.interrupt-self.alarm[1])/1e6
        return dict(state=self.terminal['action'],reason=self.terminal.get('reason'),
                    capture=self.camera.report(),reflex=self.fast.report(),strategy=self.planner.report(),
                    captured=self.captured,overwritten=self.overwritten,skipped=self.skipped,
                    boundary_reads=self.extra,boundary_reflexes=self.reflex_extra,
                    world_ms=summary((end-start)/1e6 for start,end in self.updates),
                    decisions=latency(self.decisions),commands=latency(self.commands),
                    reaction_ms=reaction)
