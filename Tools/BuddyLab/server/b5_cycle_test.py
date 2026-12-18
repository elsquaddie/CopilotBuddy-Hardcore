"""Regression cases for B5 -> B5 replay without assuming every exit was avoidable."""
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import DEFAULT, call, patch

import b5_cycle
from b5_cycle import signals


class Feedback(unittest.TestCase):
    def test_verified_versus_possible(self):
        a = dict(status='escaped', variant=0, quality=True, key='10', withdrawal=True,
                 kills=0, enemies=[10,11], cohort=0, level=20)
        b = dict(a, key='11', variant=2, status='won', kills=2, applied=True, extra=False,
                 broken=False, exposure=0, reaggro=False, min_hp=.7)
        def result(grade='equal_observed', **fields):
            row = dict(b,**fields)
            data = dict(cases=[a,row], pairs=[dict(control=10,trial=11,grade=grade)])
            return signals(data,{'10'})['10']
        self.assertIn('supported',result())
        for change in [dict(applied=False),dict(quality=False),dict(extra=True),dict(min_hp=.04),
                       dict(status='interrupted'),dict(variant=0)]:
            self.assertNotIn('supported',result(**change))
        self.assertEqual(result('different'),{'alternative','early'})
        a.update(kills=1,withdrawal=False)
        self.assertEqual(result(),{'early','partial','alternative'})

    def test_boundaries(self):
        a = dict(key='1', status='escaped', variant=0, withdrawal=True,
                 quality=True, kills=1, enemies=[42])
        b = dict(a, key='2', variant=1, status='won', applied=True, extra=False,
                 broken=False, exposure=0, reaggro=False, min_hp=.8)
        data = dict(cases=[a,b], pairs=[dict(control=1,trial=2,grade='long_buff_time_only')])
        self.assertEqual(signals(data,set())['1'], {'supported'})
        with self.assertRaises(ValueError):
            signals(data,{'2'})

    def test_only_quality_starts_with_signal(self):
        run = '20261214T155736Z.q1U3g4Hi'
        cases = [dict(key=str(i), quality=i!=2, status='escaped', kills=0, variant=3)
                 for i in range(1,4)]
        events = [dict(event='start',serial=i) for i in range(1,4)] + [dict(event='end')]
        with patch.multiple(b5_cycle, b5_search=DEFAULT, b5_model=DEFAULT,
                            field_match=DEFAULT, b5_plan=DEFAULT) as deps:
            deps['b5_search'].evaluate.return_value = dict(cases=cases,pairs=[])
            deps['b5_model'].archive.return_value = [
                SimpleNamespace(key=c['key'],replay=c['key']!='3') for c in cases]
            deps['field_match'].load.return_value = events
            plan = deps['b5_plan']
            plan.DATA = Path('datasets')
            self.assertEqual(list(b5_cycle.candidates(run)), [plan.replay.return_value])
            deps['field_match'].load.assert_called_once_with(plan.DATA/'training'/run)
            plan.replay.assert_called_once_with(run,events[0],dict(cases[0],policy='B5/3'),{'early'})

    def test_closed_chronological_runs(self):
        a,b = '20261214T155736Z.q1U3g4Hi','20261214T160458Z.fTJpCS7C'
        with patch.multiple(b5_cycle, b5_plan=DEFAULT, b5_model=DEFAULT) as deps, \
                patch.object(b5_cycle.b5_search,'evaluate') as evaluate, \
                patch.object(b5_cycle.b5_search,'publish') as publish:
            plan = deps['b5_plan']
            plan.DATA = Path('datasets')
            plan.build.return_value = ('meta','data')
            for runs in ([],[a,a],[b,a],[a,'invalid']):
                with self.assertRaises(ValueError):
                    b5_cycle.cycle(runs,'test')
            plan.require_closed.assert_not_called()
            b5_cycle.cycle([a,b],'test')
            self.assertEqual(plan.require_closed.call_args_list,
                             [call(plan.DATA/'training'/r) for r in (a,b)])
            self.assertEqual(evaluate.call_args_list,[call(a),call(b)])
            self.assertEqual(publish.call_count,2)
            deps['b5_model'].study.assert_called_once_with([a,b],10**6)
            plan.persist.assert_called_once_with('test','meta','data',deps['b5_model'].study.return_value)
