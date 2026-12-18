"""Exercise the actual C1/C2/C3 adapters with a short controlled surface."""
from pathlib import Path
import unittest
from unittest.mock import patch
from c1_world import Atlas
from c2 import Goal,Mission
from c3_follow_test import Probe
from c4_loop import Loop
from c4_routes import Leg
from c4_driver import Driver, Trial


def short():
    a,b,c = (0,0,0),(1,0,0),(2,0,0)
    atlas = Atlas(Path('unused'),20,0,assets=Path('unused'))
    atlas.loaded.add(1)
    goal = Goal('visit',c)
    return Leg('short',(a,b,c),1,atlas,Probe(),Mission(1,a,(goal,),1),goal,False,())


class DriverTests(unittest.TestCase):
    def test_complete_and_confirm(self):
        d = Driver(short())
        r = Loop(d,40,5).run(2)
        self.assertEqual(r['state'],'arrived')
        self.assertEqual(d.events,{'start':1,'extend':1,'arrived':1})
        self.assertEqual(len(d.wait_ms),1)
        self.assertEqual(r['commands']['total_ms']['n'],2)
        self.assertEqual(d.acknowledged,2)

    def test_emergency_bypasses_slow_plan(self):
        for kind,reason in [('attack','attacked'),('stop','manual_stop')]:
            d = Driver(short(),Trial(kind,.08,'strategy',.2))
            r = Loop(d,50,5).run(1)
            self.assertEqual(r['reason'],reason)
            self.assertEqual(d.events['halt'],1)
            self.assertEqual(d.events['extend'],0)
            self.assertLess(r['reaction_ms'],150)

    def test_strategy_checks_cost(self):
        d = Driver(short())
        sample = d.read(500)
        view = d.update(sample)
        with patch('c2_plan.assess',return_value={'blocks':['blocked_observation']}):
            self.assertEqual(d.strategy(view),'blocked_observation')
        with self.assertRaises(ValueError):
            d.apply(dict(action='extend',token='bad',end=(3,0,0)),501)

    def test_strategy_preserves_arrival_times_when_yielding(self):
        d = Driver(short())
        view = d.update(d.read(500))
        prices = []
        def quote(atlas,map_id,points,depart,speed,**kwargs):
            prices.append((depart,points))
            return dict(seconds=1/speed,blocks=[] if len(prices)==1 else ['new_aggro'])
        with patch('c2_plan.assess',side_effect=quote):
            self.assertEqual(d.strategy(view),'new_aggro')
        self.assertEqual(len(prices),2)
        self.assertAlmostEqual(prices[1][0],1+1/7)
        self.assertEqual(prices[0][1][-1],prices[1][1][0])

    def test_work_and_pursuit_identity_only_at_destination(self):
        from dataclasses import replace
        leg = short()
        goal = replace(leg.goal,spawn='objective',work=2)
        job = replace(leg.job,goals=(goal,),chasing=True)
        d = Driver(replace(leg,goal=goal,job=job))
        frame = d.read(500).value.frame
        first = d._context(job,frame,False)
        self.assertEqual(first.goal.work,0)
        self.assertEqual(first.job.goals[0],first.goal)
        self.assertEqual(d._context(job,frame,True).goal.work,2)
        self.assertEqual(job.goals[0],goal)
