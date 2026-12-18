"""Diagnostic replay only. Queue decisions without claiming a counterfactual win."""
from collections import Counter, defaultdict
import json
from statistics import median

from a1_trace import records
from a4 import save


def early(frame, damage_seen):
    return (frame['ms'] <= 3000 and frame['hp'] == frame['max_hp'] and not damage_seen
            and not any(e['damage'] for e in frame['enemies']))


def withdrawal(frame, damage_seen):
    return dict(ms=frame['ms'], early=early(frame, damage_seen),
                reserve=frame['mana'] * 5 >= 3 * frame['max_mana'],
                casting=sum(e['casting_ms'] is not None for e in frame['enemies']),
                attackers=sum(e['attacking'] for e in frame['enemies']))


def departures(folder):
    seen, result = set(), {}
    for path in sorted(folder.glob('trace-*.jsonl')):
        for frame in records(path):
            key = frame['encounter_id']
            if key in result:
                continue
            if frame['event'] == 'withdrawal':
                result[key] = withdrawal(frame, key in seen)
            if any(e['damage'] for e in frame['enemies']):
                seen.add(key)
    return result


def audit(cases, depart):
    groups = defaultdict(list)
    queue = []
    for case in cases:
        key = case['key']
        if case['status'] != 'escaped' or key not in depart:
            continue
        row = depart[key]
        groups[case['policy']].append(row)
        if row['early'] and row['reserve']:
            queue.append(dict(key=key, policy=case['policy'], plan=case['plan'], **row,
                                spent_ms=case['ms'], after_ms=case['ms'] - case['prep_ms'] - row['ms'],
                                mana_used=case['mana_used'], kills=case['kills'], later_extra=case['extra'],
                                tags=case['tags'], partial=case.get('partial', False)))
    summary = {}
    for policy, items in groups.items():
        summary[policy] = dict(escapes=len(items), median_ms=median(i['ms'] for i in items),
                               early=sum(i['early'] for i in items),
                               with_reserve=sum(i['early'] and i['reserve'] for i in items))
    return dict(summary=summary, replay=queue, partial=sum(r['partial'] for r in queue),
                after_ms=sum(r['after_ms'] for r in queue), kills=sum(r['kills'] for r in queue),
                empty_queue=sum(not r['kills'] for r in queue),
                triggers=Counter(k for r in queue for k in r['tags']))


def replay(folder, dest):
    cases = json.loads((dest / 'cases.json').read_bytes())
    summary = audit(cases, departures(folder))
    save(dest, 'early-review', summary)
    save(dest, 'resume-review', resume_evidence(folder, cases))
    return summary


def resume_signals(folder):
    rows = {}
    for event in records(folder / 'events.jsonl'):
        if not event['event'].startswith('b3_resume_'):
            continue
        key = str(event['id'])
        target = event['target_guid']
        if event['event'] == 'b3_resume_sent':
            rows[key] = dict(target=target, sent_ms=event['after'], verdict=None, verdict_ms=None,
                             contact_ms=None, damage_before=0, damage_after=0)
        if key in rows and rows[key]['target'] == target and event['event'] in ('b3_resume_confirmed', 'b3_resume_unconfirmed'):
            rows[key].update(verdict=event['event'], verdict_ms=event['after']-rows[key]['sent_ms'])
    return rows


def resume_evidence(folder, cases):
    """Check the specific second opponent independently of the decision timer."""
    rows = resume_signals(folder)
    if not rows:
        return rows
    for path in sorted(folder.glob('trace-*.jsonl')):
        for frame in records(path):
            row = rows.get(frame['encounter_id'])
            if row:
                track_opponent(row, frame)
    for case in cases:
        if case['key'] in rows:
            rows[case['key']].update(status=case['status'], partial=case['partial'], kills=case['kills'])
    return rows


def track_opponent(row, frame):
    offset = frame['ms'] - row['sent_ms']
    for enemy in frame['enemies']:
        if not enemy['planned'] or enemy['counter'] != row['target']:
            continue
        if offset < 0:
            row['damage_before'] = max(row['damage_before'], enemy['damage'])
            continue
        if row['contact_ms'] is None and enemy['attacking']:
            row['contact_ms'] = offset
        row['damage_after'] = max(row['damage_after'], enemy['damage'] - row['damage_before'])
