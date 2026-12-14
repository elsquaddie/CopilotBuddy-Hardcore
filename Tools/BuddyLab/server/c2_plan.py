"""Compare direct, detour, bounded observation waits and other objectives. Never execute."""
from dataclasses import dataclass

from c2_cost import assess
from c2_paths import routes
from c2_patrol import forecast
from c2_request import Goal, Mission, prepare

RECOVERY_SECONDS = 10.


@dataclass
class Context:
    atlas: object
    job: Mission
    goal: Goal
    observations: list

    def leg(self,path,delay,returning=False):
        j,g = self.job,self.goal
        points = path['points']
        active = [f for f in self.observations if f.key!=g.spawn]
        motion = forecast(active,j.map_id,points,j.now,j.speed,delay=delay,dwell=0. if returning else g.work)
        # Only replace a session observation already present in the local atlas.
        # A moving unit from a recording cannot suppress a world-catalog spawn.
        dynamic = frozenset(f.key for f in active if f.key.startswith('unit:'))
        chase = j.chasing and g==j.goals[0] and not returning
        cost = assess(self.atlas,j.map_id,points,j.now+delay,j.speed,now=j.now,
                      target=g.spawn,chasing=chase,tracked=dynamic)
        return dict(kind=path['kind'],points=points,depart=j.now+delay,motion=motion,**cost)

    def trip(self,out,back,wait=None):
        j,g = self.job,self.goal
        lag = wait['until']-j.now if wait else 0.
        home = self.leg(back,lag+out['seconds']+g.work,True)
        reasons = barriers(out,home,wait)
        supplies = out['supplies']+home['supplies']+g.supplies
        if j.stock is not None and supplies>j.stock:
            reasons.add('over_budget')
        elapsed = lag+out['seconds']+g.work+home['seconds']
        risk = out['risk']+home['risk']
        return dict(goal=g.name,out=out,back=home,wait=wait,blocks=sorted(reasons),
                    seconds=elapsed,risk=risk,supplies=supplies,
                    total=elapsed+risk+supplies*RECOVERY_SECONDS)


def barriers(out,home,wait):
    reasons = set(out['blocks']+out['motion']['blocks'])
    reasons.update('return:'+b for b in home['blocks'])
    motion = home['motion']
    # Waiting is only a request to observe. Never authorize movement on a pending return.
    for reason in motion['blocks']:
        if wait and reason=='unresolved_motion' and set(motion['hazards'])<=set(wait['keys']):
            continue
        reasons.add('return:'+reason)
    return reasons


def proposals(ctx,path,pending):
    out = ctx.leg(path,0.)
    yield out,None
    wait = out['motion']['wait']
    if not wait or pending or out['blocks'] or ctx.job.chasing:
        return
    sources = {f.key:f.source for f in ctx.observations if f.seen==ctx.job.now}
    ticket = dict(wait,goal=ctx.goal.name,issued=ctx.job.now,
                  origins={k:sources[k] for k in wait['keys']})
    yield ctx.leg(path,wait['until']-ctx.job.now),ticket


def alternatives(ctx,forward,reverse,pending):
    missing = []
    for prefix,r in [('',forward),('return:',reverse)]:
        if not r['paths']:
            missing.append(prefix+r['direct'])
    if missing:
        yield dict(goal=ctx.goal.name,blocks=missing)
        return
    for path in forward['paths']:
        for out,ticket in proposals(ctx,path,pending):
            for back in reverse['paths']:
                yield ctx.trip(out,back,ticket)


def action(choice,job):
    if not choice:
        return 'stop_chase' if job.chasing else 'decline'
    if choice['wait']:
        return 'wait'
    if choice['goal']!=job.goals[0].name:
        return 'switch'
    return choice['out']['kind']


def choose(options,job):
    viable = [o for o in options if not o['blocks']]
    if job.committed:
        retained = [o for o in viable if o['goal']==job.goals[0].name]
        viable = retained or viable
    return min(viable,key=lambda o:o['total'],default=None)


def resume_block(pending,rows,now):
    if pending is None:
        return None
    if now<pending['until']:
        return 'before_recheck'
    fresh = {f.key for f in rows if f.seen==now and f.present and f.rank==2
             and f.source==pending['origins'].get(f.key)}
    if not fresh.issuperset(pending['keys']):
        return 'missing_patrol_update'
    return None


def attacked(rows,now):
    return any(f.value.get('attacker') and f.present and f.active(now,None) for f in rows)


def defend():
    return dict(action='defend',choice=None,geometry=[],options=[],recheck='attacker',install=False)


def compare(atlas,job,rows,geometry,pending=None):
    if attacked(rows,job.now):
        return defend()
    if len(geometry)!=2*len(job.goals):
        raise ValueError('Missing directed geometry')
    options,checks = [],[]
    for i,g in enumerate(job.goals):
        out,back = geometry[2*i:2*i+2]
        checks.append(dict(goal=g.name,out=out['direct'],back=back['direct']))
        ctx = Context(atlas,job,g,rows)
        options.extend(alternatives(ctx,out,back,pending))
    hold = resume_block(pending,rows,job.now)
    choice = None if hold else choose(options,job)
    return dict(action=action(choice,job),choice=choice,geometry=checks,options=options,
                recheck=hold,install=False)


def decide(atlas,job,observations=(),pending=None):
    rows,requests = prepare(atlas,job,observations)
    if attacked(rows,job.now):
        return defend()
    return compare(atlas,job,rows,routes(requests),pending)
