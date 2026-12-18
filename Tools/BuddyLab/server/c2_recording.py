"""Audit a C2 prediction for staying at a recorded position, without running a client."""
import argparse
from collections import Counter, deque
from copy import copy
from itertools import islice, tee
import json
from math import hypot
from pathlib import Path
import re

from c1_frame import facts
from c1_space import Point, finite
from c2_patrol import HORIZON, MAX_GAP, forecast


def _record(line):
    record = json.loads(line)
    frame = record["frame"]
    scope = record["session"],frame["Map"],frame["Level"]
    return scope,frame


def _discontinuity(scope,current,previous,frame):
    return scope != current or frame["Time"] <= previous or frame["Blocked"]


def _history(rows, number):
    last = None
    for window in _windows(islice(rows,number)):
        last = window
    if not last or last[0]!=number:
        raise ValueError("Missing or blocked forecast frame")
    return last[1:5]


def _future(rows,scope,now,horizon):
    samples = []
    last = now
    for current,frame in rows:
        t = frame["Time"]
        if current != scope or frame["Blocked"] or not last < t <= last+MAX_GAP:
            break
        if t <= now+horizon:
            samples.append((t-now,{a.key:a for a in facts(frame,scope[0])}))
        if t >= now+horizon:
            return samples,True
        last = t
    return samples,False


def _distance(actor,p):
    return round(hypot(actor.x-p.x,actor.y-p.y),3)


def _entered(hits,seen,samples,complete):
    if hits:
        return True
    if complete and seen and len(seen)==len(samples):
        return False
    return None


def _check(key,anchor,history,samples,complete):
    last = next(a for a in reversed(history) if a.key==key)
    seen = [(t,units[key]) for t,units in samples if key in units]
    hits = [t for t,a in seen if a.overlaps(anchor,0)]
    attacks = [t for t,a in seen if a.value["attacker"]]
    return dict(radius=last.radius,start_distance=_distance(last,anchor),samples=len(seen),
                min_distance=min((_distance(a,anchor) for _,a in seen),default=None),
                entered=_entered(hits,seen,samples,complete),
                contact_after=round(hits[0],4) if hits else None,
                attacked_after=round(attacks[0],4) if attacks else None)


def replay(rows, number, horizon):
    """Freeze forecast first. Compare the SAME location with subsequent samples only."""
    if number<1 or not finite(horizon) or not 0 < horizon <= HORIZON:
        raise ValueError("Expected one-based cutoff row and short positive horizon")
    stream = iter(rows)
    scope,anchor,now,history = _history(stream,number)
    point = (anchor.x,anchor.y,anchor.z)
    # No travel. Only the time spent at the decision point contributes exposure.
    prediction = forecast(history,anchor.map_id,[point],now,1.,dwell=horizon)
    samples,complete = _future(map(_record,stream),scope,now,horizon)
    checks = [_check(k,anchor,history,samples,complete) for k in prediction["hazards"]]
    return dict(row=number,time=now,map_id=anchor.map_id,anchor=point,horizon=horizon,
                forecast=prediction,checks=checks)


def _freeze(anchor, now, history, current, horizon):
    by_key = {}
    for f in history:
        by_key.setdefault(f.key,[]).append(f)
    pending = {}
    for f in current:
        if f.value['attacker'] or f.overlaps(anchor,0) or not f.overlaps(anchor,12):
            continue
        prediction = forecast(by_key[f.key],anchor.map_id,[(anchor.x,anchor.y,anchor.z)],
                              now,1.,dwell=horizon)
        pending[f.key] = next(iter(prediction['blocks']),'clear')
    return pending


def _windows(rows):
    history = deque()
    scope,previous = None,None
    source,tail = tee(map(_record,rows))
    for index,(current,frame) in enumerate(source,1):
        next(tail)
        now = frame['Time']
        if _discontinuity(scope,current,previous,frame):
            history.clear()
        scope,previous = current,now
        if frame['Blocked']:
            continue
        observations = list(facts(frame,scope[0]))
        history.extend(observations)
        while history and history[0].seen < now-MAX_GAP:
            history.popleft()
        p = frame['Pos']
        yield index,scope,Point(frame['Map'],p['X'],p['Y'],p['Z']),now,history,observations,tail


def audit(rows, horizon):
    """Score every eligible (frame, actor) at the original anchor, not just warnings."""
    if not finite(horizon) or not 0<horizon<=HORIZON:
        raise ValueError('Invalid forecast horizon')
    results = {}
    # Advance an independent look-ahead cursor only after each prediction is frozen.
    for _,scope,p,now,history,current,tail in _windows(rows):
        predictions = _freeze(p,now,history,current,horizon)
        if predictions:
            samples,complete = _future(copy(tail),scope,now,horizon)
            for key,kind in predictions.items():
                check = _check(key,p,history,samples,complete)
                status = {True:'entered',False:'outside',None:'unknown'}[check['entered']]
                results.setdefault(kind,Counter())[status] += 1
    return results


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--frame",required=True)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--row",type=int)
    mode.add_argument("--audit",action="store_true")
    parser.add_argument("--horizon",type=float,default=1.2)
    args = parser.parse_args()
    if not re.fullmatch(r'field-\d{8}-\d{6}\.jsonl',args.frame):
        parser.error("Expected a local field recording")
    folder = Path(__file__).resolve().parents[1]/"datasets"/"agent"
    path = folder/args.frame
    if path.is_symlink():
        parser.error("Expected a local recording")
    with path.open('rb') as stream:
        result = audit(stream,args.horizon) if args.audit else replay(stream,args.row,args.horizon)
    print(json.dumps(result,allow_nan=False))


if __name__ == '__main__':
    main()
