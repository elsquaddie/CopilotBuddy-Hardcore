"""Evaluate independent local C2 missions. Produce recommendations only, never commands."""
import argparse
from dataclasses import replace
from hashlib import sha256
from itertools import groupby
import json
from pathlib import Path

from c1_space import Fact
from c1_world import Atlas
from c2_paths import routes
from c2_plan import Goal, Mission, compare, decide, prepare

ROOT = Path(__file__).resolve().parents[1]/'datasets'


def survey(paths):
    for p in paths:
        a,b = p['points'][0],p['points'][-1]
        if len(p['points'])>1:
            yield dict(name=p['name'],map_id=p['map'],level=20,start=a,now=10,
                       goals=[dict(name='visit',pos=b)])


def mission(row):
    goals = tuple(Goal(**g) for g in row['goals'])
    config = {k:row[k] for k in ('home','stock','committed','speed','chasing') if k in row}
    return Mission(row['map_id'],row['start'],goals,row['now'],**config)


def simulated(rows,map_id,source):
    for actor in rows:
        for seen,x,y,z in actor['samples']:
            yield Fact('aggro',actor['key'],map_id,x,y,z,source,seen,1.,rank=2,
                       radius=actor['radius'],value=dict(attacker=actor.get('attacker',False)))


def load(root,case):
    atlas = Atlas(root,case['level'],0)
    atlas.load(case['map_id'])
    if 'run' in case:
        atlas.replay(case['run'])
    for f in case.get('fixed',[]):
        atlas.space.add(Fact('aggro',f['key'],case['map_id'],*f['pos'],'scenario:'+case['name'],
                             0,86400,radius=f['radius'],value=dict(hostile=True)))
    return atlas


def profile(c):
    return c['map_id'],c['level'],c.get('run',''),c['name'] if c.get('fixed') else ''


def compact(result):
    def summary(o):
        item = {k:v for k,v in o.items() if k not in ('out','back')}
        if 'out' in o:
            for k in ('out','back'):
                item[k] = {key:v for key,v in o[k].items() if key!='points'}
        return item
    return dict(result,options=[summary(o) for o in result['options']],
                choice=summary(result['choice']) if result['choice'] else None)


def follow(atlas,job,result,case,source):
    ticket = (result['choice'] or {}).get('wait')
    if ticket:
        for update in case.get('updates',[]):
            obs = list(simulated(update['observations'],job.map_id,source))
            next_job = replace(job,now=update['now'])
            # Each update tests the same pending wait, independently from the others.
            yield decide(atlas,next_job,obs,ticket)


def evaluate(root,cases,details=False):
    results = {}
    for _,group in groupby(sorted(cases,key=profile),key=profile):
        batch = list(group)
        atlas = load(root,batch[0])
        jobs,queries = [],[]
        for case in batch:
            job = mission(case)
            source = 'scenario:'+case['name']
            obs = simulated(case.get('observations',[]),job.map_id,source)
            events,requests = prepare(atlas,job,obs)
            jobs.append((case,job,events,source,len(requests)))
            queries.extend(requests)
        edges = iter(routes(queries))
        for case,job,events,source,count in jobs:
            name = case['name']
            if not name or name in results:
                raise ValueError('Missing or duplicate case identity')
            report = compare(atlas,job,events,[next(edges) for _ in range(count)])
            updates = list(follow(atlas,job,report,case,source))
            show = (lambda r:r) if details else compact
            results[name] = dict(result=show(report),updates=list(map(show,updates)),
                                 simulated=bool(events or case.get('fixed')))
    return results


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--missions',type=Path,help='JSON list of local objectives')
    parser.add_argument('--survey',type=Path,help='C1 survey, use the endpoints of each nontrivial path')
    parser.add_argument('--details',action='store_true',help='include all ground coordinates')
    args = parser.parse_args()
    cases,hashes = [],{}
    for kind,path in [('survey',args.survey),('missions',args.missions)]:
        if path:
            data = path.read_bytes()
            hashes[kind] = sha256(data).hexdigest()
            rows = json.loads(data)
            cases.extend(survey(rows) if kind=='survey' else rows)
    if not cases:
        parser.error('Expected a nonempty --survey or --missions input')
    results = evaluate(ROOT,cases,args.details)
    print(json.dumps(dict(schema=1,sha256=hashes,cases=results),allow_nan=False))


if __name__ == '__main__':
    main()
