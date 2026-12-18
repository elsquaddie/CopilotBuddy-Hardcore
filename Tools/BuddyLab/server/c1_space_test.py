"""C1 spatial contracts: floor separation, direction, precedence and expiry."""
import math
import unittest
from dataclasses import replace
from c1_space import Fact, Space, Point


class SpaceTests(unittest.TestCase):
    def setUp(self):
        self.base = Fact('aggro', '1', 0, -1, 2, 8, 'world', 0, 60, radius=2)
        self.here = Point(0, -1, 2, 8, 0)

    def test_boundary_across_negative_cells_and_floors(self):
        index = Space([self.base])
        for change in [dict(map_id=1), dict(z=22), dict(x=1.01)]:
            self.assertFalse(index.near(replace(self.here, **change), 8))
        self.assertEqual(index.near(replace(self.here, x=1), 8), [self.base])
        self.assertEqual(index.near(replace(self.here, z=12), 8), [self.base])
        self.assertEqual(index.near(replace(self.here, x=3), 8, 2), [self.base])
        self.assertFalse(index.near(replace(self.here, z=12.01), 8, 2))
        self.assertFalse(index.near(self.here, 60))

    def test_direction_and_segment(self):
        path = replace(self.base, layer='passage', end=(126,2,22), radius=1,
                       heading=2*math.pi-.01, value={'walkable':True})
        index = Space([path])
        point = Point(0, 65, 2, 15, .02)
        self.assertEqual(index.near(point, 2), [path])
        for change in [dict(heading=math.pi), dict(z=8), dict(x=130), dict(heading=None)]:
            self.assertFalse(index.near(replace(point, **change), 2))

    def test_moved_and_absent_suppress_catalog_only_during_validity(self):
        newer = replace(self.base, x=300, rank=2, seen=1, ttl=5, source='frame')
        absent = replace(newer, seen=3, ttl=4, present=False)
        index = Space([absent, self.base, newer])
        there = replace(self.here, x=300)
        self.assertEqual(index.near(self.here, 0), [self.base])
        self.assertFalse(index.near(self.here, 1))
        self.assertEqual(index.near(there, 2), [newer])
        self.assertFalse(index.near(there, 3))
        self.assertFalse(index.near(self.here, 6))
        self.assertEqual(index.near(self.here, 7), [self.base])

    def test_equal_time_absence_is_conservative_for_danger(self):
        index = Space([self.base, replace(self.base, present=False, source='other')])
        self.assertEqual(index.near(self.here, 10), [self.base])

    def test_bad_input(self):
        for change in [dict(x=float('nan')), dict(end=(3,4)), dict(rank=-1),
                       dict(radius=-.1), dict(ttl=0), dict(map_id=-2), dict(source=''),
                       dict(layer='passage', value={'walkable':1}), dict(z=float('inf')), dict(layer='n/a'),
                       dict(seen=1e308,ttl=1e308), dict(heading=float('inf'))]:
            with self.assertRaises(ValueError):
                replace(self.base, **change)
        with self.assertRaises(ValueError):
            Space([]).near(self.here, float('nan'))
