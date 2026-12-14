"""Plan server rematches and audit the outcomes of the field experiment."""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path

import field_model
from mass_compare import ARMS, compare, load, prepared
from mass_report import COMPOSITIONS


LAYOUT = {v: k for k, v in COMPOSITIONS.items()}


def eligible(rows):
    return [row for row in rows if row['quality']['usable_for_binary_win'] and prepared(row)]


def lineup(row):
    enemies = row['features']['initial_opponents'] + row['evidence']['reinforcements']
    return tuple((npc['template'], npc['level']) for npc in enemies)


def scenario(row):
    group = row['assignment']
    layout = LAYOUT[group['planned_composition']]
    enemies = lineup(row)
    if len(enemies) != row['evidence']['planned_opponents']:
        return None
    far = int(row['features']['initial_opponents'][0]['distance_yards'] >= 18)
    return (group['level'], layout, far, len(enemies), *(v for enemy in enemies for v in enemy))


def replay_plan(rows):
    # Losses first. Fill missing levels with real withdrawals, then wins.
    seen = set()
    priorities = {'died': 0, 'escaped': 1, 'won': 2}
    for row in sorted(eligible(rows), key=lambda r: priorities[r['outcome']['status']]):
        key = scenario(row)
        if key is None or key in seen:
            continue
        seen.add(key)
        yield (key[0], row['encounter_id'], *key[1:])


def write_plan(run, rows):
    choices = list(replay_plan(rows))
    if not choices or any(row['run'] != run.name for row in rows):
        raise ValueError('Expected an intact mass training archive')
    print(run.name)
    for choice in choices:
        print(*choice, sep='\t')


def field_events(folder):
    """Attach events only while the matching character and serial are active."""
    by_serial = defaultdict(list)
    active = {}
    with (folder / 'events.jsonl').open('rb') as stream:
        for line in stream:
            if not line.endswith(b'\n'):
                break
            row = json.loads(line)
            event, guid = row['event'], row['guid']
            if event == 'mass_begin':
                active[guid] = row['id']
            elif event in ('mass_end', 'mass_restart_interrupted'):
                active.pop(guid, None)
            elif guid in active and (event.startswith(('mass_field_', 'field_'))
                                     or event in ('escape_decision', 'withdraw', 'potion', 'heal_applied',
                                                  'caster_interrupt_confirmed', 'trial_root_confirmed')):
                by_serial[active[guid]].append(row)
    return by_serial


def audit_attempt(stats, row, events):
    names = {e['event'] for e in events}
    if not names.intersection({'mass_field_withdrawal', 'escape_decision'}):
        return
    stats['decisions'] += 1
    moved = 'mass_field_withdrawal' in names
    stats['movement'] += moved
    stats['separated'] += 'mass_field_separated' in names
    stats['reengaged'] += 'mass_field_reaggro' in names
    outcome = row['outcome']['status']
    stats[outcome] += 1
    if moved and outcome == 'escaped' and 'mass_field_separated' in names:
        stats['confirmed_safe_after_move'] += 1


def rematch(row, source, event):
    original = source.get(event['id'])
    exact = (original is not None and row['encounter_id'] == event['before']
             and row['assignment']['build'] == original['assignment']['build']
             and scenario(row) is not None and scenario(row) == scenario(original))
    return dict(source=event['id'], encounter=row['encounter_id'], matched=exact,
                prior=original['outcome']['status'] if original else None,
                tactic=row['assignment']['tactic'], result=row['outcome']['status'])


def heal_spacing(trace):
    # Compare different resources only. A tonic may have two log messages,
    # and a HoT has several ticks. Neither should count as a second action.
    last = {}
    nearest = None
    for e in trace:
        if e['event'] == 'potion':
            kind = 'potion'
        elif e['event'] in ('field_rotation_heal_confirmed', 'heal_applied'):
            kind = 'class'
        elif e['event'] == 'field_action_active':
            kind = 'lifeblood' if e['id'] in (55428, 55480) else 'bandage'
        else:
            continue
        for other, when in last.items():
            if other != kind:
                gap = e['world'] - when
                nearest = gap if nearest is None else min(gap, nearest)
        last[kind] = e['world']
    return nearest


def record_decisions(row, trace, decisions):
    serial = row['encounter_id']
    for e in trace:
        if e['event'] in ('mass_field_critical', 'mass_field_retreat', 'mass_field_withdrawal'):
            decisions.append(dict(encounter=serial, tactic=row['assignment']['tactic'], snapshot=e, context=[]))
        elif e['event'].startswith('mass_field_context') and decisions and decisions[-1]['encounter'] == serial:
            decisions[-1]['context'].append(e)


def checked_trace(row, events):
    serial = row['encounter_id']
    arm = row['assignment']['tactic']
    trace = events.get(serial, ())
    if not any(e['event'] == 'mass_field_profile' and e['id'] == serial
               and e['after'] == int(arm != 'usual') for e in trace):
        raise ValueError(f'Missing verified field profile for encounter {serial}')
    return trace


def audit(run, rows, source):
    events = field_events(run)
    replays, decisions = [], []
    exits = {arm: Counter() for arm in ARMS}
    actions = {arm: Counter() for arm in ARMS}
    spacing = {arm: defaultdict(Counter) for arm in ARMS}
    for row in rows:
        arm = row['assignment']['tactic']
        trace = checked_trace(row, events)
        audit_attempt(exits[arm], row, trace)
        actions[arm].update(x['event'] for x in trace)
        gap = heal_spacing(trace)
        if gap is not None and row['quality']['usable_for_binary_win'] and prepared(row):
            spacing[arm]['within_2s' if gap <= 2 else 'apart'][row['outcome']['status']] += 1
        record_decisions(row, trace, decisions)
        replays.extend(rematch(row, source, e) for e in trace if e['event'] == 'field_replay')
    return dict(retreats=exits, actions=actions, replays=replays, heal_spacing=spacing), decisions


class StudyWriter:
    """Refresh outside of the world process with progressively larger batches."""
    def __init__(self, folder):
        self.folder = folder
        # B5 mixes sources per row and has its own grouped analysis.
        self.enabled = (folder / 'field-trials').is_file() and not (folder / 'field-b5-run').exists()
        self.next_study = 25

    def update(self, closed, final=False):
        if not self.enabled or not closed or (not final and closed < self.next_study):
            return
        try:
            analyze(self.folder, list(load(self.folder / 'mass_encounters.jsonl')))
            self.next_study = closed + max(150, closed // 5)
        except (OSError, ValueError, KeyError, TypeError) as error:
            print(f'Ошибка анализа тактик в серии {self.folder.name} — {error}', flush=True)


def save_json(path, value, lines=False):
    tmp = path.with_suffix(path.suffix + '.pending')
    with tmp.open('w', encoding='utf-8') as dest:
        if lines:
            for row in value:
                dest.write(json.dumps(row, ensure_ascii=False) + '\n')
        else:
            json.dump(value, dest, indent=2, ensure_ascii=False)
    tmp.replace(path)


def analyze(run, rows):
    clean = eligible(rows)
    table = field_model.fit(clean)
    report = compare(rows)
    report['validation'] = field_model.validate(clean)
    report['arm_counts'] = {arm: Counter(r['outcome']['status'] for r in clean
                                        if r['assignment']['tactic'] == arm) for arm in ARMS}
    marker = run / 'field-trials'
    if marker.is_file():
        with marker.open() as source:
            prior = source.readline().strip()
        if Path(prior).name != prior or prior in ('', '.', '..'):
            raise ValueError('Invalid replay source')
        original = {r['encounter_id']: r for r in load(run.parent / prior / 'mass_encounters.jsonl')}
        report['source'] = prior
        analysis, decisions = audit(run, rows, original)
        report.update(analysis)
        save_json(run / 'field_decisions.jsonl', decisions, lines=True)
    save_json(run / 'field_model.json', dict(run=run.name, samples=len(clean), counts=table,
                                            outcomes=field_model.OUTCOMES, version=1))
    live = (r for r in load(run / 'mass_open.jsonl') if r['quality']['features_complete'])
    save_json(run / 'field_forecasts.jsonl', (field_model.forecast(table, r) for r in live), lines=True)
    save_json(run / 'field_analysis.json', report)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('run', type=Path)
    parser.add_argument('--plan', action='store_true')
    args = parser.parse_args()
    rows = list(load(args.run / 'mass_encounters.jsonl'))
    if args.plan:
        write_plan(args.run, rows)
    else:
        result = analyze(args.run, rows)
        print(json.dumps({k: result[k] for k in ('closed', 'usable', 'triplets', 'validation', 'arm_counts')}))


if __name__ == '__main__':
    main()
