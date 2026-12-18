import json
import unittest
from unittest.mock import patch
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace as Row

import e1
from e1_model_test import example


class OfflineRun(unittest.TestCase):
    def test_one_control_prediction_per_eligible_landmark(self):
        windows = [example(i, i % 2) for i in range(80)]
        for w in windows:
            s = w[0]
            s.zone = int(s.episode) // 40
            s.actual_zone = s.zone
            s.target = 'won' if s.labels['won'] else 'escaped'
            s.kind = 'field'
            s.tactic = 'policy'
        windows[0][0].labels['won'] = None
        split = {zone: Row(train={s.episode for s, in windows if s.zone != zone},
                           test={s.episode for s, in windows if s.zone == zone}) for zone in [0, 1]}
        summary, rows = e1.study(windows, split, 'won')
        self.assertEqual(len(rows), 80)
        self.assertEqual(summary['all']['labeled'], 79)
        self.assertEqual(summary['all']['scored']['n'], 79)
        self.assertEqual(summary['zones']['0']['scored']['n'], 39)
        self.assertEqual(summary['zones']['1']['scored']['n'], 40)
        self.assertEqual(summary['folds']['0']['train'], 40)
        self.assertEqual(summary['folds']['1']['train'], 39)
        self.assertEqual(summary['comparison']['rule']['n'], 79)
        self.assertNotIn('gru', summary['comparison'])
        self.assertEqual(len({r['key'] for r in rows}), len(rows))
        self.assertEqual(summary['disagreement']['censored'], 1)

    def test_run_only_publishes_verified_results(self):
        rows = []
        for i in range(1, 5):
            for s in example(i, i % 2, length=3):
                s.zone = s.actual_zone = 1 if i < 3 else 2
                s.target, s.kind, s.tactic = 'won', 'solo', 'base'
                s.hero = s.slot = s.seed = i
                s.point, s.pair = (1, 5000 * i, 0), (i,)
                s.labels.update({k: None for k in e1.e1_data.TARGETS if k != 'won'})
                rows.append(s)
        with TemporaryDirectory() as folder, patch.object(e1.e1_data, 'load', return_value=(rows, {'episodes': 4})), \
                patch.object(e1.e1_demos, 'analyze', return_value={}):
            root = Path(folder)
            weights = root / 'server' / 'training'
            weights.mkdir(parents=True)
            for name in ('RiskWeights.h', 'DecisionWeights.h'):
                (weights / name).write_bytes(b'preserved')
            report = e1.run(root, 'example')
            dest = root / 'datasets' / 'e1' / 'example'
            self.assertEqual(json.loads((dest / 'summary.json').read_bytes()), report)
            self.assertEqual(len(list(dest.glob('*.jsonl'))), 18)
            self.assertEqual(report['results']['3000']['won']['all']['scored']['n'], 4)
            self.assertEqual(report['results']['0']['died']['all']['reasons'], {'no_labels': 4})
            with patch.object(e1, '_weights', side_effect=[{'old': 1}, {'changed': 2}]), \
                    patch.object(e1, '_score', return_value={}):
                with self.assertRaises(ValueError):
                    e1.run(root, 'invalid')
            self.assertFalse((dest.parent / 'invalid' / 'summary.json').exists())

    def test_no_model_available(self):
        r = dict(key='x', group='1', y=0, baseline=.2, rule=.3, p=None,
                 start=None, gru=None, reason='one_class', novel=False)
        self.assertEqual(e1.explain(r), 'no_prediction')
        self.assertEqual(e1.explain(dict(r, p=.9, y=None)), 'censored')
        self.assertEqual(e1.explain(dict(r, p=.9)), 'rule_only_correct')
        self.assertEqual(e1.explain(dict(r, p=.9, y=1)), 'model_only_correct')
        self.assertEqual(e1.explain(dict(r, p=.3, y=1)), 'both_wrong')

    def test_exclusive_output(self):
        with TemporaryDirectory() as d:
            root = Path(d)
            dest = e1.reserve(root, 'local-1')
            self.assertEqual(dest, root.resolve() / 'datasets' / 'e1' / 'local-1')
            with self.assertRaises(FileExistsError):
                e1.reserve(root, 'local-1')
            for bad in ('../escape', 'dir/name', '', '.', 'a:b'):
                with self.assertRaises(ValueError):
                    e1.reserve(root, bad)
