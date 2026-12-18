"""Regression checks for source identity and the B5 FieldReplay contract."""
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import b5_plan as b


def case(level):
    return dict(level=level, kind='replay', source=level, source_run='archive',
                serial=level, source_mirrored=False, seed=1, layout=3, ranged=1, opponents=[[94, 6], [285, 6]],
                reasons=['early'])


class Plan(unittest.TestCase):
    def test_each_level(self):
        catalog = b.catalog()
        for level in b.LEVELS:
            rows = b.schedule(level, [case(level), {**case(level), 'ranged': 0}], catalog)
            self.assertEqual([r['kind'] for r in rows[:4]], ['solo', 'replay'] * 2)
            self.assertEqual({rows[0]['layout'], rows[2]['layout']}, {1, 2})
            self.assertEqual(rows[1], {**case(level), 'cohort': 1})
            self.assertEqual(rows[0]['opponents'][0][1], level)
            self.assertEqual(rows[0]['source_run'], None)
            for row in rows:
                b.check(row, catalog)

    def test_model_priority_yields_to_verified_win_and_merges_duplicates(self):
        early = {**case(6), 'priority': {'rank': 1}}
        proof = {**case(6), 'serial': 77, 'reasons': ['supported'], 'priority': None}
        ranked = {**early, 'serial': 88, 'ranged': 0}
        third = {**early, 'level': 6, 'source_mirrored': True, 'priority': None, 'layout': 4}
        rows = b.ordered([third, ranked, early, proof])
        self.assertEqual([row['serial'] for row in rows], [77, 88, 6])
        self.assertEqual(rows[0]['duplicates'][0]['priority'], {'rank': 1})

    def test_ineligible_priority(self):
        report = dict(scope='offline_replay_only', install=False, archives={'X': {}},
                      replay=[dict(run='X', key='5', estimate=dict(lower=.2, support=1))])
        self.assertEqual(b.ranks(report, ['X'])['X', '5']['rank'], 1)
        for change in [dict(install=True), dict(scope='live'), dict(archives={'Y': {}})]:
            with self.assertRaises(ValueError):
                b.ranks({**report, **change}, ['X'])

    def test_rotation_uses_full_pool_and_prior_acceptance(self):
        models = {(0, 6, 100 + k): k for k in (1, 2, 3)}
        models[1, 6, 300] = 1
        order = list(b.rotate(6, models, [], {(6, 103): 'accepted'}))
        self.assertEqual(order, [(1, 103), (2, 102), (1, 101)])
        shifted = list(b.rotate(6, models, [[103, 6], [101, 7]], {(6, 103): 'accepted'}))
        self.assertEqual(shifted, [(1, 101), (2, 102), (1, 103)])

    def test_no_invented_replays(self):
        rows = b.schedule(6, [], b.catalog())
        self.assertTrue(rows and all(row['kind'] == 'solo' for row in rows))

    def test_catalog_bounds(self):
        catalog = b.catalog()
        for change in [dict(layout=8), dict(source=0), dict(opponents=[[0, 6], [94, 6]]),
                       dict(ranged=2), dict(level=31)]:
            with self.assertRaises(ValueError):
                b.check({**case(6), **change}, catalog)

    def test_tamper_and_unsafe_paths(self):
        with tempfile.TemporaryDirectory() as directory, patch.object(b, 'DATA', Path(directory)):
            run = '20261214T102815Z.6G6Kamny'
            for tag, runs in [('../outside', [run]), ('test', ['..']), ('test', [run, run])]:
                with self.assertRaises(ValueError):
                    b.write(tag, runs)
            with patch.object(b, 'candidates', return_value=[case(6)]):
                folder = b.write('test', [run])
                self.assertEqual(b.validate(folder)['sources'], [run])
                (folder / 'field-trials').write_bytes(b'bad')
                with self.assertRaises(ValueError):
                    b.validate(folder)


if __name__ == '__main__':
    unittest.main()
