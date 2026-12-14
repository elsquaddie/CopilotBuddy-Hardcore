"""Ballistic proposal versus measured takeoff, landing and historical effects."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from c3_jump import Jump, demo, replay


def frame(t,x,z=0.,**extra):
    return dict(time=t,map_id=1,pos=(x,0,z),safe=True,grounded=True) | extra


def sweep(t,**extra):
    return dict(seen=t,end=(10,0,0),near=1.8,far=2.8,height=.5,ceiling=4.7,
                clear=True,launch=8.8,landing_at=6.4,landing=[0.]*9) | extra


class JumpTests(unittest.TestCase):
    def prepared(self):
        j = Jump()
        a = j.step(frame(1,-1.4),sweep(1,near=3.2,far=4.2))
        self.assertEqual(a['phase'],'approach')
        self.assertEqual(a['action'],'prepare')
        return j

    def issued(self):
        j = self.prepared()
        r = j.step(frame(1.2,0),sweep(1.2))
        self.assertEqual(r['phase'],'requested')
        self.assertEqual(r['action'],'jump')
        return j

    def flying(self):
        j = self.issued()
        self.assertEqual(j.step(frame(1.4,1.4,1.37,grounded=False))['phase'],'airborne')
        j.step(frame(1.7,3.5,1.98,grounded=False))
        j.step(frame(1.95,5.25,1.17,grounded=False))
        return j

    def test_landing_needs_actual_support(self):
        j = self.flying()
        r = j.step(frame(2.12,6.4,support=0.))
        self.assertEqual(r['phase'],'landed')
        self.assertEqual(j.step(frame(2.2,6.9),sweep(2.2))['action'],'none')
        for end in (frame(2.12,6.4),frame(2.12,6.4,support=1.),frame(2.12,4,support=0.),
                    frame(2.12,6.4,-2,support=-2),frame(2.12,6.4,support=0.,safe=False)):
            self.assertNotEqual(self.flying().step(end)['phase'],'landed')

    def test_never_repeat_or_assume_launch(self):
        j = self.issued()
        for t in (1.2,1.25,1.32):
            result = j.step(frame(t,0),sweep(t))
            self.assertEqual(result['action'],'none')
            self.assertEqual(result['phase'],'requested')
        self.assertEqual(j.step(frame(1.8,4,support=0.))['phase'],'rejected')
        self.assertEqual(self.issued().step(frame(1.3,.7,-.3,grounded=False))['phase'],'rejected')

    def test_require_recent_forward_run_and_real_probe(self):
        for f in (frame(1.2,-1.4),frame(1.2,-2.8),frame(1.2,3),frame(2.,0),
                  frame(1.2,0,safe=False),frame(1.2,0,grounded=False),frame(1.2,0,map_id=0)):
            self.assertNotEqual(self.prepared().step(f,sweep(f['time']))['action'],'jump')
        for p in (None,sweep(1.),sweep(1.2,end=(0,10,0))):
            self.assertNotEqual(self.prepared().step(frame(1.2,0),p)['action'],'jump')

    def test_arc_and_obstacle_boundaries(self):
        for fields in (dict(near=.2),dict(far=4.1),dict(height=1.5),dict(height=1.,near=1.,far=1.7),
                       dict(height=0),dict(ceiling=3.9),dict(clear=None),dict(clear=False),
                       dict(launch=-1.),dict(landing_at=5.),dict(landing=[0.]*8),
                       dict(landing=[0.]*8+[1.]),dict(landing=[None]*9),dict(near=float('nan'))):
            with self.subTest(fields=fields):
                self.assertEqual(self.prepared().step(frame(1.2,0),sweep(1.2,**fields))['phase'],'rejected')

    def test_replay_distinguishes_approach_from_observed_air(self):
        with TemporaryDirectory() as root:
            def line(t,x,z,effect):
                f = dict(Time=t,Map=1,Pos=dict(X=x,Y=0,Z=z))
                return json.dumps(dict(session='sample',frame=f,effect=effect))+'\n'
            p = Path(root)/'sample.jsonl'
            p.write_text(line(1,-1,0,'jump-approach')+line(2,0,0,'jump')+
                         line(2.2,1.4,1.3,'jump-airborne')+line(2.5,3.5,1.98,'jump-airborne')+
                         line(2.7,4.9,1.4,'jump-airborne')+line(2.9,6.4,0,'jump-landed'))
            a,b = replay(p)
            self.assertEqual(a['phase'],'approach')
            self.assertEqual(b['phase'],'reported_landing')
            self.assertFalse(b['confirmed'])
            self.assertEqual(b['air_frames'],3)
            self.assertNotIn('sample',str(b))
            p.write_text(line(1,0,0,'jump')+line(1.8,6,0,'jump-landed'))
            self.assertNotEqual(replay(p)[0]['phase'],'reported_landing')

    def test_last_stride_must_have_forward_motion(self):
        j = self.prepared()
        p=sweep(1.15,near=2.15,far=3.15)
        self.assertEqual(j.step(frame(1.15,-.35),p)['phase'],'approach')
        # Average since -1.4 is >4, but the hero has stopped for the last 0.1 s.
        stopped = j.step(frame(1.25,-.35),sweep(1.25,near=2.,far=3.,landing_at=3.83))
        self.assertEqual(stopped['reason'],'lost_stride')

    def test_stale_or_partial_measurements(self):
        for changes in [dict(height=None),dict(clear=1),dict(landing=None)]:
            self.assertEqual(self.prepared().step(frame(1.2,0),sweep(1.2,**changes))['phase'],'rejected')
        invalid = self.prepared().step(frame(1.2,0,grounded=1),sweep(1.2))
        self.assertEqual(invalid['reason'],'unknown_frame')
        for state in [dict(safe=1),dict(grounded=None),dict(time=float('inf'))]:
            current = frame(1.2,0) | state
            self.assertEqual(self.prepared().step(current,sweep(1.2))['phase'],'rejected')

    def test_uncertain_replay_is_not_joined_across_sessions(self):
        with TemporaryDirectory() as root:
            p = Path(root)/'sample.jsonl'
            def row(t,z,session,effect):
                f = dict(Time=t,Map=1,Pos=dict(X=t*7,Y=0,Z=z))
                return json.dumps(dict(session=session,frame=f,effect=effect))+'\n'
            p.write_text(row(1,0,'a','jump')+row(1.1,.5,'b','jump-airborne'))
            self.assertEqual(replay(p)[0]['phase'],'requested')

    def test_demo(self):
        self.assertIn('landed', json.dumps(demo()))

    def test_detour_only_from_fresh_ground_before_launch(self):
        from c3_jump import Bypass
        calls = []
        def replan(f):
            calls.append(f['pos'])
            return dict(action='detour')
        b = Bypass(replan)
        a = b.step(frame(1,-1.4),sweep(1,near=3.2,far=4.2),1)
        self.assertEqual(a['action'],'prepare')
        r = b.step(frame(1.2,0),sweep(1.2,ceiling=3.9),1.2)
        self.assertEqual(r['fallback']['action'],'detour')
        self.assertEqual(r['action'],'none')
        b.step(frame(1.3,0),sweep(1.3),1.3)
        self.assertEqual(calls,[(0,0,0)])
        for fields in (dict(stop=True),dict(attacked=True),dict(safe=False),dict(grounded=False)):
            b = Bypass(replan)
            self.assertEqual(b.step(frame(1,0,**fields),None,1)['phase'],'rejected')
            self.assertEqual(b.step(frame(2,0),None,2)['phase'],'rejected')
        b = Bypass(replan)
        self.assertEqual(b.step(frame(1,0),None,2)['reason'],'stale_frame')
        b = Bypass(replan)
        b.step(frame(1,-1.4),sweep(1,near=3.2,far=4.2),1)
        self.assertEqual(b.step(frame(1.2,0),sweep(1.2),1.2)['action'],'jump')
        b.step(frame(1.5,0),None,1.5)
        self.assertEqual(len(calls),1)
