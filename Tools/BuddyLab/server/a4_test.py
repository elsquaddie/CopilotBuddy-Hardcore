"""Regression examples for censoring, time alignment and transitive leakage."""
import unittest
from collections import Counter
import json
from dataclasses import replace

from a4_data import Link, components, landmark, label, demonstration, features, audit_split
from pursuit import Frame
from a4_trace import trajectory, visible, trace_times, trace_start, verified
from a4_archive import parse


def link(i, x, **kwargs):
    return replace(Link(str(i), i, i, i, (1, x, 0), (i, i+1)), **kwargs)


class Evidence(unittest.TestCase):
    def test_connected_across_keys(self):
        starts = [link(1, 0), link(2, 1400), link(3, 2800), link(4, 4500, hero=3),
                  link(5, 7000, pair=(4, 5)), link(6, 9500, seed=5), link(7, 12000)]
        groups = components(starts)
        self.assertEqual(len(set(groups.values())), 2)
        self.assertEqual(groups['1'], groups['6'])
        self.assertNotEqual(groups['1'], groups['7'])
        with self.assertRaises(ValueError):
            components(starts[:-1])

    def test_zone_and_visibility(self):
        starts = [link(1, 0, zone=1), link(2, 8500, actual_zone=1), link(3, 5000)]
        with self.assertRaises(ValueError):
            audit_split(starts, {'1':1, '2':2, '3':3})
        def sample(ms, uid, gap, los=True):
            return dict(ms=ms, enemies=[dict(id=uid, distance=gap, los=los, hp=1, visible=1)])
        frames = [sample(1000, 'A', 15), sample(1900, 'A', 6), sample(2000, 'B', 8)]
        self.assertEqual(visible(frames, 1900)[:4], [1, 6, True, -10])
        self.assertEqual(visible(frames, 2000)[:4], [1, 8, False, 0])
        self.assertFalse(any(visible([sample(2000, 'A', 10, False)], 2000)))

    def test_observation_time_v2(self):
        frame = dict(ms=2900, hp=40, max_hp=100, mana=25, max_mana=50, form=0,
                     pos=[3, 4, 0], enemies=[], withdrawal=1)
        start = dict(resources=[100, 100, 50, 50], position=[0, 0, 0])
        base = [6, 1, 1, 0, 0]
        series = [dict(frame, ms=1000), frame, dict(frame, ms=3001, hp=5)]
        x, rule = trajectory(base, start, series, 3000)
        self.assertEqual(x[len(base):len(base)+8], [100, .4, .5, 0, -.6, -.5, 5, 1])
        self.assertEqual(rule, (False, True))
        self.assertIsNone(trajectory(base, start, series[:1], 3000))
        hidden = dict(id='A', distance=3, visible=0, hp=1, los=1)
        self.assertFalse(any(visible([dict(frame, enemies=[hidden])], 3000)))

    def test_trace_start_and_censoring(self):
        start = dict(opponents=[dict(entry=1, resources=[10,10]), dict(entry=2)],
                     position=[0,0,0], resources=[100,100,100,100])
        enemy = dict(id=10, planned=1, los=1, visible=0, hp=10, distance=2, entry=1)
        row = dict(ms=0, enemies=[enemy], event='start')
        self.assertFalse(trace_start(start, [row])['opponents'])
        enemy['visible'] = 1
        self.assertEqual(len(trace_start(start, [row])['opponents']), 1)
        missing = {s: Counter() for s in ('fight_3s','critical_3s')}
        self.assertFalse(list(trace_times([], start, 3000, None, [row], missing)))
        self.assertEqual(missing['fight_3s']['ended'], 1)
        self.assertEqual(missing['critical_3s']['no_critical'], 1)
        frame = dict(row, ms=3000, hp=90, max_hp=100, mana=10, max_mana=20, form=0,
                     pos=[1,1,1], withdrawal=0, event='frame')
        result = list(trace_times([6,1,1], start, 3020, dict(elapsed_ms=20), [row,frame], missing))
        self.assertEqual([r[0] for r in result], ['fight_3s'])

    def test_no_cross_session_demonstration(self):
        def line(session, seq, answer=None):
            return json.dumps(dict(frame=dict(Seq=seq, Time=seq/10, Hp=seq),
                                   session=session, answer=answer, mode='preview'))
        reply = dict(Seq=1, Action=dict(Op='Wait'))
        records = [line('A',1), line('B',2,reply), line('A',3,reply), line('A',4,reply)]
        demos = list(parse(records, 'sample', Counter()))
        self.assertEqual(len(demos), 1)
        self.assertEqual(demos[0]['source'], 'policy_intent')
        self.assertEqual(demos[0]['ms'], 100)
        self.assertEqual(demos[0]['x']['Hp'], 1)

    def test_bad_trace_link(self):
        row = dict(slot=1, player_guid=91)
        trace = dict(schema_version=2, slot=1, player_guid='91', run='pilot', ms=0)
        verified(trace, row, 'pilot')
        for change in [dict(slot=2), dict(ms=-1), dict(run='old'), dict(player_guid='92'),
                       dict(schema_version=1)]:
            with self.assertRaises(ValueError):
                verified(dict(trace, **change), row, 'pilot')

    def test_clock(self):
        def frame(ms):
            return Frame(ms, 5, .7, 2, 3, 2, 0, 0, False, 2)
        trace = [frame(0), frame(1000), frame(3000)]
        self.assertEqual(landmark(trace, 20, 5000), (trace[1], 1980))
        self.assertEqual(landmark(trace, 0, 5000), (trace[2], 0))
        self.assertIsNone(landmark(trace, 0, 3000))
        self.assertIsNone(landmark(trace[:1], 20, 5000))
        self.assertEqual(landmark(trace[:1], 750, 3001), (trace[0], 2250))
        self.assertIsNone(landmark(trace[:1], 749, 3001))
        self.assertIsNone(landmark(trace, 3001, 5000))

    def test_no_invented_actions_or_survival(self):
        self.assertIsNone(label(dict(reason='logout', status='interrupted')))
        self.assertEqual(label(dict(reason='no_separation', status='interrupted')), 'no_separation')
        self.assertIsNone(demonstration('id', 1000, [1, 2], None, 'human'))
        self.assertEqual(demonstration('id', 1000, [1, 2], 'run', 'human')['action'], 'run')

    def test_future_spawn_is_invisible(self):
        mob = dict(level=12, position=[0, 300, 0], resources=[100, 120], los=1, killed=0)
        start = dict(level=12, position=[0,0,0], resources=[100, 120, 100, 120],
                     form=0, opponents=[mob])
        baseline = features(start)
        start.update(slot=4, arm=3, plan_seed=7, outcome='died')
        start['opponents'].extend([dict(level=30, killed=0), dict(mob, los=0)])
        self.assertEqual(features(start), baseline)


if __name__ == '__main__':
    unittest.main()
