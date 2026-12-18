"""Audit A3 assignments without rewriting a training archive.

An assignment is intention to treat. A command, an aura, physical separation
and useful healing are distinct observations. Native combat RNG is never seeded
by the catalog seed. This tool never treats uncontrolled RNG as an exact pair.
"""
import argparse
from collections import Counter, defaultdict
from hashlib import sha256
import json
from math import dist
from pathlib import Path
from statistics import median

import field_match
import a3_evidence
import a3_positions
from mass_report import ARMS, COMPOSITIONS, OUTCOMES

PLANS = ('standard', 'split', 'rejuvenation', 'regrowth', 'both', 'split_rejuvenation', 'legacy')
# Known Mark of the Wild and Thorns ranks. Their duration must exceed the
# 90 s combat cap + 8 s preparation, with 2 s extra for update quantization.
LONG_BUFFS = {1126, 5232, 6756, 5234, 467, 782, 1075}
BANDAGES = {1251, 2581, 3530, 3531, 6450, 6451, 8544}
TOUCH = {5185, 5186, 5187, 5188, 5189, 6778}


def normalized_aura(aura):
    spell, source, time, *rest = aura
    if not source and time >= 100_000 and spell in LONG_BUFFS:
        time = 'long'
    return [spell, source, time, *rest]


def comparable_auras(left, right):
    def normalized(row):
        return [normalized_aura(a) for a in row['auras']]
    return normalized(left) == normalized(right)


def differences(left, right):
    diff = field_match.compare(left, right)['differences']
    if left['guid'] != right['guid']:
        diff.append('hero')
    if left.get('target_state') != right.get('target_state'):
        diff.append('target_state')
    if any(row.get('mismatch') or not row.get('build') or 'context_v1' not in row for row in (left, right)):
        diff.append('missing_or_rejected')
    return diff


def classify(left, right, diff):
    if not diff:
        return 'equal_observed'
    if diff == ['auras'] and comparable_auras(left, right):
        return 'long_buff_time_only'
    return 'different'


def target_state(row):
    # Use slot within the formation, not the freshly allocated summon GUID.
    labels = {enemy['id']: index for index, enemy in enumerate(row['enemies'])}

    def target(guid):
        return labels.get(guid, guid)

    return (target(row['selected']), target(row['victim']), row['moving'],
            [(e['entry'], e['moving'], e['combat'], target(e['victim']), e['casting_ms'], e['rank_spell_id'])
             for e in row['enemies']])


def recorded_starts(files):
    for path in files:
        with path.open('rb') as stream:
            for line in stream:
                if b'"start"' not in line:
                    continue
                row = json.loads(line)
                if row['event'] == 'start':
                    yield row


def attach_targets(folder, starts):
    files = list(folder.glob('trace-*.jsonl'))
    if not files:
        return False
    index = {row['serial']: row for row in starts}
    seen = set()
    for trace in recorded_starts(files):
        serial = int(trace['encounter_id'])
        if serial in seen or serial not in index or int(trace['player_guid']) != index[serial]['guid']:
            raise ValueError(f'Wrong or duplicate trace {serial}')
        seen.add(serial)
        index[serial]['target_state'] = target_state(trace)
    if seen != index.keys():
        raise ValueError('Start traces and snapshots disagree')
    return True


def accept_event(active, seen, event):
    name, key, guid = event['event'], event['id'], event['guid']
    if name == 'mass_begin':
        if key in seen or guid in active:
            raise ValueError(f'Duplicate or overlapping start {key}')
        active[guid] = key
        seen.add(key)
    serial = active.get(guid)
    if name.startswith('a3_') and serial != key:
        raise ValueError(f'Unbound trial event {key}')
    if name == 'mass_end':
        if key != serial:
            raise ValueError(f'Unbound terminal event {key}')
        del active[guid]
    return serial


def active_stream(folder):
    active = {}
    seen = set()
    with (folder / 'events.jsonl').open('rb') as stream:
        for line in stream:
            event = json.loads(line)
            serial = accept_event(active, seen, event)
            if serial is not None:
                yield serial, event


def episodes(folder):
    result = defaultdict(list)
    for key, event in active_stream(folder):
        result[key].append(event)
    return result


def assignment(row, events):
    stamps = [e for e in events if e['event'] == 'a3_assignment']
    if len(stamps) > 1:
        raise ValueError(f"Repeated assignment {row['serial']}")
    if not stamps:
        return 'archive_' + ARMS[row['arm']]
    stamp = stamps[0]
    if stamp.get('hostiles') != row['arm']:
        raise ValueError(f"Assignment arm disagrees with start {row['serial']}")
    name = PLANS[stamp['before']]
    return 'legacy_' + ARMS[row['arm']] if name == 'legacy' else name


def status(events):
    end = events[-1]
    return OUTCOMES[end['before']] if end['event'] == 'mass_end' else 'open'


def short_digest(items):
    return sha256(json.dumps(items, separators=(',', ':')).encode()).hexdigest()[:16]


def geometry(row):
    position = row['position'][:3]
    opponents = [e['position'][:3] for e in row['opponents'] if 'position' in e]
    nearest = min(dist(position, xyz) for xyz in opponents) / 100
    slope = max(abs(xyz[2] - position[2]) for xyz in opponents) / 100
    two_sided = len(opponents) == 2 and dist(*opponents) > .97 * sum(dist(position, x) for x in opponents)
    context = row.get('context_v1')
    return dict(near_yards=round(nearest, 2), delta_z_yards=round(slope, 2),
                opposite=two_sided, passable=context[10] if context else None,
                clear_exits=context[11] if context else None)


def evidence(events):
    contact = next((e for e in events if e['event'] == 'a3_contact_request'), None)
    ticks = [e for e in events if e['event'] == 'a3_hot_tick' and e['hostiles'] > 0]
    alive = [e for e in events if e['hp'] > 0]
    effects = Counter(e['event'] for e in events)
    spells = [e['before'] for e in events if e['event'] == 'a3_hot_confirmed']
    return dict(confirmed=spells, prep_ms=contact['after'] if contact else None,
                mana_spent=events[0]['mana'] - contact['mana'] if contact else None,
                first_useful_ms=ticks[0]['after'] if ticks else None,
                effective_hp=sum(e['hostiles'] for e in ticks), roots=effects['a3_root_confirmed'],
                left=effects['a3_left_reach'], focused=effects['a3_focus_outside'],
                withdrawal=effects['mass_field_withdrawal'], critical=effects['mass_field_critical'],
                minimum_mana=min(e['mana'] for e in alive), forms=sorted({e['form'] for e in alive}))


def case(row, events):
    if not events or events[0]['guid'] != row['guid']:
        raise ValueError(f"Missing matching start for {row['serial']}")
    info = field_match.fields(row)
    return dict(serial=row['serial'], level=row['level'], build=row['build'], form=row['form'],
                arm=assignment(row, events), layout=COMPOSITIONS[row['layout']],
                equal=all(n['level'] == row['level'] for n in row['opponents']),
                gear=short_digest(info['equipment']), stock=short_digest(info['inventory']),
                abilities=info['spell_ranks'], mana=row['resources'][2:4],
                geometry=geometry(row), outcome=status(events), **evidence(events))


def contrast(left, right, trials, other=None):
    diff = differences(left, right)
    grade = classify(left, right, diff)
    row = a3_evidence.contrast(trials[left['serial']], (other or trials)[right['serial']], diff, grade)
    row['native_rng'] = [left['native_rng'], right['native_rng']]
    return row


def event_counts(cases):
    return Counter(e['event'] for events in cases.values() for e in events)


def ranks(cases, name):
    return Counter(e['id'] for events in cases.values() for e in events if e['event'] == name)


def observations(cases):
    named = ('potion', 'field_heal_observed', 'heal_applied', 'field_rotation_heal_confirmed',
             'trial_root_confirmed', 'caster_interrupt_confirmed', 'training_cast')
    actions = {name: ranks(cases, name) for name in named}
    actions['bandage_hp_observed'] = sum(actions['field_heal_observed'][i] for i in BANDAGES)
    actions['touch_cast'] = sum(actions['training_cast'][i] for i in TOUCH)
    return actions


def by_arm(trials):
    groups = defaultdict(list)
    for item in trials:
        groups[item['arm']].append(item)
    return {name: arm(items) for name, items in groups.items()}


def middle(items, key):
    values = [row[key] for row in items if row[key] is not None]
    return median(values) if values else None


def arm(items):
    return dict(n=len(items), outcomes=Counter(i['outcome'] for i in items),
                with_hot=sum(bool(i['confirmed']) for i in items), double=sum(len(i['confirmed']) == 2 for i in items),
                useful=sum(i['effective_hp'] > 0 for i in items),
                mana_median=middle(items, 'mana_spent'), prep_ms_median=middle(items, 'prep_ms'),
                useful_ms_median=middle(items, 'first_useful_ms'),
                **{k: sum(bool(i[k]) for i in items) for k in ('roots', 'left', 'focused', 'withdrawal', 'critical')})


def coverage(items):
    geo = [i['geometry'] for i in items]
    return dict(levels=Counter(i['level'] for i in items), builds=Counter(i['build'] for i in items),
                layouts=Counter(i['layout'] for i in items), gear_sets=len({i['gear'] for i in items}),
                stock_sets=len({i['stock'] for i in items}), equal=sum(i['equal'] for i in items),
                low_mana=sum(i['mana'][0] * 2 < i['mana'][1] for i in items),
                low_any=sum(i['minimum_mana'] * 2 < i['mana'][1] for i in items),
                form_changed=sum(len(i['forms']) > 1 for i in items),
                opposite=sum(g['opposite'] for g in geo), far=sum(g['near_yards'] >= 18 for g in geo),
                slope_gt_1yd=sum(g['delta_z_yards'] > 1 for g in geo),
                zero_exit=sum(g['clear_exits'] == 0 for g in geo),
                partial_rays=sum(g['passable'] not in (8, None) for g in geo))


def ledger(folder):
    rows = field_match.load(folder)
    starts = [r for r in rows if r['event'] == 'start']
    targets = attach_targets(folder, starts)
    events = episodes(folder)
    if not starts or set(events) != {row['serial'] for row in starts}:
        raise ValueError('Start snapshots and event ledger disagree')
    trials = {r['serial']: case(r, events[r['serial']]) for r in starts}
    counts = event_counts(events)
    if counts['a3_assignment'] not in (0, len(starts)):
        raise ValueError('Partial assignment ledger')
    return rows, starts, trials, events, targets, counts


def summary(folder, reference=None):
    rows, starts, trials, events, targets, counts = ledger(folder)
    pairs = [contrast(a, b, trials) for a, b in field_match.local_pairs(starts)]
    result = dict(run=folder.name, selected_target_observed=targets, heroes=len({r['guid'] for r in starts}), starts=len(starts),
                rejected=sum(r['event'] == 'rejected' for r in rows), coverage=coverage(trials.values()),
                assigned=by_arm(trials.values()), **a3_evidence.pair_stats(pairs),
                actions=observations(events), events=counts, matrix=list(trials.values()), pairs=pairs)
    result['control_windows'] = a3_positions.analyze(folder, events)
    if reference:
        _, old, base, *_ = ledger(reference)
        cross = [contrast(a, b, base, trials) for a, b in a3_evidence.same_cohort(old, starts)]
        result.update(reference=reference.name, cross=a3_evidence.pair_stats(cross), cross_pairs=cross)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('archive', type=Path)
    parser.add_argument('--reference', type=Path, help='Independent baseline with one active-control arm per cohort')
    parser.add_argument('--output', type=Path, help='New local report outside any training archive')
    args = parser.parse_args()
    data = summary(args.archive, args.reference)
    if args.output:
        if args.archive.resolve().parent in args.output.resolve().parents:
            parser.error('Keep results outside the training archive tree')
        with args.output.open('x', encoding='utf-8') as output:
            json.dump(data, output, separators=(',', ':'))
    print(json.dumps({k: v for k, v in data.items() if k not in ('events', 'actions', 'matrix', 'pairs', 'cross_pairs', 'control_windows')}))


if __name__ == '__main__':
    main()
