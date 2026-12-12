"""Only count core events from the local simulation, never AI intents."""
from collections import Counter, defaultdict
from hardcore_memory import Memory
from datetime import datetime, timezone
import json
from pathlib import Path

SKILLS = {129: 'Первая помощь', 164: 'Кузнечное дело', 165: 'Кожевничество',
          171: 'Алхимия', 182: 'Травничество', 185: 'Кулинария', 186: 'Горное дело',
          197: 'Портняжное дело', 202: 'Инженерное дело', 333: 'Наложение чар',
          356: 'Рыбалка', 393: 'Снятие шкур', 755: 'Ювелирное дело', 773: 'Начертание'}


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
                status = 'замена' if self.counts[guid]['death'] else 'вход в мир'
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

    def lines(self, bots, when, transfers):
        self.read()
        online = {b['guid']: b for b in bots if b['guid'] in self.roster}
        self.names.update({k: v['name'] for k, v in online.items()})
        playing = sum(not self.counts[g]['death'] and not self.counts[g]['goal'] and b['level'] < 30
                      and b['health'] > 0 for g, b in online.items())
        event_time = datetime.fromtimestamp(self.last_event, timezone.utc).strftime('%H:%M:%S') if self.last_event else '—'
        result = ['# Хардкор в локальном мире BuddyLab', '',
                  f'Прокачиваются {playing} из 5. Цель — уровень 30.',
                  f'Состояние базы на {when:%d.%m.%Y %H:%M:%S} UTC. Последнее событие в {event_time} UTC.',
                  '', self.speed(),
                  '', 'Одна жизнь · опыт ×1 · урон существ ×1,5 · автоматические воскрешения отключены.', '',
                  '| Персонаж | Статус | Ур. | Опыт | Победы | Добыча | В журнале | Взято | Сдано | Изготовления | Рост навыков | Смены пути |',
                  '|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|']
        self.append_roster(result, online)
        current = sum((self.counts[g] for g in self.series), Counter())
        result.extend(['', '## Серия с первого уровня', '',
                       f"Начато попыток {len(self.series)}, смертей {current['death']}, достигли 30-го уровня {current['goal']} из 5.",
                       f"Побед {current['kill']}, принято заданий {current['accepted']}, сдано {current['rewarded']}, "
                       f"изготовлено {current['created']}, уроков {current['lesson']}.",
                       f"Начато обходов {current['avoid_pack'] + current['bypass_start']}, решений отступить {current['escape_decision']}, "
                       f"выходов из боя после отхода {current['escaped']}, не найден путь {current['no_escape_path']}.",
                       'Смерть освобождает место для нового персонажа того же класса. Уровень 30 закрывает место. '
                       'Все попытки учитываются по уникальному номеру персонажа.'])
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
        return len(self.roster) == 5 and all((self.source.parent / f'goal-{guid}').is_file()
                                             for guid in self.roster)
