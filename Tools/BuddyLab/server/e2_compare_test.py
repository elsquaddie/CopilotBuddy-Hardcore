"""Independent reruns only, without dropping discordant or unsafe observations."""
import json
import unittest

from e2_compare import compare


def plan(case='x', **extra):
    return dict(dict(case=case, group=case, initial='i-' + case, rng='stream',
                     control='c', advice='a', allowed=['a', 'b', 'c']), **extra)


def run(case='x', action='c', outcome='escaped', **extra):
    return dict(dict(case=case, attempt=case + action, initial='i-' + case, rng='stream',
                     action=action, confirmed=True, outcome=outcome, min_hp=20, seconds=3,
                     mana_spent=5, kills=int(outcome == 'won'), unsafe=False), **extra)


class Comparison(unittest.TestCase):
    def test_paired_direction_and_clustered_uncertainty(self):
        plans = [plan(), plan('y', group='x'), plan('z')]
        rows = [run(), run('x', 'a', 'won', seconds=2, min_hp=32, mana_spent=2),
                run('y'), run('y', 'a', 'won'), run('z', 'c', 'won'),
                run('z', 'a', 'died', unsafe=True, min_hp=0)]
        report = compare(iter(plans), iter(rows))
        self.assertEqual(compare(reversed(plans), reversed(rows)), report)
        json.dumps(report, allow_nan=False)
        self.assertEqual(report['policy'], report['switches'])
        p = report['policy']
        self.assertEqual([p[k] for k in ('planned', 'paired', 'groups', 'missing', 'coverage')],
                         [3, 3, 2, 0, 1])
        self.assertEqual((p['wins_gained'], p['wins_lost'], p['ties']), (2, 1, 0))
        self.assertEqual(p['metrics']['won'], dict(control=1/3, advice=2/3, delta=1/3,
                                                 jackknife_se=1, leave_one_group_out=[-1, 1]))
        for key, delta in dict(seconds=-1/3, mana_spent=-1, kills=1/3, min_hp=-8/3,
                               unsafe=1/3, died=1/3).items():
            self.assertEqual(p['metrics'][key]['delta'], delta)

    def test_agreement_and_refusal_reuse_only_control(self):
        plans = [plan(advice=None), plan('y', advice='c'), plan('z')]
        rows = [run(), run('x', 'b', 'won'), run('y', 'c', 'won'), run('z')]
        report = compare(plans, rows)
        self.assertEqual(report['decisions'], dict(agree=1, abstain=1, switch=1))
        self.assertEqual(report['policy']['coverage'], 2/3)
        self.assertEqual(report['policy']['metrics']['won']['advice'], .5)
        self.assertEqual(report['switches']['missing'], 1)
        self.assertEqual(report['switches']['coverage'], 0)
        self.assertIsNone(report['switches']['metrics']['won']['delta'])
        self.assertEqual(report['exclusions'], {'advice:missing': 1})
        self.assertIsNone(report['pairs'][2]['deltas'])

    def test_safety_includes_unmatched_and_unused_attempts(self):
        rows = [run(initial='wrong'), run('x', 'a', 'died', confirmed=False, unsafe=True),
                run('x', 'b', 'died', unsafe=True)]
        report = compare([plan()], rows)
        self.assertEqual(report['attempts'], 3)
        self.assertEqual(report['safety']['died'], 2)
        self.assertEqual(report['safety']['unconfirmed'], 1)
        self.assertEqual(report['safety']['unsafe'], 2)
        self.assertEqual(report['exclusions'], {'control:initial': 1, 'advice:unconfirmed': 1})
        self.assertEqual(report['policy']['paired'], 0)

    def test_each_arm_must_independently_match_the_frozen_plan(self):
        for change, reason in [({'rng': 'new'}, 'rng'), ({'initial': None}, 'initial'),
                               ({'outcome': 'timeout'}, 'timeout'),
                               ({'outcome': 'unknown'}, 'unknown')]:
            with self.subTest(reason=reason):
                report = compare([plan()], [run(**change), run('x', 'a', **change)])
                self.assertEqual(report['exclusions'], {'control:' + reason: 1, 'advice:' + reason: 1})
                self.assertEqual(report['policy']['missing'], 1)
                if reason in ('unknown', 'timeout'):
                    self.assertEqual(report['safety'][reason], 2)

    def test_missing_measurements_only_for_unconfirmed_or_censored_rows(self):
        for flags in (dict(confirmed=False), dict(outcome='unknown')):
            report = compare([plan()], [run(seconds=None, **flags)])
            self.assertEqual(report['policy']['missing'], 1)
            with self.assertRaises(ValueError):
                compare([plan()], [run(seconds=-1, **flags)])
        with self.assertRaises(ValueError):
            compare([plan()], [run(seconds=None)])

    def test_full_health_and_fractional_timings_keep_group_estimates(self):
        plans = [plan(), plan('y')]
        rows = [run(min_hp=100), run('x', 'a', seconds=4.25), run('y'),
                run('y', 'a', seconds=3.25)]
        timings = compare(plans, rows)['switches']['metrics']['seconds']
        self.assertEqual(timings, dict(control=3, advice=3.75, delta=.75,
                                       jackknife_se=.5, leave_one_group_out=[.25, 1.25]))

    def test_no_invented_support_or_precision(self):
        self.assertIsNone(compare([], [])['policy']['coverage'])
        m = compare([plan()], [run(), run('x', 'a')])['policy']['metrics']['won']
        self.assertEqual(m, dict(control=0, advice=0, delta=0, jackknife_se=None,
                                 leave_one_group_out=None))

    def test_reject_duplicates_unknown_ids_and_invalid_data(self):
        for plans, rows in [
            ([plan(), plan()], []), ([plan(), plan('y', initial='i-x')], []),
            ([plan(advice='x')], []), ([plan(control='b', allowed=['a'])], []),
            ([plan(allowed=['a', 'a', 'c'])], []), ([plan(group=' ')], []),
            ([plan()], [run(), run(attempt='new')]),
            ([plan()], [run(), run('x', 'a', attempt='xc')]),
            ([plan()], [run('y')]), ([plan()], [run('x', 'unplanned')]),
            *[([plan()], [run(**{k: v})]) for k, v in [
                ('confirmed', 1), ('unsafe', 0), ('min_hp', -1), ('min_hp', 101),
                ('seconds', float('nan')), ('mana_spent', float('inf')), ('kills', .5),
                ('attempt', ''), ('outcome', 'win')]]]:
            with self.subTest(plans=plans, rows=rows), self.assertRaises(ValueError):
                compare(plans, rows)
