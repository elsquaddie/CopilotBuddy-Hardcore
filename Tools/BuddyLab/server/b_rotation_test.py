"""Guard the handoff between offline ranking and the next training matrix."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import b_rotation
from b_rotation import allocation


class Handoff(unittest.TestCase):
    def setUp(self):
        self.selection = dict(schema=1, scope='local_trial_only', install=False, status='trial_candidate',
                              arm=3, variant=2, evidence=[{'wins_delta': 2}])
        self.report = dict(self.selection, sources=['previous'], frozen=None)

    def test_archive_is_rechecked(self):
        source = '20261214T090000Z.abcdefgh'
        with tempfile.TemporaryDirectory() as tmp, patch.object(b_rotation, 'DATA', Path(tmp)), \
                patch.object(b_rotation.a4_data, 'archive', return_value={'events': 'original'}), \
                patch.object(b_rotation.b_trials, 'read', return_value=([], {}, {'hero': [22]})):
            folder = Path(tmp) / 'b4' / (source + '-final')
            folder.mkdir(parents=True)
            report = dict(b_rotation.b_select.select([], []), sources=[source], keys={'hero': [22]})
            path = folder / 'recommendation.json'
            path.write_text(json.dumps(report))
            for run, digest in [('other', 'original'), (source, 'tampered'), (source, 'original')]:
                (folder / 'manifest.json').write_text(json.dumps(dict(run=run, sha256={'events': digest})))
                if run == source and digest == 'original':
                    self.assertEqual(b_rotation.select(source), '0-0')
                else:
                    with self.assertRaises(ValueError):
                        b_rotation.select(source)
            path.write_text(json.dumps(dict(report, keys={'hero': [45]})))
            with self.assertRaises(ValueError):
                b_rotation.select(source)
            with self.assertRaises(ValueError):
                b_rotation.select('../bad')

    def test_no_install(self):
        for field, value in [('schema', 2), ('scope', 'other'), ('install', True), ('frozen', '3/2'),
                             ('sources', ['other']), ('variant', 1), ('arm', 2), ('evidence', [])]:
            with self.subTest(field=field):
                with self.assertRaises(ValueError):
                    allocation(dict(self.report, **{field: value}), self.selection, 'previous')

    def test_reject_unsupported_ranker(self):
        for field, value in [('schema', 2), ('scope', 'other'), ('install', True)]:
            with self.assertRaises(ValueError):
                allocation(dict(self.report, **{field: value}), dict(self.selection, **{field: value}), 'previous')

    def test_only_bounded_assignments(self):
        for arm, variant in [(1, 0), (2, 0), (3, 1), (3, 2)]:
            computed = dict(self.selection, arm=arm, variant=variant)
            report = dict(self.report, arm=arm, variant=variant)
            self.assertEqual(allocation(report, computed, 'previous'), f'{arm}-{variant}')
        for arm, variant in [(0, 0), (3, 3), (1, 2), (4, 1)]:
            with self.assertRaises(ValueError):
                allocation(dict(self.report, arm=arm, variant=variant),
                           dict(self.selection, arm=arm, variant=variant), 'previous')

    def test_abstain_preserves_matrix(self):
        for status in ['abstain', 'validated_for_replication', 'unknown']:
            computed = dict(self.selection, status=status, arm=None, variant=None)
            report = dict(computed, sources=['previous'])
            if status == 'abstain':
                self.assertEqual(allocation(report, computed, 'previous'), '0-0')
            else:
                with self.assertRaises(ValueError):
                    allocation(report, computed, 'previous')


if __name__ == '__main__':
    unittest.main()
