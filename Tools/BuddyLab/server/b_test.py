"""Regression cases for paired opportunities and no automatic promotion."""
import unittest
import json
import tempfile
from pathlib import Path
from b_compare import validate, require_closed
from b_select import opportunity, select, independence, partial_gains
from b_models import risk_set
from b_review import withdrawal, track_opponent
from b_trials import assignment, after_control, first_extra, treatment, partial_pair, resumption
from a4_data import Sample


class FinalExport(unittest.TestCase):
    def test_reject_live_incomplete_or_mismatched_archive(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            for name, pending, final in [('other', '', True), (folder.name, '{}', True),
                                         (folder.name, '', False), (folder.name, '', True)]:
                (folder / 'mass_run.json').write_text(json.dumps(dict(run=name)))
                (folder / 'mass_open.jsonl').write_text(pending)
                text = 'Процесс мира завершён. Снимок' if final else 'Мир запущен.'
                (folder / 'summary.md').write_text(text, encoding='utf-8')
                if name == folder.name and not pending and final:
                    require_closed(folder)
                else:
                    with self.assertRaises(ValueError):
                        require_closed(folder)



def row(key, policy, outcome, **values):
    base = dict(key=key, policy=policy, status=outcome, applied=True, withdrawal=True,
                ms=10000, mana_used=40, kills=int(outcome == 'won'), min_hp=.8, extra=False,
                group='1', plan=key, role=2, reaggro=False, quality=True)
    return dict(base, **values)


class Gates(unittest.TestCase):
    def test_only_actual_comparable_repeats(self):
        left = row('1', '0/0', 'escaped')
        right = row('2', '1/1', 'won')
        self.assertEqual(opportunity(left, right, 'equal_observed')['grade'], 'equal_observed')
        self.assertEqual(opportunity(right, left, 'long_buff_time_only')['exit'], '1')
        self.assertFalse(opportunity(left, right, 'different')['supported'])
        self.assertFalse(opportunity(left, dict(right, applied=False), 'equal_observed')['supported'])
        self.assertIsNone(opportunity(left, dict(right, status='died'), 'equal_observed'))
        self.assertFalse(opportunity(dict(left, withdrawal=False), right, 'equal_observed')['supported'])

    def test_no_promotion_from_signal_or_failure(self):
        self.assertEqual(select([])['status'], 'abstain')
        self.assertFalse(select([])['install'])

    def test_reject_one_death_or_repeated_plan(self):
        pairs = []
        cases = []
        for i in ('a','b'):
            base = row(i, '0/0', 'escaped', group=i, plan=i)
            new = row(i + 't', '1/2', 'won', group=i, plan=i)
            pairs.append((base, new, 'equal_observed', []))
            cases.extend([base,new])
        self.assertEqual(select(pairs, cases)['status'], 'trial_candidate')
        self.assertEqual(select(pairs, cases, '1/2')['status'], 'validated_for_replication')
        self.assertEqual(select(pairs[:1] * 4, cases)['status'], 'abstain')
        self.assertEqual(select(pairs, cases, '2/2')['status'], 'abstain')
        loss = (row('lost','0/0','won'), row('lost2','1/2','escaped'), 'equal_observed', [])
        self.assertEqual(select(pairs+[loss], cases+list(loss[:2]))['status'], 'abstain')
        self.assertEqual(select(pairs, cases + [row('risk', '1/2', 'died')])['status'], 'abstain')

    def test_time_or_control_cannot_hide_risk(self):
        base = [row(x, '0/0', 'escaped', group=x) for x in ('a','b')]
        new = [row(x, '3/2', 'won', group=x) for x in ('a','b')]
        cases = base + new
        pairs = [(b, n, 'equal_observed', []) for b,n in zip(base,new)]
        for cause in (dict(min_hp=.15), dict(extra=True), dict(quality=False), dict(rooted_damage=1),
                      dict(status='no_separation'), dict(reaggro=True), dict(broken=True)):
            self.assertFalse(select(pairs, cases + [dict(new[0], **cause)])['arm'])

    def test_aggro_and_damage_boundaries(self):
        example = Sample('x', 'a', (1, 2), 'control', 'pair', 'escaped', (False, False), [])
        cases = {'x': dict(extra_ms=3000, critical_ms=500, extra=True)}
        self.assertEqual(risk_set('start', [example], cases)[0].target, 'extra_attacker')
        self.assertEqual(risk_set('fight_3s', [example], cases), [])
        self.assertEqual(risk_set('critical_3s', [example], cases), [])
        def sample(k,t,damage):
            return dict(ms=t, enemies=[dict(id=k,root=1,hp=1,damage=damage,attacking=1,planned=0)])
        frames = [sample('a',100,2),sample('a',200,8),sample('b',300,10)]
        self.assertEqual(first_extra([dict(event='b_extra', after=70)], frames, 'escaped'),70)
        self.assertEqual(after_control(frames), (1,6))

    def test_healing_needs_a_linked_gain(self):
        effect = dict(event='b2_first_useful',before=774,hostiles=4)
        prep = dict(event='a3_hot_confirmed',before=774)
        self.assertFalse(treatment([effect]))
        self.assertFalse(treatment([prep,dict(prep,event='a3_hot_lost'),effect]))
        self.assertTrue(treatment([prep,effect]))
        self.assertFalse(treatment([dict(event='b2_heal_request', id=778),effect]))
        self.assertTrue(treatment([dict(event='b2_heal_request', id=774),effect]))

    def test_partial_pair_needs_escape_and_verified_exact_target(self):
        event = dict(event='b1_single_verified',id=8,target_guid=25,hostiles=26)
        proof = dict(initial_opponent_guids=[26,25],exact_kill_guids=[25],planned_opponents=2)
        self.assertTrue(partial_pair('escaped', proof, [event]))
        for status in ('died','won','no_separation'):
            self.assertFalse(partial_pair(status, proof, [event]))
        self.assertFalse(partial_pair('escaped', proof, []))
        self.assertFalse(partial_pair('escaped', proof, [dict(event,target_guid=26)]))
        self.assertFalse(partial_pair('escaped', dict(proof,exact_kill_guids=[26]), [event]))

    def test_sleep_requires_effect_not_melee_gap(self):
        from b_trials import effective_control
        from collections import Counter
        effect = dict(effect='sleep', samples=3, outside_ms=None, area_or_maul=[],
                      damage=Counter(total=0, decrease_inside=1))
        self.assertTrue(effective_control(effect))
        self.assertFalse(effective_control(dict(effect,samples=1)))
        self.assertTrue(effective_control(dict(effect,samples=2)))
        self.assertFalse(effective_control(dict(effect,damage=Counter(total=0,decrease_inside=0))))
        self.assertFalse(effective_control(dict(effect,effect='root')))
        self.assertFalse(effective_control(dict(effect,damage=Counter(total=1,decrease_inside=30))))
        self.assertFalse(effective_control(dict(effect,damage=Counter(total=0))))
        self.assertFalse(effective_control(dict(effect,area_or_maul=[779])))
        self.assertTrue(effective_control(dict(effect,effect='root',outside_ms=300)))

    def test_incomplete_goal_separate_from_retreat(self):
        from b_select import incomplete_pair
        a = row('1','2/0','escaped',kills=1,partial=True,withdrawal=False)
        b = row('2','3/2','won',kills=2,resume='sent')
        finding = opportunity(a,b,'long_buff_time_only')
        self.assertFalse(finding['supported'])
        self.assertTrue(incomplete_pair(finding,a,b))
        self.assertTrue(incomplete_pair(finding,b,a))
        self.assertFalse(incomplete_pair(finding,a,dict(b,kills=1)))
        self.assertFalse(incomplete_pair(finding,a,dict(b,kills=3)))
        self.assertFalse(incomplete_pair(finding,dict(a,resume='sent'),b))
        self.assertFalse(incomplete_pair(finding,a,dict(b,resume=None)))
        self.assertFalse(incomplete_pair(opportunity(a,b,'different'),a,b))
        self.assertFalse(incomplete_pair(opportunity(dict(a,partial=False),b,'equal_observed'),a,b))

    def test_partial_progress_does_not_substitute_for_win(self):
        a = row('1','0/0','escaped',partial=True,kills=1)
        b = row('2','1/0','won',kills=2)
        self.assertEqual(opportunity(a,b,'equal_observed')['progress_delta'],.5)
        c = row('3','1/0','escaped')
        report = select([(a,c,'equal_observed',[])],[a,c])['evidence'][0]
        self.assertEqual(report['wins_delta'],0)
        self.assertEqual(report['objective_delta'],-.5)
        self.assertIn('lost_progress',report['reasons'])
        for alternative in (b,dict(c,partial=True)):
            checked = select([(a,alternative,'equal_observed',[])],[a,alternative])['evidence'][0]
            self.assertNotIn('lost_progress',checked['reasons'])

    def test_partial_gains_are_separate(self):
        base = row('1','0/0','escaped')
        half = row('2','2/0','escaped',partial=True,withdrawal=False,kills=1)
        pairs = [(base,half,'equal_observed',[]),(half,base,'different',[]),
                 (dict(base,withdrawal=False),half,'equal_observed',[])]
        got = list(partial_gains(pairs))
        self.assertEqual([(r['exit'],r['partial']) for r in got],[('1','2')])
        self.assertIsNone(opportunity(base,half,'equal_observed'))

    def test_resume_requires_exact_second_target(self):
        proof = dict(initial_opponent_guids=[25,26],exact_kill_guids=[25,26],planned_opponents=2)
        one = dict(event='b1_single_verified',id=8,target_guid=25,hostiles=26)
        sent = dict(event='b3_resume_sent',id=8,target_guid=26)
        seen = dict(sent,event='b3_resume_confirmed')
        self.assertEqual(resumption('won',proof,[one,sent,seen]),'won_pair')
        self.assertEqual(resumption('escaped',dict(proof,exact_kill_guids=[25]),[one,sent,seen]),'contact')
        self.assertEqual(resumption('won',proof,[one,sent,dict(seen,target_guid=25)]),'sent')
        self.assertEqual(resumption('won',proof,[one,sent]),'sent')
        self.assertEqual(resumption('won',proof,[one,seen]),None)
        self.assertEqual(resumption('won',proof,[one,sent,dict(seen,id=9)]),'sent')

    def test_trace_second_target_only(self):
        r = dict(sent_ms=110,target=25,contact_ms=None,damage_before=0,damage_after=0)
        def frame(ms, uid, damage, attacking=True):
            return dict(ms=ms,enemies=[dict(counter=uid,planned=True,attacking=attacking,damage=damage)])
        for f in [frame(60,25,3),frame(140,24,80),frame(170,25,3,False),frame(210,25,9),frame(250,25,10)]:
            track_opponent(r,f)
        self.assertEqual((r['contact_ms'],r['damage_after']),(100,7))

    def test_trial_identity(self):
        e = dict(event='b_assignment', before=3, after=2, id=4)
        case = dict(serial=4,confirmed=[])
        self.assertEqual(assignment([e], case), ('3/2', False))
        with self.assertRaises(ValueError):
            assignment([dict(e, id=5)],case)
        with self.assertRaises(ValueError):
            assignment([e,e],case)

    def test_frozen_trial(self):
        old = dict(point=[[1,0,0]],hero=[1],seed=[1],pair=['x'],zone=[1])
        new = dict(point=[[1,2000,0]],hero=[2],seed=[2],pair=['y'],zone=[2])
        frozen = dict(schema=1,status='trial_candidate',install=False,scope='local_trial_only',
                      sources=['01'], arm=3,variant=1,keys=old)
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)/'frozen.json'
            path.write_text(json.dumps(frozen))
            self.assertEqual(validate(path, new, '02'),'3/1')
            with self.assertRaises(ValueError):
                validate(path, old, '02')
            with self.assertRaises(ValueError):
                validate(path, new, '01')
            path.write_text(json.dumps(dict(frozen,install=True)))
            with self.assertRaises(ValueError):
                validate(path, new, '02')

    def test_early_signal_requires_undamaged_hero(self):
        f = dict(ms=3000,hp=100,max_hp=100,mana=60,max_mana=100,
                 enemies=[dict(damage=0,casting_ms=None,attacking=1)])
        self.assertTrue(withdrawal(f,False)['early'])
        self.assertFalse(withdrawal(f,True)['early'])
        self.assertFalse(withdrawal(dict(f,ms=3001),False)['early'])
        self.assertFalse(withdrawal(dict(f,hp=99),False)['early'])
        self.assertFalse(withdrawal(dict(f,mana=59),False)['reserve'])

    def test_independent_holdout(self):
        keys = dict(point=[[1,0,0]], hero=[1], zone=[2], seed=[3], pair=['x'])
        self.assertFalse(independence(keys, dict(point=[[1,2000,0]],hero=[2], zone=[1], seed=[4], pair=['x'])))
        self.assertTrue(independence(keys, dict(point=[[1,2000,0]],hero=[2], zone=[1], seed=[4], pair=['y'])))


if __name__ == '__main__':
    unittest.main()
