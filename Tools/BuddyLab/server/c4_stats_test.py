"""Deterministic timing examples, independent of the speed of the machine."""
import unittest

from c4_stats import Clocked, latency, summary


class SummaryTest(unittest.TestCase):
    def test_empty(self):
        self.assertEqual(summary([]), dict(n=0, median=None, p95=None, max=None))

    def test_nearest_rank_and_median(self):
        self.assertEqual(summary(range(19, -1, -1)), dict(n=20, median=9.5, p95=18, max=19))
        self.assertEqual(summary(iter([1.5, 2, 0])), dict(n=3, median=1.5, p95=2, max=2))
        self.assertEqual(summary([7]), dict(n=1, median=7, p95=7, max=7))

    def test_invalid_samples(self):
        for bad in (-1, float("inf"), float("nan"), True, "3", None):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                summary([0, bad])


class ClockTest(unittest.TestCase):
    def test_empty_early_and_first_sample(self):
        clock = Clocked(1, 10)
        self.assertEqual(clock.due_ns, 10)
        self.assertFalse(clock.tick(9))
        self.assertEqual(clock.report(), dict(n=0, missed=0, hz=None,
                         interval_ms=summary([]), lateness_ms=summary([])))
        self.assertTrue(clock.tick(10))
        self.assertEqual(clock.report(), dict(n=1, missed=0, hz=None,
                         interval_ms=summary([]), lateness_ms=summary([0])))
        self.assertEqual(clock.due_ns, 1_000_000_010)

    def test_fractional_period_does_not_drift(self):
        clock = Clocked(3, 17)
        for due in (17, 333_333_350, 666_666_683, 1_000_000_017):
            self.assertEqual(clock.due_ns, due)
            self.assertTrue(clock.tick(due))
        self.assertEqual(clock.report()["hz"], 3)
        self.assertEqual(clock.report()["missed"], 0)

    def test_late_wake_counts_only_elapsed_deadlines(self):
        clock = Clocked(1000, 0)
        for now in (0, 3_250_000, 4_999_999, 6_000_000):
            self.assertTrue(clock.tick(now))
            self.assertFalse(clock.tick(now))
        self.assertEqual(clock.due_ns, 7_000_000)
        self.assertEqual(clock.report(), dict(n=4, missed=3, hz=500,
                         interval_ms=summary([3.25, 1.749999, 1.000001]),
                         lateness_ms=summary([0, 2.25, .999999, 1])))

    def test_first_wake_can_be_late_by_many_frames(self):
        start = 10**18
        clock = Clocked(60, start)
        self.assertTrue(clock.tick(start + 10**15 - 1))
        self.assertEqual(clock.due_ns, start + 10**15)
        self.assertEqual(clock.report()["missed"], 59_999_999)
        self.assertTrue(clock.tick(clock.due_ns))
        self.assertEqual(clock.report()["hz"], 10**9)

    def test_invalid_clock_inputs(self):
        for rate in (0, 1001, 30.0, True):
            with self.subTest(rate=rate), self.assertRaises(ValueError):
                Clocked(rate, 0)
        clock = Clocked(30, 0)
        for bad in (-1, True, 1.0):
            with self.assertRaises(ValueError):
                Clocked(30, bad)
            with self.assertRaises(ValueError):
                clock.tick(bad)
        self.assertEqual(clock.report()["n"], 0)


class LatencyTest(unittest.TestCase):
    def test_components_and_paired_totals(self):
        rows = [(0, 0, 5_000_000), (5, 1_000_005, 1_000_005), (10, 2_000_010, 2_000_011)]
        self.assertEqual(latency(rows), dict(world_ms=summary([0, 1, 2]),
                         control_ms=summary([5, 0, .000001]), total_ms=summary([5, 1, 2.000001])))

    def test_empty_and_simultaneous(self):
        for rows, expected in (([], []), ([(0, 0, 0)], [0])):
            self.assertEqual(latency(rows), dict.fromkeys(("world_ms", "control_ms", "total_ms"),
                                                         summary(expected)))

    def test_invalid_or_noncausal_row(self):
        for row in ((3, 2, 4), (1, 3, 2), (-1, 0, 1), (0, True, 2), (0, 1, 2.0), (0, 1)):
            with self.subTest(row=row), self.assertRaises(ValueError):
                latency([(0, 0, 0), row])
