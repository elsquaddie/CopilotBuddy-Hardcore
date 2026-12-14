"""C2 admission must survive width screening, return checks and dynamic repricing."""
from pathlib import Path
import unittest
from unittest.mock import patch

from c1_space import Fact
from c1_world import Atlas
from c2_plan import Goal, Mission
from c3 import screen, review
from c3_follow_test import Probe


A,B = (0,0,0),(6,0,0)


def path(a,b):
    return dict(direct='connected',paths=[dict(kind='direct',points=[a,b])])


def corrected(probe,m,points):
    return dict(ok=True,changed=True,reason='shifted',failed=[0],
                points=[points[0],(3,5,0),points[1]])


class Integration(unittest.TestCase):
    def setUp(self):
        self.atlas = Atlas(Path('unused'),20,0,assets=Path('unused'))
        self.atlas.loaded.add(1)
        self.job = Mission(1,A,(Goal('first',B),),0)
        self.edges = [path(A,B),path(B,A)]

    @patch('c3.refine',side_effect=corrected)
    def test_shift_is_repriced(self,_):
        self.atlas.space.add(Fact('aggro','mob',1,3,5,0,'catalog',0,60,radius=1))
        report = review(self.atlas,self.job,[],self.edges,Probe())
        self.assertEqual(report['before'],'direct')
        self.assertEqual(report['action'],'decline')
        self.assertIn('new_aggro',report['reasons'])
        self.assertFalse(report['trips'])

    def test_bad_return_refuses_entire_trip(self):
        def proposal(probe,m,points):
            return dict(ok=points[0]==A,changed=False,points=points,reason='edge',failed=[0])
        with patch('c3.refine',side_effect=proposal):
            report = review(self.atlas,self.job,[],self.edges,Probe())
            self.assertEqual(report['action'],'decline')
            self.assertIn('return:edge',report['reasons'])

    @patch('c3.refine',side_effect=corrected)
    def test_shifted_both_ways(self,_):
        report = review(self.atlas,self.job,[],self.edges,Probe())
        self.assertEqual(report['action'],'detour')
        self.assertEqual([r['leg'] for r in report['trips']],['out','back'])
        for r in report['trips']:
            self.assertEqual(r['motion']['state'],'arrived')
            self.assertEqual(r['motion']['extensions'],1)
            self.assertEqual(r['control']['pauses'],1)

    def test_attack_is_not_a_movement_plan(self):
        danger = Fact('aggro','enemy',1,0,0,0,'frame',0,1,radius=18,rank=2,
                      value=dict(attacker=True))
        report = review(self.atlas,self.job,[danger],self.edges,Probe())
        self.assertEqual(report['action'],'defend')
        self.assertFalse(report['trips'])

    def test_abort_during_execution_is_not_a_travel_permit(self):
        with patch('c3.refine',side_effect=corrected):
            probe = Probe()
            probe.check = lambda q:[dict(ok=False,reason='edge')]
            report = review(self.atlas,self.job,[],self.edges,probe)
            self.assertEqual(report['action'],'halt')
            self.assertIn('edge',report['reasons'])
            self.assertEqual(len(report['trips']),1)

    def test_missing_update_does_not_authorize_retry(self):
        ticket = dict(until=0,keys=['actor'],origins={'actor':'frame'})
        report = review(self.atlas,self.job,[],self.edges,Probe(),pending=ticket)
        self.assertEqual(report['action'],'decline')
        self.assertIn('missing_patrol_update',report['reasons'])
        self.assertFalse(report['trips'])

    def test_patrol_retry_and_cli(self):
        import json,sys
        from tempfile import TemporaryDirectory
        from c3 import main, evaluate
        a,b = (0,0,0),(-6,0,0)
        def seen(t,y):
            return [dict(key='mob',radius=18,samples=[[t-.25,-18,y-1,0],[t,-18,y,0]])]
        case = dict(name='cross',level=20,map_id=1,start=a,now=10,
                    goals=[dict(name='road',pos=b)],observations=seen(10,10),
                    updates=[dict(now=10.3,observations=[]),dict(now=14,observations=seen(14,26))])
        with TemporaryDirectory() as folder, patch('c3.c2.load',return_value=self.atlas), \
                patch('c3.routes',return_value=[path(a,b),path(b,a)]), \
                patch('c3.Probe') as shell, patch('builtins.print') as output:
            shell.return_value.__enter__.return_value = Probe()
            file = Path(folder)/'cases.json'
            file.write_text(json.dumps([case]))
            with patch.object(sys,'argv',['c3','--missions',str(file)]):
                main()
            record = json.loads(output.call_args.args[0])['cases']['cross']
            self.assertEqual(record['action'],'wait')
            self.assertEqual([v['action'] for v in record['updates']],['decline','direct'])
            self.assertEqual(len(record['updates'][1]['trips']),2)
            with self.assertRaises(ValueError):
                evaluate(Path(folder),[case,case],Probe(),.05)

    def test_archives_and_special_cli(self):
        import sys
        from c3 import main,special
        with self.assertRaises(ValueError):
            special(Path('missing'),['../unsafe'])
        with patch('c3_jump.replay',return_value=[]),patch('c3_lift.demo',return_value={}), \
                patch.object(sys,'argv',['c3','--special','--frame','field-20261212-000254.jsonl']), \
                patch('builtins.print') as output:
            main()
            self.assertIn('recordings',output.call_args.args[0])

    def test_survey_cli_and_no_arguments(self):
        from tempfile import TemporaryDirectory
        import sys
        from c3 import main
        with TemporaryDirectory() as folder,patch('builtins.print'),patch('sys.stderr'):
            with patch.object(sys,'argv',['c3']),self.assertRaises(SystemExit):
                main()
            file = Path(folder)/'empty.json'
            file.write_text('[]')
            with patch.object(sys,'argv',['c3','--survey',str(file)]):
                main()

    def test_low_obstacle_replans_from_end_of_runup(self):
        from c3 import obstacle
        from c3_jump_test import frame,sweep
        attempt = obstacle(self.atlas,self.job,Probe())
        start = frame(1,0,observations=[])
        self.assertEqual(attempt.step(start,sweep(1,near=3.2,far=4.2),1)['action'],'prepare')
        wall = Fact('passage','wall',1,3.7,0,0,'frame',1.2,10,rank=2,radius=1,value=dict(walkable=False))
        advanced = frame(1.2,1.4,observations=[],barrier=wall)
        with patch('c3.routes',return_value=[path(advanced['pos'],B),path(B,A)]) as query:
            event = attempt.step(advanced,sweep(1.2,ceiling=3.5),1.2)
            self.assertEqual(event['reason'],'head_clearance')
            self.assertEqual(event['fallback']['action'],'decline')
            self.assertIn('blocked_observation',event['fallback']['reasons'])
            self.assertEqual(query.call_args.args[0][0]['start'],advanced['pos'])
            self.assertEqual(query.call_args.args[0][1]['end'],A)
