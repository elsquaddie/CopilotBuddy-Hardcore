"""Rank observed local rotations. Nothing in this module executes a game action."""
from collections import Counter, defaultdict
from itertools import combinations
from statistics import mean
from math import dist

import a3_pairs

VALID = {'won', 'died', 'escaped'}
CONTROL = '0/0'
ARMS = ('control', 'separate', 'healing', 'separate+healing')


def progress(row):
    return 1 if row['status'] == 'won' else .5 if row.get('partial') else 0


def opportunity(left, right, grade):
    if {left['status'], right['status']} != {'won', 'escaped'}:
        return None
    escape, win = (left, right) if left['status'] == 'escaped' else (right, left)
    reasons = []
    if grade not in ('equal_observed', 'long_buff_time_only'):
        reasons.append('different_start')
    if escape['policy'] == win['policy']:
        reasons.append('same_policy')
    if not escape['withdrawal']:
        reasons.append('no_movement_evidence')
    if not all(r['applied'] and r['quality'] for r in (escape, win)):
        reasons.append('unverified_exposure_or_quality')
    return dict(exit=escape['key'], win=win['key'], grade=grade, supported=not reasons, reasons=reasons,
                change=[escape['policy'], win['policy']], exit_ms=escape['ms'], win_ms=win['ms'],
                net_mana=[escape['mana_used'], win['mana_used']], exit_kills=escape['kills'],
                verified_partial=bool(escape.get('partial')), kills_delta=win['kills'] - escape['kills'],
                min_hp_win=win['min_hp'], progress_delta=progress(win)-progress(escape))


def pair_rows(cases, starts):
    cohorts = defaultdict(list)
    for item in cases:
        s = starts[item['key']]
        cohorts[s['slot'], s['plan_seed']].append(item)
    for rows in cohorts.values():
        for a, b in combinations(sorted(rows, key=lambda r: r['key']), 2):
            left, right = starts[a['key']], starts[b['key']]
            diff = a3_pairs.differences(left, right)
            yield a, b, a3_pairs.classify(left, right, diff), diff


def transitions(pairs):
    for left, right, grade, _ in pairs:
        if grade == 'different' or left['policy'] == right['policy']:
            continue
        if right['policy'] == CONTROL:
            left, right = right, left
        if left['policy'] == CONTROL and left['role'] == right['role']:
            yield left, right


def hazard(row):
    if row.get('rooted_damage', 0) or row.get('broken', False):
        return 'control_exposure'
    if not row['quality'] or row['status'] not in VALID:
        return 'unresolved'
    if row['status'] == 'died' or row['min_hp'] <= .15:
        return 'danger'
    if row['extra'] or row['reaggro']:
        return 'additional_threat'
    return None


def paired_gains(rows):
    # Each initial plan votes once. Never cherry-pick among repeated candidates.
    unique = {}
    for left, right in rows:
        unique.setdefault(right['plan'], (left, right))
    delta, objective, gains = [], [], []
    for a, b in unique.values():
        if not all(r['quality'] and r['status'] in VALID for r in (a, b)):
            continue
        delta.append(int(b['status'] == 'won') - int(a['status'] == 'won'))
        objective.append(progress(b) - progress(a))
        if delta[-1] > 0 and b['applied']:
            gains.append(b)
    return len(unique), delta, gains, objective


def candidate(policy, rows, all_cases):
    n, delta, gains, objective = paired_gains(rows)
    areas = sorted({r['group'] for r in gains})
    all_risks = Counter(filter(None, (hazard(r) for r in all_cases if r['policy'] == policy)))
    reasons = sorted(all_risks)
    if len(areas) < 2:
        reasons.append('need_gains_in_two_independent_groups')
    if any(change < 0 for change in objective):
        reasons.append('lost_progress')
    if len(delta) != n:
        reasons.append('incomplete_pairs')
    partial = dict(objective_delta=sum(objective)) if delta != objective else {}
    return dict(policy=policy, pairs=n, resolved=len(delta), wins_delta=sum(delta), **partial,
                net_per_plan=mean(objective) if objective else None, winning_examples=[r['key'] for r in gains],
                winning_groups=areas, risks=all_risks, reasons=reasons)


def independence(old, new):
    required = {'hero', 'seed', 'zone', 'pair', 'point'}
    if any(not old.get(k) or not new.get(k) for k in required):
        return False
    for key in old.keys() & new.keys():
        if key != 'point' and not set(old[key]).isdisjoint(new[key]):
            return False
    return not any(a[0] == b[0] and dist(a[1:], b[1:]) <= 1500 for a in old['point'] for b in new['point'])


def ranking(pairs, cases):
    by_policy = defaultdict(list)
    for left, right in transitions(pairs):
        by_policy[right['policy']].append((left, right))
    policies = {r['policy'] for r in cases if r['policy'] != CONTROL and not r['policy'].startswith('A3/')}
    scores = [candidate(key, by_policy[key], cases) for key in sorted(policies)]
    scores.sort(key=lambda s: (s['net_per_plan'] if s['resolved'] else -2, s['resolved']), reverse=True)
    return scores


def select(pairs, cases=(), frozen=None):
    scores = ranking(pairs, cases)
    eligible = [s for s in scores if not s['reasons'] and (not frozen or s['policy'] == frozen)]
    report = dict(schema=1, scope='local_trial_only', status='abstain', install=False,
                  arm=None, variant=None, evidence=scores, reasons=['insufficient_safe_matched_repeats'])
    if not scores:
        report['reasons'] = ['no_b_assignments']
    if eligible:
        winner = eligible[0]['policy']
        arm, variant = map(int, winner.split('/'))
        report.update(arm=arm, variant=variant, reasons=[], rotation=ARMS[arm],
                      status='validated_for_replication' if frozen else 'trial_candidate')
    return report


def verified_exit(row):
    return row['quality'] and row['applied'] and row['status'] == 'escaped'


def partial_gains(pairs):
    """Record progress on one isolated target separately from a full opportunity."""
    for a, b, grade, _ in pairs:
        if grade not in ('equal_observed', 'long_buff_time_only') or a['policy'] == b['policy']:
            continue
        if not all(map(verified_exit, (a, b))):
            continue
        if b['kills'] == 0:
            a, b = b, a
        if a['withdrawal'] and a['kills'] == 0 and b.get('partial'):
            yield dict(exit=a['key'], partial=b['key'], grade=grade, change=[a['policy'], b['policy']],
                       progress_delta=.5, mana_delta=b['mana_used']-a['mana_used'], ms_delta=b['ms']-a['ms'])


def incomplete_pair(finding, a, b):
    """A quiet stop after one goal and a full repeat are not a withdrawal."""
    if finding['reasons'] != ['no_movement_evidence'] or not finding['verified_partial']:
        return False
    partial, win = (a, b) if a['key'] == finding['exit'] else (b, a)
    return not partial.get('resume') and bool(win.get('resume')) and win['kills'] == 2


def compare(cases, starts):
    pairs = list(pair_rows(cases, starts))
    grades, offers, rejects = Counter(), [], Counter()
    seen, incomplete = {}, []
    for a, b, grade, diff in pairs:
        grades[grade] += 1
        rejects.update(diff)
        finding = opportunity(a, b, grade)
        if finding:
            offers.append(finding)
            if incomplete_pair(finding, a, b):
                incomplete.append(finding)
            if finding['supported']:
                seen.setdefault(finding['exit'], finding)
    counts = Counter()
    for a, b, grade, _ in pairs:
        if grade != 'different':
            counts[a['policy'], b['policy'], a['status'], b['status']] += 1
    return pairs, dict(grades=grades, discrepancies=rejects, unique_exits=len(seen),
                       partial_gains=list(partial_gains(pairs)), unfinished_pairs=incomplete,
                       objective_gap=sum(r['progress_delta'] for r in seen.values()),
                       exit_ms=sum(r['exit_ms'] for r in seen.values()),
                       mana_used=sum(r['net_mana'][0] for r in seen.values()),
                       alternatives=offers, resolved_comparisons=[[*k, n] for k, n in counts.items()],
                       suspicion_only=[r['key'] for r in cases if r['signal'] and r['key'] not in seen])
