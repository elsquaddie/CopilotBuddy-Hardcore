"""C3 lift control using measured anchors and explicitly simulated passenger observations."""
from dataclasses import replace
from pathlib import Path
from hashlib import sha256
import struct
from tempfile import TemporaryDirectory
import unittest

from c3_lift import Frame, Lift, Ride, load, simulate


def example():
    return Lift(1,'70',17,(0.,0.,0.),((0.,0.),(2.,0.),(5.,18.),(7.,18.),(10.,0.)),
                (((4.,0.,0.),(6.,0.,0.)),((0.,4.,18.),(0.,6.,18.))))


def shot(t,**changes):
    f = Frame(1,'70',17,t,t,(0,0,0),(4,0,0),False,True,True,True)
    return replace(f,**changes)


class Lifts(unittest.TestCase):
    def test_round_trips(self):
        for down in [True,False,True]:
            events = simulate(example(),down)
            self.assertEqual(events['state'],'arrived')
            self.assertEqual(events['board'],1)
            self.assertEqual(events['leave'],1)
            self.assertEqual(events['boarded'],1)
            self.assertGreater(events['ride'],2)

    def test_anchor_alone_does_not_start_ride(self):
        for change in (dict(clear=False),dict(crossing=None),dict(crossing=False),dict(clear=None)):
            ride = Ride(example(),False)
            for t in (0,.2,.4):
                self.assertEqual(ride.step(shot(t,**change),t),'wait')
        ride = Ride(example(),False)
        self.assertEqual(ride.step(shot(1.6),1.6),'wait')
        self.assertEqual(ride.step(shot(1.8),1.8),'wait')

    def test_attachment_and_exit_are_observations(self):
        ride = Ride(example(),False)
        self.assertEqual(ride.step(shot(0),0),'wait')
        self.assertEqual(ride.step(shot(.2),.2),'board')
        self.assertEqual(ride.step(shot(.2),.2),'hold')
        self.assertEqual(ride.step(shot(.3),.3),'hold')
        for i in range(1,7):
            t=(i+3)/10
            self.assertEqual(ride.step(shot(t,feet=(4-4*i/6,0,0)),t),'hold')
        self.assertEqual(ride.step(shot(1,feet=(0,0,0),attached=True),1),'boarded')
        self.assertEqual(ride.step(shot(1.1,feet=(0,0,0),attached=False),1.1),'abort')
        self.assertEqual(ride.step(shot(1.2),1.2),'abort')

    def test_missing_or_foreign_frame(self):
        for change in [dict(spawn='71'),dict(entry=18),dict(map_id=0),dict(supported=None),
                       dict(phase=None),dict(center=(0,0,3)),dict(attached=None),
                       dict(feet=(0,0,float('nan'))),dict(supported=False)]:
            ride = Ride(example(),False)
            self.assertEqual(ride.step(shot(0,**change),0),'abort',change)
        for now in (.3,-.1):
            self.assertEqual(Ride(example(),False).step(shot(0),now),'abort')
        ride = Ride(example(),False)
        ride.step(shot(.1),.1)
        self.assertEqual(ride.step(shot(0),0),'abort')

    def test_no_teleport_during_boarding(self):
        ride = Ride(example(),False)
        ride.step(shot(0),0)
        ride.step(shot(.2),.2)
        self.assertEqual(ride.step(shot(.25,feet=(0,0,0),attached=True),.25),'abort')

    def test_no_boarding_without_floor(self):
        for frame in (None,shot(0,feet=(4,1,0)),shot(0,attached=True)):
            self.assertEqual(Ride(example(),False).step(frame,0),'abort')
        ride = Ride(example(),False)
        ride.step(shot(0),0)
        ride.step(shot(.1),.1)
        self.assertEqual(ride.step(shot(.2,attached=True),.2),'abort')

    def test_lost_support_and_unsafe_transfer(self):
        for phase,change in [('riding',dict(attached=False)),('riding',dict(feet=(1,0,0))),
                             ('boarding',dict(clear=False)),('leaving',dict(crossing=False)),
                             ('leaving',dict(attached=False))]:
            def corrupt(state,frame):
                return replace(frame,**change) if state==phase else frame
            self.assertEqual(simulate(example(),True,observe=corrupt)['state'],'abort')

    def test_docks_and_clock(self):
        base=example()
        for keys in (base.keys[:2],((0,0),(0,0),(1,0)),((0,0),(2,0),(3,5))):
            with self.assertRaises(ValueError):
                replace(base,keys=keys)
        for bad in [((80,0,0),(90,0,0)),((4,0,0),(4,0,0))]:
            with self.assertRaises(ValueError):
                replace(base,stops=(bad,base.stops[1]))
        with self.assertRaises(ValueError):
            base.height(float('nan'))
        ride = Ride(base,True)
        ride.step(shot(0,feet=(0,4,18)),0)
        self.assertEqual(ride.step(shot(.1,phase=.8,feet=(0,4,18)),.1),'abort')

    def test_demo_demands_all_ground_edges(self):
        from unittest.mock import patch
        from c3_lift import demo
        with patch.object(Path,'read_bytes',return_value=b'[{"map":1,"spawn":"70","stops":[]}]'), \
                patch('c3_lift.load',return_value=example()), patch('c1.segments') as probe, \
                patch('c3_footing.check') as width:
            probe.return_value = []
            with self.assertRaises(ValueError):
                demo(Path('.'))
            probe.return_value = [(0,0,dict(walkable=True))]*4
            width.return_value = [dict(ok=False,clearance=.1)]*4
            with self.assertRaises(ValueError):
                demo(Path('.'))
            width.return_value = [dict(ok=True,clearance=.8)]*4
            result = demo(Path('.'))
            self.assertEqual(result['min_clearance'],.8)
            self.assertEqual(result['ground_edges'],4)
            self.assertEqual(result['lifts'][0]['lost_support'],'abort')
            self.assertEqual(result['lifts'][0]['blocked_exit'],'abort')

    def test_wrong_lift_and_door(self):
        with TemporaryDirectory() as name:
            root = Path(name)
            (root/'c1').mkdir()
            (root/'agent').mkdir()
            files = dict(actors=b'',paths=b'',transports=b'70\t17\t0\t0\t0\n')
            manifest=[]
            for kind,data in files.items():
                path = root/'c1'/f'{kind}-1.tsv'
                path.write_bytes(data)
                manifest.append(sha256(data).hexdigest()+'  '+path.name)
            (root/'c1/catalog.sha256').write_text('\n'.join(manifest))
            dbc = root/'agent/TransportAnimation.dbc'
            for high in (18.,4.):
                keys = [(0,0),(2000,0),(5000,high),(7000,high),(10000,0)]
                dbc.write_bytes(struct.pack('<4s4I',b'WDBC',5,7,28,0)+b''.join(
                    struct.pack('<IIIfffI',i,17,t,0,0,z,0) for i,(t,z) in enumerate(keys)))
                if high==18:
                    lift = load(root,1,'70',example().stops)
                    self.assertEqual(lift.height(3.5),9.)
                else:
                    with self.assertRaises(ValueError):
                        load(root,1,'70',example().stops)
            with self.assertRaises(ValueError):
                load(root,1,'80',example().stops)
            for data in (bytes(20),struct.pack('<4s4I',b'WDBC',1,7,28,0)+struct.pack('<IIIfffI',1,17,0,2,0,0,0)):
                dbc.write_bytes(data)
                with self.assertRaises(ValueError):
                    load(root,1,'70',example().stops)
            dbc.write_bytes(b'incomplete')
            with self.assertRaises(ValueError):
                load(root,1,'70',example().stops)

    def test_cancel_boarding(self):
        for flag in ('stop','attacked'):
            ride = Ride(example(),False)
            ride.step(shot(0),0)
            self.assertEqual(ride.step(replace(shot(.2),**{flag:True}),.2),'abort')
            self.assertEqual(ride.step(shot(.3),.3),'abort')
