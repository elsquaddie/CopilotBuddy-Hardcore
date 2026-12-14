"""Offline decision interface, conditional observations and archived forecast scoring."""
import json
from pathlib import Path
import unittest
from unittest.mock import patch

import c2
from c2_plan_test import geometry
from c2_recording import audit


def row(time, y, blocked=False):
    actor = dict(Id=2,Level=7,Hostile=True,Attacker=False,Dead=False,Health=6,
                 Aggro=17,Pos=dict(X=0,Y=y,Z=1))
    frame = dict(Time=time,Map=1,Level=10,Pos=dict(X=0,Y=0,Z=1),Units=[actor],Blocked=blocked)
    return json.dumps(dict(frame=frame,session='sample'))


class Offline(unittest.TestCase):
    def test_scoring_without_future_access(self):
        common = [row(1,20),row(1.5,18)]
        hit = audit(common+[row(1.9,16),row(2.05,16)],.5)
        miss = audit(common+[row(1.9,19),row(2.05,20)],.5)
        self.assertEqual(hit['patrol_crossing']['entered'],1)
        self.assertEqual(miss['patrol_crossing']['outside'],1)
        short = audit(common+[row(1.9,18,True)],.5)
        self.assertEqual(short['patrol_crossing']['unknown'],1)

    def test_offline_followup_needs_new_observations(self):
        case = dict(name='follow',map_id=1,level=20,start=[0,0,0],now=10,
                    goals=[dict(name='visit',pos=[6,0,0])],
                    observations=[dict(key='one',radius=18,samples=[[9.75,18,9,0],[10,18,10,0]])],
                    updates=[dict(now=10.3,observations=[])])
        with patch('c1_world.catalog',return_value=[]),patch('c2.routes',side_effect=geometry), \
             patch('c2_plan.routes',side_effect=geometry),patch('c2_cost.sample',return_value=[]):
            report = c2.evaluate(Path('.'),[case])['follow']
            self.assertEqual(report['result']['action'],'wait')
            self.assertEqual(report['updates'][0]['recheck'],'missing_patrol_update')

    def test_cli_summary(self):
        raw = json.dumps([dict(name='floor',map=1,points=[[0,0,0],[2,1,0]])]).encode()
        with patch('sys.argv',['c2','--survey','data.json']),patch.object(Path,'read_bytes',return_value=raw), \
             patch('c1_world.catalog',return_value=[]), patch('c2.routes',side_effect=geometry), \
             patch('c2_cost.sample',return_value=[]), patch('builtins.print') as out:
            c2.main()
            result = json.loads(out.call_args.args[0])['cases']['floor']['result']
            self.assertEqual(result['action'],'direct')
            self.assertNotIn('points',result['choice']['back'])

    def test_explicit_missions(self):
        case = dict(name='detour',map_id=1,level=10,start=[0,0,0],now=0,
                    goals=[dict(name='station',pos=[10,0,0])],
                    fixed=[dict(key='a',pos=[5,0,0],radius=1)])
        with patch('c1_world.catalog',return_value=[]),patch('c2.routes',side_effect=geometry), \
             patch('c2_cost.sample',return_value=[]):
            report = c2.evaluate(Path('.'),[case],True)['detour']
            self.assertTrue(report['simulated'])
            self.assertIn('new_aggro',report['result']['options'][0]['blocks'])
            with self.assertRaises(ValueError):
                c2.evaluate(Path('.'),[case,case])
