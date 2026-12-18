"""Offline timing checks for archived observations and command receipts."""
import json
import tempfile
import unittest
from pathlib import Path

from c4_archive import analyze, archives


def row(seq, attacker=0, op='Wait', effect='idle', target=0, source=None):
    command = dict(Op=op, Id=target)
    source = seq - 1 if source is None else source
    receipt = dict(Seq=source, At=seq + .125, Command=command, Effect=effect)
    unit = dict(Id=attacker, Attacker=bool(attacker), Dead=False)
    frame = dict(Seq=seq, Time=seq, Units=[unit], Last=receipt, Combat=True)
    return dict(session='sensitive', frame=frame, answer=dict(Action=command, Seq=source),
                effect=effect, ageMs=42, readMs=7)


class Archive(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        (self.root / 'agent').mkdir()

    def measure(self, *rows, name='sample'):
        path = self.root / 'agent' / name
        path.write_text(''.join(json.dumps(r)+'\n' for r in rows), encoding='utf-8')
        return analyze(path)

    def test_gap_and_receipt(self):
        result = self.measure(row(1), row(3, 88), row(4, 88, 'Cast', 'held', 88),
                              row(6, 88, 'Cast', 'cast', 88, 4))
        self.assertEqual((4, 5, .6, 1), tuple(result[k] for k in
                          ('frames', 'span_s', 'logged_hz', 'seq_span_hz')))
        self.assertEqual(2, result['seq_gap_count'])
        self.assertEqual(2, result['missing_seq'])
        self.assertEqual(2000, result['frame_interval_ms']['median'])
        self.assertEqual(3, result['attack_frames'])
        self.assertEqual(1, result['onset_after_gap'])
        self.assertEqual(3125, result['first_response_ms']['max'])
        self.assertEqual(1, result['response_after_gap'])
        self.assertEqual(0, result['uninterrupted_response_ms']['n'])
        self.assertNotIn('sensitive', json.dumps(result))

    def test_heal_and_direct_are_distinct(self):
        r = self.measure(row(1), row(2, 5), row(3, 5, 'Cast', 'cast', 9),
                         row(4, 5, 'Heal', 'heal'), row(5, 5, 'Melee', 'melee', 5))
        self.assertEqual(2125, r['uninterrupted_response_ms']['median'])
        self.assertEqual(3125, r['first_targeted_ms']['median'])
        self.assertEqual(0, r['censored'])

    def test_no_known_onset_or_missing_receipt(self):
        a = row(5, 8, 'Cast', 'cast', 8)
        a['frame']['Last'] = None
        r = self.measure(row(1, 9), row(2, 9, 'Cast', 'cast', 9), row(3),
                         row(4, 8), a, row(6, 8, 'Cast', 'stale', 8), row(7), row(8, 2))
        self.assertEqual(1, r['unknown_onset'])
        self.assertEqual(2, r['episodes'])
        self.assertEqual(2, r['censored'])
        self.assertEqual(2000, r['censored_ms']['max'])
        self.assertEqual(0, r['first_response_ms']['n'])

    def test_bad_receipts_and_source_frame(self):
        for field, value in [('Seq', 3), ('At', 2.99), ('Command', {}), ('Effect', 'held')]:
            bad = row(3, 8, 'Cast', 'cast', 8)
            bad['frame']['Last'][field] = value
            r = self.measure(row(1), row(2, 8), bad)
            self.assertEqual(1, r['censored'], field)
        for source in (1, 3, 4):
            r = self.measure(row(1), row(2, 8), row(4, 8, 'Cast', 'cast', 8, source))
            self.assertEqual(1, r['censored'])

    def test_dead_idle_and_invalid_clock(self):
        a = row(1, 77)
        a['frame']['Units'][0]['Dead'] = True
        a['answer'] = a['ageMs'] = None
        result = self.measure(a)
        self.assertEqual(0, result['attack_frames'])
        self.assertIsNone(result['logged_hz'])
        self.assertEqual(0, result['answer_age_ms']['n'])
        for key, value in [('Seq', 1), ('Seq', False), ('Time', 1), ('Time', float('nan'))]:
            bad = row(2)
            bad['frame'][key] = value
            with self.assertRaises(ValueError):
                self.measure(row(1), bad)
        with self.assertRaises(ValueError):
            self.measure(row(1), dict(row(2), session='other'))
        with self.assertRaises(ValueError):
            self.measure()
        with self.assertRaises(ValueError):
            self.measure(row(0))

    def test_receipt_at_frame_start_and_no_answer(self):
        no_answer = dict(row(3, 8), answer=None, ageMs=None)
        accepted = row(4, 8, 'Cast', 'cast', 8)
        accepted['frame']['Last']['At'] = 4
        result = self.measure(row(1), row(2, 8), no_answer, accepted)
        self.assertEqual(2000, result['first_response_ms']['median'])

    def test_fixed_recordings(self):
        for stamp in ('005135', '005953', '010309', '011514', '012241',
                      '013028', '013716', '014725', '221100'):
            self.measure(row(1), name=f'field-20261212-{stamp}.jsonl')
        result = archives(self.root)
        self.assertEqual(8, len(result))
        self.assertNotIn('field-20261212-221100.jsonl', result)


    def test_unexecuted_attempts_before_first_defense(self):
        r = self.measure(row(1),row(2,8),row(3,8,'Cast','held',8),
                         row(4,8,'Cast','stale',8),row(5,8,'Cast','held',9),
                         row(6,8,'Cast','held',8),row(7,8,'Heal','heal'),row(8,8,'Cast','held',8))
        self.assertEqual(r['before_response'],[dict(held=2,stale=1,response_ms=5125)])
        self.assertEqual(r['first_targeted_ms']['n'],0)
