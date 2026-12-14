"""Offline regression tests for B5 XP and simulated time accounting."""
import json
from pathlib import Path
import tempfile
import unittest

import b5_progress as progress


def encounter():
    def event(name, **fields):
        return dict(dict(event=name, id=1, guid=9, target_guid=9, hostiles=1,
                         before=800, after=100, level=16, world=1000), **fields)

    row = dict(run='run', encounter_id=1, player_guid=9, quality={'issues': []},
               evidence={'exact_kill_guids': [42]}, outcome=dict(status='escaped', elapsed_game_ms=4000))
    events = [event('mass_begin', target_guid=42),
              event('b5_assignment', before=0, after=3, hostiles=16, target_guid=42),
              event('b5_xp_start'),
              event('a3_assignment', before=2), event('a3_contact_request', after=2000),
              event('mass_kill', id=99, before=15, target_guid=42),
              event('b5_xp_kill', before=110, after=15, target_guid=42),
              event('b5_xp_end', world=1006),
              event('b5_game_time', before=800, after=4000, hostiles=0, world=1006),
              event('mass_end', before=3, after=4000, world=1006)]
    return row, events


class Progress(unittest.TestCase):
    def test_closed_partial_kill(self):
        row, events = encounter()
        with tempfile.TemporaryDirectory() as base:
            folder = Path(base) / 'run'
            folder.mkdir()
            for name, data in [('events', events), ('mass_encounters', [row]), ('mass_open', [])]:
                (folder / f'{name}.jsonl').write_text(''.join(json.dumps(e) + '\n' for e in data))
            (folder / 'mass_run.json').write_text('{"run":"run"}')
            (folder / 'summary.md').write_text('Процесс мира завершён.', encoding='utf-8')
            result = progress.report(folder)
            data = result['by_level_variant']['16']['0']
            self.assertEqual(data['outcomes'], {'escaped': 1})
            self.assertEqual(data['kills_per_game_hour'], 600)
            self.assertEqual(data['estimated_xp_per_game_hour'], 66000)
            self.assertEqual(data['actual_xp_per_game_hour'], 0)
            self.assertEqual(data['xp_locked'], 1)

    def test_actual_gain_and_level_boundary(self):
        row, events = encounter()
        start, end = events[2], events[7]
        start['hostiles'] = end['hostiles'] = 0
        end['after'] = 181
        self.assertEqual(progress.case(row, events)['actual_xp'], 81)
        end.update(level=17, after=3)
        self.assertEqual(progress.gained(start, end), 703)
        end.update(level=18)
        self.assertIsNone(progress.gained(start, end))

    def test_aggregate_by_player_time_and_unknowns(self):
        row = progress.case(*encounter())
        other = dict(row, game_ms=12000, kills=0, estimated_xp=0)
        self.assertEqual(progress.stats([row, other])['kills_per_game_hour'], 200)
        self.assertIsNone(progress.stats([dict(row, game_ms=0)])['kills_per_game_hour'])
        item, events = encounter()
        events[6]['hostiles'] = 0
        missing = progress.case(item, events)
        data = progress.stats([row, missing])
        self.assertEqual(data['estimated_xp_unknown'], 1)
        self.assertIsNone(data['estimated_xp_per_game_hour'])
        self.assertEqual(data['kills'], 2)

    def test_clock_versions_prepare_and_last_tick(self):
        row, events = encounter()
        events[8].update(hostiles=2, before=6060)
        case = progress.case(row, events)
        self.assertEqual(case['game_ms'], 6000)
        self.assertEqual(case['clock_ms'], 6060)
        events[8].update(before=9040)
        with self.assertRaises(ValueError):
            progress.case(row, events)
        events[8].update(hostiles=0)
        events.pop(4)
        with self.assertRaises(ValueError):
            progress.case(row, events)
        events[3]['before'] = 0
        events[6]['world'] = 1005
        self.assertEqual(progress.case(row, events)['game_ms'], 4000)

    def test_reject_wrong_identity_missing_kill_and_wrong_clock(self):
        for index, fields in [(1, dict(hostiles=8)), (6, dict(target_guid=75)), (2, dict(id=11)),
                              (7, dict(world=1008)), (9, dict(before=1))]:
            row, events = encounter()
            events[index].update(fields)
            with self.subTest(index=index), self.assertRaises(ValueError):
                progress.case(row, events)
        row, events = encounter()
        events.pop(6)
        with self.assertRaises(ValueError):
            progress.case(row, events)


if __name__ == '__main__':
    unittest.main()
