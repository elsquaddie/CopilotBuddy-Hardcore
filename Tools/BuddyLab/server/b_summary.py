"""Local outcome, progress and safety accounting for B rotations."""
from collections import Counter, defaultdict
from statistics import median

from b_select import VALID, progress


def stats(rows):
    status = Counter(r['status'] for r in rows)
    total = sum(r['ms'] for r in rows)
    success = status['won'] + status['escaped']
    observed = success + status['died']
    events, choices = Counter(), Counter()
    for row in rows:
        events.update(row['events'])
        choices.update(row['choices'])
    return dict(n=len(rows), outcomes=status, survived=success, resolved=observed,
                observed_survival=success/observed if observed else None, unresolved=len(rows) - observed,
                resume=Counter(r['resume'] for r in rows if r['resume']),
                partial_escapes=sum(r['partial'] for r in rows),
                escapes_with_kills=sum(r['status'] == 'escaped' and r['kills'] > 0 for r in rows),
                objectives_per_100=100*sum(progress(r) for r in rows)/len(rows),
                progress_per_100=100*status['won']/len(rows),
                wins_per_combat_hour=status['won']*3600000/total if total else None,
                min_hp_median=median(r['min_hp'] for r in rows),
                mana_used_median=median(r['mana_used'] for r in rows), ms_median=median(r['ms'] for r in rows),
                near_death=sum(0 < r['min_hp'] <= .15 for r in rows),
                detected=Counter({key: sum(bool(r[key]) for r in rows) for key in
                                   ('extra', 'withdrawal', 'reaggro', 'rooted_damage', 'applied')}),
                totals={key: sum(r[key] for r in rows) for key in
                        ('kills', 'ms', 'mana_used', 'potion', 'bandage', 'useful_hot', 'rooted_intervals',
                         'rooted_damage', 'effective_self', 'attributed', 'raw_heal')},
                events=events, choices=choices, quest_return=None)


def slices(cases):
    groups = defaultdict(list)
    for row in cases:
        groups['all'].append(row)
        groups['policy/' + row['policy']].append(row)
        for tag in row['tags']:
            groups['slice/' + tag].append(row)
            groups['slice/' + tag + '/' + row['policy']].append(row)
    report = {name: stats(rows) for name, rows in groups.items()}
    for tag in ('equal', 'elite', 'caster', 'pair', 'triple', 'reinforcement', 'low_mana', 'immune', 'no_exit'):
        report.setdefault('slice/' + tag, dict(n=0))
    return report


def changes(cases, opportunities):
    """Trial hypotheses, never policy rewrites. Keep contradicting examples visible."""
    lookup = {r['key']: r for r in cases}
    grouped = defaultdict(list)
    for example in opportunities:
        if example['supported']:
            before, after = example['change']
            grouped[before, after].append(example)
    result = []
    for (before, after), rows in grouped.items():
        ids = {r['exit'] for r in rows}
        contrasting = grouped.get((after, before), [])
        result.append(dict(change=[before, after], n_exits=len(ids),
                           exits=sorted(ids), win_examples=[r['win'] for r in rows],
                           groups=sorted({lookup[i]['group'] for i in ids}),
                           opposite=[r['exit'] for r in contrasting],
                           objective_gap=sum(1-progress(lookup[i]) for i in ids),
                           cost_ms=sum(lookup[i]['ms'] for i in ids),
                           net_mana=sum(lookup[i]['mana_used'] for i in ids),
                           risks=Counter(r['status'] for r in cases if r['policy'] == after and
                                         r['status'] not in VALID - {'died'})))
    return result


def probes(rows):
    """Suggest checks from independent symptoms, never execute or infer efficacy."""
    programs = {
        'pressure_after_control': ('1/0', '3/1', 'Repeat with identical starting mana and compare probe to early withdrawal.'),
        'early_withdrawal': ('3/1', '3/2', 'Compare 3.0 vs 5.0 s probe and 3.5 vs 5.5 s finish under reserve guards.'),
        'healing_cost': ('2/0', '0/0', 'Compare a reserved pre-pull heal with no preparation. Track first useful tick.'),
        'lost_control': ('3/2', '1/0', 'Recheck separation and hold a single target before extending pressure.'),
    }
    examples = defaultdict(list)
    for r in rows:
        for trigger in triggers(r):
            examples[trigger].append(r['key'])
    return {k: dict(compare=programs[k][:2], reason=programs[k][2], triggers=v, efficacy=None)
            for k, v in examples.items()}


def triggers(row):
    if row['signal']:
        yield 'early_withdrawal'
    if row['broken'] or row['rooted_damage']:
        yield 'lost_control'
    if row['prep_ms'] and not row['useful_hot'] and row['mana_used'] > 0:
        yield 'healing_cost'
    if row['choices'].get(5) and row['status'] == 'escaped':
        yield 'pressure_after_control'
