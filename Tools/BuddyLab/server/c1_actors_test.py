"""C1 actor layer contracts, independent of the installed world database."""
import json
from pathlib import Path
import tempfile
import unittest

from c1_actors import facts, respawn_after


class Catalog(unittest.TestCase):
    def setUp(self):
        home = tempfile.TemporaryDirectory()
        self.addCleanup(home.cleanup)
        self.root = Path(home.name)
        self.extra = self.root / 'c1'
        self.extra.mkdir()
        self.world = self.root / 'world-index'
        self.world.mkdir()
        self.actor = dict(Entry=77, Pos=dict(X=1, Y=2, Z=3), Low=9, High=12,
                          EnemyGroups=4, Elite=True, Optional=False, Respawn=300)

    def index(self, *entries):
        (self.world/'map-1.json').write_text(json.dumps(entries), encoding='utf8')

    def metadata(self, flags=0, extra=0, motion=0, wander=0, path=0, detect=20):
        row = [12, 77, 1, 2, 3, flags, extra, motion, wander, path, 10, detect]
        (self.extra/'actors-1.tsv').write_text('\t'.join(map(str, row))+'\n', encoding='utf8')

    def layers(self, level=10):
        return {f.layer: f for f in facts(self.root, 1, 15, level)}

    def test_horde_and_player_mask_level_and_detection(self):
        self.metadata(flags=0x10080, extra=0x8000, detect=24)
        for group in [1, 4, 5]:
            self.index(dict(self.actor, EnemyGroups=group))
            data = self.layers()
            self.assertEqual(set(data), {'aggro', 'respawn'})
            self.assertEqual((data['aggro'].key, data['aggro'].radius), ('12', 26))
            self.assertEqual(self.layers(80)['aggro'].radius, 5)
        self.metadata(detect=0)
        self.assertNotIn('aggro', self.layers())
        self.metadata(detect=29)
        self.index(dict(self.actor, High=80))
        self.assertEqual(self.layers(1)['aggro'].radius, 45)

    def test_nonhostile_inn_and_guard(self):
        self.index(dict(self.actor, EnemyGroups=2))
        self.metadata(flags=0x10080, extra=0x8000)
        data = self.layers()
        self.assertNotIn('aggro', data)
        self.assertEqual(data['guard'].key, data['rest'].key)
        self.assertEqual(set(data['service'].value['services']), {'inn', 'vendor'})
        self.assertFalse(data['rest'].value['confirmed'])
        self.metadata(flags=0x10)
        self.assertNotIn('rest', self.layers())
        self.assertNotIn('guard', self.layers())

    def test_entries_do_not_leak_across_positions_or_maps(self):
        self.index(self.actor, dict(self.actor, Pos=dict(X=2,Y=2,Z=3)),
                   dict(self.actor, Entry=-77))
        self.metadata(detect=30)
        rows = [r for r in facts(self.root, 1, 0, 10) if r.layer=='aggro']
        self.assertEqual([r.radius for r in rows], [32,22])
        self.assertNotEqual(rows[0].key, rows[1].key)
        self.assertEqual(list(facts(self.root, 42, 0, 10)), [])

    def test_paths_use_only_confirmed_neighbors_no_teleport_chords(self):
        self.index(self.actor)
        self.metadata(motion=2, path=88)
        (self.extra/'paths-1.tsv').write_text(
            '88\t2\t12\t2\t4\n88\t1\t1\t2\t3\n88\t3\t500\t2\t4\n'
            '88\t6\t502\t2\t4\n88\t7\t504\t2\t45\n', encoding='utf8')
        paths = [r for r in facts(self.root, 1, 15, 10) if r.layer=='patrol']
        self.assertEqual(len(paths), 1)
        self.assertEqual(paths[0].end, (12,2,4))
        self.assertEqual(paths[0].radius, 22)
        self.metadata(motion=1, wander=7)
        self.assertEqual(self.layers()['patrol'].radius, 29)
        self.metadata(motion=0, wander=7, path=88)
        self.assertNotIn('patrol', self.layers())

    def test_respawn_forecast_has_bounded_lifetime_and_requires_binding(self):
        self.index(self.actor)
        timer = self.layers()['respawn']
        with self.assertRaises(ValueError):
            respawn_after(timer, 42)
        self.metadata()
        timer = self.layers()['respawn']
        prediction = respawn_after(timer, 42)
        self.assertEqual(prediction.value['likely_at'], 342)
        self.assertEqual((prediction.seen, prediction.ttl, prediction.rank), (42,300,1))
        self.assertNotIn('likely_at', timer.value)
        self.assertEqual(respawn_after(timer, 86410).ttl, 5)
        for stamp in [14,86415,float('nan')]:
            with self.assertRaisesRegex(ValueError, 'outside timer validity'):
                respawn_after(timer, stamp)
        with self.assertRaises(ValueError):
            respawn_after(self.layers()['aggro'], 42)
        self.index(dict(self.actor, Respawn=0))
        self.assertNotIn('respawn', self.layers())

    def test_invalid_level_rejected(self):
        with self.assertRaises(ValueError):
            self.layers(0)

    def test_invalid_roaming_extent_and_ambiguous_spawns(self):
        self.index(self.actor)
        self.metadata(motion=1, wander=1734830)
        self.assertNotIn('patrol', self.layers())
        self.index(self.actor, self.actor)
        a, b = [f for f in facts(self.root, 1, 15, 10) if f.layer=='aggro']
        self.assertNotEqual(a.key, b.key)
        self.assertIsNone(a.value['spawn'])
        self.assertIsNone(b.value['spawn'])

    def test_guard_patrol_is_not_a_hostile(self):
        self.index(dict(self.actor, EnemyGroups=2))
        self.metadata(motion=1, wander=12, extra=0x8000)
        self.assertFalse(self.layers()['patrol'].value['hostile'])
        self.index(self.actor)
        self.assertTrue(self.layers()['patrol'].value['hostile'])

    def test_catalog_fallback_for_duplicate_sql_matches(self):
        self.index(self.actor)
        self.metadata()
        path = self.extra/'actors-1.tsv'
        path.write_text(path.read_text(encoding='utf8')*2, encoding='utf8')
        self.assertIsNone(self.layers()['aggro'].value['spawn'])

    def test_roaming_limits_and_minimum_detection(self):
        self.index(self.actor)
        for extent in [0, 1, 100, 101]:
            self.metadata(motion=1, wander=extent, detect=1)
            layers = self.layers()
            self.assertEqual('patrol' in layers, extent in (1, 100))
            self.assertEqual(layers['aggro'].radius, 5)
        self.metadata(motion=2, wander=1)
        self.assertNotIn('patrol', self.layers())

    def test_death_at_first_and_last_valid_second(self):
        self.index(self.actor)
        self.metadata()
        timer = self.layers()['respawn']
        self.assertEqual(respawn_after(timer, 15).value['likely_at'], 315)
        self.assertEqual(respawn_after(timer, 86414).ttl, 1)
        with self.assertRaises(ValueError):
            respawn_after(timer, 86416)
