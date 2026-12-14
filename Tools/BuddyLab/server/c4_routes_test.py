"""C4 keeps C3 admission and measures only synchronous checks in the same frame."""
import json
from pathlib import Path
import unittest
from unittest.mock import patch

import c3
import c4_routes as routes
from c1_world import Atlas
from c3_follow_test import Probe


LINE = ((0,0,0),(-2,0,0),(-4,0,0),(-6,0,0))


def edge(points):
    return dict(direct='connected',paths=[dict(kind='direct',points=points)])


class Routes(unittest.TestCase):
    def setUp(self):
        self.atlas = Atlas(Path('unused'),20,0,assets=Path('unused'))
        self.atlas.loaded.add(1)
        self.probe = Probe()
        self.case = dict(name='cross',level=20,map_id=1,start=LINE[0],now=10,
                         goals=[dict(name='road',pos=LINE[-1],work=1)])
        for mock in (patch('c3.c2.load',return_value=self.atlas),
                     patch('c3.routes',return_value=[edge(LINE),edge(LINE[::-1])]),
                     patch('c2_cost.sample',return_value=[]),
                     patch('c4_routes.cases',return_value=[self.case])):
            mock.start()
            self.addCleanup(mock.stop)

    def test_default_c3_report_unchanged(self):
        before = c3.evaluate(None,[self.case],self.probe,.05)
        after = c3.evaluate(None,[self.case],self.probe,.05,leg_factory=routes.Leg.capture)
        for trip in after['cross']['trips']:
            self.assertIsInstance(trip.pop('input'),routes.Leg)
        self.assertEqual(before,after)
        json.dumps(before,allow_nan=False)

    def test_independent_guards_both_ways(self):
        out,back = routes.load(None,self.probe)
        self.assertEqual([out.name,back.name],['cross/out','cross/back'])
        self.assertEqual(out.points,LINE)
        self.assertEqual(back.points,LINE[::-1])
        self.assertAlmostEqual(back.depart,out.depart+6/7+1)
        self.assertIs(type(out.depart),float)
        self.assertIs(back.guard().atlas,self.atlas)
        self.assertIs(back.guard().probe,self.probe)
        self.assertIs(back.guard().goal,back.goal)
        self.assertTrue(back.guard().returning)
        self.assertFalse(out.guard().returning)
        self.assertIsNot(back.guard(),back.guard())

    def test_wait_and_independent_updates(self):
        def seen(t,y):
            return [dict(key='mob',radius=18,samples=[[t-.25,-18,y-1,0],[t,-18,y,0]])]
        self.case['goals'][0]['work'] = 0
        self.case.update(observations=seen(10,10),updates=[
            dict(now=10.3,observations=[]),dict(now=14,observations=seen(14,26))])
        legs,report = routes.workload(None,self.probe)
        self.assertEqual((report['missions'],report['updates'],report['pairs']),(1,2,1))
        self.assertEqual(legs[0].name,'cross/update-2/out')
        self.assertEqual(legs[0].depart,14.)
        self.assertEqual(legs[0].guard().observations[-1].seen,14.)
        self.assertEqual(report['aborted'],[])
        json.dumps(report,allow_nan=False)

    def test_blocking_cost_follows_actual_step(self):
        # One start, lookahead, recheck, lookahead in that same step, final recheck.
        stamps = [0,1,1,3,3,13,13,22,22,23]
        with patch('c4_routes.perf_counter_ns',side_effect=[t*10**6 for t in stamps*4]):
            report = routes.measure(None,self.probe)
        for hz,expected in [('30',0),('60',.5)]:
            run = report['rates'][hz]
            self.assertEqual((run['legs'],run['checks'],run['seams'],run['pauses']),(2,10,4,0))
            self.assertEqual(run['prepare_ms']['median'],5.5)
            self.assertEqual(run['repeat_ms']['max'],10)
            self.assertEqual(run['seam_block_ms'],dict(n=4,median=10,p95=19,max=19))
            self.assertEqual(run['over_budget_fraction'],expected)

    def test_aborted_outbound_never_in_completed_samples(self):
        self.probe.check = lambda requests: ([dict(ok=False,reason='edge')] if len(requests)==1
                                            else [dict(ok=True) for _ in requests])
        legs,report = routes.workload(None,self.probe)
        self.assertEqual(legs,[])
        self.assertEqual(report['pairs'],0)
        item, = report['aborted']
        self.assertEqual((item['name'],item['reason']),('cross/out','edge'))
        for hz,run in report['rates'].items():
            self.assertEqual(run['checks'],0)
            self.assertIsNone(run['over_budget_fraction'])
            self.assertEqual(item['rates'][hz]['checks'],1)
            self.assertEqual(item['rates'][hz]['state'],'halt')

    def test_return_failure_discards_whole_pair(self):
        check = self.probe.check
        def one_way(requests):
            if len(requests)==1 and requests[0]['start']==LINE[-1]:
                return [dict(ok=False,reason='step_gap')]
            return check(requests)
        self.probe.check = one_way
        legs,report = routes.workload(None,self.probe)
        item, = report['aborted']
        self.assertEqual(legs,[])
        self.assertEqual((item['name'],item['reason']),('cross/back','step_gap'))

    def test_fresh_check_cannot_silently_shrink_sample(self):
        legs = routes.load(None,self.probe)
        self.probe.check = lambda requests: [dict(ok=False,reason='edge')]
        with self.assertRaisesRegex(ValueError,'cross/out at 30 Hz: edge'):
            routes._completed(legs,30)

    def test_budget_exactly_met_and_multiple_seams(self):
        line = LINE+((-8,0,0),)
        self.case['goals'][0]['pos'] = line[-1]
        with patch('c3.routes',return_value=[edge(line),edge(line[::-1])]):
            leg,_ = routes.load(None,self.probe)
        stamps = [0,1,1,3,3,13,13,22,22,37,37,42,42,43]
        with patch('c4_routes.perf_counter_ns',side_effect=[t*10**6 for t in stamps]):
            result = routes._completed([leg],50)
        self.assertEqual(result['seam_block_ms'],dict(n=3,median=19,p95=20,max=20))
        self.assertEqual(result['over_budget'],0)


class Inputs(unittest.TestCase):
    def test_full_local_selection(self):
        data = routes.cases()
        self.assertEqual(len(data),27)
        self.assertEqual(sum(len(c.get('updates',())) for c in data),4)
