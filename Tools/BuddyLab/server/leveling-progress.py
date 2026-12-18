"""Summarize observed progress and precompute local navigation near the five bots."""
from collections import Counter, deque
from hardcore_report import Activity
from datetime import datetime, timezone
from pathlib import Path
import json
import math
import os
import re
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
REPORTS = HERE.parent / 'datasets/server-observations'
ROOT = Path('/opt/buddylab/playerbots/runtime')
ASSETS = Path('/opt/buddylab/baseline/assets')
MAPS = (0, 1, 530)


def process_matches(pid):
    profile = (ROOT / 'world.profile').read_text().strip()
    return (profile in ('leveling', 'hardcore') and (ROOT / 'world.pid').read_text().strip() == str(pid)
            and Path(f'/proc/{pid}/exe').resolve() == ROOT / f'{profile}-bin/worldserver')


def instant(sample):
    return datetime.fromisoformat(sample['observedAtUtc'].replace('Z', '+00:00'))


def near_tile(bot, dx, dy):
    area = bot['map']
    if area not in MAPS or bot['level'] >= 30:
        return None
    px, py, _ = bot['position']
    x = math.floor(32 - py * 3 / 1600) + dx
    y = math.floor(32 - px * 3 / 1600) + dy
    if 0 <= x < 64 and 0 <= y < 64:
        return f'{area:03}{y:02}{x:02}', f'{area},{x},{y}'
    return None


def pending(bots, failed):
    seen = set()
    for dx, dy in ((0, 0), (0, 1), (0, -1), (1, 0), (-1, 0), (1, 1), (-1, -1), (-1, 1), (1, -1)):
        for bot in bots:
            tile = near_tile(bot, dx, dy)
            if tile is None:
                continue
            key, arg = tile
            if key in seen or key in failed or (ASSETS / f'mmaps/{key}.mmtile').exists():
                continue
            if (ASSETS / f'maps/{key}.map').exists():
                seen.add(key)
                yield key, arg


def idle_minutes(rows, bot, when):
    first = when
    for row in reversed(rows):
        prior = next((v for v in row.get('onlineBots') or [] if v['guid'] == bot['guid']), None)
        if prior is None or (prior['level'], prior['xp']) != (bot['level'], bot['xp']):
            break
        first = instant(row)
    return int((when - first).total_seconds() / 60)


def normal_lines(when, bots, rows, counts):
    lines = ['# Локальная прокачка Playerbots', '',
             f'Снимок от {when:%d.%m.%Y %H:%M:%S} UTC. В мире {len(bots)} из 5 персонажей. Цель — уровень 30.', '',
             '| Персонаж | Уровень | Опыт на уровне | Зона | Сдано заданий | Телепорты при застревании | Минут без нового опыта |',
             '|---|---:|---:|---:|---:|---:|---:|']
    for bot in bots:
        minutes = idle_minutes(rows, bot, when)
        flag = 'цель достигнута' if bot['level'] >= 30 else str(minutes)
        if minutes >= 5 and bot['level'] < 30:
            flag += ' · проверить'
        lines.append(f"| {bot['name']} | {bot['level']} | {bot['xp']} | {bot['zone']} | {bot['rewarded']} | {counts[bot['name']]} | {flag} |")
    return lines


def report(rows, missing, failed, counts, activity):
    latest = rows[-1]
    when = instant(latest)
    bots = sorted(latest.get('onlineBots') or [], key=lambda b: b['guid'])
    lines = activity.lines(bots, when, counts, rows) if activity else normal_lines(when, bots, rows, counts)
    lines.extend(['', f'В очереди навигации {len(missing)} участков. Ошибок сборки за запуск {len(failed)}.',
                  '', 'Сводка обновляется автоматически. Открой файл заново, чтобы увидеть свежий снимок. '
                  'Переносы считаются по журналу Playerbots за текущий запуск. Пять минут без опыта могут означать переход или работу в лагере. '
                  'Если время снимка отстаёт больше чем на три минуты, проверь состояние сервера.', ''])
    with tempfile.NamedTemporaryFile(mode='w', dir=REPORTS, encoding='utf-8', delete=False) as output:
        output.write('\n'.join(lines))
    os.replace(output.name, REPORTS / 'leveling-current.md')


def current_history(pid):
    for _ in range(20):
        if not process_matches(pid):
            return None
        stream = next(iter(sorted(REPORTS.glob(f'leveling-*-{pid}.jsonl'), reverse=True)), None)
        if stream:
            return stream
        time.sleep(1)
    raise RuntimeError('No leveling observations')


def read_complete(source, rows):
    start = source.tell()
    line = source.readline()
    while line.endswith('\n'):
        rows.append(json.loads(line))
        start = source.tell()
        line = source.readline()
    source.seek(start)


def build(jobs, failed):
    # One batch at low priority. Do not retry invalid or empty tiles in a loop.
    chunk = jobs[:3]
    status = subprocess.run(['nice', '-n', '12', 'bash', str(HERE / 'prepare-tiles.sh'),
                             *(arg for _, arg in chunk)], check=False)
    failed.update(key for key, _ in chunk if not (ASSETS / f'mmaps/{key}.mmtile').exists())
    if status.returncode:
        print('Tile batch returned', status.returncode, sorted(failed), flush=True)


def recoveries(source, counts):
    # Count only explicit server fallback messages, never infer travel from a coordinate delta.
    if os.fstat(source.fileno()).st_size < source.tell():
        source.seek(0)
    for line in source:
        match = re.search(rb'\bTeleport (\w+) from .* as it stuck', line)
        if match:
            counts[match[1].decode('ascii')] += 1


def all_done(activity, bots):
    if activity:
        return activity.finished(bots)
    return len(bots) == 5 and all(b['level'] >= 30 for b in bots)


def watch(pid):
    stream = current_history(pid)
    if stream is None:
        return
    rows, failed, counts = deque(maxlen=121), set(), Counter()
    activity = Activity(ROOT, REPORTS) if (ROOT / 'world.profile').read_text().strip() == 'hardcore' else None
    with stream.open(encoding='utf8') as source, (ROOT / 'core/Playerbots.log').open('rb') as log:
        while process_matches(pid):
            read_complete(source, rows)
            recoveries(log, counts)
            if not rows:
                time.sleep(5)
                continue
            bots = rows[-1].get('onlineBots') or []
            jobs = list(pending(bots, failed))
            report(rows, jobs, failed, counts, activity)
            if all_done(activity, bots):
                return
            if (datetime.now(timezone.utc) - instant(rows[-1])).total_seconds() > 200:
                raise RuntimeError('Stale leveling observations')
            if jobs:
                build(jobs, failed)
            time.sleep(5 if jobs else 20)


if __name__ == '__main__':
    watch(int(sys.argv[1]))
