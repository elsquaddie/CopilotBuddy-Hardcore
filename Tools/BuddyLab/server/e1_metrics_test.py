"""Observer quality on selected, rejected and censored predictions."""
import json
import unittest

from e1_metrics import summarize


def row(key='a', p=.5, y=1, **extra):
    return dict(dict(key=key, group=key, p=p, y=y, baseline=.5,
                     reason=None, novel=False), **extra)


class Metrics(unittest.TestCase):
    def test_missing_and_censored_are_distinct(self):
        rows = [
            row('a', .75, 1),
            row('b', .1, 1, baseline=.8, novel=True, reason='out_of_domain'),
            row('c', None, 0, novel=True),
            row('d', .5, None, novel=True, reason='out_of_domain'),
            row('e', None, None, reason='no_history'),
        ]
        result = summarize(iter(rows))
        self.assertEqual(result['novel']['n'], 3)
        self.assertEqual(result['familiar']['refusal_rate'], .5)
        self.assertEqual(result['novel']['scored']['events'], 1)
        self.assertEqual(result['novel']['accepted']['n'], 0)
        all_rows = result['all']
        self.assertEqual((all_rows['n'], all_rows['labeled'], all_rows['censored']), (5, 3, 2))
        self.assertEqual((all_rows['missing'], all_rows['refused'], all_rows['refusal_rate']), (2, 4, .8))
        self.assertEqual(all_rows['reasons'], dict(out_of_domain=2, missing_prediction=1, no_history=1))
        scored, accepted = all_rows['scored'], all_rows['accepted']
        self.assertEqual((scored['n'], scored['events'], accepted['n']), (2, 2, 1))
        self.assertAlmostEqual(scored['brier'], (.0625 + .81) / 2)
        self.assertAlmostEqual(scored['baseline_brier'], (.25 + .04) / 2)
        self.assertAlmostEqual(scored['delta'], (.0625 + .81 - .25 - .04) / 2)
        self.assertEqual(accepted['brier'], .0625)
        self.assertEqual(accepted['baseline_brier'], .25)
        self.assertEqual(accepted['delta'], -.1875)

    def test_calibration_boundaries(self):
        rows = [row(str(i), p, int(i % 2 == 0), group='same')
                for i, p in enumerate((0, .009, .01, .049, .05, .2, .5, 1))]
        score = summarize(rows)['all']['scored']
        self.assertEqual(set(score['low']), {'0.01', '0.05'})
        bins = score['bins']
        self.assertEqual([b['n'] for b in bins], [2, 2, 1, 1, 2])
        self.assertEqual([b['lower'] for b in bins], [0, .01, .05, .2, .5])
        self.assertEqual([b['upper'] for b in bins], [.01, .05, .2, .5, 1])
        self.assertEqual([b['observed'] for b in bins], [.5, .5, 1, 0, .5])
        self.assertEqual(bins[-1]['predicted'], .75)
        self.assertAlmostEqual(score['ece'], (.991 + .941 + .95 + .2 + .5) / 8)
        self.assertEqual(score['low']['0.01'], dict(n=2, events=1, groups=1))
        self.assertEqual(score['low']['0.05'], dict(n=4, events=2, groups=1))
        self.assertEqual(score['groups'], 1)
        self.assertIsNone(score['delta_jackknife_se'])
        self.assertIsNone(score['omit_group_range'])

    def test_paired_cluster_uncertainty(self):
        rows = [row('a', 1, group='x'), row('b', 1, group='x'), row('c', 0, group='y')]
        result = summarize(rows)
        self.assertEqual(result, summarize(reversed(rows)))
        score = result['all']['scored']
        self.assertAlmostEqual(score['delta'], 1 / 12)
        self.assertEqual(score['groups'], 2)
        self.assertEqual(score['omit_group_range'], [-.25, .75])
        self.assertAlmostEqual(score['delta_jackknife_se'], .5)

    def test_empty_is_not_perfect(self):
        result = summarize([])
        json.dumps(result, allow_nan=False)
        for subset in result.values():
            self.assertIsNone(subset['refusal_rate'])
            self.assertEqual(subset['n'], 0)
            for name in ('brier', 'baseline_brier', 'delta', 'ece', 'delta_jackknife_se'):
                self.assertIsNone(subset['accepted'][name])

    def test_no_training_outcomes(self):
        counts = summarize([row(p=None, baseline=None, reason='no_labels')])['all']
        self.assertEqual(counts['missing'], 1)
        self.assertIsNone(counts['scored']['baseline_brier'])
        with self.assertRaises(ValueError):
            summarize([row(p=.4, baseline=None, reason='no_labels')])
        with self.assertRaises(ValueError):
            summarize([row(p=None, baseline=2, reason='no_labels')])

    def test_invalid_inputs(self):
        for field, bad in dict(key=['', 1], group=[' ', None], p=[-.001, 1.001, float('nan'), True],
                               baseline=[None, float('inf')], y=[2, 0.1], novel=[0, None],
                               reason=['', 3]).items():
            for value in bad:
                with self.subTest(field=field, value=value), self.assertRaises(ValueError):
                    summarize([row(**{field: value})])
        with self.assertRaises(ValueError):
            summarize([row(), row(group='other')])
