"""End-to-end timing, preemption and command ownership for a paced local run."""
import threading
import unittest
from c4_loop import Loop, Sample


class Fixture:
    def __init__(self):
        self.events = []
        self.count = 0
        self.attack = 0
        self.drop = False
        self.owner = threading.get_ident()

    def read(self,stamp):
        self.count += 1
        if self.drop and self.count>2:
            return None
        return Sample(self.count,attacked=self.attack==self.count)

    def update(self,sample):
        return sample.value

    def strategy(self,view):
        return None

    def reflex(self,view,now):
        if not self.events:
            return dict(action='start')
        return dict(action='arrived' if view>=6 else 'keep')

    def apply(self,event,now):
        if threading.get_ident()!=self.owner:
            raise AssertionError('multiple owners')
        self.events.append(event['action'])


class Scheduler(unittest.TestCase):
    def test_commands_are_not_keeps(self):
        fixture = Fixture()
        r = Loop(fixture,40,4).run(1)
        self.assertEqual(fixture.events,['start','arrived'])
        self.assertEqual(r['commands']['total_ms']['n'],1)
        self.assertGreater(r['decisions']['total_ms']['n'],2)
        self.assertGreater(r['capture']['n'],4)
        self.assertGreater(r['strategy']['n'],0)

    def test_one_frame_attack_while_busy(self):
        for stage in ('update','reflex','strategy'):
            with self.subTest(stage=stage):
                fixture = Fixture()
                fixture.attack = 3
                released = threading.Event()
                def busy(*_):
                    released.wait(.35)
                    return None
                setattr(fixture,stage,busy)
                apply = fixture.apply
                def finish(event,now):
                    apply(event,now)
                    released.set()
                fixture.apply = finish
                r = Loop(fixture,50,4).run(1)
                self.assertEqual(r['reason'],'attacked')
                self.assertEqual(fixture.events[-1],'halt')
                self.assertLess(r['reaction_ms'],200)
                self.assertEqual(fixture.events.count('halt'),1)

    def test_stale_and_stop_latch(self):
        fixture = Fixture()
        fixture.drop = True
        self.assertEqual(Loop(fixture,50,2).run(1)['reason'],'stale_frame')
        self.assertEqual(fixture.events,['start','halt'])
        fixture = Fixture()
        fixture.read = lambda t:Sample(1,attacked=True,stop=True)
        self.assertEqual(Loop(fixture,30,1).run(1)['reason'],'manual_stop')
        self.assertEqual(fixture.events,['halt'])

    def test_faults_stop_without_resuming(self):
        fixture = Fixture()
        def fail(view):
            raise ValueError('missing data')
        fixture.update = fail
        with self.assertRaisesRegex(ValueError,'missing data'):
            Loop(fixture,30,1).run(1)
        self.assertEqual(fixture.events,['halt'])

    def test_deadline_and_strategy_veto(self):
        fixture = Fixture()
        fixture.read = lambda t:None
        self.assertEqual(Loop(fixture,50,5).run(.08)['reason'],'deadline')
        fixture = Fixture()
        fixture.strategy = lambda view:'blocked'
        self.assertEqual(Loop(fixture,50,5).run(1)['reason'],'blocked')
        self.assertEqual(fixture.events[-1],'halt')

    def test_precommit_boundary_cannot_starve_dispatch(self):
        from c4_loop import View
        loop = Loop(Fixture(),60,5)
        loop.used,loop.committed = 10,25
        loop.view = View(20,30,1,True)
        self.assertFalse(loop._urgent())
        loop.view = View(25,30,1,True)
        self.assertFalse(loop._urgent())
        loop.view = View(26,30,1,False)
        self.assertFalse(loop._urgent())
        loop.view = View(26,31,2,True)
        self.assertTrue(loop._urgent())

    def test_deadline_for_an_old_proposal_even_with_new_world(self):
        from c4_loop import View,AGE
        loop = Loop(Fixture(),60,5)
        loop.end = AGE*3
        loop.view = View(AGE,AGE,2,False)
        loop.proposal = View(1,5,1,False),dict(action='start')
        self.assertIsNone(loop._check(AGE))
        self.assertEqual(loop._check(AGE+1),'stale_decision')
        with self.assertRaises(ValueError):
            loop.run(float('inf'))

    def test_attack_is_sticky_even_if_world_coalesces(self):
        loop = Loop(Fixture(),60,5)
        loop._publish(1,Sample(1))
        self.assertIsNone(loop.alarm)
        loop._publish(2,Sample(2,attacked=True))
        loop._publish(3,Sample(3))
        self.assertEqual(loop.alarm,('attacked',2))
        loop._publish(4,Sample(4,stop=True))
        self.assertEqual(loop.alarm,('manual_stop',4))
