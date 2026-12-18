from types import SimpleNamespace as Row
import unittest

import numpy as np

import e1_model as model


def example(i, y, level=8, length=1):
    x = (level, .8, 1, 0, 1, -1, .9, i % 2, *([0] * 6))
    return tuple(Row(episode=str(i), group=str(i), rule=(False, False), labels={'won': y},
                     x=x, ms=ms) for ms in (0, 1000, 3000)[:length])


class Prediction(unittest.TestCase):
    def test_refusal_does_not_score_an_invented_class(self):
        train = [example(i, 1) for i in range(5)] + [example(5, None)]
        query = [example(9, 0)]
        result = model.evaluate(train, query, 'won')
        self.assertEqual(result['support'], [0, 5])
        self.assertEqual(result['predictions'][0]['reason'], 'one_class')
        self.assertIsNone(result['predictions'][0]['p'])
        empty = model.evaluate([], query, 'won')['predictions'][0]
        self.assertEqual(empty['reason'], 'no_labels')
        self.assertIsNone(empty['p'])
        self.assertIsNone(empty['baseline'])

    def test_label_blind_score_and_support(self):
        train = [example(i, i % 2) for i in range(40)]
        a = model.evaluate(train, [example(51, 1), example(52, None, 30)], 'won')
        b = model.evaluate(train[::-1], [example(51, 0), example(52, 0, 30)], 'won')
        self.assertEqual(a['digests'], b['digests'])
        self.assertEqual(a['predictions'], b['predictions'])
        first, second = a['predictions']
        self.assertEqual(first['baseline'], .5)
        self.assertFalse(first['novel'])
        self.assertIsNone(first['reason'])
        self.assertTrue(second['novel'])
        self.assertEqual(second['reason'], 'unfamiliar')
        self.assertGreater(first['p'], .5)
        self.assertEqual(first['rule'], .5)
        self.assertIsNone(first['gru'])
        self.assertEqual(first['driver']['index'], 7)
        self.assertGreater(first['driver']['log_odds'], 0)
        self.assertEqual(first['driver']['ms'], 0)
        self.assertIsNone(model.evaluate([], [example(9, None)], 'won')['predictions'][0]['driver'])

    def test_sequence_comparison(self):
        train = [example(i, i % 2, length=3) for i in range(40)]
        result = model.evaluate(train, [example(51, None, length=3)], 'won')
        for name in ('p', 'gru', 'start', 'rule', 'baseline'):
            self.assertTrue(0 <= result['predictions'][0][name] <= 1)
        self.assertTrue(np.isfinite(result['elapsed_ms']))
