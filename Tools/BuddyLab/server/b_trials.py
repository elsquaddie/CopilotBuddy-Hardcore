"""Read the closed Mass archive, keeping outcomes independent of tactical assignment."""
from collections import Counter, defaultdict
import json

import a1_trace
import a3_evidence
import a3_pairs
import a4_data
import b1_windows
from mass_compare import load

SERIAL_EVENTS = {'b_extra', 'b3_choice', 'b1_single_verified', 'b1_natural', 'b1_single_contact', 'b1_pull_sent'}
POLICIES = {(0, 0), (1, 0), (2, 0), (3, 1), (3, 2)}


def assignment(events, case, frames=()):
    stamps = [e for e in events if e['event'] == 'b_assignment']
    if not stamps:
        return 'A3/' + case['arm'], a3_evidence.received(case)
    stamp, = stamps
    key = stamp['before'], stamp['after']
    if key not in POLICIES or stamp['id'] != case['serial']:
        raise ValueError('Unsupported rotation or mismatched assignment')
    return f'{key[0]}/{key[1]}', exposure(events, key[0], frames)


def treatment(events):
    linked = set()
    for e in events:
        name = e['event']
        if name == 'a3_hot_confirmed':
            linked.add(e['before'])
        elif name == 'b2_heal_request':
            linked.add(e['id'])
        elif name == 'a3_hot_lost':
            linked.discard(e['before'])
        elif name in ('b2_direct_gain', 'b2_first_useful') and e['hostiles'] > 0 and e['before'] in linked:
            return True
    return False


def effective_control(window):
    if window['area_or_maul'] or window['samples'] < 2:
        return False
    if window['effect'] == 'root':
        return window['outside_ms'] is not None
    damage = window['damage']
    return not damage['total'] and any(v > 0 for k, v in damage.items() if k.startswith('decrease_'))


def exposure(events, arm, frames):
    counts = Counter(e['event'] for e in events)
    positioned = any(effective_control(b1_windows.describe(frames, win))
                     for win in b1_windows.windows(events))
    if counts['b1_natural']:
        selected = any(e['event'] == 'b1_natural' and e['before'] for e in events)
        positioned |= bool(selected and counts['b1_pull_sent'] and counts['b1_single_contact']
                           and not counts['b1_pull_unconfirmed'])
    healed = treatment(events)
    exposed = [True, positioned, healed, positioned and healed]
    return exposed[arm]


def suspected(frames, result):
    """A review queue only. Never label an unplayed alternative as a win."""
    if result != 'escaped':
        return False
    frame = next((f for f in frames if f['event'] == 'withdrawal'), None)
    if not frame or frame['hp'] <= .75 * frame['max_hp'] or frame['mana'] < .30 * frame['max_mana']:
        return False
    initial = {m['id']: m['hp'] for m in frames[0]['enemies']}
    return any(m['visible'] and m['los'] and 0 < m['hp'] <= .20 * initial.get(m['id'], 0)
               for m in frame['enemies'])


def after_control(frames):
    """Count intervals with incoming damage from the same rooted unit at both ends."""
    last = {}
    intervals = amount = 0
    for f in frames:
        current = {e['id']: e['damage'] for e in f['enemies'] if e['root'] and e['hp']}
        for uid in current.keys() & last.keys():
            change = max(0, current[uid] - last[uid])
            intervals += int(change > 0)
            amount += change
        last = current
    return intervals, amount


def labels(case, counts):
    layout = case['layout']
    flags = dict(equal=case['equal'], elite=layout.startswith('elite'), caster='caster' in layout or layout == 'mixed_pair',
                 pair=layout in ('pair', 'mixed_pair'), triple=layout == 'triple', reinforcement=layout == 'reinforcement',
                 low_mana=case['mana'][0] <= case['mana'][1] * .3,
                 immune=any('immune' in event for event in counts),
                 no_exit=case['geometry']['clear_exits'] == 0, flanked=case['geometry']['opposite'])
    return [layout, *[k for k, flag in flags.items() if flag and k != layout]]


def lifecycle(frames, result, counts):
    a1_trace.verify(frames, result)
    intervals, damage = after_control(frames)
    return dict(min_hp=min(f['hp']/f['max_hp'] for f in frames),
                mana_used=frames[0]['mana'] - frames[-1]['mana'],
                min_mana=min(f['mana'] for f in frames),
                withdrawal=any(f['event'] == 'withdrawal' for f in frames),
                reaggro=bool(counts['mass_field_reaggro']),
                rooted_damage=damage, rooted_intervals=intervals,
                extra=any(e['attacking'] and not e['planned'] for f in frames for e in f['enemies']))


def first_extra(events, frames, status):
    hits = [e['after'] for e in events if e['event'] == 'b_extra']
    hits.extend(f['ms'] for f in frames if any(e['attacking'] and not e['planned'] for e in f['enemies']))
    if status == 'extra_attacker':
        hits.append(frames[-1]['ms'])
    return min(hits, default=None)


def actions(events):
    flags = Counter(e['event'] for e in events if e['event'].startswith(('b1_', 'b2_', 'b3_')))
    amount = Counter()
    for event in events:
        if event['event'] in ('b2_self_gain', 'b2_raw_heal', 'b2_effective_heal'):
            amount[event['event']] += event['hostiles']
    return dict(choices=Counter(e['before'] for e in events if e['event'] == 'b3_choice'),
                effective_self=amount['b2_self_gain'], attributed=amount['b2_effective_heal'],
                raw_heal=amount['b2_raw_heal'], events=flags)


def partial_pair(status, evidence, events):
    if status != 'escaped' or evidence['planned_opponents'] != 2:
        return False
    pair = set(evidence['initial_opponent_guids'])
    kills = evidence['exact_kill_guids']
    return len(pair) == 2 and any(
        e['event'] == 'b1_single_verified' and kills == [e['target_guid']]
        and {e['target_guid'], e['hostiles']} == pair for e in events)


def resume_state(events, serial, target):
    state = None
    for event in events:
        if event['id'] != serial or event.get('target_guid') != target:
            continue
        if event['event'] == 'b3_resume_sent':
            state = 'sent'
        if state == 'sent' and event['event'] == 'b3_resume_confirmed':
            return 'contact'
    return state


def resumption(status, evidence, events):
    one = next((e for e in events if e['event'] == 'b1_single_verified'), None)
    if not one or evidence['planned_opponents'] != 2:
        return None
    pair = set(evidence['initial_opponent_guids'])
    if {one['target_guid'], one['hostiles']} != pair or one['target_guid'] == one['hostiles']:
        return None
    state = resume_state(events, one['id'], one['hostiles'])
    if (state, status, set(evidence['exact_kill_guids'])) == ('contact', 'won', pair):
        return 'won_pair'
    return state


def case_record(row, snapshot, case, events, frames):
    result = row['outcome']
    status = result.get('reason') or result['status']
    policy, applied = assignment(events, case, frames)
    counts = Counter(e['event'] for e in events)
    observations = lifecycle(frames, result, counts)
    if any(e['id'] != case['serial'] for e in events if e['event'] in SERIAL_EVENTS):
        raise ValueError('Mismatched battle event')
    if status == 'extra_attacker' or counts['b_extra']:
        observations['extra'] = True
    prep = case['prep_ms'] or 0
    return dict(extra_ms=first_extra(events, frames, status),
                critical_ms=next((f['ms'] for f in frames if f['event'] == 'critical'), None),
                key=str(case['serial']), policy=policy, applied=applied, role=snapshot['arm'],
                plan=snapshot['plan_seed'], level=case['level'], build=case['build'], status=status,
                quality=not row['quality']['issues'], ms=result['elapsed_game_ms'] + prep, prep_ms=prep,
                resume=resumption(status, row['evidence'], events),
                partial=partial_pair(status, row['evidence'], events),
                kills=len(row['evidence']['exact_kill_guids']), signal=suspected(frames, status),
                tags=labels(case, counts), potion=counts['potion'], useful_hot=case['effective_hp'],
                bandage=sum(e['event'] == 'field_heal_observed' and e['id'] in a3_pairs.BANDAGES for e in events),
                broken=bool(counts['b1_broken']), **actions(events), **observations)


def grouping(folder, snapshots, rows, zones, events):
    profiles = json.loads((folder / 'profiles.json').read_bytes())
    replay = {serial: str(e['id']) for serial, history in events.items()
              for e in history if e['event'] == 'field_replay'}
    starts = {(s['serial'], 'start'): s for s in snapshots}
    links = list(a4_data.links_for(rows, starts, replay, zones, profiles))
    keys = defaultdict(set)
    for link in links:
        for name, value in link.keys():
            keys[name].add(value)
    return links, {name: sorted(values) for name, values in keys.items()}


def read(folder):
    counts, events = a1_trace.signals(folder)
    frames = a1_trace.timeline(folder)
    rows = {r['encounter_id']: r for r in load(folder / 'mass_encounters.jsonl')}
    snapshots = [s for s in a3_pairs.field_match.load(folder) if s['event'] == 'start']
    if counts['open'] or events.keys() != frames.keys() or len(snapshots) != len(rows) or len(rows) != len(events):
        raise ValueError('Incomplete event or trace ledger')
    cases, starts, zones = [], {}, {}
    for s in snapshots:
        key = serial, hero = s['serial'], s['guid']
        item = a3_pairs.case(s, events[key])
        trace = frames[key]
        s['target_state'] = a3_pairs.target_state(trace[0])
        zones[serial] = trace[0]['zone_id']
        starts[str(serial)] = s
        cases.append(case_record(rows[serial], s, item, events[key], trace))
    links, keys = grouping(folder, snapshots, rows, zones, {k[0]: v for k, v in events.items()})
    groups = a4_data.components(links)
    for case in cases:
        case['group'] = groups[case['key']]
    if len({r['policy'].startswith('A3/') for r in cases}) != 1:
        raise ValueError('Partial rotation assignment')
    return cases, starts, keys
