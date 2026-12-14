"""C2 must earn movement for the whole round trip, including the return leg."""
from dataclasses import replace
from pathlib import Path
import unittest
from unittest.mock import patch

from c1_space import Fact
from c1_world import Atlas
from c2_plan import Goal, Mission, compare, decide


def geometry(requests):
    return [dict(direct='connected',paths=[dict(kind='direct',points=[q['start'],q['end']])])
            for q in requests]


def evaluation(atlas, map_id, points, depart, speed, **options):
    return dict(seconds=1.,risk=0.,supplies=.1,blocks=[],hazards=[])


class Selection(unittest.TestCase):
    def setUp(self):
        self.atlas = Atlas(Path('unused'),20,0)
        self.atlas.loaded.add(1)
        self.primary = Goal('primary',(7,0,0))
        self.second = Goal('other',(0,7,0))
        self.job = Mission(1,(0,0,0),(self.primary,self.second),10,speed=7)
        for name,fn in [('routes',geometry),('assess',evaluation)]:
            stub = patch('c2_plan.'+name,side_effect=fn)
            setattr(self,name,stub.start())
            self.addCleanup(stub.stop)

    def test_one_batch_includes_return_and_holds_commitment(self):
        goal = replace(self.primary,work=15)
        report = decide(self.atlas,replace(self.job,goals=(goal,self.second)))
        self.assertEqual(report['action'],'direct')
        self.assertEqual(report['choice']['goal'],'primary')
        self.assertEqual(report['choice']['total'],19.)
        self.assertEqual(self.routes.call_count,1)
        self.assertEqual(len(self.routes.call_args.args[0]),4)
        self.assertEqual(self.assess.call_args_list[1].args[3],26.)
        self.assertEqual(self.assess.call_args_list[1].kwargs['now'],10.)
        free = decide(self.atlas,replace(self.job,goals=(goal,self.second),committed=False))
        self.assertEqual(free['action'],'switch')

    def test_return_cost_and_resource_limit(self):
        def costly(*args,**kw):
            result = evaluation(*args,**kw)
            if args[2][0] == self.primary.pos:
                result.update(supplies=.6,risk=25)
            return result
        self.assess.side_effect = costly
        result = decide(self.atlas,replace(self.job,stock=.5))
        self.assertEqual(result['action'],'switch')
        self.assertIn('over_budget',result['options'][0]['blocks'])
        self.assertEqual(result['options'][0]['total'],34.)
        self.assertEqual(decide(self.atlas,replace(self.job,stock=.1))['action'],'decline')

    def test_unknown_return_does_not_permit_movement(self):
        def one_way(requests):
            rows = geometry(requests)
            rows[1].update(direct='no_ground',paths=[])
            return rows
        self.routes.side_effect = one_way
        result = decide(self.atlas,self.job)
        self.assertEqual(result['action'],'switch')
        self.assertIn('return:no_ground',result['options'][0]['blocks'])

    def test_detour_wins_over_unsafe_path(self):
        def alternatives(requests):
            rows = geometry(requests)
            rows[0]['paths'].append(dict(kind='detour',points=[(0,0,0),(4,3,0),(7,0,0)]))
            return rows
        def danger(*args,**kw):
            row = evaluation(*args,**kw)
            if args[2] == [(0,0,0),(7,0,0)]:
                row['blocks'] = ['new_aggro']
            return row
        self.routes.side_effect,self.assess.side_effect = alternatives,danger
        self.assertEqual(decide(self.atlas,self.job)['action'],'detour')


    def test_wait_requires_fresh_contact_and_never_repeats(self):
        job = replace(self.job,goals=(replace(self.primary,pos=(6,0,0)),))
        def track(y,t):
            return Fact('aggro','patrol',1,18,y,0,'local',t,1,radius=18,rank=2)
        motion = [track(9,9.75),track(10,10)]
        decision = decide(self.atlas,job,motion)
        self.assertEqual(decision['action'],'wait')
        ticket = decision['choice']['wait']
        self.assertEqual(ticket['event'],'fresh_patrol_update')
        self.assertEqual(decide(self.atlas,job,motion,ticket)['recheck'],'before_recheck')
        check = replace(job,now=ticket['until'])
        self.assertEqual(decide(self.atlas,check,[],ticket)['recheck'],'missing_patrol_update')
        repeated = [replace(f,seen=ticket['until']+(f.seen-10)) for f in motion]
        self.assertEqual(decide(self.atlas,check,repeated,ticket)['action'],'decline')
        cleared = [track(28.,check.now)]
        self.assertEqual(decide(self.atlas,check,cleared,ticket)['action'],'direct')

    def test_moving_group_stops_pursuit(self):
        job = replace(self.job,goals=(replace(self.primary,spawn='runner'),),chasing=True)
        group = Fact('aggro','guard',1,8,0,0,'local',10,1,radius=2,rank=2)
        self.assertEqual(decide(self.atlas,job,[group])['action'],'stop_chase')
        self.assertEqual(decide(self.atlas,job,[replace(group,key='runner')])['action'],'direct')
        with self.assertRaises(ValueError):
            decide(self.atlas,job,[replace(group,seen=11)])
        with self.assertRaises(ValueError):
            compare(self.atlas,job,[],[])

    def test_attack_interrupts_even_before_wake(self):
        attacker = Fact('aggro','opponent',1,0,0,0,'local',10,1,radius=1,rank=2,
                        value={'attacker':True})
        result = decide(self.atlas,self.job,[attacker],dict(until=10.5,keys=['patrol']))
        self.assertEqual(result['action'],'defend')
        self.assertIsNone(result['choice'])

    def test_exact_stock_and_return_after_pursuit(self):
        goal = replace(self.primary,spawn='runner')
        job = replace(self.job,goals=(goal,),chasing=True,stock=.2)
        self.assertEqual(decide(self.atlas,job)['action'],'direct')
        self.assertTrue(self.assess.call_args_list[0].kwargs['chasing'])
        self.assertFalse(self.assess.call_args_list[1].kwargs['chasing'])
        self.assertEqual(decide(self.atlas,replace(job,stock=.199))['action'],'stop_chase')

    def test_unknown_fields_and_filters(self):
        for updates in [dict(name=''),dict(spawn=5),dict(work=-1),dict(supplies=float('inf'))]:
            with self.assertRaises(ValueError):
                decide(self.atlas,replace(self.job,goals=[replace(self.primary,**updates)]))
        with self.assertRaises(ValueError):
            decide(self.atlas,replace(self.job,committed=1))
        base = Fact('aggro','target',1,3,0,0,'local',0,20,radius=1)
        self.atlas.space.add(base)
        self.atlas.space.add(replace(base,layer='patrol',key='guard'))
        self.atlas.space.add(replace(base,layer='passage',key='ok',value={'walkable':True}))
        self.atlas.space.add(replace(base,layer='incident',key='danger',x=5))
        j = replace(self.job,home=(1,0,0),goals=[replace(self.primary,spawn='target')])
        decide(self.atlas,j,[replace(base,map_id=0)])
        self.assertEqual(self.routes.call_args.args[0][0]['avoid'],[(5,0,0,1)])
        self.assertEqual(self.routes.call_args.args[0][1]['end'],j.home)

    def test_interrupt_skips_geometry(self):
        snapshot = Fact('aggro','enemy',1,5,0,0,'local',10,1,radius=5,rank=2,
                        value={'attacker':True})
        self.assertEqual(compare(self.atlas,self.job,[snapshot],[])['action'],'defend')
        self.assertEqual(decide(self.atlas,self.job,[snapshot])['action'],'defend')
        self.routes.assert_not_called()

    def test_incomplete_or_stale(self):
        for change in [dict(goals=()),dict(speed=0),dict(stock=-.3),dict(now=float('nan')),
                       dict(goals=(self.primary,self.primary)),dict(chasing=True)]:
            with self.assertRaises(ValueError):
                decide(self.atlas,replace(self.job,**change))
        self.atlas.last=11
        with self.assertRaises(ValueError):
            decide(self.atlas,self.job)
