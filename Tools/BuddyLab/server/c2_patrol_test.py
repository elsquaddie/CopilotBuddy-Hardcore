"""Measured motion, floor separation, safe polling and conservative fallbacks."""
from dataclasses import replace
import unittest

from c1_space import Fact
from c2_patrol import forecast


def actor(x, y, t, **fields):
    base = Fact("aggro","one",1,x,y,0,"frame",t,1,radius=18,rank=2)
    return replace(base,**fields)


PATH = [(0,0,0),(6,0,0)]


def plan(obs, path=PATH, **params):
    return forecast(obs,1,path,10,7,**params)


class Patrol(unittest.TestCase):
    def setUp(self):
        self.motion = [actor(18,8.5,9.75,ttl=1.35),actor(18,9.5,10,ttl=1.35)]

    def test_direction_does_not_grant_clearance_past_observation_expiry(self):
        retreat = [actor(-20.25,11.36,9.507),actor(-21.39,10.85,10)]
        self.assertFalse(plan(retreat,[(0,0,0)],dwell=.9)['blocks'])
        self.assertIn('unresolved_motion',plan(retreat,[(0,0,0)],dwell=1.2)['blocks'])
        self.assertIn('unresolved_motion',plan(retreat,[(0,0,0)],delay=1.)['blocks'])
        self.assertIsNone(plan([actor(18,8.5,9.75),actor(18,9.5,10)])['wait'])

    def test_wait_then_fresh_check(self):
        report = plan(self.motion)
        self.assertEqual(report["blocks"], ["patrol_crossing"])
        self.assertEqual(report["hazards"], ["one"])
        wait = report["wait"]
        self.assertEqual(wait["reason"],"patrol_crossing")
        self.assertEqual(wait["event"],"fresh_patrol_update")
        self.assertGreater(wait["until"],10)
        self.assertLess(wait["until"],11)
        self.assertFalse(plan(self.motion,delay=wait["until"]-10)["blocks"])
        self.assertTrue(plan(self.motion,delay=2)["blocks"])

    def test_no_wait_in_unsafe_start_or_when_already_engaged(self):
        for extra in (actor(-18,0,10,key="two"),
                      actor(35,0,10,key="two",value={"attacker":True})):
            report = plan([*self.motion,extra])
            self.assertIsNone(report["wait"])
            self.assertIn("two",report["hazards"])
        # One enemy sweeps into the rest point after departure.
        approaching = [actor(-19.5,0,9.75,key="two"),actor(-18.7,0,10,key="two")]
        self.assertIsNone(plan([*self.motion,*approaching])["wait"])

    def test_between_waypoints(self):
        obs = [actor(3.5,2.25,9.75,radius=.1),actor(3.5,1.5,10,radius=.1)]
        self.assertIn("one",plan(obs)["hazards"])
        self.assertFalse(plan([replace(f,z=20) for f in obs])["blocks"])
        self.assertFalse(plan([replace(f,map_id=2) for f in obs])["blocks"])

    def test_catalog_missing_stale_or_implausible(self):
        a,b = self.motion
        for obs in ([b],[replace(a,seen=9),b],[replace(a,y=-100),b],
                    [replace(a,z=6),b],[replace(a,rank=0),replace(b,rank=0)],
                    [replace(a,seen=7),replace(b,seen=8)], [replace(a,seen=9.99),b],
                    [replace(a,y=9.48),b]):
            with self.subTest(obs=obs):
                self.assertTrue(plan(obs)["blocks"])
                self.assertIsNone(plan(obs)["wait"])

    def test_approach_after_retreat_and_different_clock(self):
        obs = [actor(18,11,9.75),actor(18,10,10)]
        self.assertTrue(plan(obs)["blocks"])
        self.assertIsNone(plan(obs)["wait"])
        self.assertIsNone(plan([replace(obs[0],source="other"),obs[1]])["wait"])
        self.assertFalse(plan([])["blocks"])
        self.assertFalse(plan([actor(70,0,10)])["blocks"])

    def test_malformed(self):
        for path, speed, delay in [([],1,0),(PATH,0,0),(PATH,1,-.1),(PATH,float("inf"),0)]:
            with self.assertRaises(ValueError):
                forecast([],1,path,10,speed,delay=delay)
        with self.assertRaises(ValueError):
            plan([actor(18,9,11)])

    def test_climb_and_descend_at_shared_xy(self):
        obs = [actor(0,0,10)]
        for levels in ((-8,8),(10,4),(4,10)):
            self.assertTrue(plan(obs,[(0,0,z) for z in levels])['blocks'])
        for levels in ((5,12),(-5,-6),(-4.01,-10)):
            self.assertFalse(plan(obs,[(0,0,z) for z in levels])['blocks'])

    def test_interval_and_wake_boundaries(self):
        a,b = self.motion
        self.assertEqual(plan([a,b])['wait']['until'],10.3)
        self.assertIsNone(plan([a,replace(b,ttl=.3)])['wait'])
        self.assertEqual(plan([a,b],delay=1.1)['blocks'],['unresolved_motion'])
        self.assertEqual(plan([replace(b,value={'attacker':True})])['blocks'],['attacker'])
        self.assertFalse(plan([replace(a,layer='rest')])['blocks'])
        self.assertIsNone(plan([a,replace(b,value={'stunned':True})])['wait'])
        with self.assertRaises(ValueError):
            plan([replace(a,radius=0)])

    def test_delayed_arrival_not_same_as_immediate(self):
        obs = [actor(23,0,9.75),actor(22,0,10)]
        self.assertFalse(plan(obs,[(0,0,0)])['blocks'])
        self.assertEqual(plan(obs,[(0,0,0)],delay=1.)['blocks'],['patrol_crossing'])
        self.assertTrue(plan(obs,[(0,0,0)],delay=2.)['blocks'])
        self.assertFalse(plan(obs,[(0,0,10)],delay=1.)['blocks'])
        self.assertEqual(plan(obs,[(0,0,0),(0,0,0),(1,0,0)])['blocks'],[])

    def test_dwell_catches_crossing_between_arrival_and_return(self):
        obs = [actor(1.4,3.25,9.75,radius=.1,ttl=1.35),actor(1.4,2.5,10,radius=.1,ttl=1.35)]
        path = [(0,0,0),(1.4,0,0)]
        self.assertFalse(plan(obs,path)["blocks"])
        self.assertFalse(plan(obs,path[::-1],delay=1.1)["blocks"])
        self.assertEqual(plan(obs,path,dwell=.9)["blocks"],["patrol_crossing"])
        with self.assertRaises(ValueError):
            plan(obs,path,dwell=-1)
        self.assertTrue(plan(obs,[(1.4,0,0)],dwell=1.)["blocks"])

class Recording(unittest.TestCase):
    @staticmethod
    def row(t, x, session="sample"):
        import json
        unit = dict(Id=998123, Level=8, Hostile=True, Dead=False, Aggro=5, Health=9,
                    Attacker=False,Pos=dict(X=x,Y=0,Z=0))
        frame = dict(Time=t,Map=1,Level=9,Pos=dict(X=0,Y=0,Z=0),Blocked=False,
                     Units=[] if x is None else [unit])
        return json.dumps(dict(frame=frame,session=session))

    def test_no_future_leakage(self):
        from c2_recording import replay
        before = [self.row(1,8),self.row(1.5,7)]
        hit = replay(iter(before+[self.row(2,6),self.row(2.5,5)]),2,1.)
        turn = replay(iter(before+[self.row(2,8),self.row(2.5,9)]),2,1.)
        self.assertEqual(hit['forecast'],turn['forecast'])
        self.assertEqual(hit['forecast']['blocks'],['patrol_crossing'])
        self.assertTrue(hit['checks'][0]['entered'])
        self.assertFalse(turn['checks'][0]['entered'])
        self.assertNotIn("998123",str(hit))

    def test_missing_observation_is_unknown(self):
        from c2_recording import replay
        before = [self.row(1,8),self.row(1.5,7)]
        for after in ([],[self.row(2,None),self.row(2.5,9)],[self.row(2,8,'another')]):
            result = replay(iter(before+after),2,1.)
            self.assertIsNone(result['checks'][0]['entered'])
        for row,horizon in [(0,1),(4,1),(1,0),(1,2)]:
            with self.assertRaises(ValueError):
                replay(iter(before),row,horizon)

    def test_cli_uses_local_file_and_expires_old_frame(self):
        import io
        from pathlib import Path
        from unittest.mock import patch
        import c2_recording
        argv = ['c2_recording.py','--frame','field-20260101-111111.jsonl','--row','2']
        raw = self.row(1,3)+'\n'+self.row(2,None)+'\n'
        with patch('sys.argv',argv),patch.object(Path,'is_symlink',return_value=False), \
                patch.object(Path,'open',return_value=io.StringIO(raw)),patch('builtins.print') as out:
            c2_recording.main()
            self.assertIn('"blocks": []',out.call_args.args[0])
        for name,linked in (('../agent/private',False),('field-20260101-111111.jsonl',True)):
            argv[2]=name
            with patch('sys.argv',argv),patch.object(Path,'is_symlink',return_value=linked), \
                    patch('sys.stderr',io.StringIO()),self.assertRaises(SystemExit):
                c2_recording.main()
