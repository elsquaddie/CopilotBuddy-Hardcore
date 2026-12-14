"""BuddyLab C4. Run from WSL with the local C1 catalog, Detour and field recordings."""
from collections import Counter
from itertools import pairwise
import json
from math import dist
import sys

from c2 import ROOT
from c3_footing import Probe
from c4_archive import archives
from c4_vision import measure
from c4_driver import Driver, Trial
from c4_loop import Loop
from c4_routes import workload
from c4_stats import latency, summary


def _rate(runs,name):
    clocks = [r[name] for r in runs]
    active = [c for c in clocks if c['hz']]
    span = sum((c['n']-1)/c['hz'] for c in active)
    count = sum(c['n']-1 for c in active)
    return dict(hz=count/span if span else None,n=sum(c['n'] for c in clocks),
                missed=sum(c['missed'] for c in clocks),intervals=count,
                longest_ms=max((c['interval_ms']['max'] for c in active),default=None))


def _complete(d,result):
    edges = len(d.leg.points)-1
    return (result['state']=='arrived' and d.events['start']==1 and
            d.events['extend']==edges-1 and d.acknowledged==edges and not d.events['pause'])


def paced(legs,hz,slow):
    """Pool original samples. Never average quantiles or count gaps between jobs."""
    runs,misses,seams,commands,decisions,updates = [],[],[],[],[],[]
    counts = Counter()
    late = []
    acknowledged = 0
    for leg in legs:
        d = Driver(leg)
        loop = Loop(d,hz,slow)
        length = sum(dist(a,b) for a,b in pairwise(leg.points))
        result = loop.run(3+length/d.speed*1.5)
        runs.append(result)
        counts.update(d.events)
        acknowledged += d.acknowledged
        if not _complete(d,result):
            misses.append(dict(name=leg.name,reason=result['reason'],events=d.events))
        late.extend(dict(name=leg.name,join=i,ms=ms) for i,ms in enumerate(d.wait_ms,1) if ms>1000/hz)
        seams.extend(d.wait_ms)
        commands.extend(loop.commands)
        decisions.extend(loop.decisions)
        updates.extend(loop.updates)
    return dict(arrivals=len(runs)-len(misses),misses=misses,events=counts,
                acknowledged=acknowledged,commands=latency(commands),decisions=latency(decisions),
                clocks={k:_rate(runs,k) for k in ('capture','reflex','strategy')},
                world_ms=summary((b-a)/1e6 for a,b in updates),
                seam_ms=summary(seams),over_budget=len(late),late=late,
                **{k:sum(r[k] for r in runs) for k in
                   ('captured','overwritten','skipped','boundary_reads','boundary_reflexes')})


def _interrupt(leg,hz,slow,trial):
    d = Driver(leg,trial)
    loop = Loop(d,hz,slow)
    r = loop.run(1.5)
    expected = 'attacked' if trial.signal=='attack' else 'manual_stop'
    if r['reason']!=expected or d.events['halt']!=1 or not d.triggered:
        return None
    if any(row[-1]>=d.triggered for row in loop.commands):
        return None
    return r['reaction_ms'],(loop.interrupt-d.start)/1e6-trial.after*1000


def interrupts(leg,hz,slow,repeats=6):
    # Offset attack onset across a capture period. Include the wait for the next
    # frame separately from the time between observation and the halt command.
    stops,attacks,total,misses = [],[],[],[]
    by_stage = {}
    for stage in ('','world','strategy','reflex','stop'):
        times = []
        signal = 'stop' if stage=='stop' else 'attack'
        for i in range(repeats):
            trial = Trial(signal,.08+(i+.5)/repeats/hz,stage,.16 if stage else 0)
            result = _interrupt(leg,hz,slow,trial)
            if result is None:
                misses.append(dict(stage=stage,attempt=i))
                continue
            ms,full = result
            times.append(ms)
            if signal=='stop':
                stops.append(ms)
            else:
                attacks.append(ms)
                total.append(full)
        by_stage[stage or 'normal'] = summary(times)
    return dict(attack_ms=summary(attacks),onset_to_halt_ms=summary(total),
                stop_ms=summary(stops),by_stage=by_stage,misses=misses)


def evaluate():
    result = dict(schema=1,simulated_motor=True,rates={},interrupts={})
    with Probe() as probe:
        legs,result['geometry'] = workload(ROOT,probe)
        longest = max(legs,key=lambda x:len(x.points))
        for hz,slow in ((30,1),(60,5)):
            print(f'C4 {hz} Hz, {len(legs)} legs',file=sys.stderr,flush=True)
            result['rates'][str(hz)] = paced(legs,hz,slow)
            result['interrupts'][str(hz)] = interrupts(longest,hz,slow)
    result['recordings'] = archives(ROOT)
    result['vision'] = measure(ROOT)
    return result


def main():
    report = evaluate()
    print(json.dumps(report,allow_nan=False))
    if any(r['misses'] for key in ('rates','interrupts') for r in report[key].values()):
        raise SystemExit('Incomplete movement or interrupt trials')


if __name__=='__main__':
    main()
