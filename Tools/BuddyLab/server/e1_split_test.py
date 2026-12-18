import unittest
from types import SimpleNamespace as Row

import e1_split as split


def sample(i, zone, **fields):
    data = dict(episode=str(i), group=str(i), hero=i, slot=i, seed=i, point=(1, i * 5000, 0),
                pair=(i,), zone=zone, actual_zone=zone, ms=0)
    return Row(**dict(data, **fields))


class Isolation(unittest.TestCase):
    def test_remove_related_starts_before_scoring(self):
        test = sample(1, 14)
        rows = [test, sample(2, 17, slot=1), sample(3, 17, hero=1), sample(4, 17, pair=(1,)),
                sample(5, 17, group='1'), sample(6, 17, point=(1, 6500, 0)),
                sample(7, 17, point=(1, 6500.1, 0)), sample(8, 17, point=(0, 5000, 0)),
                sample(9, 17, seed=1), sample(10, 17, actual_zone=14)]
        folds = split.holdouts(rows)
        self.assertEqual(folds[14].train, {'7', '8'})
        self.assertEqual(folds[14].test, {'1'})
        self.assertEqual(folds[17].test, {str(i) for i in range(2, 11)})
        self.assertFalse(folds[17].train)
        self.assertEqual(folds, split.holdouts(list(reversed(rows))))

    def test_causal_window(self):
        a, b = sample(1, 14), sample(1, 14, ms=1000)
        c = sample(1, 14, ms=3000)
        self.assertEqual(split.sequences([c, a, b], 1000), [(a, b)])
        self.assertEqual(split.sequences([c, b, a], 3000), [(a, b, c)])
        self.assertEqual(split.sequences([a, c], 3000), [])
        self.assertEqual(split.sequences([a, c], 0), [(a,)])
        with self.assertRaises(ValueError):
            split.sequences([a, a], 0)
        with self.assertRaises(ValueError):
            split.holdouts([a, sample(1, 17)])
        with self.assertRaises(ValueError):
            split.holdouts([b])

    def test_independent_support(self):
        self.assertEqual(split.refusal(False, 3, 3), None)
        self.assertEqual(split.refusal(True, 4, 3), 'unfamiliar')
        self.assertEqual(split.refusal(False, 2, 3), 'few_groups')
        self.assertEqual(split.refusal(False, 3, 2), 'few_groups')
        self.assertEqual(split.refusal(True, 0, 3), 'one_class')
        self.assertEqual(split.refusal(False, 4, 0), 'one_class')
        self.assertEqual(split.refusal(False, 0, 0), 'no_labels')
