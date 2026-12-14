"""Bounded lateral alternatives on an existing C2 path. Reprice before any use."""
from itertools import pairwise,product
from math import dist,hypot
from pathlib import Path

from c1_terrain import sample


ROOT = Path(__file__).resolve().parents[1]/'datasets'


def _height(map_id,p):
    facts = sample(ROOT,map_id,*p,0)
    return next((f.z for f in facts if f.layer=='passage' and f.value['walkable']),None)


def _positions(map_id,prev,point,nxt):
    """Only move perpendicular to the local tangent, within a small search strip."""
    dx,dy = nxt[0]-prev[0],nxt[1]-prev[1]
    length=hypot(dx,dy)
    yield point
    if length<.01:
        return
    for offset in (.45,-.45,.9,-.9,1.35,-1.35):
        p=(point[0]-dy*offset/length,point[1]+dx*offset/length,point[2])
        z=_height(map_id,p)
        if z is not None and abs(z-point[2])<=.85:
            yield p[0],p[1],z


def _failed(probe,map_id,edges):
    requests=[]
    for a,b in edges:
        requests.extend((dict(map_id=map_id,start=a,end=b),dict(map_id=map_id,start=b,end=a)))
    checked=probe.check(requests)
    if len(checked)!=len(requests):
        raise ValueError('Incomplete support sweep')
    results=iter(checked)
    return [i for i,(u,v) in enumerate(zip(results,results,strict=True))
            if not (u['ok'] and v['ok'])]


def _advance(probe,map_id,best,candidates,base):
    options=list(product(best,candidates))
    rejected=set(_failed(probe,map_id,options))
    scores={}
    for i,(a,b) in enumerate(options):
        if i not in rejected:
            # Prefer the existing path. Penalize both displacement and extra travel.
            cost=best[a]+dist(a,b)+dist(base,b)
            if b not in scores or cost<scores[b][0]:
                scores[b]=(cost,a)
    return scores


def _search(probe,map_id,points,bad):
    near = {i+delta for i in bad for delta in (-1,0,1,2)}
    best={points[0]:0.}
    parents=[]
    for i,p in enumerate(points[1:],1):
        candidates = (p,)
        if i<len(points)-1 and i in near:
            candidates=_positions(map_id,points[i-1],p,points[i+1])
        scores=_advance(probe,map_id,best,candidates,p)
        if not scores:
            return []
        parents.append({b:a for b,(_,a) in scores.items()})
        best={b:cost for b,(cost,_) in scores.items()}
    path=[points[-1]]
    for links in reversed(parents):
        path.append(links[path[-1]])
    return path[::-1]


def refine(probe,map_id,points):
    """Check both directions; a failure returns no usable movement points."""
    if not 2<=len(points)<=4096:
        raise ValueError('Expected a local polyline')
    points=list(map(tuple,points))
    bad=_failed(probe,map_id,pairwise(points))
    if not bad:
        return dict(ok=True,reason='supported',points=points,changed=False,failed=[])
    endpoints=[(p,p) for p in (points[0],points[-1])]
    if _failed(probe,map_id,endpoints):
        return dict(ok=False,reason='unsafe_endpoint',points=[],changed=False,failed=bad)
    result=_search(probe,map_id,points,bad)
    if result and not _failed(probe,map_id,pairwise(result)):
        return dict(ok=True,reason='shifted',points=result,changed=True,failed=bad)
    return dict(ok=False,reason='no_corridor',points=[],changed=False,failed=bad)
