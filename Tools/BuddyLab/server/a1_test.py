import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from a1_trace import summarize_run, records, reconcile, legacy, enemies, velocity, signals, verify, summarize
from contextlib import redirect_stdout
from io import StringIO
from a1_trace import at, changes, horizon, loops


class CausalTrace(unittest.TestCase):
    def test_minimum_and_identity(self):
        def frame(ms, a, b):
            return dict(ms=ms, seq=ms//250, enemies=[
                dict(id=k, distance=d, hp=20, attacking=True) for k,d in [('a',a), ('b',b)]])
        frames = [frame(0,5,8), frame(250,4,6), frame(500,7,3)]
        switch, = changes(frames)
        self.assertEqual((switch['old'], switch['new'], switch['previous_now']), ('a','b',7))
        self.assertEqual(at(frames, 499)['ms'], 250)
        self.assertIsNone(at(frames, 501))
        self.assertIsNone(at(frames[1:], 249))

    def test_readback_and_censoring(self):
        with TemporaryDirectory() as temp:
            root = Path(temp)
            common = dict(encounter_id='5', player_guid='7')
            def write(name, rows):
                (root/name).write_text(''.join(json.dumps(r)+'\n' for r in rows))
            terminal = dict(status='died', server_code=2, elapsed_game_ms=10200)
            write('mass_encounters.jsonl', [dict(common, outcome=terminal)])
            write('events.jsonl', [dict(event='mass_'+name, id=5, guid=7) for name in ('begin','end')])
            names = ('start','critical','intent','sent','withdrawal','displaced','frame','end')
            unit = dict(id='42', distance=3, dx=3, dy=0, dz=0, hp=2, attacking=True, planned=False)
            rows = [dict(common, run=root.name, schema_version=2, seq=i+1, ms=t, event=name, command_id=1,
                         selected=None, victim=None, pos=[i,0,0], hp=15, max_hp=100, enemies=[unit])
                    for i,(name,t) in enumerate(zip(names,(0,10,20,20,20,400,10000,10200)))]
            rows[1]['ms']=1
            rows[-1].update(server_code=2, hp=0, enemies=[])
            write('trace-1.jsonl', rows)
            log = StringIO()
            with redirect_stdout(log):
                summarize_run(root, root/'nested'/'out')
                (root/'nested'/'out').rename(root/'out')
                summarize_run(root, root/'out')
            self.assertNotIn("sha256", log.getvalue())
            report = json.loads((root/'out'/'results.json').read_text())
            self.assertEqual(report['counts'], dict(starts=1, ends=1, open=0, frames=8, commands=1, displaced=1))
            self.assertEqual(report['outcomes'], {'died':1})
            self.assertEqual(report['horizon'], {'attacked':1})
            self.assertEqual(report['heroes'],1)
            result, = records(root/'out'/'index.jsonl')
            self.assertEqual((result['encounter'],result['hero'],result['outcome']), (5,7,'died'))
            self.assertEqual(result['samples']['0']['ms'],0)
            self.assertEqual(result['horizon'],'attacked')
            self.assertEqual(result['displaced'],1)
            for f in rows:
                f.update(hp=16, enemies=[dict(unit, planned=True)])
            self.assertFalse(summarize(rows, terminal)['flags']['low'])
            self.assertFalse(summarize(rows, terminal)['flags']['extra'])
            rows[0]['hp']=15
            self.assertTrue(summarize(rows, terminal)['flags']['low'])
            for malformed in (rows[:-1], rows[1:], rows[:3]+rows[4:], rows[:4]+rows[2:]):
                with self.assertRaises(ValueError):
                    verify(malformed, terminal)
            self.assertEqual(result['activity'], [[0,'42','appeared'],[0,'42','attacking'],[10200,'42','gone_or_dead']])
            self.assertEqual(result['flags'], dict(extra=True, low=True, death=True, possible_loop=False))
            self.assertIsNone(result['samples']['1000'])
            self.assertEqual(result['retreat']['10000']['ms'], 10000)
            incident, = records(root/'out'/'incidents.jsonl')
            self.assertEqual(incident['trace'][1]['enemies'][0]['velocity'], [1000,0,0])
            reverse = [*rows[:-1], dict(rows[-1], ms=50)]
            for bad in (reverse, rows[1:], rows+[rows[-1]], [dict(rows[0],run='other')]):
                write('trace-1.jsonl', bad)
                with self.assertRaises(ValueError):
                    reconcile(root)

            write('trace-1.jsonl', [])
            original = dict(common, outcome=terminal)
            start = dict(event='mass_begin', id=5, guid=7)
            end = dict(start,event='mass_end')
            write('mass_encounters.jsonl',[original,original])
            with self.assertRaises(ValueError):
                reconcile(root)
            write('mass_encounters.jsonl',[original,dict(original,encounter_id=6)])
            write('events.jsonl',[start,end,dict(start,id=6),dict(end,id=6)])
            with redirect_stdout(StringIO()):
                summarize_run(root, root/'old')
            self.assertEqual(json.loads((root/'old'/'results.json').read_text())['heroes'],1)
            write('events.jsonl',[start,end])
            with self.assertRaises(ValueError):
                reconcile(root)
            write('trace-1.jsonl', rows)
            original = dict(common, outcome=terminal)
            for broken in ([],[original, original],[dict(original, player_guid=88)]):
                write('mass_encounters.jsonl', broken)
                with self.assertRaises(ValueError):
                    reconcile(root)
            write('mass_encounters.jsonl',[original])
            write('trace-1.jsonl',[dict(rows[0],player_guid=88)])
            with self.assertRaises(ValueError):
                reconcile(root)
            start = dict(event='mass_begin', id=5, guid=7)
            write('events.jsonl',[start])
            with self.assertRaises(ValueError):
                reconcile(root)
            write('events.jsonl',[start,dict(start,id=6)])
            with self.assertRaises(ValueError):
                signals(root)

    def test_legacy_and_limits(self):
        sample = dict(ms=10000,enemies=[],selected=None,victim=None,seq=1)
        self.assertIs(at([sample],10000),sample)
        self.assertIs(at([sample,dict(sample,ms=11000)],10250),sample)
        self.assertIsNone(at([sample,dict(sample,ms=11000)],10251))
        self.assertEqual(horizon([sample],0),'quiet')
        self.assertEqual(legacy([dict(event='pursuit_gap',before=3010,after=760)])['gaps'],[[3010,7.6]])
        self.assertEqual(list(enemies(dict(enemies=[dict(id=1,hp=1),dict(id=2,hp=0)]))),[1])
        known={}
        u=dict(id=1,dx=1,dy=0,dz=0)
        velocity(u,dict(ms=20,pos=[2,1,0]),known)
        u['dx']=2
        velocity(u,dict(ms=520,pos=[2,1,0]),known)
        self.assertEqual(u['velocity'],[2,0,0])

    def test_censoring_and_loop(self):
        rows = [dict(ms=t, pos=[0,1,t/10000]) for t in (0,1000,4500)]
        self.assertEqual(horizon(rows, 0), 'ended_before')
        self.assertTrue(loops(rows))
        rows[0]['ms']=200
        rows[2]['ms']=5200
        self.assertTrue(loops(rows))
        rows[2]['ms']=5201
        self.assertFalse(loops(rows))
        rows[2].update(ms=5200,pos=[0,0.0,0])
        rows[0]['pos']=[0,2,0]
        self.assertFalse(loops(rows))
        rows.append(dict(ms=10100))
        self.assertEqual(horizon(rows, 0), 'missing')
        self.assertEqual(horizon(rows, None), 'no_withdrawal')


if __name__ == '__main__':
    unittest.main()
