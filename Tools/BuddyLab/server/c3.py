"""Run C2 selections through the local C3 movement lab. Nothing is installed."""
import argparse
from dataclasses import replace
from itertools import groupby
import json
from pathlib import Path
import re

import c2
from c2_paths import routes
from c2_plan import compare
from c2_request import prepare
from c3_corridor import refine
from c3_follow import Guard, simulate
from c3_footing import Probe


MOVES = ('direct','switch','detour')


def screen(probe,map_id,edge):
    paths,audit = [],[]
    for path in edge['paths']:
        data = refine(probe,map_id,path['points'])
        audit.append(dict(reason=data['reason'],failed=data['failed']))
        if data['ok']:
            kind = 'detour' if data['changed'] else path['kind']
            paths.append(dict(kind=kind,points=data['points']))
    status = edge['direct'] if paths or not audit else audit[0]['reason']
    return dict(direct=status,paths=paths),audit


def _run(probe,atlas,job,choice,rows,period,leg_factory=None):
    goal = next(g for g in job.goals if g.name==choice['goal'])
    for key in ('out','back'):
        path = choice[key]
        pair = dict(leg=key)
        for option in ('control','motion'):
            guard = Guard(atlas,probe,job,goal,key=='back',rows)
            if leg_factory is not None and option=='motion':
                pair['input'] = leg_factory(key,path,guard)
            pair[option] = simulate(option+'/'+key,path['points'],path['depart'],guard,
                                    period=period,preload=option=='motion')
        yield pair
        if pair['motion']['state']!='arrived':
            break


def review(atlas,job,rows,geometry,probe,period=.05,pending=None,*,leg_factory=None):
    original = compare(atlas,job,rows,geometry,pending)
    report = original
    audit,trips = [],[]
    if original['action'] in MOVES:
        checked = []
        for edge in geometry:
            updated,findings = screen(probe,job.map_id,edge)
            checked.append(updated)
            audit.append(findings)
        # Price the new coordinates from scratch. The old C2 choice is not a permit.
        report = compare(atlas,job,rows,checked,pending)
        if report['action'] in MOVES:
            trips = list(_run(probe,atlas,job,report['choice'],rows,period,leg_factory))
    return _summary(original,report,audit,trips)


def _summary(original,report,audit,trips):
    action = report['action']
    reasons = {reason for o in report['options'] for reason in o['blocks']}
    if report['recheck']:
        reasons.add(report['recheck'])
    if trips and trips[-1]['motion']['state']=='halt':
        action = 'halt'
        reasons.add(trips[-1]['motion']['reason'])
    return dict(before=original['action'],action=action,reasons=sorted(reasons),
                wait=(report['choice'] or {}).get('wait'),
                choice=(report['choice'] or {}).get('goal'),corridors=audit,trips=trips)


def _retry(atlas,case,job,probe,period,ticket,leg_factory=None):
    for update in case.get('updates',[]):
        current = replace(job,now=update['now'])
        obs = c2.simulated(update['observations'],job.map_id,'scenario:'+case['name'])
        rows,requests = prepare(atlas,current,obs)
        yield review(atlas,current,rows,routes(requests),probe,period,pending=ticket,leg_factory=leg_factory)


def evaluate(root,cases,probe,period,*,leg_factory=None):
    result = {}
    for _,group in groupby(sorted(cases,key=c2.profile),key=c2.profile):
        batch = list(group)
        atlas = c2.load(root,batch[0])
        jobs,queries = [],[]
        for case in batch:
            job = c2.mission(case)
            obs = c2.simulated(case.get('observations',[]),job.map_id,'scenario:'+case['name'])
            rows,requests = prepare(atlas,job,obs)
            jobs.append((case,job,rows,len(requests)))
            queries.extend(requests)
        edges = iter(routes(queries))
        for case,job,rows,count in jobs:
            name = case['name']
            if not name or name in result:
                raise ValueError('Missing or duplicate mission name')
            geometry = [next(edges) for _ in range(count)]
            result[name] = record = review(atlas,job,rows,geometry,probe,period,leg_factory=leg_factory)
            if record['wait']:
                record['updates'] = list(_retry(atlas,case,job,probe,period,record['wait'],leg_factory))
    return result


def obstacle(atlas,job,probe,period=.05):
    """Resolve one observed low obstacle before committing to a walking detour."""
    from c3_jump import Bypass

    def replan(frame):
        if job.map_id!=frame['map_id'] or frame['time']<job.now:
            return dict(action='halt',reasons=['changed_context'])
        wall = frame.get('barrier')
        if not _barrier(wall,job.map_id,frame['time']) or 'observations' not in frame:
            return dict(action='halt',reasons=['missing_observation'])
        atlas.space.add(wall)
        current = replace(job,now=frame['time'],start=frame['pos'],home=job.home or job.start)
        rows,requests = prepare(atlas,current,frame['observations'])
        return review(atlas,current,rows,routes(requests),probe,period)

    return Bypass(replan)


def _barrier(f,map_id,now):
    return (f and f.layer=='passage' and f.map_id==map_id and f.seen==now and f.rank==2
            and f.present and f.value.get('walkable') is False and f.radius>0)


def special(root,archives):
    import c3_jump
    import c3_lift
    records = {}
    for name in archives:
        if not re.fullmatch(r'field-\d{8}-\d{6}\.jsonl',name):
            raise ValueError('Expected local field recording')
        path = root/'agent'/name
        if path.is_symlink():
            raise ValueError('Expected unlinked field recording')
        records[name] = c3_jump.replay(path)
    return dict(jump=c3_jump.demo(),recordings=records,lift=c3_lift.demo(root))


def arguments():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--survey',type=Path)
    parser.add_argument('--missions',action='append',type=Path,default=[])
    parser.add_argument('--period',type=float,default=.05)
    parser.add_argument('--special',action='store_true')
    parser.add_argument('--frame',action='append',default=[])
    args = parser.parse_args()
    if not (args.survey or args.missions or args.special) or (args.frame and not args.special):
        parser.error('Choose a survey, missions or --special for jump/lift observations')
    return args


def main():
    args = arguments()
    cases = []
    if args.survey:
        cases.extend(c2.survey(json.loads(args.survey.read_bytes())))
    for file in args.missions:
        cases.extend(json.loads(file.read_bytes()))
    report = dict(schema=1,simulated=True,period=args.period)
    if cases:
        with Probe() as probe:
            report['cases'] = evaluate(c2.ROOT,cases,probe,args.period)
    if args.special:
        report.update(special(c2.ROOT,args.frame))
    print(json.dumps(report,allow_nan=False,ensure_ascii=False))


if __name__=='__main__':
    main()
