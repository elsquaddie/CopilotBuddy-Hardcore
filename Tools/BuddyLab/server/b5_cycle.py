"""Reassess closed local B5 trials and build the next replay queue. Never start a world."""
import argparse
from collections import defaultdict
import json

import b5_model
import b5_plan
import b5_search
import field_match


def supported(pair, exit_row, winner):
    return (pair['grade'] in ('equal_observed', 'long_buff_time_only')
            and winner['variant'] != 0 and exit_row['variant'] != winner['variant']
            and exit_row['withdrawal'] and exit_row['quality']
            and winner['applied'] and not b5_search.hazard(winner))


def signals(report, early):
    cases = {c['key']:c for c in report['cases']}
    reasons = defaultdict(set)
    for key in early:
        if cases[key]['status'] != 'escaped':
            raise ValueError('Unverified exit')
        reasons[key].add('early')
    for item in cases.values():
        if item['status'] == 'escaped' and 0 < item['kills'] < len(item['enemies']):
            reasons[item['key']].add('partial')
    for pair in report['pairs']:
        a,b = (cases[str(pair[k])] for k in ('control','trial'))
        if {a['status'],b['status']} != {'won','escaped'}:
            continue
        exit_row, winner = (a,b) if a['status']=='escaped' else (b,a)
        # A nomination requires a verified experimental action. A loss to
        # control remains interesting, but is never evidence for a new action.
        reasons[exit_row['key']].add('supported' if supported(pair, exit_row, winner) else 'alternative')
    return reasons


def candidates(run):
    folder = b5_plan.DATA / 'training' / run
    report = b5_search.evaluate(run)
    early = {r.key for r in b5_model.archive(run) if r.replay}
    signals_by_key = signals(report, early)
    cases = {c['key']:c for c in report['cases']}
    for s in field_match.load(folder):
        if s['event'] != 'start':
            continue
        key = str(s['serial'])
        case = cases[key]
        if case['quality'] and signals_by_key[key]:
            yield b5_plan.replay(run,s,dict(case,policy=f"B5/{case['variant']}"),signals_by_key[key])


def cycle(runs, tag):
    if not runs or runs != sorted(set(runs)) or any(not b5_search.IDS.fullmatch(r) for r in runs):
        raise ValueError('Expected chronological B5 run IDs')
    parents = []
    for run in runs:
        folder = b5_plan.DATA / 'training' / run
        b5_plan.require_closed(folder)
        parents.append(b5_plan.read(folder,'field-b5'))
        b5_search.publish(b5_search.evaluate(run))
    priority = b5_model.study(runs, 10**6)
    rotation = b5_plan.rotation_history(*parents)
    plan,payload = b5_plan.build(runs, priority, rotation=rotation)
    return b5_plan.persist(tag,plan,payload,priority)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--tag',required=True)
    parser.add_argument('runs',nargs='+')
    args = parser.parse_args()
    print(cycle(args.runs,args.tag))
