"""Positive-only frame updates, session boundaries and catalog independence."""
from dataclasses import asdict
import unittest

from c1_frame import facts
from c1_space import Fact, Point, Space


def frame(**changes):
    actor = dict(Id=65432198, Level=9, Hostile=True, Dead=False, Aggro=20, Health=80,
                 Attacker=True, Pos=dict(X=1, Y=2, Z=3), Name="secret-name") | changes
    return dict(Time=4.5, Map=1, Level=8, Units=[actor], Pos=dict(X=0, Y=0, Z=1))


class Frames(unittest.TestCase):
    def test_positive_observation_and_anonymous_stable_identity(self):
        source = "private-session/path"
        item, = facts(frame(), source)
        self.assertEqual((item.layer, item.map_id, item.rank, item.heading), ("aggro", 1, 2, None))
        self.assertEqual((item.seen, item.ttl, item.radius), (4.5, 1, 20))
        self.assertEqual((item.x, item.y, item.z), (1, 2, 3))
        self.assertEqual(item.value, dict(level=9, attacker=True))
        for secret in ("65432198", "secret-name", "private-session"):
            self.assertNotIn(secret, str(asdict(item)))
        self.assertNotEqual(item.key, next(iter(facts(frame(), "other"))).key)
        self.assertNotEqual(item.key, next(iter(facts(frame(Id=12), source))).key)

    def test_motion_controls_propagate(self):
        for flag in ('Rooted','Stunned'):
            unit, = facts(frame(**{flag:True}), 'local')
            self.assertTrue(unit.value[flag.lower()])

    def test_move_and_expiration_leave_catalog_untouched(self):
        catalog = Fact("aggro", "65432198", 1, 1, 2, 3, "catalog", 0, 60, radius=20)
        first, = facts(frame(), "session")
        second, = facts(frame(Pos=dict(X=100, Y=0, Z=3)) | dict(Time=5), "session")
        self.assertEqual(first.key, second.key)
        index = Space([catalog, first, second, *facts(frame(Dead=True), "session")])
        here = Point(1, 1, 2, 3)
        self.assertCountEqual(index.near(here, 4.5), [catalog, first])
        self.assertEqual(index.near(here, 5), [catalog])
        self.assertEqual(index.near(Point(1, 100, 0, 3), 6), [])

    def test_no_identity_or_no_positive_evidence(self):
        for change in (dict(Id=0), dict(Id=True), dict(Hostile=False), dict(Dead=True),
                       dict(Health=0), dict(Aggro=0), dict(Aggro=-1), dict(Aggro=float("nan"))):
            with self.subTest(change):
                self.assertFalse(list(facts(frame(**change), "session")))
        self.assertFalse(list(facts(frame() | dict(Units=[]), "session")))

    def test_lowest_live_readings_are_allowed(self):
        item, = facts(frame(Id=1, Level=1, Health=1, Aggro=1, Attacker=False) | dict(Time=0), "a")
        self.assertEqual((item.seen, item.radius, item.value), (0, 1, dict(level=1, attacker=False)))

    def test_invalid_source_time_and_duplicate(self):
        for source, change in (("", {}), ("a", dict(Time=-1)), ("a", dict(Time=True)),
                               ("a", dict(Units=frame()["Units"] * 2))):
            with self.assertRaises(ValueError):
                list(facts(frame() | change, source))
