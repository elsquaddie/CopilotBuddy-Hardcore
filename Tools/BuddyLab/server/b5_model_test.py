"""Run with lab-risk Python and -B, from the BuddyLab directory."""
import unittest
from dataclasses import replace

import b5_model as b


def example(i, y, group='a', level=10):
    return b.Row(str(i), group, (level, 1, 1, 0, 1, 0, 1, 10) + (0,)*6, y, False)


class B5(unittest.TestCase):
    def test_continuation(self):
        self.assertIsNone(b.outcome('won', True, 4000, 3000))
        self.assertIsNone(b.outcome('escaped', True, 2000, None))
        self.assertEqual(b.outcome('won', True, 1000, None), 'won')
        self.assertEqual(b.outcome('died', True, 9000, 3100), 'died')
        for label in ('escaped', 'no_separation', 'logout', 'other_attacker'):
            self.assertEqual(b.outcome(label, True, 5000, None), 'unknown')
        self.assertEqual(b.outcome('won', False, 6000, None), 'unknown')

    def test_censoring_is_not_defeat(self):
        train = [example(1, 'won'), example(2, 'died')]
        row = example(3, None, 'b')
        p = b.estimate(train, [row])[0]
        q = b.estimate(train + [example(4, 'unknown')], [row])[0]
        self.assertEqual(p['resolved_win'], q['resolved_win'])
        self.assertLess(q['lower'], p['lower'])
        self.assertGreater(q['upper'], p['upper'])

    def test_one_class_abstains(self):
        p = b.estimate([example(1, 'won')], [example(2, None, 'b')])[0]
        self.assertIsNone(p['resolved_win'])
        self.assertIsNone(b.estimate([], [example(2, None)])[0])

    def test_holdout_isolated(self):
        train = [example(1, 'won'), example(2, 'died')]
        test = example(3, 'won', 'b')
        self.assertEqual(b.crossfit(train + [test])['3'],
                         b.crossfit(train + [replace(test, y='died')])['3'])
        with self.assertRaises(ValueError):
            b.estimate(train, [example(4, None)])
        with self.assertRaises(ValueError):
            b.crossfit(train + train)

    def test_compare_same_coverage(self):
        from collections import defaultdict
        rows = [example(1, 'won'), example(2, 'died'), example(3, 'won', 'b')]
        results = defaultdict(list)
        b.collect(rows, b.crossfit(rows), results)
        self.assertEqual(len(results['resolved_win']), 1)
        self.assertEqual(len(results['resolved_win_base']), 1)
        self.assertEqual(len(results['resolution']), 3)

    def test_calibration(self):
        m = b.metrics([(0.0, 0), (0.5, 1), (1., 1)])
        self.assertAlmostEqual(m['brier'], 1/12)
        self.assertAlmostEqual(m['ece'], 1/6)
        self.assertEqual(sum(v['n'] for v in m['bins']), 3)
        self.assertEqual(b.metrics([]), {'n': 0})


if __name__ == '__main__':
    unittest.main()
