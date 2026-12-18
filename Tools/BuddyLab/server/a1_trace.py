"""Read-only reconciliation of BuddyLab encounters. Outputs live outside the archive."""
from collections import Counter, defaultdict
from pathlib import Path
import argparse
import hashlib
import json
import math

DATA = Path(__file__).resolve().parents[1] / 'datasets'
POINTS = (0, 1000, 3000, 6000, 10000, 20000, 30000)


def records(path):
    with path.open('rb') as file:
        for line in file:
            if not line.endswith(b'\n'):
                raise ValueError(f'Truncated {path.name}')
            yield json.loads(line)


def key(row):
    return int(row['encounter_id']), int(row['player_guid'])


def signals(folder):
    active, events = {}, defaultdict(list)
    counts = Counter()
    for row in records(folder / 'events.jsonl'):
        name, hero = row['event'], row['guid']
        if name == 'mass_begin':
            if hero in active or (row['id'], hero) in events:
                raise ValueError('Duplicate or overlapping encounter')
            active[hero] = row['id'], hero
            counts['starts'] += 1
        if hero in active:
            events[active[hero]].append(row)
        if name == 'mass_end':
            if active.pop(hero, None) != (row['id'], hero):
                raise ValueError('Unmatched end')
            counts['ends'] += 1
    counts['open'] = len(active)
    return counts, events


def timeline(folder):
    traces = defaultdict(list)
    for path in sorted(folder.glob('trace-*.jsonl')):
        for row in records(path):
            group = traces[key(row)]
            if row['run'] != folder.name or row['schema_version'] != 2 or row['seq'] != len(group) + 1:
                raise ValueError('Wrong run, schema or sequence')
            if group and row['ms'] < group[-1]['ms']:
                raise ValueError('Time reversed')
            group.append(row)
    return traces


def at(frames, ms):
    if not frames or ms > frames[-1]['ms']:
        return None
    return next((x for x in reversed(frames) if 0 <= ms - x['ms'] <= 250), None)


def enemies(frame):
    return {u['id']: u for u in frame['enemies'] if u['hp'] > 0}


def nearest(units):
    return min(units, key=lambda k: (units[k]['distance'], k), default=None)


def frame_info(frame):
    if frame is None:
        return None
    units = enemies(frame)
    focus = nearest(units)
    return dict(seq=frame['seq'], ms=frame['ms'], selected=frame['selected'], victim=frame['victim'],
                closest=focus, gap=units[focus]['distance'] if focus else None,
                attackers=[k for k, v in units.items() if v['attacking']])


def changes(rows):
    previous = {}
    for row in rows:
        current = enemies(row)
        old, new = nearest(previous), nearest(current)
        if old and new and old != new:
            yield dict(ms=row['ms'], seq=row['seq'], old=old, new=new,
                       old_gap=previous[old]['distance'], now=current[new]['distance'],
                       previous_now=current.get(old, {}).get('distance'),
                       both_attacking=all(current.get(k, {}).get('attacking') for k in (old, new)))
        previous = current


def horizon(frames, withdrawal):
    if withdrawal is None:
        return 'no_withdrawal'
    t = withdrawal + 10000
    if frames[-1]['ms'] < t:
        return 'ended_before'
    frame = at(frames, t)
    if not frame:
        return 'missing'
    return 'attacked' if frame_info(frame)['attackers'] else 'quiet'


def loops(commands):
    return any(c['ms'] - a['ms'] <= 5000 and math.dist(a['pos'], c['pos']) < 2
               for a, c in zip(commands, commands[2:]))


def verify(frames, result):
    if frames[0]['event'] != 'start' or frames[-1]['event'] != 'end':
        raise ValueError('Incomplete frame chain')
    if (frames[-1]['server_code'], frames[-1]['ms']) != (result['server_code'], result['elapsed_game_ms']):
        raise ValueError('End mismatch')
    commands = [f for f in frames if f['event'] == 'sent']
    intents = [f['command_id'] for f in frames if f['event'] == 'intent']
    if intents != [f['command_id'] for f in commands] or len(intents) != len(set(intents)):
        raise ValueError('Unmatched commands')
    return commands


def landmarks(frames, origin):
    return {t: frame_info(at(frames, origin + t)) for t in POINTS} if origin is not None else None


def velocity(unit, frame, recent):
    now, uid = frame['ms'], unit['id']
    xyz = [a + unit[k] for a,k in zip(frame['pos'], ('dx','dy','dz'))]
    if uid in recent:
        then, before = recent[uid]
        if now > then:
            unit['velocity'] = [round((a-b)*1000/(now-then), 3) for a,b in zip(xyz,before)]
    recent[uid] = now, xyz


def activity(frames):
    """Measure ground speed from prior samples. Never present run speed as velocity."""
    last, recent = {}, {}
    for frame in frames:
        now = frame['ms']
        current = enemies(frame)
        for uid in sorted(current.keys() | last.keys()):
            prev, unit = last.get(uid), current.get(uid)
            if unit is None:
                yield [now, uid, 'gone_or_dead']
                recent.pop(uid, None)
                continue
            if prev is None:
                yield [now, uid, 'appeared']
            if bool(unit['attacking']) != bool(prev and prev['attacking']):
                yield [now, uid, 'attacking' if unit['attacking'] else 'released']
            velocity(unit, frame, recent)
        last = current


def summarize(frames, result):
    commands = verify(frames, result)
    times = {}
    for frame in frames:
        times.setdefault(frame['event'], frame['ms'])
    flags = dict(death=result['status'] == 'died', low=min(x['hp']/x['max_hp'] for x in frames) <= .15,
                 possible_loop=loops(commands),
                 extra=any(e['attacking'] and not e['planned'] for f in frames for e in f['enemies']))
    return dict(times=times, flags=flags, horizon=horizon(frames, times.get('withdrawal')),
                commands=len(commands), displaced=sum(x['event'] == 'displaced' for x in frames),
                samples=landmarks(frames, 0), critical=landmarks(frames, times.get('critical')),
                retreat=landmarks(frames, times.get('withdrawal')), changes=list(changes(frames)),
                activity=list(activity(frames)))


def legacy(events):
    times = {r['event']: r['before'] for r in events if r['event'].startswith('mass_field_')}
    return dict(critical=times.get('mass_field_critical'), withdrawal=times.get('mass_field_withdrawal'),
                progress=times.get('mass_field_progress'), closest=None, attackers=None,
                gaps=[[r['before'], r['after']/100] for r in events if r['event'] == 'pursuit_gap'])


def reconcile(folder):
    counts, events = signals(folder)
    traces = timeline(folder)
    rows = list(records(folder / 'mass_encounters.jsonl'))
    keys = {key(r) for r in rows}
    if len(keys) != len(rows) or keys != events.keys() or counts['open'] or (traces and traces.keys() != keys):
        raise ValueError('Incomplete or duplicate archive')
    return counts, events, traces, rows


def summarize_run(folder, out):
    counts, events, traces, rows = reconcile(folder)
    out.mkdir(parents=True, exist_ok=True)
    outcomes, flags, horizons = Counter(), Counter(), Counter()
    with (out / 'index.jsonl').open('w') as index, (out / 'incidents.jsonl').open('w') as incidents:
        for row in rows:
            k = key(row)
            result = row['outcome']
            reason = result.get('reason') or result['status']
            outcomes[reason] += 1
            details = summarize(traces[k], result) if traces else legacy(events[k])
            info = dict(run=folder.name, encounter=k[0], hero=k[1], outcome=reason, **details)
            print(json.dumps(info), file=index)
            if traces:
                flags.update(details['flags'])
                horizons[details['horizon']] += 1
                counts.update({x: details[x] for x in ('commands', 'displaced')})
                counts['frames'] += len(traces[k])
                if any(details['flags'][f] for f in ('low', 'death', 'possible_loop')):
                    print(json.dumps(dict(info=info, trace=traces[k], events=events[k])), file=incidents)
    files = [folder/'events.jsonl', folder/'mass_encounters.jsonl', *sorted(folder.glob('trace-*.jsonl'))]
    result = dict(run=folder.name, counts=counts, heroes=len({k[1] for k in events}), outcomes=outcomes,
                  flags=flags, horizon=horizons, sha256={f.name:hashlib.sha256(f.read_bytes()).hexdigest() for f in files})
    (out/'results.json').write_text(json.dumps(result, indent=2))
    print({k:v for k,v in result.items() if k != 'sha256'})


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('run', nargs='+', choices=[p.name for p in (DATA/'training').iterdir() if p.is_dir()])
    for run in parser.parse_args().run:
        summarize_run(DATA/'training'/run, DATA/'a1'/run)
