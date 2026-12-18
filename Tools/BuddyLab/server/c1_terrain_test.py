"""Tiny deterministic AzerothCore v20 tiles, no client or WSL required."""
import struct
import tempfile
import unittest
from pathlib import Path

from c1_terrain import sample


def mesh(levels):
    n = len(levels)
    payload = bytearray(struct.pack('<15i10f', 0x444e4156, 7, 0, 0, 0, 0, n, 3*n, 0,
                                    n, 0, n, 2*n, 0, n, 1, .5, 1, 0, 0, 0, 533, 120, 533, 1))
    for z, flags in levels:
        payload.extend(struct.pack('<9f', 0, z, 0, 10, z, 0, 0, z, 10))
    for i, (_, flags) in enumerate(levels):
        payload.extend(struct.pack('<4x3H18xHBB', 3*i, 3*i+1, 3*i+2, flags, 3, 0))
    for i in range(n):
        payload.extend(struct.pack('<IIBB2x', 0, i, 0, 1))
    payload.extend(bytes([0, 1, 2, 0])*n)
    for i in range(n):
        payload.extend(struct.pack('<6Hi', 0, 0, 0, 10, 120, 10, i))
    payload.extend(bytes(16*n))
    return struct.pack('<4sIII40x', b'PAMM', 7, 20, len(payload)) + payload


class Terrain(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        for d in ['local-terrain', 'mmaps', 'maps']:
            (self.root/d).mkdir()
        (self.root/'local-terrain/roads-001.json').write_text('[[-1,-1,-1]]')
        self.nav = self.root/'mmaps/0013131.mmtile'
        self.ground = self.root/'maps/0013131.map'
        self.ground.write_bytes(struct.pack('<4sI12xII16x4sIff', b'MAPS', 9, 44, 16,
                                            b'MHGT', 1, 10, 10))

    def query(self, z, x=1, y=1):
        return {f.layer: f for f in sample(self.root, 1, x, y, z, 30, assets=self.root)}

    def test_bridge_is_not_a_road_of_lower_floor(self):
        self.nav.write_bytes(mesh([(10, 1), (20, 1)]))
        lower, upper = self.query(10), self.query(20)
        self.assertEqual(lower['height'].z, 10)
        self.assertEqual(upper['height'].z, 20)
        self.assertTrue(lower['passage'].value['walkable'])
        self.assertIn('road', lower)
        self.assertNotIn('road', upper)
        self.assertFalse(self.query(15))

    def test_water_and_missing_polygon(self):
        self.nav.write_bytes(mesh([(10, 8)]))
        self.assertFalse(self.query(10)['passage'].value['walkable'])
        self.assertNotIn('road', self.query(10))
        self.assertNotIn('passage', self.query(10, 9, 9))

    def test_bad_mesh_no_walkability_and_other_map_no_leak(self):
        self.nav.write_bytes(mesh([(10, 1)])[:-1])
        self.assertEqual(set(self.query(10)), {'road','height'})
        self.assertFalse(sample(self.root, 0, 1, 1, 10, 30, assets=self.root))

    def test_known_hole(self):
        self.ground.write_bytes(struct.pack('<4sI12xII8xII4sIff', b'MAPS', 9, 44, 16, 60, 512,
                                            b'MHGT', 1, 10, 10) + bytes([255])*512)
        self.assertFalse(self.query(10))

    def test_refresh_and_unusable_masks(self):
        self.assertNotIn('passage', self.query(10))
        self.nav.write_bytes(mesh([(10, 1)]))
        (self.root/'local-terrain/roads-001.json').write_text('[[]]')
        updated = sample(self.root, 1, 1, 1, 10, 86430, assets=self.root)
        self.assertEqual({f.layer for f in updated}, {'height', 'passage'})

    def test_uncertain_or_conflicting_surface(self):
        self.nav.write_bytes(mesh([(10, 8), (10, 1)]))
        self.assertNotIn('passage', self.query(10))
        self.assertNotIn('road', self.query(10))
        self.assertFalse(self.query(10, x=90000))

    def test_compressed_height_in_both_halves(self):
        # All V9 corners are 10 and all V8 centres 12.
        body = bytes(129*129) + bytes([255])*(128*128)
        self.ground.write_bytes(struct.pack('<4sI12xII16x4sIff', b'MAPS', 9, 44, 16+len(body),
                                            b'MHGT', 4, 10, 12) + body)
        for u,v,expected in [(.5,.5,12),(.75,.875,10.5),(.125,.4,10.5)]:
            with self.subTest(u=u,v=v):
                result = self.query(11, x=(1-u)/.24, y=(1-v)/.24)
                self.assertAlmostEqual(result['height'].z,expected)
                self.assertNotIn('passage', result)

    def test_damaged_mesh_does_not_project_unrelated_vertices(self):
        data = bytearray(mesh([(10, 1)]))
        struct.pack_into('<H',data,156+36+4,300)
        self.nav.write_bytes(data)
        self.assertNotIn('passage', self.query(10))

    def test_bad_formats_are_unknown(self):
        for i, (offset, value) in enumerate([(56,0), (56+8*4,500), (156+36+30,2),
                                              (156+36+6,0)],1):
            with self.subTest(offset=offset):
                data = bytearray(mesh([(10, 1)]))
                struct.pack_into('<H',data,offset,value)
                self.nav.write_bytes(data)
                self.ground.write_bytes(b'MAPS\x09\0\0\0' + bytes(52 if i%2 else 0))
                self.assertFalse(sample(self.root, 1, 1, 1, 10, 86400*i, assets=self.root))

    def test_missing_masks(self):
        for i, mask in enumerate(['', 'not JSON']):
            (self.root/'local-terrain/roads-001.json').write_text(mask)
            facts = sample(self.root, 1, 1, 1, 10, i*86400, assets=self.root)
            self.assertEqual([f.layer for f in facts], ['height'])
