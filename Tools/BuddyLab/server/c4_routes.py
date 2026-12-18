"""Collect C3's admitted legs and time their synchronous safety checks in isolation."""
from dataclasses import dataclass, replace
import json
from pathlib import Path
from time import perf_counter_ns

import c2
import c3
from c4_stats import summary


RATES = (30,60)


def cases():
    folder = Path(__file__).with_name('training')
    data = list(c2.survey(json.loads((folder/'c1.json').read_bytes())))
    for source in ('c2.json','c3.json'):
        data.extend(json.loads((folder/source).read_bytes()))
    return data


@dataclass(frozen=True)
class Leg:
    name: str
    points: tuple
    depart: float
    atlas: c2.Atlas
    probe: c3.Probe
    job: c2.Mission
    goal: c2.Goal
    returning: bool
    observations: tuple

    @classmethod
    def capture(cls,direction,path,guard):
        return cls(direction,tuple(map(tuple,path['points'])),float(path['depart']),
                   guard.atlas,guard.probe,guard.job,guard.goal,guard.returning,guard.observations)

    def guard(self,factory=c3.Guard):
        return factory(self.atlas,self.probe,self.job,self.goal,self.returning,self.observations)


def _records(results):
    for name,record in results.items():
        yield name,record
        for i,update in enumerate(record.get('updates',()),1):
            yield f'{name}/update-{i}',update


def _collect(root,probe):
    results = c3.evaluate(root,cases(),probe,.05,leg_factory=Leg.capture)
    completed,aborted = [],[]
    for name,record in _records(results):
        legs = [replace(t['input'],name=name+'/'+t['leg']) for t in record['trips']]
        if record['action']=='halt':
            # No complete pair. Preserve the failed direction separately, never invent a return.
            aborted.append((legs[-1],record['trips'][-1]['motion']))
        elif record['action'] in c3.MOVES:
            out,back = legs
            completed.extend((out,back))
    return completed,aborted,len(results),sum(len(r.get('updates',())) for r in results.values())


def load(root,probe):
    """Only round trips approved and completed in the reference C3 replay."""
    return _collect(root,probe)[0]


class _TimedGuard(c3.Guard):
    def __init__(self,*args):
        super().__init__(*args)
        self.prepare = []
        self.repeat = []
        self.seams = []
        self.commit_frame = None

    def __call__(self,frame,start,end,delay):
        before = perf_counter_ns()
        reason = super().__call__(frame,start,end,delay)
        ms = (perf_counter_ns()-before)/1e6
        if delay>0:
            self.prepare.append(ms)
            if self.commit_frame is frame:
                self.seams[-1] += ms
        elif self.checks>1:
            self.repeat.append(ms)
            self.seams.append(ms)
            self.commit_frame = frame
        return reason


def _run(leg,hz):
    guard = leg.guard(_TimedGuard)
    result = c3.simulate(leg.name,leg.points,leg.depart,guard,period=1/hz)
    return result,guard


def _metrics(runs,hz):
    def samples(field):
        return [ms for _,guard in runs for ms in getattr(guard,field)]
    def total(key):
        return sum(result[key] for result,_ in runs)
    seams = samples('seams')
    over = sum(ms>1000/hz for ms in seams)
    return dict(legs=len(runs),checks=total('checks'),seams=total('extensions'),
                pauses=total('pauses'),paused_seconds=total('paused_seconds'),
                prepare_ms=summary(samples('prepare')),repeat_ms=summary(samples('repeat')),
                seam_block_ms=summary(seams),over_budget=over,
                over_budget_fraction=over/len(seams) if seams else None)


def _completed(legs,hz):
    runs = [_run(leg,hz) for leg in legs]
    for leg,(result,_) in zip(legs,runs,strict=True):
        if result['state']!='arrived':
            raise ValueError(f"{leg.name} at {hz} Hz: {result['reason']}")
    return _metrics(runs,hz)


def _aborted(leg,original):
    rates = {}
    for hz in RATES:
        result,guard = _run(leg,hz)
        rates[str(hz)] = dict(_metrics([(result,guard)],hz),state=result['state'],
                              reason=result['reason'],distance=result['distance'])
    return dict(name=leg.name,reason=original['reason'],distance=original['distance'],rates=rates)


def workload(root,probe):
    """One reference selection. Time fresh guards separately from planning and motion time."""
    legs,aborted,missions,updates = _collect(root,probe)
    rates = {str(hz):_completed(legs,hz) for hz in RATES}
    return legs,dict(missions=missions,updates=updates,pairs=len(legs)//2,rates=rates,
                     aborted=[_aborted(*item) for item in aborted])


def measure(root,probe):
    return workload(root,probe)[1]
