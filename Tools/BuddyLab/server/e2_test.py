import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import e2
import e2_rank as rank


def sample(i):
    row = dict(case=str(i), group='g'+str(i), split='train' if i < 9 else 'test',
               rng='rng'+str(i), initial='state'+str(i), allowed=['a', 'b'], control='a',
               candidates=[dict(id=k, target=1, step=None, count=1, spell=n, x=[i, n])
                           for k, n in zip('ab', (5176, 8921))])
    runs = [dict(case=str(i), attempt=str(i)+k, initial=row['initial'], rng=row['rng'],
                 action=k, confirmed=True, outcome='won', unsafe=False,
                 min_hp=hp, seconds=5, mana_spent=25, kills=1) for k, hp in zip('ab', (50, 70))]
    return row, runs


class AdvisorTests(unittest.TestCase):
    def setUp(self):
        cases = [sample(i) for i in range(12)]
        self.rows = [p for p, _ in cases]
        self.train = [r for _, runs in cases[:9] for r in runs]
        self.test = [r for _, runs in cases[9:] for r in runs]

    def test_blind_fit_and_missing_support(self):
        self.rows[-1]['candidates'][1]['step'] = [1, 2]
        plans, info = rank.recommend(self.rows, self.train)
        self.assertEqual([p['advice'] for p in plans], ['b', 'b', None])
        self.assertEqual(plans[-1]['reason'], 'unsupported')
        self.assertAlmostEqual(plans[0]['ranking'][0]['gain'], .06)
        self.assertEqual(info['pairs'], 9)
        self.assertEqual(rank.audit(plans, self.test)['checked'], 2)
        self.test[1]['confirmed'] = False
        self.assertEqual(rank.audit(plans, self.test)['checked'], 1)

    def test_refusal(self):
        for r in self.train:
            r['min_hp'] = 52
        self.rows[-1].update(allowed=['rules'], candidates=[], control='rules')
        plans, _ = rank.recommend(self.rows, self.train)
        self.assertEqual([p['reason'] for p in plans], ['margin', 'margin', 'rules'])
        self.assertIsNone(rank.audit(plans, [])['mae'])

    def test_no_leakage(self):
        for key in ('case', 'initial', 'rng', 'group'):
            altered = dict(self.rows[-1], **{key: self.rows[0][key]})
            with self.assertRaises(ValueError):
                rank.recommend(self.rows[:-1]+[altered], self.train)
        with self.assertRaises(ValueError):
            rank.recommend(self.rows, self.train+self.test)
        with self.assertRaises(ValueError):
            rank.recommend(self.rows, self.train[:-1])

    def test_incomplete_pairs(self):
        self.train[1]['confirmed'] = False
        self.train[2]['outcome'] = 'timeout'
        self.train[4]['initial'] = 'other'
        _, info = rank.recommend(self.rows, self.train)
        self.assertEqual(info['pairs'], 6)
        self.assertLess(rank.value(dict(self.train[0], outcome='died')), -2)
        self.assertLess(rank.value(dict(self.train[0], unsafe=True)), -1)

    def test_missed_wins_include_rule_and_unchosen_openings(self):
        plans, _ = rank.recommend(self.rows, self.train)
        self.test[1]['outcome'] = 'escaped'
        self.test[2]['outcome'] = 'escaped'
        plans[1]['advice'] = None
        summary = rank.audit(plans, self.test)
        self.assertEqual(summary['missed_wins'], ['10', '9'])
        self.assertEqual(summary['missed_after_switch'], ['9'])
        self.test[0]['confirmed'] = False
        self.test[3]['rng'] = 'unmatched'
        self.assertEqual(rank.audit(plans, self.test)['missed_wins'], [])

    def test_bad_inputs_and_no_identifiable_contrast(self):
        for patch in (dict(split='typo'), dict(control='missing'), dict(allowed=['a'])):
            with self.assertRaises(ValueError):
                rank.split(self.rows[:-1]+[dict(self.rows[-1], **patch)])
        self.train = [dict(r, confirmed=False) for r in self.train]
        plans, info = rank.recommend(self.rows, self.train)
        self.assertEqual(info['pairs'], 0)
        self.assertEqual({p['reason'] for p in plans}, {'unsupported'})
        with self.assertRaises(ValueError):
            e2.evaluate(plans, self.test[:-1])

    def test_cli_rejects_outside_series(self):
        with patch('sys.argv', ['e2.py', 'plan', '--tag', '../outside']):
            with self.assertRaises(ValueError):
                e2.main()

    def test_seals(self):
        with TemporaryDirectory() as root:
            folder = Path(root).resolve()
            def write(name, rows):
                (folder/name).write_text(''.join(json.dumps(p)+'\n' for p in rows), encoding='utf8')
            write('catalog.jsonl', self.rows)
            write('train.jsonl', self.train)
            inputs = dict(catalog=e2.digest(folder/'catalog.jsonl'), train=e2.digest(folder/'train.jsonl'),
                          attempts=len(self.train), seconds=1)
            write('catalog.json', [inputs])
            e2.plan(folder)
            with self.assertRaises(FileExistsError):
                e2.plan(folder)
            write('results.jsonl', self.test)
            write('replay.json', [dict(inputs, plan=e2.digest(folder/'plans.jsonl'),
                  results=e2.digest(folder/'results.jsonl'), attempts=len(self.test))])
            self.assertEqual(e2.score(folder)['decisions']['switch'], 3)
            for name in ('plans.jsonl', 'results.jsonl', 'train.jsonl', 'catalog.jsonl'):
                path = folder/name
                original = path.read_bytes()
                path.write_bytes(original+b' ')
                with self.assertRaises(ValueError):
                    e2.score(folder)
                path.write_bytes(original)
            with self.assertRaises(ValueError):
                e2.plan(folder)
