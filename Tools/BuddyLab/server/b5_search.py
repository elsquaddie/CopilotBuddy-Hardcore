"""Verify a factorial trial and decide which rotation needs independent replication."""
from collections import Counter, defaultdict
from hashlib import sha256
import json
from math import dist
from pathlib import Path
import re
import sys

import a1_trace
import a3_pairs
import a4_data
import b5_progress
import b_trials
import field_match

DATA = Path(__file__).resolve().parents[1] / 'datasets'
IDS = re.compile(r'[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8}')


def assign(index, order, nominee, version=2):
    slot = (index + order - 1) % 3
    if slot == 0:
        return 0
    cohort = (order - 1) // 3
    if version == 1:
        first = 1 + (index * 3 + cohort * 5) % 8
        second = 1 + (first + 3) % 8
    else:
        bits = (index * 3 % 8) ^ (cohort // 2 % 4) ^ (cohort % 2 * 4) ^ (cohort // 8 % 2 * 7)
        first, second = 1 + bits, 1 + (bits ^ 7)
    if slot == 1:
        return nominee or first
    return first if second == nominee else second


def verify_schedule(slot, order, cohort, variant, nominee, version=2):
    if (order < 1 or (order-1)//3 != cohort or nominee not in range(9)
            or assign(slot-1, order, nominee, version) != variant):
        raise ValueError('Unexpected B5 slot, cohort or rotation')


def plan_for(plan, start, source):
    rows = plan[start['level']]
    planned = rows[start['cohort'] % len(rows)]
    actual = [[m['entry'], m['level']] for m in start['opponents']]
    if (planned['source'] != source or planned['layout'] != start['layout']
            or actual != planned['opponents']):
        raise ValueError('Missing or changed opponent assignment')
    return planned


def manifest_for(folder):
    config = json.loads((folder / 'field-b5.json').read_bytes())
    hashes = a4_data.archive(folder)
    if config['sha256'] != hashes['field-trials']:
        raise ValueError('Replay file changed')
    manifest = json.loads((folder / 'mass_run.json').read_bytes())['inputs']
    for name in ('field-b5-run', 'field-b5.json', 'field-trials', 'profiles.json'):
        hashes[name] = sha256((folder / name).read_bytes()).hexdigest()
        if hashes[name] != manifest[name]:
            raise ValueError(f'B5 input mismatch {name}')
    return config, hashes


def inputs(folder):
    run, variant, parent, *suffix = (folder / 'field-b5-run').read_text().split()
    if suffix not in ([], ['2']):
        raise ValueError('Unknown B5 schedule')
    version = 2 if suffix else 1
    if run != folder.name or (parent != 'none' and (not IDS.fullmatch(parent) or parent >= run)):
        raise ValueError('Bad run lineage')
    config, hashes = manifest_for(folder)
    plans = defaultdict(list)
    for item in config['rows']:
        plans[item['level']].append(item)
    return plans, int(variant), parent, hashes, version


def checked_plan(start, row, plan, events, nominee, version):
    serial, hero = row['serial'], row['hero']
    if start['guid'] != hero or start['level'] != row['level'] or start['mismatch']:
        raise ValueError('Hero mismatch')
    verify_schedule(start['slot'], serial % 1000000, row['cohort'], row['variant'], nominee, version)
    replay, = (e for e in events if e['event'] == 'field_replay')
    spec = plan_for(plan, start, replay['id'])
    if replay['before'] != serial or replay['after'] != spec['ranged'] or row['cohort'] != start['cohort']:
        raise ValueError('Replay mismatch')
    return spec


def cast_observed(events):
    # Exposure only. Completion of an ability is not proof of damage or healing.
    casts = {e['id'] for e in events if e['event'] == 'training_cast' and e['before']}
    return any(e['event'] in ('b5_request','b1_pull_sent','b2_heal_request') and
                  (e['before'] if e['event'] != 'b2_heal_request' else e['id']) in casts for e in events)


def enrich(folder, rows, plan, nominee, version):
    starts = {s['serial']: s for s in field_match.load(folder) if s['event'] == 'start'}
    timeline = a1_trace.timeline(folder)
    counts, signals = a1_trace.signals(folder)
    if len(starts) != len(rows) or counts['open'] or timeline.keys() != signals.keys():
        raise ValueError('Incomplete B5 ledger')
    for row in rows:
        serial, hero = row['serial'], row['hero']
        key = (serial, hero)
        events, frames, start = signals[key], timeline[key], starts[serial]
        spec = checked_plan(start, row, plan, events, nominee, version)
        start['target_state'] = a3_pairs.target_state(frames[0])
        counts = Counter(e['event'] for e in events)
        result = dict(server_code=events[-1]['before'], elapsed_game_ms=row['combat_ms'])
        flags = b_trials.lifecycle(frames, result, counts)
        flags['extra'] |= bool(counts['b_extra'])
        row.update(key=str(serial), group=start['slot'], kind=spec['kind'], source=spec['source'],
                   source_run=spec['source_run'], source_status=spec.get('status'), reasons=spec['reasons'],
                   enemies=[n[0] for n in spec['opponents']], point=[start['map'], *[x/100 for x in start['position'][:2]]],
                   zone=frames[0]['zone_id'], seed=start['plan_seed'], applied=cast_observed(events),
                   potions=counts['potion'], broken=bool(counts['b1_broken']), requests=counts['b5_request'],
                   exposure=flags['rooted_damage'], healing=b_trials.actions(events)['attributed'], **flags)
    return starts


def hazard(row):
    return (not row['quality'] or row['status'] == 'died' or row['min_hp'] <= .15 or row['extra']
            or row['reaggro'] or row['broken'] or row['exposure'] > 0)


def pairs_for(rows, starts):
    grouped = defaultdict(dict)
    for row in rows:
        group = grouped[row['level'], row['cohort']]
        if row['variant'] in group:
            raise ValueError('Duplicate arm')
        group[row['variant']] = row
    counts, accepted, evidence = Counter(), [], []
    for group in grouped.values():
        if 0 not in group:
            counts['missing_control'] += len(group)
            continue
        a = group.pop(0)
        for b in group.values():
            x, y = starts[a['serial']], starts[b['serial']]
            diff = a3_pairs.differences(x,y)
            grade = a3_pairs.classify(x,y,diff)
            counts[grade] += 1
            if grade != 'different' and a['quality'] and b['quality']:
                accepted.append((a,b))
            evidence.append(dict(control=a['serial'], trial=b['serial'], grade=grade, diff=diff))
    return counts, accepted, evidence


def pair_effect(a, b):
    delta = b['kills'] - a['kills']
    both = a['status'] == b['status'] == 'won'
    faster = both and b['game_ms'] < .9 * a['game_ms']
    regression = delta < 0 or (a['status'] == 'won' and not both) or b['potions'] > a['potions']
    gain = b['status'] == 'won' and b['applied'] and (delta > 0 or faster)
    return delta, a['game_ms'] - b['game_ms'] if both else 0, regression, gain


def score(variant, matched, trials):
    reasons = set()
    if any(hazard(r) for r in trials):
        reasons.add('risk')
    gains = set()
    kills = saved = 0
    for a, b in matched:
        if any(r['status'] not in ('won', 'escaped') or hazard(r) for r in (a,b)):
            reasons.add('uncertain_or_unsafe_pair')
            continue
        delta, elapsed, regression, gain = pair_effect(a, b)
        kills += delta
        saved += elapsed
        if regression:
            reasons.add('regression')
        if gain:
            gains.add((b['level'], tuple(b['enemies'])))
    if len({level for level,_ in gains}) < 2:
        reasons.add('insufficient_distinct_gains')
    if kills == 0 and saved <= 0:
        reasons.add('no_net_gain')
    return dict(variant=variant, n=len(trials), comparable=len(matched), gains=len(gains),
                kills_delta=kills, saved_ms=saved, reasons=sorted(reasons))


def choose(pairs, rows):
    scores = []
    for variant in sorted({r['variant'] for r in rows} - {0}):
        trials = [r for r in rows if r['variant'] == variant]
        matched = [(a,b) for a,b in pairs if b['variant'] == variant]
        scores.append(score(variant, matched, trials))
    eligible = [s for s in scores if not s['reasons']]
    best = max(eligible,key=lambda s:(s['kills_delta'],s['gains'],s['saved_ms']),default=None)
    return dict(nominee=best['variant'] if best else 0, install=False, scores=scores,
                status='replicate_only' if best else 'abstain')

def disjoint(test, fit):
    for r in fit:
        if (any(test[k] == r[k] for k in ('group','hero','zone','seed','source','home'))
                or not set(test['enemies']).isdisjoint(r['enemies'])):
            return False
        p,q = test['point'],r['point']
        if p[0] == q[0] and dist(p[1:],q[1:]) <= 1500:
            return False
    return True


def analyze(folder):
    plan, nominee, parent, hashes, version = inputs(folder)
    rows = b5_progress.read(folder)
    starts = enrich(folder, rows, plan, nominee, version)
    grades, pairs, evidence = pairs_for(rows, starts)
    zones = [p['zone'] for p in json.loads((folder/'profiles.json').read_bytes())]
    primary = Counter(zones).most_common(1)[0][0]
    for row in rows:
        row['home'] = zones[row['group']-1]
    fit = [r for r in rows if r['home']==primary]
    fit_pairs = [(a,b) for a,b in pairs if a['home']==primary]
    proposal = choose(fit_pairs,fit)
    held = [r for r in rows if r['home']!=primary and disjoint(r,fit)]
    ids = {r['key'] for r in held}
    held_pairs = [(a,b) for a,b in pairs if a['key'] in ids and b['key'] in ids]
    return dict(schema=1, schedule=version, run=folder.name, parent=parent, assigned=nominee, sha256=hashes,
                progress=b5_progress.summarize(rows), cases=rows, pairs=evidence, grades=grades,
                solo=b5_progress.summarize([r for r in rows if r['kind']=='solo']),
                replay=b5_progress.summarize([r for r in rows if r['kind']=='replay']),
                discovery=primary, training_n=len(fit), recommendation=proposal,
                holdout=b5_progress.summarize(held), validation=choose(held_pairs,held))


def evaluate(run):
    if not IDS.fullmatch(run):
        raise ValueError('Expected a local B5 archive ID')
    return analyze(DATA/'training'/run)


def nomination(source):
    computed = evaluate(source)
    report = DATA / 'b5' / source / 'report.json'
    if not report.is_file() or json.loads(report.read_bytes()) != json.loads(json.dumps(computed)):
        raise ValueError('Recompute B5 report before trial allocation')
    return computed['recommendation']['nominee']


def publish(result):
    dest = DATA/'b5'/result['run']
    dest.mkdir(exist_ok=True,parents=True)
    output = dest/'report.json'
    encoded = (json.dumps(result, sort_keys=True, indent=2)+'\n').encode()
    if output.exists() and output.read_bytes() != encoded:
        raise ValueError('Existing B5 results differ')
    if not output.exists():
        with output.open('xb') as stream:
            stream.write(encoded)
    return output


if __name__ == '__main__':
    result = evaluate(sys.argv[1])
    publish(result)
    print(result['run'], result['grades'], result['recommendation']['status'])
    for key in ('solo','replay','holdout'):
        print(key, result[key]['all']['outcomes'])
