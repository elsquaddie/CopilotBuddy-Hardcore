"""Focused regressions for A3 observation matching and treatment accounting."""
from copy import deepcopy
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

import a3_pairs as audit
import a3_positions


class Pairs(unittest.TestCase):
    def setUp(self):
        self.row = dict.fromkeys(audit.field_match.FIELDS, 0)
        self.row.update(serial=101, arm=1, guid=7, build='balance', items=[], abilities=[],
                        auras=[[1126, 0, 130000, 1800000, 1, 0, 7]], event='start',
                        context_v1=[0] * 15, native_rng='uncontrolled')
        self.other = deepcopy(self.row)
        self.other.update(serial=102, arm=2)

    def grade(self):
        diff = audit.differences(self.row, self.other)
        return audit.classify(self.row, self.other, diff)

    def test_elapsed_duration_does_not_create_an_exact_match(self):
        self.assertEqual(self.grade(), 'equal_observed')
        self.other['auras'][0][2] = 100000
        self.assertEqual(self.grade(), 'long_buff_time_only')
        self.other['auras'][0][2] = 99999
        self.assertEqual(self.grade(), 'different')

    def test_not_arbitrary_durations(self):
        for spell, source in [(774, 0), (1126, 12)]:
            self.row['auras'][0][:3] = [spell, source, 160000]
            self.other['auras'][0][:3] = [spell, source, 150000]
            self.assertEqual(self.grade(), 'different')

    def test_reject_mismatches(self):
        for key in ('guid', 'items', 'abilities', 'patrols', 'combat_state', 'opponents', 'mismatch', 'position',
                    'resources', 'plan_seed', 'preparation', 'stats', 'form', 'target_state'):
            with self.subTest(key=key):
                self.other = deepcopy(self.row)
                self.other[key] = [[0, 1]] if key in ('items', 'abilities') else 1
                self.assertEqual(self.grade(), 'different')
        self.other = deepcopy(self.row)
        del self.other['context_v1']
        self.assertEqual(self.grade(), 'different')

    def test_assignment_does_not_imply_exposure(self):
        trials = {101: dict(serial=101, arm='legacy_usual', outcome='won', critical=0),
                  102: dict(serial=102, arm='legacy_stand', outcome='escaped', critical=1)}
        result = audit.contrast(self.row, self.other, trials)
        self.assertTrue(result['eligible_assignment'])
        self.assertFalse(result['exposed_assignment'])
        trials[101]['critical'] = 1
        self.assertTrue(audit.contrast(self.row, self.other, trials)['exposed_assignment'])
        trials[102]['outcome'] = 'interrupted'
        self.assertFalse(audit.contrast(self.row, self.other, trials)['eligible_assignment'])

    def test_no_substitution_after_refusal(self):
        trials = {101: dict(serial=101, arm='standard', outcome='won', confirmed=[]),
                  102: dict(serial=102, arm='split_rejuvenation', outcome='won', confirmed=[774], roots=0)}
        self.assertFalse(audit.contrast(self.row, self.other, trials)['exposed_assignment'])
        trials[102]['roots'] = 1
        self.assertTrue(audit.contrast(self.row, self.other, trials)['exposed_assignment'])
        trials[102]['arm'] = 'both'
        self.assertFalse(audit.contrast(self.row, self.other, trials)['exposed_assignment'])
        trials[102]['arm'] = 'archive_active_control'
        self.assertFalse(audit.contrast(self.row, self.other, trials)['eligible_assignment'])

    def test_cohort_control_is_unique_and_independent_of_result(self):
        control = dict(slot=1, cohort=0, arm=2)
        other = dict(control, arm=1)
        group = audit.a3_evidence.same_cohort
        self.assertEqual(list(group([other, control], [other, dict(other, slot=2)])), [(control, other)])
        with self.assertRaises(ValueError):
            list(group([control, control], [other]))

    def test_different_observed_states_never_count(self):
        left = dict(serial=101, arm='standard', outcome='won', confirmed=[])
        right = dict(serial=102, arm='split', outcome='won', confirmed=[], roots=1)
        match = audit.a3_evidence.contrast(left, right, ['items'], 'different')
        self.assertFalse(match['eligible_assignment'])
        self.assertFalse(match['exposed_assignment'])

    def test_treatment_is_not_a_successful_heal(self):
        assignment = dict(event='a3_assignment', before=2, hostiles=1, form=0, hp=120, mana=300)
        self.assertEqual(audit.assignment(self.row, [assignment]), 'rejuvenation')
        with self.assertRaises(ValueError):
            audit.assignment(self.other, [assignment])
        with self.assertRaises(ValueError):
            audit.assignment(self.row, [assignment, assignment])
        data = [assignment, dict(assignment, event='a3_hot_confirmed', before=774),
                dict(assignment, event='a3_contact_request', after=500, mana=260),
                dict(assignment, event='a3_hot_tick', hostiles=0, after=3000)]
        self.assertIsNone(audit.evidence(data)['first_useful_ms'])
        data.append(dict(assignment, event='a3_hot_tick', hostiles=17, after=6000))
        data.append(dict(assignment, event='mass_end', form=1, hp=0, mana=0))
        proof = audit.evidence(data)
        self.assertEqual((proof['minimum_mana'], proof['forms']), (260, [0]))
        self.assertEqual((proof['first_useful_ms'], proof['effective_hp'], proof['mana_spent']), (6000, 17, 40))

    def test_control_window_never_spans_reapplication_or_focus_change(self):
        def frame(ms, hp, rooted=True, near=False, victim='second'):
            add = dict(id='first', counter=9, planned=True, hp=50, root=rooted, in_reach=near)
            other = dict(id='second', planned=True, counter=10, hp=hp)
            return dict(ms=ms, enemies=[add, other], victim=victim)
        rows = [frame(100, 80), frame(200, 70, near=True), frame(300, 65), frame(400, 60),
                frame(500, 55, victim=None), frame(600, 50, rooted=False), frame(700, 40), frame(800, 20)]
        proof = a3_positions.proof(rows, (9, 200, 12000))
        self.assertEqual(proof['other_hp_drops'], [[300, 400, 5]])
        self.assertEqual((proof['first_free'], proof['last_root']), (300, 500))

        self.assertEqual(proof['root_frames'], 4)
        self.assertEqual(proof['outside_frames'], 3)
        self.assertEqual(proof['other_victim_frames'], 2)
        self.assertEqual(a3_positions.proof(rows, (9, 200, 400))['root_frames'], 2)
        echo = [frame(0, 20), frame(0, 10), frame(40, 20), frame(80, 10, near=True)]
        self.assertEqual(a3_positions.proof(echo, (9, 0, 1000))['other_hp_drops'], [])
        echo[0]['enemies'][0]['planned'] = False
        self.assertEqual(a3_positions.proof(echo, (9, 0, 1000))['root_frames'], 0)

    def test_early_release_needs_live_same_enemy(self):
        unit = dict(id='a', counter=3, planned=True, hp=50, root=True, in_reach=False)
        begin = dict(ms=400, enemies=[unit], victim=None)
        def observed(ms=800, event='frame', **overrides):
            end = dict(ms=ms, event=event, enemies=[dict(unit, **overrides)], victim=None)
            return a3_positions.proof([begin, dict(begin, ms=500), dict(begin, ms=600), end], (3,400,2000))['released_early_ms']
        self.assertEqual(observed(1499, root=False),1499)
        self.assertIsNone(observed(1500, root=False))
        self.assertIsNone(observed(event='end', root=False))
        self.assertIsNone(observed(id='b',root=False))
        self.assertIsNone(observed(hp=0, root=False))
        self.assertIsNone(observed())

    def test_preparation_is_not_part_of_the_combat_clock(self):
        root = dict(event='a3_root_confirmed', target_guid=9, after=2550, hostiles=15000)
        prep = dict(event='a3_contact_request', after=1020)
        self.assertIsNone(a3_positions.root_window([prep]))
        self.assertEqual(a3_positions.root_window([root]), (9, 2550, 17550))
        self.assertEqual(a3_positions.root_window([prep, root]), (9, 1530, 16530))
        with TemporaryDirectory() as folder:
            trace = Path(folder) / 'trace-1.jsonl'
            frames = [dict(encounter_id=str(i), ms=1700, enemies=[]) for i in (10,11)]
            trace.write_text(''.join(json.dumps(f)+'\n' for f in frames))
            windows = a3_positions.analyze(Path(folder), {10: [prep, root], 11: [prep]})
            self.assertEqual(list(windows), [10])
            self.assertEqual(windows[10]['start_ms'], 1530)
            self.assertIsNone(windows[10]['first_free'])

    def test_target_identity_is_scoped_to_episode(self):
        enemy = dict(id='a', entry=4, moving=False, combat=False, victim=None, casting_ms=None, rank_spell_id=None)
        start = dict(event='start', encounter_id='101', player_guid='7', enemies=[enemy],
                     selected='a', victim=None, moving=False)
        other = dict(start, enemies=[dict(enemy, id='b')], selected='b')
        self.assertEqual(audit.target_state(start), audit.target_state(other))
        self.assertNotEqual(audit.target_state(start), audit.target_state(dict(other, selected=None)))
        with TemporaryDirectory() as root:
            log = Path(root) / 'trace-1.jsonl'
            log.write_text(json.dumps(start) + '\n')
            self.assertTrue(audit.attach_targets(Path(root), [self.row]))
            with self.assertRaises(ValueError):
                audit.attach_targets(Path(root), [self.other])
            log.write_text(json.dumps(dict(start, player_guid='8')) + '\n')
            with self.assertRaises(ValueError):
                audit.attach_targets(Path(root), [self.row])
            log.write_text((json.dumps(start) + '\n') * 2)
            with self.assertRaises(ValueError):
                audit.attach_targets(Path(root), [self.row])

    def test_cross_encounter_contamination(self):
        start = dict(event='mass_begin', id=101, guid=7)
        with TemporaryDirectory() as root:
            for wrong in [start, dict(start, event='mass_end', id=102), dict(start, event='a3_hot_tick', guid=8)]:
                (Path(root) / 'events.jsonl').write_text(json.dumps(start) + '\n' + json.dumps(wrong) + '\n')
                with self.assertRaises(ValueError):
                    audit.episodes(Path(root))


if __name__ == '__main__':
    unittest.main()
