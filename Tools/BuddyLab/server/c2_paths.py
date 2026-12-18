"""Batch verified direct and alternative ground corridors for C2 (local Detour)."""
from itertools import pairwise
from math import dist, hypot
from pathlib import Path
import subprocess

from c1_space import finite, location, FLOOR_GAP


def _blocked(a, b, avoid):
    # Projection of circles onto the directed chord. A nearby floor is distinct.
    dx,dy,dz = (y-x for x,y in zip(a,b))
    span = hypot(dx,dy)
    for x,y,z,radius in avoid:
        if not span or not radius:
            continue
        along = ((x-a[0])*dx+(y-a[1])*dy)/span
        t = max(0.,min(1.,along/span))
        if abs(a[2]+t*dz-z) > FLOOR_GAP:
            continue
        if hypot(a[0]+dx*t-x,a[1]+dy*t-y) <= radius+1:
            side = ((y-a[1])*dx-(x-a[0])*dy)/span
            yield along,side,radius


def _bypasses(a,b,avoid):
    hits = list(_blocked(a,b,avoid))
    if not hits:
        return
    dx,dy,dz = (y-x for x,y in zip(a,b))
    length = hypot(dx,dy)
    # Pass on each side of the projected union. C2 still checks actual exposure.
    left = min(x-r-1 for x,_,r in hits)
    right = max(x+r+1 for x,_,r in hits)
    for sign in (-1,1):
        width = max(sign*y+r+2 for _,y,r in hits)
        def via(x):
            t = max(0.,min(1.,x/length))
            return a[0]+dx*t-dy*sign*width/length, a[1]+dy*t+dx*sign*width/length, a[2]+dz*t
        yield [via(left),via(right)]


def _lines(request):
    a,b,m = request['start'],request['end'],request['map_id']
    location(m,a,None)
    location(m,b,None)
    avoid = request.get('avoid',[])
    for x,y,z,r in avoid:
        location(m,(x,y,z),None)
        if not finite(r) or not 0 <= r <= 256:
            raise ValueError('Invalid threat radius')
    for via in ([],*_bypasses(a,b,avoid)):
        xyz = [v for p in (a,*via,b) for v in p]
        yield ' '.join(map(str,(m,len(via)+2,*xyz)))+'\n'


def _points(request,data):
    points = [tuple(map(float,data[i:i+3])) for i in range(0,len(data),3)]
    for point in points:
        location(request['map_id'],point,None)
    if dist(points[0],request['start'])>.01 or dist(points[-1],request['end'])>.01:
        raise ValueError('Incomplete corridor')
    points[0],points[-1] = tuple(request['start']),tuple(request['end'])
    if any(dist(a,b)>100 for a,b in pairwise(points)):
        raise ValueError('Unverified long edge')
    return points


def _decode(request, line):
    status,size,*data = line.split()
    n = int(size)
    if n == 0 and not data and status != 'connected':
        return status, None
    if status not in ('connected','wall','different_floor','unknown_floor','incomplete'):
        raise ValueError('Unexpected corridor status')
    if not 2 <= n <= 4096 or len(data)!=3*n:
        raise ValueError('Invalid corridor')
    return status,_points(request,data)


def routes(requests):
    """One native process per batch. Reverse routes are independent requests."""
    work = [(r,i,line) for r in requests for i,line in enumerate(_lines(r))]
    if not work:
        return []
    command = ['bash',str(Path(__file__).with_name('c2-paths.sh'))]
    result = subprocess.run(command, input=''.join(job[2] for job in work), text=True,
                            stdout=subprocess.PIPE,check=True)
    answers = []
    for (request,i,_),line in zip(work,result.stdout.splitlines(),strict=True):
        status,points = _decode(request,line)
        if i == 0:
            answers.append(dict(direct=status,paths=[]))
        if points:
            kind = 'direct' if i == 0 and status=='connected' else 'detour'
            answers[-1]['paths'].append(dict(kind=kind,points=points))
    return answers
