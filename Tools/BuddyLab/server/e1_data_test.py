"""E1 landmarks and lineage, with no game process or training dependency."""
from hashlib import sha256
import json
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

from e1_data import FEATURES, Link, groups, load, labels, observe, verify_archive


def frame(ms, event='frame', hp=100, enemies=()):
    return dict(ms=ms, event=event, hp=hp, max_hp=100, mana=40, max_mana=80,
                pos=[0, 0, 0], enemies=list(enemies), withdrawal=0, form=0)


def enemy(uid, distance):
    return dict(id=uid, entry=20, hp=80, planned=True, visible=1, los=1, distance=distance,
                level=6, attacking=1, root=0, stun=0, in_reach=0, casting_ms=None)


class Evidence(unittest.TestCase):
    def test_raw_interruption_is_not_a_negative(self):
        for code in ('logout', 'other_attacker', 'missing_npc'):
            self.assertTrue(all(y is None for y in labels(code, 0, None).values()))
        for code in ('no_separation', 'timeout'):
            y = labels(code, 0, None)
            self.assertEqual(y[code], 1)
            self.assertIsNone(y['won'])
            self.assertIsNone(y['died'])
        self.assertEqual(labels('won', 0, None)['escaped'], 0)

    def test_future_incident_only(self):
        self.assertEqual(labels('died', 1000, 1200)['extra_attacker'], 1)
        self.assertEqual(labels('logout', 1000, 1200)['extra_attacker'], 1)
        self.assertEqual(labels('escaped', 0, None)['extra_attacker'], 0)
        for at in (1200, 2000):
            self.assertIsNone(labels('escaped', at, 1200)['extra_attacker'])

    def test_global_replay_components(self):
        def link(name, seed, replay=''):
            return Link(name, 1, 1, seed, (1, 0, 0), (9, 8), replay)
        sources = [link('A:1', 1), link('A:2', 1), link('B:4', 2, 'A:2'),
                   link('C:3', 2), link('D:2', 3, 'solo:9'), link('F:3', 4, 'solo:9')]
        connected = groups(sources)
        self.assertEqual(len(set(connected.values())), 2)
        self.assertEqual(connected['A:1'], connected['C:3'])
        self.assertEqual(connected['D:2'], connected['F:3'])
        self.assertEqual(groups(reversed(sources)), connected)
        with self.assertRaises(ValueError):
            groups(sources + [sources[0]])

    def test_manifest_must_cover_full_archive(self):
        with TemporaryDirectory() as td:
            path = Path(td) / 'manifest.json'
            path.write_text(json.dumps({'run': 'a', 'sha256': {'file': 'hash'}}))
            verify_archive(path, 'a', {'file': 'hash'})
            for run, hashes in [('b', {'file': 'hash'}), ('a', {'file': 'new'}), ('a', {})]:
                with self.assertRaises(ValueError):
                    verify_archive(path, run, hashes)


class Observations(unittest.TestCase):
    start = dict(position=[0, 0, 0], level=6, resources=[100, 100, 40, 80], form=0,
                 opponents=[dict(entry=20, position=[1400, 0, 0], level=6, resources=[80, 80],
                                 los=1, killed=0)])

    def setUp(self):
        self.start_frame = frame(0, 'start', enemies=[enemy('a', 14)])

    def test_causal_dynamics_and_current_action_boundary(self):
        frames = [self.start_frame, frame(600, hp=95, enemies=[enemy('a', 10)]),
                  frame(1000, hp=80, enemies=[enemy('a', 9)])]
        x, rule = observe(self.start, frames, 1000)
        self.assertEqual(rule, (False, False))
        self.assertEqual(len(x), len(FEATURES))
        self.assertEqual(len(FEATURES), len(set(FEATURES)))
        values = dict(zip(FEATURES, x))
        self.assertEqual(values['hp_now'], .8)
        self.assertAlmostEqual(values['hp_rate'], -.2)
        self.assertAlmostEqual(values['visible0_radial_yards_per_s'], -2.5)
        post = [frame(1000, 'intent'), frame(1000, 'withdrawal', 11), frame(1001, hp=40)]
        self.assertEqual(observe(self.start, frames + post, 1000), (x, rule))
        self.assertEqual(observe(self.start, frames, 0), observe(self.start, frames[:1], 0))

    def test_missing_invisible_and_replaced_units(self):
        self.assertIsNone(observe(self.start, [self.start_frame], 1000))
        hidden = dict(enemy('b', 1), visible=0, level=23)
        now = frame(1000, enemies=[hidden, enemy('c', 5)])
        x, _ = observe(self.start, [self.start_frame, now], 1000)
        values = dict(zip(FEATURES, x))
        self.assertEqual(values['visible_now'], 1)
        self.assertEqual(values['visible0_speed_known'], 0)
        self.assertEqual(values['visible0_level_delta'], 0)
        self.assertEqual(values['visible0_cast_known'], 0)
        self.assertEqual(values['visible1_present'], 0)

class Fixture(unittest.TestCase):
    name = '20261214T100000Z.local123'

    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.data = self.root / 'datasets'
        self.folder = self.data / 'training' / self.name
        self.folder.mkdir(parents=True)
        (self.folder / 'mass_run.json').write_text(json.dumps(dict(run=self.name)))
        (self.folder / 'mass_open.jsonl').write_bytes(b'')
        (self.folder / 'summary.md').write_text('Процесс мира завершён.', encoding='utf8')
        (self.folder / 'profiles.json').write_text('[{"level":6,"zone":215}]')
        (self.folder / 'field-trials').write_text('20261213T173837Z.G8HdfUDY')
        data = dict(run=self.name, encounter_id=11, player_guid=21, slot=1, schema_version=2)
        start = dict(Observations.start, event='start', serial=11, mismatch=0, elapsed_ms=0,
                     guid=21, plan_seed=8, slot=1, cohort=2, schema_version=1, layout=1, map=1)
        self.write('field-match-1.jsonl', [start])
        self.write('mass_encounters.jsonl', [dict(data, assignment=dict(build='x', planned_composition='melee'),
              outcome=dict(status='won', elapsed_game_ms=2500, server_code=1), quality=dict(issues=[]))])
        self.write('trace-1.jsonl', [
            dict(data, seq=1, zone_id=215, **frame(0, 'start', enemies=[enemy('a', 14)])),
            dict(data, seq=2, **frame(800)),
            dict(data, seq=3, server_code=1, **frame(2500, 'end'))])
        self.events = [dict(id=11, event=name, guid=21, before=1, after=0)
                       for name in ('mass_begin', 'b_assignment', 'mass_end')]

    def write(self, name, rows):
        (self.folder / name).write_bytes(b''.join(json.dumps(r).encode() + b'\n' for r in rows))

    def seal(self, b5=False):
        self.write('events.jsonl', self.events)
        paths = [p for p in self.folder.iterdir()
                 if p.name.startswith(('trace-', 'events.', 'field-', 'mass_encounters.', 'profiles.'))]
        hashes = {p.name: sha256(p.read_bytes()).hexdigest() for p in paths}
        report = self.data / ('b5' if b5 else 'b4') / (self.name if b5 else self.name + '-final')
        report.mkdir(parents=True, exist_ok=True)
        path = report / ('report.json' if b5 else 'manifest.json')
        path.write_text(json.dumps(dict(run=self.name, sha256=hashes)))

    def test_read_only_archive_and_censoring(self):
        self.seal()
        rows, metadata = load(self.root, [self.name])
        self.assertEqual([r.ms for r in rows], [0, 1000])
        self.assertEqual(metadata['coverage']['3000'], {'ended': 1})
        self.assertEqual(rows[0].tactic, 'B/1/0')
        self.assertEqual(rows[0].kind, 'field')
        self.assertEqual(rows[0].labels['won'], 1)
        self.assertEqual(rows[0].group, rows[1].group)
        (self.folder / 'profiles.json').write_text('[]')
        with self.assertRaisesRegex(ValueError, 'Changed archive'):
            load(self.root, [self.name])

    def test_replay_source_and_factorial_plan(self):
        self.events.insert(1, dict(id=20, guid=21, event='field_replay', before=11))
        self.seal()
        self.assertEqual(load(self.root, [self.name])[0][0].replay, '20261213T173837Z.G8HdfUDY:20')
        self.events.insert(1, dict(id=11, event='b5_assignment', before=3, guid=21))
        spec = dict(level=6, kind='solo', layout=1, source_run=None, source=20, opponents=[[20, 6]])
        (self.folder / 'field-b5-run').write_text(self.name)
        config = self.folder / 'field-b5.json'
        config.write_text(json.dumps(dict(rows=[spec])))
        self.seal(True)
        row = load(self.root, [self.name])[0][0]
        self.assertEqual((row.kind, row.replay, row.tactic), ('solo', 'solo:20', 'B5/3'))
        config.write_text(json.dumps(dict(rows=[dict(spec, source=21)])))
        self.seal(True)
        with self.assertRaisesRegex(ValueError, 'lineage'):
            load(self.root, [self.name])

    def test_bad_ledger_and_unsafe_path(self):
        self.seal()
        for run in ['../other', '']:
            with self.assertRaisesRegex(ValueError, 'identifier'):
                load(self.root, [run])
        self.events.pop()
        self.seal()
        with self.assertRaisesRegex(ValueError, 'ledger'):
            load(self.root, [self.name])
