"""Integration checks for C4 rollups on the public lab command."""
from contextlib import nullcontext
import unittest
from unittest.mock import patch

import c4
from c4_driver_test import short


class Acceptance(unittest.TestCase):
    def test_both_limits_and_one_cohort(self):
        with patch('c4.Probe',return_value=nullcontext(None)), \
             patch('c4.workload',return_value=([short()],{})), \
             patch('c4.archives',return_value={}),patch('c4.measure',return_value={}),patch('c4.interrupts',return_value={}):
            report = c4.evaluate()
        self.assertEqual(set(report['rates']),{'30','60'})
        for r in report['rates'].values():
            self.assertEqual(r['arrivals'],1)
            self.assertEqual(r['seam_ms']['n'],1)
            self.assertEqual(r['commands']['total_ms']['n'],2)
            self.assertEqual(r['acknowledged'],2)
            self.assertEqual(r['misses'],[])

    def test_interrupts_and_sampling(self):
        r = c4.interrupts(short(),60,5,repeats=1)
        self.assertEqual(r['stop_ms']['n'],1)
        self.assertEqual(r['attack_ms']['n'],4)
        self.assertEqual(r['misses'],[])

    def test_incomplete_leg_is_visible(self):
        leg = short()
        leg.probe.check = lambda q:[dict(ok=False,reason='edge')]
        report = c4.paced([leg],30,1)
        self.assertEqual(report['arrivals'],0)
        self.assertEqual(report['misses'][0]['reason'],'edge')

    def test_missing_interrupt_does_not_pass_as_no_latency(self):
        with patch('c4._interrupt',return_value=None):
            result = c4.interrupts(short(),60,5,repeats=1)
        self.assertEqual(len(result['misses']),5)
        self.assertIsNone(result['attack_ms']['max'])
        report = dict(rates={},interrupts={'60':result})
        with patch('c4.evaluate',return_value=report),patch('builtins.print'),self.assertRaises(SystemExit):
            c4.main()

    def test_late_movement_and_missing_trigger_are_rejected(self):
        with patch('c4.Loop') as loop,patch('c4.Driver') as driver:
            d = driver.return_value
            d.events = dict(halt=1)
            d.triggered = 100
            r = loop.return_value
            r.run.return_value = dict(reason='attacked')
            for stamp in (100,101):
                r.commands = [(1,10,stamp)]
                self.assertIsNone(c4._interrupt(short(),60,5,c4.Trial('attack')))
            d.triggered = None
            r.commands = []
            self.assertIsNone(c4._interrupt(short(),60,5,c4.Trial('attack')))
