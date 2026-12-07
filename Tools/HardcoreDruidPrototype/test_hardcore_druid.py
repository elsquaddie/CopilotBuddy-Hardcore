import unittest
from dataclasses import replace

from hardcore_druid import (AggroModel, AggroSample, Enemy, HardcoreDruid, Snapshot,
                            Track, Waypoint, corridor_blocker)


class AggroTests(unittest.TestCase):
    def setUp(self):
        self.model = AggroModel()
        self.sample = AggroSample(42, 14, 12, 22, 21, 7, .2)
        for _ in range(3):
            self.model.observe(self.sample)

    def test_upper_bound_buffer_and_level_change(self):
        self.assertAlmostEqual(self.model.radius(42, 14, 12), 27.4)
        self.assertIsNone(self.model.radius(42, 14, 13))
        self.assertIsNone(self.model.radius(43, 14, 12))

    def test_rare_larger_measurement_is_kept_and_bad_sample_rejected(self):
        self.model.observe(replace(self.sample, last_clear=28, first_alert=27))
        self.assertAlmostEqual(self.model.radius(42, 14, 12), 33.4)
        with self.assertRaises(ValueError):
            self.model.observe(replace(self.sample, first_alert=26))

    def test_segment_crosses_aggro_even_with_both_endpoints_clear(self):
        track = Track("m", 42, 14, 0, 0, (0, 0))
        path = (Waypoint(0, -40, 0), Waypoint(3, 40, 0))
        self.assertIn("intersects", corridor_blocker(path, (track,), self.model, 12))
        self.assertIsNone(corridor_blocker(path, (track,), self.model, 12, allowed=frozenset({"m"})))

    def test_patrol_prediction_and_unknown_data(self):
        path = (Waypoint(0, 0, 0), Waypoint(3, 0, 0))
        track = Track("patrol", 42, 14, 42, 0, (-5, 0))
        self.assertIn("intersects", corridor_blocker(path, (track,), self.model, 12))
        self.assertIsNone(corridor_blocker(path, (replace(track, velocity=(0, 0)),), self.model, 12))
        self.assertIn("unmeasured", corridor_blocker(path, (track,), self.model, 13))


class CombatTests(unittest.TestCase):
    def setUp(self):
        self.bot = HardcoreDruid()
        self.kill = Enemy("kill", long_lived=True)
        self.cc = Enemy("cc", melee_only=True, rootable=True)
        self.s = Snapshot(12, .98, .85, (self.kill, self.cc), "kill", "cc",
                          frozenset({"entangling_roots", "wrath", "moonfire"}),
                          fresh=True, pull_clear=True, retreat_clear=True)

    def test_pair_root_confirm_kill_then_swap(self):
        choice = self.bot.decide(self.s)
        self.assertEqual((choice.spell, choice.target), ("entangling_roots", "cc"))
        self.assertEqual(self.bot.decide(replace(self.s, pull_pending=True)).action, "wait")
        rooted = replace(self.cc, engaged=True, root_seconds=8)
        self.assertEqual(self.bot.decide(replace(self.s, enemies=(self.kill, rooted), in_combat=True)).target, "kill")
        dead = replace(self.kill, alive=False)
        self.assertEqual(self.bot.decide(replace(self.s, enemies=(dead, rooted), in_combat=True)).target, "cc")

    def test_no_double_before_roots_and_no_control_of_ranged_or_dotted(self):
        for snapshot in (replace(self.s, level=7),
                         replace(self.s, enemies=(self.kill, replace(self.cc, melee_only=False))),
                         replace(self.s, enemies=(self.kill, replace(self.cc, periodic_damage=True)))):
            self.assertEqual(self.bot.decide(snapshot).action, "wait")

    def test_root_break_requires_refresh_or_retreat(self):
        fight = replace(self.s, enemies=(replace(self.kill, engaged=True), replace(self.cc, engaged=True)),
                        in_combat=True)
        self.assertEqual(self.bot.decide(fight).target, "cc")
        self.assertEqual(self.bot.decide(replace(fight, ready=frozenset({"wrath"}))).action, "retreat")
        self.assertEqual(self.bot.decide(fight).action, "retreat")

    def test_third_mob_and_racial_safety(self):
        fight = replace(self.s, enemies=(replace(self.kill, engaged=True), replace(self.cc, engaged=True),
                                        Enemy("third", engaged=True)), in_combat=True,
                        race="tauren", ready=frozenset({"war_stomp"}))
        self.assertIsNone(self.bot.decide(fight).spell)
        result = self.bot.decide(replace(fight, stomp_safe=True))
        self.assertEqual((result.action, result.spell), ("retreat", "war_stomp"))

    def test_no_add_when_fighting_single(self):
        fight = replace(self.s, enemies=(replace(self.kill, engaged=True), self.cc), in_combat=True)
        self.assertEqual(self.bot.decide(fight).target, "kill")

    def test_unexpected_second_cannot_cause_a_third_pull(self):
        fight = replace(self.s, enemies=(self.kill, replace(self.cc, engaged=True), Enemy("add", engaged=True)),
                        in_combat=True)
        self.assertEqual(self.bot.decide(fight).action, "retreat")

    def test_level_cap_stale_and_death(self):
        self.assertEqual(self.bot.decide(replace(self.s, fresh=False)).action, "hold")
        self.assertEqual(self.bot.decide(replace(self.s, level=30)).action, "park")
        self.assertEqual(self.bot.decide(replace(self.s, level=30, pull_pending=True)).action, "retreat")
        self.assertEqual(self.bot.decide(replace(self.s, alive=False)).action, "stop")
        self.assertEqual(self.bot.decide(self.s).action, "stop")


if __name__ == "__main__":
    unittest.main()
