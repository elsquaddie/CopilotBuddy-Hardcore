"""Exercise C3 handovers at the public observation boundary."""
from dataclasses import replace
import unittest

from c3_motion import Frame, Walk


LINE = ((0.,0.,0.), (2.,0.,0.), (4.,0.,0.))


class Movement(unittest.TestCase):
    def setUp(self):
        self.log = []
        self.block = None
        def verify(frame,a,b,delay):
            self.log.append((frame.time,a,b,delay))
            return self.block if b==LINE[2] else None
        self.walk = Walk('trial',1,LINE,7.,verify)
        self.frame = Frame(0.,1,LINE[0],True)

    def observe(self,t,x,**changes):
        f = replace(self.frame,time=t,pos=(x,0.,0.),ack=self.walk.token,**changes)
        return self.walk.step(f,t)

    def test_prepare_and_validate_at_join(self):
        start = self.walk.step(self.frame,0)
        self.assertEqual(start['action'],'start')
        token = self.walk.token
        self.assertEqual(self.observe(.15,1)['action'],'keep')
        self.assertEqual(self.walk.token,token)
        self.assertGreater(self.log[-1][3],0)
        self.assertEqual(self.log[-1][2],LINE[2])
        self.assertEqual(self.observe(.3,2)['action'],'extend')
        self.assertEqual(self.log[-1][3],0)
        self.assertNotEqual(self.walk.token,token)
        self.assertEqual(self.observe(.6,4)['action'],'arrived')
        self.assertEqual(self.observe(.7,4)['action'],'arrived')

    def test_recheck_cancels_prepared_continuation(self):
        self.walk.step(self.frame,0)
        self.observe(.15,1)
        self.block = 'lost_support'
        event = self.observe(.3,2)
        self.assertEqual((event['action'],event['reason']),('halt','lost_support'))
        self.assertIsNone(self.walk.token)
        self.assertEqual(self.observe(.4,2)['action'],'halt')

    def test_no_advance_on_old_ack_or_spoofed_displacement(self):
        for ack,x,t,expected in [('other',2,.3,'unconfirmed'),(None,0,.8,'unconfirmed'),
                                 ('valid',2,.001,'position_jump'),('valid',0,.8,'stalled')]:
            with self.subTest(expected=expected):
                walk = Walk('test',1,LINE,7,lambda *a:None)
                walk.step(self.frame,0)
                f = Frame(t,1,(x,0,0),True,walk.token if ack=='valid' else ack)
                self.assertEqual(walk.step(f,t)['reason'],expected)

    def test_stop_has_priority_and_is_sticky(self):
        self.walk.step(self.frame,0)
        stop = replace(self.frame,stop=True,attacked=True)
        self.assertEqual(self.walk.step(stop,1)['reason'],'manual_stop')
        self.assertEqual(self.observe(2,1)['reason'],'manual_stop')

    def test_stale_wrong_floor_and_map(self):
        for change,reason in [({'map_id':0},'map_changed'),({'grounded':None},'no_support'),
                              ({'pos':(0,0,18)},'off_route'),({'attacked':True},'attacked'),
                              ({'time':-.8},'stale_frame')]:
            w = Walk('test',1,LINE,7,lambda *a:None)
            self.assertEqual(w.step(replace(self.frame,**change),0)['reason'],reason)

    def test_no_credit_for_replayed_time_or_late_arrival(self):
        for t,x,reason in [(0,.25,'stale_frame'),(.7,2,'observation_gap'),
                           (.15,.8,'off_route')]:
            walk = Walk('test',1,LINE,7,lambda *a:None)
            walk.step(self.frame,0)
            f = Frame(t,1,(x,.5 if reason=='off_route' else 0,0),True,walk.token)
            self.assertEqual(walk.step(f,t).get('reason'),reason)
        with self.assertRaises(ValueError):
            replace(self.frame,revision=None)

    def test_no_seam_advance_on_duplicate_or_unconfirmed_noise(self):
        walk = Walk('tiny',1,[LINE[0],(.01,0,0),LINE[1]],7,lambda *a:None)
        token = walk.step(self.frame,0)['token']
        for t in (0,.1):
            event = walk.step(replace(self.frame,ack=token,time=t),t)
            self.assertEqual(event['action'],'keep')
        self.assertEqual(walk.step(replace(self.frame,ack=token,time=.11,pos=(.01,0,0)),.11)['action'],'extend')

    def test_bad_inputs_and_revision_rollback(self):
        for pts,speed in [([LINE[0]]*2,7),(LINE,0)]:
            with self.assertRaises(ValueError):
                Walk('test',1,pts,speed,lambda *a:None)
        with self.assertRaises(ValueError):
            replace(self.frame,time=float('nan'))
        self.walk.step(replace(self.frame,revision=4),0)
        self.assertEqual(self.observe(.1,.6,revision=3)['reason'],'stale_frame')

    def test_blocked_seam_awaits_new_frame(self):
        self.block = 'edge'
        self.walk.step(self.frame,0)
        self.assertEqual(self.observe(.3,2)['action'],'pause')
        self.block = None
        self.assertEqual(self.observe(.3,2)['reason'],'awaiting_frame')
        self.assertEqual(self.observe(.4,2)['action'],'start')

    def test_gap_at_limit_with_ack_is_valid(self):
        self.walk.step(self.frame,0)
        self.assertEqual(self.observe(.5,2)['action'],'extend')
