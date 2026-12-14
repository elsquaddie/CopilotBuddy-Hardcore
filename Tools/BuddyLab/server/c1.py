"""Inspect a point, previous agent frame or two-way survey in the local C1 atlas."""
import argparse
from collections import Counter
from hashlib import sha256
from itertools import islice
import json
from math import atan2, cos, sin
from pathlib import Path
import re
import subprocess

from c1_space import Point
from c1_world import Atlas

ROOT = Path(__file__).resolve().parents[1]/'datasets'


def route(map_id, positions):
    """Directions are measured along the approach, including at the last point."""
    previous = None
    for xyz in positions:
        if len(xyz) != 3:
            raise ValueError('Expected XYZ survey positions')
        origin = previous if previous is not None else xyz
        target = xyz if previous is not None else positions[min(1,len(positions)-1)]
        dx,dy = target[0]-origin[0],target[1]-origin[1]
        heading = atan2(dy,dx) if dx or dy else None
        yield Point(map_id, *xyz, heading)
        previous = xyz


def relation(point, fact):
    if point.heading is None or not fact['end']:
        return 'unknown'
    dx,dy = (fact['end'][i]-fact['xyz'][i] for i in range(2))
    dot = dx*cos(point.heading)+dy*sin(point.heading)
    return 'opposed' if dot < 0 else 'aligned' if dot > 0 else 'cross'


def inspect(atlas, point, now, reach):
    result = atlas.at(point,now,reach)
    for f in result['layers'].get('patrol',[]):
        f['approach'] = relation(point,f)
    return result


def summarize(rows):
    hits = Counter()
    directions = Counter()
    for row in rows:
        hits.update(row['layers'].keys())
        for f in row['layers'].get('patrol',[]):
            if f['here'] and f['value']['hostile']:
                directions[f['approach']] += 1
    support = Counter(str(row['walkable']) for row in rows)
    return dict(n=len(rows),support=dict(support),layers=dict(hits),
                hostile_segments=dict(directions),height=[row['height'] for row in rows])


def survey(atlas, paths, now, reach, details=False):
    """Sample the same named point sets twice. No inference between samples."""
    results = {}
    for path in paths:
        name, map_id, points = path['name'], path['map'], path['points']
        if name in results or not points:
            raise ValueError('Empty or repeated survey')
        atlas.load(map_id)
        both = {}
        for direction, line in [('forward',points),('back',points[::-1])]:
            rows = [inspect(atlas,p,now,reach) for p in route(map_id,line)]
            both[direction] = rows if details else summarize(rows)
        results[name] = both
    return results


def segments(paths, now):
    """Batch directed queries against the installed local server mesh, with no game process."""
    edges = []
    for path in paths:
        for direction, line in [('forward',path['points']),('back',path['points'][::-1])]:
            for a,b in zip(route(path['map'],line), line[1:]):
                edges.append((path['name'],direction,a,b))
    raw = ''.join(' '.join(map(str,(p.map_id,p.x,p.y,p.z,*b)))+'\n' for _,_,p,b in edges)
    script = Path(__file__).with_name('c1-surface.sh')
    result = subprocess.run(['bash',str(script)],input=raw,text=True,check=True,
                            stdout=subprocess.PIPE)
    states = {'connected':True, 'different_floor':False, 'wall':False}
    for (name,direction,p,b),status in zip(edges,result.stdout.splitlines(),strict=True):
        yield name,direction,dict(source='Detour',map_id=p.map_id,xyz=(p.x,p.y,p.z),
                                  end=b,heading=atan2(b[1]-p.y,b[0]-p.x) if
                                  (b[0],b[1])!=(p.x,p.y) else None,seen=now,review=now+86400,
                                  walkable=states.get(status),status=status)


def from_frame(root, name, line_number, reach):
    if not re.fullmatch(r'field-\d{8}-\d{6}\.jsonl',name) or line_number < 1:
        raise ValueError('Expected a local recording and one-based row')
    with (root/'agent'/name).open('rb') as stream:
        record = json.loads(next(islice(stream,line_number-1,line_number)))
    frame = record['frame']
    p = frame['Pos']
    # Facing is not a measured direction of movement.
    at = Point(frame['Map'],p['X'],p['Y'],p['Z'])
    now = frame['Time']
    atlas = Atlas(root,frame['Level'],now)
    atlas.load(at.map_id)
    atlas.observe(frame,record['session'])
    return [inspect(atlas,at,time,reach) for time in (now,now+1.)]


def recording(args):
    if args.run or args.at or args.level is not None:
        raise ValueError('A recording owns its own time and level')
    return from_frame(ROOT,args.frame,args.row,args.reach)


def query(args):
    if args.frame:
        return recording(args)
    if args.level is None:
        raise ValueError('Set --level for catalog queries')
    atlas = Atlas(ROOT,args.level,0)
    if args.run:
        atlas.replay(args.run)
    if args.survey:
        raw = args.survey.read_bytes()
        paths = json.loads(raw)
        output = survey(atlas,paths,args.at,args.reach,args.details)
        if args.segments:
            for name,direction,edge in segments(paths,args.at):
                output[name].setdefault('segments',{}).setdefault(direction,[]).append(edge)
        return dict(survey_sha256=sha256(raw).hexdigest(),paths=output)
    map_id,x,y,z = args.point
    point = Point(int(map_id),float(x),float(y),float(z),args.heading)
    atlas.load(point.map_id)
    return inspect(atlas,point,args.at,args.reach)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    targets = parser.add_mutually_exclusive_group(required=True)
    targets.add_argument('--point',nargs=4,metavar=('MAP','X','Y','Z'))
    targets.add_argument('--survey',type=Path)
    targets.add_argument('--frame',help='file name in datasets/agent')
    parser.add_argument('--row',type=int,default=1)
    parser.add_argument('--level',type=int)
    parser.add_argument('--at',type=float,default=0.,help='game seconds from archive start')
    parser.add_argument('--heading',type=float,help='approach angle in radians')
    parser.add_argument('--reach',type=float,default=0.,help='extra yards to search')
    parser.add_argument('--run',help='one closed local B/B5 archive')
    parser.add_argument('--details',action='store_true')
    parser.add_argument('--segments',action='store_true',help='check direct surface links in WSL')
    args = parser.parse_args()
    if args.segments and not args.survey:
        parser.error('--segments needs --survey')
    print(json.dumps(query(args),allow_nan=False,ensure_ascii=False))


if __name__ == '__main__':
    main()
