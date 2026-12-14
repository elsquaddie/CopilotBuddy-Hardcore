"""Measure B5 progress per simulated encounter hour from a closed local Mass archive."""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path

import a1_trace
from b_compare import require_closed
from mass_report import OUTCOMES


def gained(start, end):
    """XP bar delta, including a single verified level boundary."""
    levels = end['level'] - start['level']
    delta = end['after'] - start['after']
    if levels == 0 and delta >= 0:
        return delta
    if levels == 1 and start['before'] > start['after']:
        return start['before'] + delta
    return None


def kill_xp(serial, events, exact):
    if (len(events), len(set(exact))) != (2 * len(exact), len(exact)):
        raise ValueError(f'Duplicate or missing kill observations in {serial}')
    seen, estimates = set(), []
    for kill, estimate in zip(events[::2], events[1::2]):
        target = kill['target_guid']
        observed = kill['event'], kill['hostiles'], estimate['event'], estimate['target_guid'], estimate['after']
        if (observed != ('mass_kill', serial, 'b5_xp_kill', target, kill['before'])
                or target not in exact or target in seen or estimate['hostiles'] not in (0, 1)):
            raise ValueError(f'Unmatched kill in {serial}')
        seen.add(target)
        if estimate['hostiles']:
            estimates.append(estimate['before'])
    return sum(estimates) if len(estimates) == len(exact) else None


def preparation(serial, events):
    plans = [e for e in events if e['event'] == 'a3_assignment']
    release = [e for e in events if e['event'] in {
        'a3_contact_request', 'a3_prep_interrupted', 'a3_staging_failed', 'a3_geometry_changed'}]
    if [p['id'] for p in plans] != [serial] or plans[0]['before'] not in range(7):
        raise ValueError(f'Missing or invalid opening in {serial}')
    staged = plans[0]['before'] in (2, 3, 4, 5)
    if [e['id'] for e in release] != ([serial] if staged else []):
        raise ValueError(f'Unverified opening duration in {serial}')
    return release[0]['after'] if staged else 0


def game_time(start, end, clock, prep):
    # Version 0 used a host-clock implementation of getMSTime(). Use the same
    # simulated update counters in all runs. Version 2 adds an independent check.
    duration = clock['after'] + prep
    seconds_ms = (end['world'] - start['world']) * 1000
    # Calendar seconds are truncated and the kill can precede the last AI
    # update by a game tick. WorldClock.h bounds each step to 120 ms.
    if prep < 0 or clock['after'] < 0 or abs(duration - seconds_ms) > 1120:
        raise ValueError(f'Inconsistent world time in {clock["id"]}')
    if clock['hostiles'] == 0:
        return duration, None
    measured = clock['before']
    if clock['hostiles'] != 2 or abs(measured - seconds_ms) > 1000 or abs(measured - duration) > 120:
        raise ValueError(f'Inconsistent simulation clock in {clock["id"]}')
    return duration, measured


def observations(serial, hero, events):
    names = {'mass_begin', 'mass_kill', 'mass_end', 'b5_assignment', 'b5_game_time',
             'b5_xp_start', 'b5_xp_kill', 'b5_xp_end'}
    stream = [e for e in events if e['event'] in names]
    boundary = ['mass_begin', 'b5_assignment', 'b5_xp_start', 'b5_xp_end', 'b5_game_time', 'mass_end']
    if len(stream) < 6 or [e['event'] for e in stream[:3] + stream[-3:]] != boundary:
        raise ValueError(f'Missing or displaced B5 observations in {serial}')
    begin, stamp, start, *kills, end, clock, terminal = stream
    if any(e['guid'] != hero or (e['event'] != 'mass_kill' and e['id'] != serial) for e in stream):
        raise ValueError(f'Mismatched B5 identity in {serial}')
    identity = stamp['hostiles'], begin['level'], stamp['target_guid']
    if (identity != (start['level'], start['level'], begin['target_guid'])
            or any(e['target_guid'] != hero for e in (start, end, clock))):
        raise ValueError(f'Mismatched B5 assignment in {serial}')
    return stamp, start, kills, end, clock, terminal


def case(row, events):
    serial, hero = a1_trace.key(row)
    stamp, start, kills, end, clock, terminal = observations(serial, hero, events)
    outcome = row['outcome']
    prep = preparation(serial, events)
    duration, measured = game_time(start, end, clock, prep)
    if (terminal['after'] != clock['after'] or outcome['elapsed_game_ms'] != terminal['after']
            or outcome['status'] != OUTCOMES[terminal['before']]):
        raise ValueError(f'Inconsistent B5 outcome or game clock in {serial}')
    exact = row['evidence']['exact_kill_guids']
    return dict(serial=serial, hero=hero, variant=stamp['before'], cohort=stamp['after'], level=start['level'],
                status=outcome['status'], reason=outcome.get('reason'), quality=not row['quality']['issues'],
                kills=len(exact), game_ms=duration, prep_ms=prep, combat_ms=terminal['after'], clock_ms=measured,
                xp_locked=bool(start['hostiles'] and end['hostiles']), actual_xp=gained(start, end),
                estimated_xp=kill_xp(serial, kills, exact))


def read(folder):
    require_closed(folder)
    counts, groups = a1_trace.signals(folder)
    if counts['open'] or not counts['ends']:
        raise ValueError('Expected closed B5 encounters')
    rows = []
    for item in a1_trace.records(folder / 'mass_encounters.jsonl'):
        events = groups.pop(a1_trace.key(item), None)
        if not events or item['run'] != folder.name:
            raise ValueError('Unmatched Mass encounter')
        rows.append(case(item, events))
    if groups:
        raise ValueError('Missing Mass encounter outcomes')
    return rows


def stats(rows):
    duration = sum(r['game_ms'] for r in rows)
    result = dict(n=len(rows), outcomes=Counter(r['status'] for r in rows),
                  reasons=Counter(r['reason'] for r in rows if r['reason']),
                  quality_issues=sum(not r['quality'] for r in rows), game_ms=duration,
                  prep_ms=sum(r['prep_ms'] for r in rows), combat_ms=sum(r['combat_ms'] for r in rows),
                  clock_verified=sum(r['clock_ms'] is not None for r in rows), xp_locked=sum(r['xp_locked'] for r in rows))
    for key in ('kills', 'actual_xp', 'estimated_xp'):
        known = [r[key] for r in rows if r[key] is not None]
        result[key + '_unknown'] = len(rows) - len(known)
        complete = len(rows) == len(known)
        result[key] = sum(known) if complete else None
        result[key + '_per_game_hour'] = 3600000 * sum(known) / duration if complete and duration else None
    return result


def summarize(rows):
    variants, levels = defaultdict(list), defaultdict(lambda: defaultdict(list))
    for row in rows:
        variant = str(row['variant'])
        variants[variant].append(row)
        levels[str(row['level'])][variant].append(row)
    return dict(all=stats(rows), by_variant={v: stats(group) for v, group in variants.items()},
                by_level_variant={level: {v: stats(group) for v, group in groups.items()}
                                  for level, groups in levels.items()})


def report(folder, include_cases=False):
    rows = read(folder)
    result = dict(run=folder.name, **summarize(rows),
                  time_basis='Summed simulated player update time including preparation, rounded to the last update. '
                             'Excludes downtime between encounters and travel.',
                  actual_xp_basis='Observed PLAYER_XP delta. Not attributable to individual kills.',
                  estimated_xp_basis='Acore::XP::Gain for confirmed solo PvE kills. Projection only, never awarded here.')
    if include_cases:
        result['cases'] = rows
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder', type=Path, help='Archive folder or training run ID')
    parser.add_argument('--cases', action='store_true', help='Include individual encounter measurements')
    args = parser.parse_args()
    path = args.folder if args.folder.is_dir() else a1_trace.DATA / 'training' / args.folder
    print(json.dumps(report(path, args.cases), ensure_ascii=False, indent=2))
