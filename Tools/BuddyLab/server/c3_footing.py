"""Local C3 swept support queries in game yards. A Probe owns one immutable mesh view."""
from pathlib import Path
import subprocess

from c1_space import finite, location


REASONS = frozenset(('supported','unknown_width','side_gap','step_gap','edge','runout_gap',
                     'missing_map','missing_tile','no_query','no_ground','different_floor',
                     'unknown_floor','wall','incomplete','out_of_range','floor_drift'))


def _input(edge):
    map_id,a,b = edge['map_id'],edge['start'],edge['end']
    radius = edge.get('radius',.4)
    location(map_id,a,None)
    location(map_id,b,None)
    if map_id>999 or not finite(radius) or not .4<=radius<=3.5:
        raise ValueError('Invalid support profile')
    return ' '.join(map(str,(map_id,*a,*b,radius)))+'\n',radius


def _reply(line,radius):
    reason,steps,clearance = line.split()
    steps,clearance = int(steps),float(clearance)
    if reason not in REASONS or steps<0 or not -1<=clearance<=3.5:
        raise ValueError('Unknown support result')
    ok = reason=='supported'
    if ok and (steps<2 or clearance<radius):
        raise ValueError('Incomplete support evidence')
    return dict(ok=ok,reason=reason,samples=steps,clearance=None if clearance<0 else clearance,
                narrow=0<=clearance<3.5)


class Probe:
    """Compile once per context. Never memoize a previous positive result."""
    def __init__(self):
        self._child = None

    def __enter__(self):
        if self._child is not None:
            raise RuntimeError('Probe already active')
        self._ready = True
        script = Path(__file__).with_name('c3-footing.sh')
        self._child = subprocess.Popen(['bash',str(script)],stdin=subprocess.PIPE,
                                       stdout=subprocess.PIPE,text=True,bufsize=1)
        return self

    def __exit__(self,exc_type,exc,tb):
        child,self._child = self._child,None
        try:
            child.stdin.close()
        finally:
            child.stdout.close()
            status = child.wait()
        if status and exc_type is None:
            raise RuntimeError('Local support query failed')

    def check(self,requests):
        if self._child is None or not self._ready:
            raise RuntimeError('Use a live Probe context')
        rows = [_input(r) for r in requests]
        self._ready = False
        result = []
        # Interleave small batches with reads so neither side can fill its pipe.
        for i in range(0,len(rows),32):
            batch = rows[i:i+32]
            self._child.stdin.write(''.join(row for row,_ in batch))
            self._child.stdin.flush()
            result.extend(_reply(self._child.stdout.readline(),radius) for _,radius in batch)
        self._ready = True
        return result


def check(requests):
    if not requests:
        return []
    with Probe() as probe:
        return probe.check(requests)
