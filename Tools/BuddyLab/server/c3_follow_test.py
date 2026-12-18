"""Observation-driven handoff. A clock step can cross several short edges."""
from pathlib import Path
import unittest
from unittest.mock import patch

from c1_space import Fact
from c1_world import Atlas
from c2_plan import Goal, Mission
from c3_follow import simulate, Guard
from c3_motion import Frame, Walk


class Probe:
    def __init__(self):
        self.calls = []

    def check(self,requests):
        self.calls.extend(requests)
        return [dict(ok=True,clearance=2,reason='supported') for _ in requests]


class Follow(unittest.TestCase):
    def setUp(self):
        self.line = [(0,0,0),(.2,0,0),(1,0,0),(1,2,0)]
        self.atlas = Atlas(Path('unused'),20,0,assets=Path('unused'))
        self.atlas.loaded.add(1)
        self.job = Mission(1,self.line[0],(Goal('visit',self.line[-1]),),0)
        self.probe = Probe()
        self.guard = Guard(self.atlas,self.probe,self.job,self.job.goals[0],False)
        patcher = patch('c2_cost.sample',return_value=[])
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_overlapping_preparation_no_lost_time(self):
        result = simulate('trip',self.line,0,self.guard)
        self.assertEqual(result['state'],'arrived')
        self.assertEqual(result['extensions'],2)
        self.assertEqual(result['starts'],1)
        self.assertEqual(result['pauses'],0)
        self.assertAlmostEqual(result['elapsed'],3/7)
        self.assertEqual(len(self.probe.calls),5)
        self.assertGreater(result['kept'],0)
        baseline = simulate('control',self.line,0,self.guard,preload=False)
        self.assertEqual(baseline['pauses'],2)
        self.assertGreater(baseline['elapsed'],result['elapsed'])

    def test_new_contact_vetoes_handoff(self):
        walk = Walk('trip',1,self.line,7,self.guard)
        walk.step(Frame(0,1,(0,0,0),True),0)
        mob = Fact('aggro','new',1,1,0,0,'frame',.03,1,radius=2,rank=2)
        event = walk.step(Frame(.03,1,(.2,0,0),True,walk.token,threats=(mob,)),.03)
        self.assertEqual(event['action'],'halt')
        self.assertIn(event['reason'],('unresolved_motion','occupied'))

    def test_failed_probe_is_not_a_shortcut(self):
        self.probe.check = lambda q:[dict(ok=False,reason='edge',clearance=.01)]
        result = simulate('trip',self.line,0,self.guard)
        self.assertEqual(result['reason'],'edge')
        self.assertEqual(result['distance'],0)

    def test_blocked_change_and_same_request(self):
        walk = Walk('trip',1,self.line,7,self.guard)
        frame = Frame(0,1,(0,0,0),True)
        first = walk.step(frame,0)
        self.assertEqual(walk.step(frame,0)['action'],'keep')
        self.assertEqual(walk.token,first['token'])
        self.atlas.space.add(Fact('passage','closed',1,.15,0,0,'frame',.01,1,
                                  value={'walkable':False},radius=.05,rank=2))
        event = walk.step(Frame(.01,1,(.07,0,0),True,walk.token,revision=1),.01)
        self.assertEqual(event['reason'],'blocked_observation')

    def test_attack_in_new_observations_during_ack_and_arrival(self):
        for ack in (False,True):
            walk = Walk('trial',1,self.line[:2],7,self.guard)
            walk.step(Frame(0,1,self.line[0],True),0)
            enemy = Fact('aggro','new',1,0,0,0,'frame',.03,1,radius=2,rank=2,value=dict(attacker=True))
            f = Frame(.03,1,self.line[int(ack)],True,walk.token if ack else None,threats=(enemy,))
            self.assertEqual(walk.step(f,.03)['reason'],'attacked')
        self.assertEqual(self.guard(f,*self.line[:2],0),'attacked')
        with self.assertRaises(ValueError):
            simulate('invalid',self.line,0,self.guard,period=0)

    def test_observed_threat_remains_on_next_edge(self):
        line = [(0,0,0),(1,0,0),(8,0,0)]
        walk = Walk('trial',1,line,7,self.guard)
        walk.step(Frame(0,1,line[0],True),0)
        mob = Fact('aggro','new',1,8,0,0,'frame',.05,1,radius=.5,rank=2)
        event = walk.step(Frame(.05,1,(.35,0,0),True,walk.token,threats=(mob,)),.05)
        self.assertEqual(event['action'],'keep')
        event = walk.step(Frame(.15,1,line[1],True,walk.token),.15)
        self.assertEqual(event['reason'],'unresolved_motion')
