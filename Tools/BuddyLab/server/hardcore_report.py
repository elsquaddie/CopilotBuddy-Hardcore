"""Only count core events from the local simulation, never AI intents."""
from collections import Counter, defaultdict
from hardcore_memory import Memory
from datetime import datetime, timezone
import json
import math
from pathlib import Path

SKILLS = {129: 'Первая помощь', 164: 'Кузнечное дело', 165: 'Кожевничество',
          171: 'Алхимия', 182: 'Травничество', 185: 'Кулинария', 186: 'Горное дело',
          197: 'Портняжное дело', 202: 'Инженерное дело', 333: 'Наложение чар',
          356: 'Рыбалка', 393: 'Снятие шкур', 755: 'Ювелирное дело', 773: 'Начертание'}


PROGRESS_FIELDS = ('map', 'level', 'xp', 'money', 'activeQuests', 'ready', 'rewarded', 'skills')


def unchanged_observations(bot, snapshots, fields=PROGRESS_FIELDS):
    previous = None
    for row in reversed(snapshots):
        prior = next((p for p in row.get('onlineBots') or () if p['guid'] == bot['guid']), None)
        if prior is None or any(prior.get(field) != bot.get(field) for field in fields):
            break
        current = datetime.fromisoformat(row['observedAtUtc'].replace('Z', '+00:00'))
        if previous and not 0 <= (previous - current).total_seconds() <= 50:
            break
        yield current, prior['position']
        previous = current


def stationary_seconds(bot, observations, radius):
    if not observations:
        return 0
    latest = previous = observations[0][0]
    for observed, position in observations:
        if math.dist(bot['position'], position) > radius:
            break
        previous = observed
    return int((latest - previous).total_seconds())


def returns_twice(origin, observations):
    departed = False
    returns = 0
    for _, position in observations:
        distance = math.dist(origin, position)
        if distance >= 80:
            departed = True
        elif distance <= 35 and departed:
            returns += 1
            if returns == 2:
                return True
            departed = False
    return False


def loop_seconds(observations):
    if not observations:
        return 0
    latest = observations[0][0]
    window = [(time, point) for time, point in observations if (latest - time).total_seconds() <= 600]
    duration = int((latest - window[-1][0]).total_seconds())
    if duration < 300:
        return 0
    # Require a recent return so a character that has left the area stops appearing here.
    for index, (observed, position) in enumerate(window):
        if (latest - observed).total_seconds() > 120:
            break
        if returns_twice(position, window[index + 1:]):
            return duration
    return 0


def stop_reason(bot, snapshots):
    # Incidental XP and copper must not mask a stalled travel/turn-in task.
    if bot.get('activeQuests'):
        route = list(unchanged_observations(bot, snapshots, ('map', 'activeQuests', 'ready', 'rewarded')))
        radius = stationary_seconds(bot, route, 60)
        if radius >= 300:
            return f'{radius} с в радиусе 60 ярдов без смены заданий, проверить маршрут'
        repeated = loop_seconds(route)
        if repeated:
            return f'{repeated} с с повторными возвратами без смены заданий, проверить маршрут'
    observations = list(unchanged_observations(bot, snapshots))
    still = stationary_seconds(bot, observations, 4)
    if still >= 60:
        return f'{still} с у одной точки'
    loop = loop_seconds(observations)
    if loop:
        return f'{loop} с без прогресса, повторные возвраты к одной точке после ухода'
    nearby = stationary_seconds(bot, observations, 60)
    if nearby >= 120:
        return f'{nearby} с в радиусе 60 ярдов, проверить маршрут'
    return ''


class Activity:
    def __init__(self, runtime, reports):
        self.source = runtime / 'core/hardcore/events.jsonl'
        self.export = reports / 'hardcore-events.jsonl'
        self.counts = defaultdict(Counter)
        self.gains = defaultdict(Counter)
        self.sale_copper = Counter()
        self.max_attackers = Counter()
        self.position = 0
        self.last_event = 0
        self.slots = self.source.parent / 'roster'
        self.memory = Memory()
        self.series = set()
        self.roster = []
        self.lost = {}
        self.names = {}
        names = runtime / 'hardcore.names'
        if names.is_file():
            for pair in names.read_text().splitlines():
                guid, name = pair.split('\t', 1)
                self.names[int(guid)] = name

    def take(self, row):
        guid = row['guid']
        self.memory.observe(row)
        if row.get('name'):
            self.names[guid] = row['name']
        self.last_event = row['utc']
        event = row['event']
        if event == 'death':
            self.lost[guid] = row
        self.counts[guid]['rewarded' if event == 'ready' else event] += 1
        if event == 'sold':
            self.sale_copper[guid] += row['after'] - row['before']
        if event == 'engaged':
            self.max_attackers[guid] = max(self.max_attackers[guid], row['after'])
        if event == 'skill':
            self.gains[guid][row['id']] += row['after'] - row['before']

    def read(self):
        self.roster = [int(i) for i in self.slots.read_text().split()]
        self.series.update(self.roster)
        attempts = self.source.parent / 'attempts.tsv'
        if attempts.is_file():
            self.series.update(int(r.split()[3]) for r in attempts.read_text().splitlines() if len(r.split()) == 4)
        if not self.source.is_file():
            return
        with self.source.open('rb') as src:
            src.seek(self.position)
            chunk = src.read().rpartition(b'\n')
        if not chunk[1]:
            return
        complete = chunk[0] + chunk[1]
        previous = len(self.lost)
        for line in complete.splitlines():
            self.take(json.loads(line))
        if previous != len(self.lost):
            self.memory.save(self.source.parent)
        with self.export.open('ab' if self.position else 'wb') as dst:
            dst.write(complete)
        self.position += len(complete)

    def row(self, guid, bot):
        count = self.counts[guid]
        status = 'погиб' if count['death'] else 'в игре'
        if not count['death'] and bot['level'] >= 30:
            status = 'цель достигнута'
        return (f"| {bot['name']} | {status} | {bot['level']} | {bot['xp']} | {count['kill']} | "
                f"{count['loot']} | {bot['activeQuests']} | {count['accepted']} | {count['rewarded']} | "
                f"{count['created']} | {sum(self.gains[guid].values())} | {count['replan']} |")

    def details(self, bot):
        items = []
        for key, (value, cap) in sorted((bot.get('skills') or {}).items()):
            gain = self.gains[bot['guid']][int(key)]
            label = f'{SKILLS.get(int(key), key)} {value}/{cap}'
            items.append(f'{label} (+{gain})' if gain else label)
        return f"- **{bot['name']}** · " + (', '.join(items) or 'профессии ещё не изучены')

    def append_roster(self, result, online):
        for guid in self.roster:
            if guid in online:
                result.append(self.row(guid, online[guid]))
            else:
                status = 'замена' if self.counts[guid]['death'] else 'нет свежих данных'
                if self.counts[guid]['goal']:
                    status = 'цель достигнута'
                result.append(f"| {self.names.get(guid, guid)} | {status} |" + ' — |' * 10)

    def routes(self, result, current):
        result.extend(['', '## Путь и снабжение в новой серии', '',
                       f"Отложено из-за риска {current['defer_danger']}, без прогресса {current['defer_stalled']}. "
                       f"Начато походов к торговцам {current['plan_vendor']}, отложено {current['defer_vendor']}.",
                       f"Обходов с проверкой продолжения {current['bypass_start']}, "
                       f"подтверждено возвратов на путь {current['bypass_rejoined']}, прервано {current['bypass_interrupted']}.",
                       f"Подтверждено продаж {current['sold']}, без подтверждения {current['sale_unconfirmed']}. "
                       "В доход включены только продажи с изменением инвентаря и денег.", '',
                       '| Персонаж | Максимум нападавших | Начато обходов | Выходов после отхода | Продано стопок | Получено медных |',
                       '|---|---:|---:|---:|---:|---:|'])
        for guid in self.roster:
            count = self.counts[guid]
            result.append(f"| {self.names.get(guid, guid)} | {self.max_attackers[guid]} | {count['avoid_pack'] + count['bypass_start']} | "
                          f"{count['escaped']} | {count['sold']} | {self.sale_copper[guid]} |")

    def append_losses(self, result):
        if self.lost:
            result.extend(['', '## Выбывшие персонажи', ''])
            for guid, loss in self.lost.items():
                events = self.counts[guid]
                result.append(f"- **{self.names.get(guid, guid)}** · ур. {loss['level']} · карта {loss['map']} · "
                              f"место ({loss['x']:.1f}, {loss['y']:.1f}, {loss['z']:.1f}) · "
                              f"побед {events['kill']}, сдано {events['rewarded']}. {self.memory.details(guid)}")

    def speed(self):
        state = self.source.parent / 'clock.tsv'
        running = self.source.parents[2] / 'world.pid'
        try:
            _, pid, wall, _, host_ms, game_ms, rate, step, window, simulated = map(int, state.read_text().split())
            if pid != int(running.read_text()) or abs(datetime.now(timezone.utc).timestamp() - wall / 1000) > 8:
                return 'Нет свежего замера скорости.'
        except (OSError, ValueError):
            return 'Нет замера скорости для этой сборки.'
        return (f'Цель ×{rate}, за последнее окно ×{simulated / max(window, 1):.2f}. '
                f'С начала запуска прошло {game_ms / 1000:.1f} игровых секунд '
                f'за {host_ms / 1000:.1f} реальных (×{game_ms / max(host_ms, 1):.2f}). '
                f'Последний шаг мира {step} мс.')

    def stops(self, online, snapshots):
        result = []
        for guid in self.roster:
            bot = online.get(guid)
            if not bot or self.counts[guid]['death'] or self.counts[guid]['goal']:
                continue
            idle = stop_reason(bot, snapshots)
            if bot.get('freeNormal') == 0:
                result.append(f"- **{bot['name']}** · нет места для обычной добычи, готово к сдаче {bot.get('ready', 0)}.")
            if idle:
                result.append(f"- **{bot['name']}** · {idle}, готово к сдаче {bot.get('ready', 0)}.")
        return ['', '## Маршрут и свободное место', '',
                'Время по снимкам. Прирост опыта и денег не скрывает повтор маршрута без смены заданий. Сигнал требует проверки.', '',
                *(result or ['По доступным снимкам длительных остановок и повторяющихся маршрутов не видно.'])]

    def lines(self, bots, when, transfers, snapshots=()):
        self.read()
        online = {b['guid']: b for b in bots if b['guid'] in self.roster}
        self.names.update({k: v['name'] for k, v in online.items()})
        playing = sum(not self.counts[g]['death'] and not self.counts[g]['goal'] and b['level'] < 30
                      and b['health'] > 0 for g, b in online.items())
        missing = sum(g not in online and not self.counts[g]['death'] and not self.counts[g]['goal']
                      for g in self.roster)
        presence = (f'Неполный снимок. Подтверждено активных персонажей {playing}, без свежих данных {missing}.'
                    if missing else f'В мире живы {playing} из {len(self.roster)}. Цель — уровень 30.')
        event_time = datetime.fromtimestamp(self.last_event, timezone.utc).strftime('%H:%M:%S') if self.last_event else '—'
        result = ['# Хардкор в локальном мире BuddyLab', '',
                  presence,
                  f'Состояние базы на {when:%d.%m.%Y %H:%M:%S} UTC. Последнее событие в {event_time} UTC.',
                  '', self.speed(),
                  '', 'Одна жизнь · опыт ×1 · урон существ ×1,5 · автоматические воскрешения отключены.', '',
                  '| Персонаж | Статус | Ур. | Опыт | Победы | Добыча | В журнале | Взято | Сдано | Изготовления | Рост навыков | Смены пути |',
                  '|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|']
        self.append_roster(result, online)
        if online:
            result.extend(self.stops(online, snapshots))
        current = sum((self.counts[g] for g in self.series), Counter())
        result.extend(['', '## Серия с первого уровня', '',
                       f"Начато попыток {len(self.series)}, смертей {current['death']}, достигли 30-го уровня {current['goal']} из {len(self.roster)}.",
                       f"Подтверждено смен экипировки {current['equipment_changed']}, установок сумок {current['bag_equipped']}, "
                       f"применений в бою {current['campaign_cast']}, лечений ротацией {current['field_rotation_heal_confirmed']}, "
                       f"прерываний каста {current['field_rotation_interrupt_confirmed']}.",
                       f"Побед {current['kill']}, принято заданий {current['accepted']}, сдано {current['rewarded']}, "
                       f"изготовлено {current['created']}, уроков {current['lesson']}.",
                       f"Начато обходов {current['avoid_pack'] + current['bypass_start']}, решений отступить {current['escape_decision']}, "
                       f"выходов из боя после отхода {current['escaped']}, не найден путь {current['no_escape_path']}.",
                       'Смерть освобождает место для нового персонажа того же класса. Уровень 30 закрывает место. '
                       'Все попытки учитываются по уникальному номеру персонажа.'])
        result.extend(['', f"Проверок простоя с вмешательством {current['stalled']}, "
                       f"начато выходов {current['unstuck_step']}, подтверждено смещений {current['unstuck_moved']}, "
                       f"без безопасного пути {current['unstuck_no_path']}.",
                       f"Камень возвращения при простое. Начато применений {current['home_request']}, "
                       f"прибытие подтверждено {current['home_arrived']}, "
                       f"не подтверждено {current['home_unconfirmed']}, отклонено {current['home_rejected']}."])
        self.routes(result, current)
        self.append_losses(result)
        result.extend(['', '## Профессии', ''])
        result.extend(self.details(bot) for bot in online.values())
        total = sum(self.counts.values(), Counter())
        result.extend(['', '## Все попытки', '',
                       f"Побед {total['kill']}, принято заданий {total['accepted']}, сдано {total['rewarded']}, "
                       f"изготовлено {total['created']}, пройдено уроков {total['lesson']}, смертей {total['death']}.",
                       f"Остановок при нападении {total['stop_on_aggro']}, начато отходов по участкам пути {total['withdraw']}, "
                       f"закончено боёв после отхода {total['escaped']}, подтверждено лечебных зелий {total['potion']}."])
        result.extend(['', f'Телепортаций из-за застревания по журналу сервера за запуск — {sum(transfers.values())}.',
                       'Счётчики относятся к каждому персонажу с начала его хардкорной попытки. Уровень и навыки включают стартовое состояние. '
                       'Победы засчитывает ядро, добыча и изготовление считаются по фактам получения предметов. '
                       'Изменение предела профессии не добавляет очков в колонку роста.',
                       '', '[Журнал событий](hardcore-events.jsonl) · [Смерти и замены](../../reports/32-SURVIVAL.md) · [Путь и снабжение](../../reports/33-PASSAGES.md) · [Игровое время](../../reports/34-GAME-TIME.md)'])
        return result

    def finished(self, bots):
        return bool(self.roster) and all((self.source.parent / f'goal-{guid}').is_file()
                                             for guid in self.roster)
