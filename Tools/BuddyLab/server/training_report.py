"""Collect saved character state and confirmed events from one training run."""
from collections import Counter, defaultdict
from dataclasses import dataclass, field
from datetime import datetime, timezone
import fcntl
import json
import os
import re
import struct
import subprocess
import time

import mass_report
from training import (DATASETS, ROOT, TALENT_DBC, atomic_write, checked_path, druid_talents,
                      mysql, read_profiles, world_running)


FORM_NAMES = {0: 'обычная', 1: 'кошка', 5: 'медведь', 8: 'лютый медведь'}
FORM_SPELLS = {5487: 'медведь', 768: 'кошка', 9634: 'лютый медведь'}
ROLE_NAMES = {'caster': 'заклинатель', 'bear': 'медведь', 'cat': 'кошка'}
# First ranks identify the ability in Spell.dbc when the core reports ID zero.
ABILITY_SPELLS = {
    'war_stomp': 20549, 'cat_form': 768, 'bear_form': 5487, 'dire_bear_form': 9634,
    'travel_form': 783, 'flight_form': 33943, 'swift_flight_form': 40120, 'bash': 5211,
    'dash': 1850, 'pounce': 9005, 'feral_charge_bear': 16979, 'feral_charge_cat': 49376,
    'roots': 339, 'natures_grasp': 16689, 'survival_instincts': 61336,
    'rejuvenation': 774, 'regrowth': 8936,
}
DRUID_ACTIONS = {
    'druid_cast': 'Команды тактики на применение',
    'druid_aura': 'Подтверждённые ауры тактики',
    'heal_applied': 'Обнаруженные ауры собственного лечения',
}
COMBAT_QUALITY = {
    'training_pull_selected': 'выбрано целей',
    'training_contact': 'боёв с выбранной целью',
    'training_pull_interrupted': 'боёв с другой целью',
    'training_round_exit': 'команд на отход в конце раунда',
}
CONTROL_MODES = {1: 'Обычная тактика', 2: 'Дополнительные корни'}
CONTROL_OUTCOMES = {1: 'ended_with_kill', 2: 'ended_without_kill', 3: 'escapes', 4: 'deaths', 5: 'interrupted'}
CONTROL_ROOT_EVENTS = {'request', 'confirmed', 'failed', 'broken'}
CONTROL_SOURCES = {
    'incidental': 'Естественные встречи',
    'directed': 'Вовлечение второго противника',
    'staged': 'Упражнения с временным противником',
}
CONTROL_INVITATIONS = {'training_control_invite': 'directed', 'training_control_spawn': 'staged'}
CASTER_ARMS = {1: 'Штатная тактика', 2: 'Дополнительная реакция'}
CASTER_OUTCOMES = {1: 'won', 2: 'unknown', 3: 'escaped', 4: 'died', 5: 'interrupted'}
CASTER_STOP_SPELLS = {5211, 6798, 8983, 22570, 49802, 20549, 16979}
CASTER_ACTIONS = {
    'caster_hostile_cast', 'caster_hostile_release', 'caster_hostile_cancel', 'caster_response',
    'caster_interrupt_confirmed', 'caster_cover_applied', 'caster_stun_applied',
    'caster_approach_confirmed', 'caster_response_unconfirmed',
    'training_equal_advance', 'training_equal_advance_rejected',
}
CASTER_SELECTION = {
    'training_pull_risk': 'пропуски по риску заклинаний',
    'training_approach': 'начатые подходы',
    'training_approach_rejected': 'отклонённые подходы',
}
EQUAL_SOURCES = {'equal_pair': 'Пара', 'equal_caster': 'Заклинатель'}
EQUAL_REJECTIONS = {1: 'pool', 2: 'terrain', 3: 'spawn', 4: 'contact', 5: 'persistence'}
DUEL_ARMS = {1: 'Обычная тактика', 2: 'Бой до конца'}
DUEL_OUTCOMES = {1: 'won', 2: 'died', 3: 'escaped', 4: 'interrupted', 5: 'timed_out', 6: 'no_contact'}
EXHAUSTION_REASONS = {
    1: 'не найден подходящий безопасный противник',
    2: 'герой не восстановился до безопасного для боя состояния',
    3: 'не удалось начать бой с подходящим противником',
    4: 'движение остановлено после как минимум 75 игровых секунд без боя',
}
BLOCK_REASONS = {
    'invalid prepared character': 'подготовленный персонаж не прошёл проверку',
    'creation failed': 'не удалось создать нового персонажа',
}
DBC_HEADER = struct.Struct('<4s4I')
DBC_UINT = struct.Struct('<I')
# Build 12340. The local overlay uses column 136 for enUS in leveling-spells.py.
SPELL_NAME_COLUMNS = (144, 136)


def name_at(data, start, length, offset):
    if not 0 < offset < length:
        return ''
    begin = start + offset
    end = data.find(b'\0', begin, start + length)
    if end < 0:
        return ''
    try:
        return data[begin:end].decode('utf-8')
    except UnicodeDecodeError:
        return ''


def dbc_spell_names(path=TALENT_DBC.with_name('Spell.dbc')):
    try:
        data = path.read_bytes()
        magic, count, fields, stride, length = DBC_HEADER.unpack_from(data)
    except (OSError, struct.error):
        return {}
    start = DBC_HEADER.size + count * stride
    if (magic, fields, stride, start + length) != (b'WDBC', 234, 936, len(data)):
        return {}
    if not length or data[start] != 0 or data[-1] != 0:
        return {}
    names = {}
    for pos in range(DBC_HEADER.size, start, stride):
        spell = DBC_UINT.unpack_from(data, pos)[0]
        for column in SPELL_NAME_COLUMNS:
            offset = DBC_UINT.unpack_from(data, pos + column * DBC_UINT.size)[0]
            name = name_at(data, start, length, offset)
            if name:
                names[spell] = name
                break
    return names


def text(path):
    if checked_path(path).is_file():
        return path.read_text(encoding='utf-8')
    return ''


def clock_state(pid):
    row = tuple(map(int, text(ROOT / 'clock.tsv').split()))
    if len(row) != 10 or row[1] != pid:
        return {}
    _, _, wall, game, host_ms, game_ms, rate, step, window, simulated = row
    return dict(wall=wall, game=game, host_ms=host_ms, game_ms=game_ms, rate=rate,
                step=step, window=window, simulated=simulated)


def db_state(guids):
    ids = ','.join(map(str, sorted(guids)))
    rows = mysql(f"""START TRANSACTION READ ONLY;
        SELECT 'character',c.guid,HEX(c.name),c.level,c.xp,c.health,c.online,c.activeTalentGroup,c.class
        FROM acore_characters.characters c WHERE c.guid IN ({ids});
        SELECT 'spell',s.guid,s.spell
        FROM acore_characters.character_spell s JOIN acore_characters.characters c ON c.guid=s.guid
        WHERE s.guid IN ({ids}) AND s.specMask & (1 << c.activeTalentGroup);
        SELECT 'talent',t.guid,t.spell
        FROM acore_characters.character_talent t JOIN acore_characters.characters c ON c.guid=t.guid
        WHERE t.guid IN ({ids}) AND t.specMask & (1 << c.activeTalentGroup);
        SELECT 'item',i.guid,i.slot,p.itemEntry,COALESCE(HEX(t.name),''),COALESCE(t.ItemLevel,0)
        FROM acore_characters.character_inventory i
        JOIN acore_characters.item_instance p ON p.guid=i.item
        LEFT JOIN acore_world.item_template t ON t.entry=p.itemEntry
        WHERE i.guid IN ({ids}) AND i.bag=0 AND i.slot BETWEEN 0 AND 18
        ORDER BY i.guid,i.slot;
        COMMIT;""")
    result = {}
    for row in rows.splitlines():
        kind, guid, *fields = row.split('\t')
        guid = int(guid)
        if kind == 'character':
            level, xp, health, online, spec, character_class = map(int, fields[1:])
            result[guid] = dict(name=decode_name(fields[0]), level=level, xp=xp,
                                health=health, online=bool(online), spec=spec,
                                character_class=character_class, spells=[], talents=[], equipment=[])
        elif kind == 'item':
            slot, entry, name, level = fields
            result[guid]['equipment'].append(dict(slot=int(slot), entry=int(entry),
                                                 name=decode_name(name), level=int(level)))
        else:
            result[guid][kind + 's'].append(int(fields[0]))
    return result


def decode_name(value):
    return bytes.fromhex(value).decode('utf-8', errors='replace')


@dataclass
class ControlTrial:
    guid: int
    level: int
    mode: int
    source: str
    build: str
    roots: Counter = field(default_factory=Counter)


class ControlTrials:
    def __init__(self):
        self.pending = {}
        self.active_by_guid = {}
        self.last_by_source = {}
        self.closed = defaultdict(Counter)
        self.invites = Counter()
        self.invites_linked = Counter()
        self.invite_by_guid = {}

    def begin(self, row):
        slot, sequence, mode = row['slot'], row['id'], row['before']
        key = (slot, sequence)
        source = row.get('control_source') or 'incidental'
        stream = (slot, source)
        if mode not in CONTROL_MODES or sequence <= self.last_by_source.get(stream, -1):
            return
        guid = row['guid']
        build = row.get('build') or f'Слот {slot}'
        self.last_by_source[stream] = sequence
        self.pending[key] = ControlTrial(guid, row['level'], mode, source, build)
        self.active_by_guid[guid] = key
        invite_key = (source, guid)
        invited = self.invite_by_guid.get(invite_key)
        if invited and invited == row.get('target_guid'):
            self.invites_linked[source] += 1
            self.invite_by_guid.pop(invite_key)

    def finish(self, row):
        key = (row['slot'], row['id'])
        trial = self.pending.get(key)
        result = CONTROL_OUTCOMES.get(row['before'])
        if not trial or trial.guid != row['guid'] or not result:
            return
        self.pending.pop(key)
        if self.active_by_guid.get(trial.guid) == key:
            self.active_by_guid.pop(trial.guid)
        counts = self.closed[trial.source, row['slot'], trial.level, trial.build, trial.mode]
        counts.update(trial.roots)
        self.count_result(counts, result, row)

    @staticmethod
    def count_result(counts, result, row):
        counts['cases'] += 1
        counts[result] += 1
        counts['kills'] += row['after']
        if result == 'ended_with_kill':
            counts['both_killed' if row['after'] == 2 else 'one_killed'] += row['after'] in {1, 2}
        hp, maximum = row.get('hp'), row.get('max_hp', 0)
        if result != 'interrupted' and hp is not None and 0 <= hp <= maximum and maximum:
            counts['health_sum'] += 100 * hp / maximum
            counts['health_count'] += 1

    def take(self, row):
        event = row['event']
        if event == 'training_control_begin':
            self.begin(row)
        elif event == 'training_control_end':
            self.finish(row)
        elif event in CONTROL_INVITATIONS:
            source = CONTROL_INVITATIONS[event]
            self.invites[source] += 1
            self.invite_by_guid[source, row['guid']] = row.get('target_guid')
        elif event.startswith('trial_root_'):
            kind = event.rsplit('_', 1)[-1]
            trial = self.pending.get(self.active_by_guid.get(row['guid']))
            if trial and trial.mode == 2 and kind in CONTROL_ROOT_EVENTS:
                trial.roots[kind] += 1

    def counts_by_slot(self):
        counts = defaultdict(Counter, {key: value.copy() for key, value in self.closed.items()})
        for (slot, _), trial in self.pending.items():
            group = counts[trial.source, slot, trial.level, trial.build, trial.mode]
            group.update(trial.roots)
            group['cases'] += 1
            group['open'] += 1
        return counts


@dataclass
class CasterTrial:
    sequence: int
    target: int
    group: tuple
    counts: Counter = field(default_factory=Counter)


class CasterTrials:
    def __init__(self):
        self.pending = {}
        self.last_sequence = {}
        self.contact_level = {}
        self.closed = defaultdict(Counter)
        self.selection = defaultdict(Counter)

    def begin(self, row, profile):
        guid, slot = row['guid'], row['slot']
        sequence, arm, target = row['id'], row['before'], row.get('target_guid')
        source = row.get('control_source') or 'caster'
        stream = source, slot
        if not target or arm not in CASTER_ARMS or sequence <= self.last_sequence.get(stream, 0):
            return
        self.last_sequence[stream] = sequence
        prior = self.pending.pop(guid, None)
        if prior:
            self.closed[prior.group].update(prior.counts)
            self.closed[prior.group]['open'] += 1
        observed_target, enemy_level = self.contact_level.get(guid, (None, None))
        group = (source, *profile, row['after'], enemy_level if observed_target == target else None, arm)
        self.pending[guid] = CasterTrial(sequence, target, group, Counter(contacts=1))

    def finish(self, row):
        guid = row['guid']
        trial = self.pending.get(guid)
        if not trial or trial.sequence != row['id'] or trial.target != row.get('target_guid'):
            return
        outcome = CASTER_OUTCOMES.get(row['before'], 'unknown')
        if outcome == 'won' and row['after'] != 1:
            outcome = 'unknown'
        self.pending.pop(guid)
        self.closed[trial.group].update(trial.counts)
        self.closed[trial.group][outcome] += 1

    def remember_contact(self, row):
        event, guid = row['event'], row['guid']
        is_contact = event in {'training_pull_selected', 'training_contact'} or (
            event == 'training_equal_opponent' and row.get('control_source') == 'equal_caster' and row['after'] == 1
        )
        if is_contact:
            self.contact_level[guid] = row.get('target_guid'), row['before']
        return is_contact

    def record_action(self, row):
        if trial := self.pending.get(row['guid']):
            event = row['event']
            trial.counts[event] += 1
            if event == 'caster_response' and row['id'] in CASTER_STOP_SPELLS:
                trial.counts['stop_attempts'] += 1

    def take(self, row):
        if self.remember_contact(row):
            return
        event = row['event']
        if event == 'training_caster_begin' or event in CASTER_SELECTION:
            slot = row['slot']
            profile = slot, row.get('build') or f'Слот {slot}', row['level']
            if event == 'training_caster_begin':
                self.begin(row, profile)
            else:
                self.selection[profile][event] += 1
        elif event == 'training_caster_end':
            self.finish(row)
        elif event in CASTER_ACTIONS:
            self.record_action(row)

    def groups(self):
        counts = defaultdict(Counter, {key: value.copy() for key, value in self.closed.items()})
        for trial in self.pending.values():
            counts[trial.group].update(trial.counts)
            counts[trial.group]['open'] += 1
        return counts


class EqualTrials:
    def __init__(self):
        self.groups = defaultdict(Counter)
        self.latest = {}
        self.closed = set()

    def take(self, row):
        source = row.get('control_source')
        if source not in EQUAL_SOURCES:
            return
        slot = row['slot']
        group = source, slot, row.get('build') or f'Слот {slot}', row['level']
        counts = self.groups[group]
        event = row['event']
        if event == 'training_equal_rejected':
            reason = EQUAL_REJECTIONS.get(row['after'], 'unknown')
            counts[reason] += 1
            if reason != 'contact':
                counts['attempts'] += 1
        elif event == 'training_equal_stage':
            counts['attempts'] += 1
            counts['staged'] += 1
            self.latest[row['guid'], source] = row['id']
        elif event in {'training_control_begin', 'training_caster_begin'}:
            counts['admitted'] += 1
            if stage := self.latest.get((row['guid'], source)):
                self.closed.add((source, slot, stage))
        elif event == 'training_equal_unadmitted':
            key = source, slot, row['id']
            if key not in self.closed:
                self.closed.add(key)
                counts['unadmitted'] += 1
                counts[{1: 'timeout', 2: 'unqualified', 3: 'died', 4: 'interrupted'}.get(row['after'], 'unknown')] += 1


class DuelTrials:
    def __init__(self):
        self.pending = {}
        self.closed = {}

    def take(self, row):
        event = row['event']
        if event not in {'duel_begin', 'duel_restart_interrupted', 'duel_end'}:
            return
        key = row['guid'], row['id']
        if key in self.closed:
            return
        value = row['before']
        if event != 'duel_end':
            if value in DUEL_ARMS:
                target = row.get('target_guid', row['after'] if event == 'duel_restart_interrupted' else None)
                self.pending.setdefault(key, (value, target))
            return
        if pending := self.pending.get(key):
            arm, target = pending
            if target and row.get('target_guid') and target != row['target_guid']:
                return
            self.pending.pop(key)
            self.closed[key] = arm, DUEL_OUTCOMES.get(value, 'interrupted')

    def groups(self):
        counts = defaultdict(Counter)
        for arm, outcome in self.closed.values():
            counts[arm][outcome] += 1
        for arm, _ in self.pending.values():
            counts[arm]['open'] += 1
        return counts


class Events:
    def __init__(self, folder, event_baseline):
        self.export = checked_path(folder / 'events.jsonl')
        self.position = event_baseline
        self.trailing_bytes = 0
        self.counts = defaultdict(Counter)
        self.forms = defaultdict(Counter)
        self.casts = defaultdict(Counter)
        self.druid_actions = defaultdict(lambda: defaultdict(Counter))
        self.exhaustion = defaultdict(Counter)
        self.pull_timeouts = defaultdict(Counter)
        self.level = {}
        self.character_class = {}
        self.ready = {}
        self.abilities = {}
        self.round_fights = Counter()
        self.control_trials = ControlTrials()
        self.caster_trials = CasterTrials()
        self.equal_trials = EqualTrials()
        self.duel_trials = DuelTrials()
        self.mass_trials = mass_report.MassTrials()
        if self.export.exists():
            with self.export.open('rb') as saved:
                for row in saved:
                    self.take(json.loads(row))
                self.position += saved.tell()

    def take(self, row):
        guid, event = row['guid'], row['event']
        if 'class' in row:
            self.character_class[guid] = row['class']
        if event.startswith('duel_'):
            self.character_class[guid] = 8
            self.duel_trials.take(row)
        elif event.startswith('mass_'):
            self.mass_trials.take(row)
        elif event in mass_report.SUPPLY_EVENTS or event == 'potion_request':
            self.mass_trials.supply(row)
        elif self.character_class.get(guid) != 8:
            if event in mass_report.CONFIRMED_CONTROL_EVENTS:
                self.mass_trials.confirm_control(row)
            self.control_trials.take(row)
            self.caster_trials.take(row)
            self.equal_trials.take(row)
        self.counts[guid][event] += 1
        self.level[guid] = row['level']
        self.activity(guid, event, row)

    def activity(self, guid, event, row):
        match event:
            case 'training_ready':
                self.ready[guid] = (row['id'], row['before'], row['after'])
                self.abilities[guid] = row.get('abilities')
            case 'training_form':
                self.forms[guid][row['after']] += 1
            case 'training_cast' if row['before']:
                self.casts[guid][(row['id'], row['form'])] += 1
            case _ if event in DRUID_ACTIONS:
                self.druid_actions[guid][event][row['id']] += 1
            case 'training_exhausted':
                self.exhaustion[guid][row['id']] += 1
            case 'training_pull_timeout':
                self.pull_timeouts[guid][(row['id'], row['before'])] += 1
            case 'round_end':
                self.round_fights[guid] += row['id']

    def read(self):
        source = checked_path(ROOT / 'events.jsonl')
        if not source.is_file():
            if self.position:
                raise ValueError('Training event stream disappeared')
            return
        with source.open('rb') as stream:
            if os.fstat(stream.fileno()).st_size < self.position:
                raise ValueError('Training event stream was truncated')
            stream.seek(self.position)
            complete, newline, tail = stream.read().rpartition(b'\n')
            self.trailing_bytes = len(tail)
        if newline:
            rows = [json.loads(row) for row in complete.splitlines()]
            with self.export.open('ab') as export:
                export.write(complete + newline)
            self.position += len(complete) + 1
            for row in rows:
                self.take(row)


def observed_talents(saved, talents):
    spells = set(saved)
    realized = {}
    for talent_id, talent in talents.items():
        for rank, spell in enumerate(talent.spells, 1):
            if spell in spells:
                realized[talent_id] = (rank, spell)
    return realized


def label_form(form):
    return FORM_NAMES.get(form, f'форма {form}')


def slot_details(guid, profile, player, events, talents):
    title = player.get('name', guid)
    lines = []
    ready = events.ready.get(guid)
    if ready:
        equipped_count, free, spent = ready
        lines.append(f'После подготовки в мире подтверждены экипировка ({equipped_count}) '
                     f'и очки талантов ({spent} потрачено, {free} свободно).')
    if not player:
        return [f'**{title}**. Запись персонажа отсутствует в последнем снимке.', *lines]

    realized = observed_talents(player['talents'], talents)
    expected = {talent_id: (rank, talents[talent_id].spells[rank - 1])
                for talent_id, rank in profile.points}
    description = ', '.join(f'{tid} {rank} (заклинание {spell})'
                            for tid, (rank, spell) in sorted(realized.items())) or 'пусто'
    check = ('Итоговые ранги талантов совпадают с профилем.' if realized == expected
             else 'Сохранённые ранги талантов расходятся с профилем.')
    known = set(player['spells'])
    availability = ', '.join(f'{role} (ID {spell}, {"изучено" if spell in known else "не изучено"})'
                             for spell, role in FORM_SPELLS.items())
    equipment = ', '.join(f"{item['name'] or item['entry']} ({item['entry']}, ур. {item['level']})"
                          for item in player['equipment'])
    forms = ', '.join(f'{label_form(form)} ×{count}' for form, count in sorted(events.forms[guid].items()))
    return [f'**{title}**. {check} Список изученных талантов в БД — {description}.', *lines,
            f'В книге заклинаний проверены формы {availability}.',
            f'Подтверждённые смены облика — {forms or "пока не зафиксированы"}.',
            f'Сохранённая экипировка — {equipment or "пока отсутствует"}.']


def speed(state):
    if not state:
        return 'Скорость пока не измерена.'
    age = int(time.time() - state['wall'] / 1000)
    freshness = f' Последний отсчёт получен {age} с назад.' if age > 8 else ''
    return (f'Цель ×{state["rate"]}. Последнее окно ×{state["simulated"] / max(state["window"], 1):.2f}. '
            f'С начала процесса ×{state["game_ms"] / max(state["host_ms"], 1):.2f} '
            f'за {state["host_ms"] / 1000:.1f} реальных секунд. Шаг мира {state["step"]} мс.{freshness}')


def outcomes(events, guids):
    total = Counter()
    for guid in guids:
        total.update(events.counts[guid])
    return total


def cast_details(events, guids, spell_names):
    casts = Counter()
    for guid in guids:
        casts.update(events.casts[guid])
    common = ', '.join(f'{spell_label(spell, spell_names)} ({label_form(form)}) ×{count}'
                       for (spell, form), count in casts.most_common(5))
    return (f'В бою ядро чаще всего запускало {common}.' if common
            else 'Запусков заклинаний в бою пока не зафиксировано.')


def spell_label(spell, names):
    name = names.get(spell)
    return f'{name} [ID {spell}]' if name else f'ID {spell}'


def ability_details(abilities, spell_names):
    if not abilities:
        return []
    learned = [spell_label(spell, spell_names) for spell in abilities.values() if spell]
    unavailable = [spell_names.get(ABILITY_SPELLS.get(key), key.replace('_', ' '))
                   for key, spell in abilities.items() if not spell]
    lines = []
    if learned:
        lines.append('Распознанные ядром способности — ' + ', '.join(learned) + '.')
    if unavailable:
        lines.append('Способности без распознанного ID — ' + ', '.join(unavailable) + '.')
    return lines


def druid_action_details(events, guids, spell_names):
    lines = []
    for event, label in DRUID_ACTIONS.items():
        counts = Counter()
        for guid in guids:
            counts.update(events.druid_actions[guid][event])
        if counts:
            common = ', '.join(f'{spell_label(spell, spell_names)} ×{count}'
                               for spell, count in counts.most_common(3))
            lines.append(f'{label} — {counts.total()}. Чаще всего {common}.')
    return lines


def combat_quality(events, guids):
    counts = outcomes(events, guids)
    if not any(counts[event] for event in COMBAT_QUALITY) and not any(
            events.abilities.get(guid) is not None for guid in guids):
        return []
    summary = ', '.join(f'{label} {counts[event]}' for event, label in COMBAT_QUALITY.items())
    return [f'Выбор и начало боя — {summary}.']


def blocked_reason(reason):
    unconfirmed = re.fullmatch(r'pending replacement was not confirmed (\d+)', reason)
    if unconfirmed:
        return f'появление нового персонажа с GUID {unconfirmed[1]} не подтвердилось'
    return BLOCK_REASONS.get(reason, reason)


def pull_timeout_details(events, guids):
    timeouts = Counter()
    for guid in guids:
        timeouts.update(events.pull_timeouts[guid])
    if not timeouts:
        return []
    common = ', '.join(f'ID {creature} ({seconds} игровых с) ×{count}'
                       for (creature, seconds), count in timeouts.most_common(5))
    return [f'Истёкших попыток начать бой — {timeouts.total()}. Частые цели — {common}.']


def session_outcomes(snapshot, events, guids):
    lines = []
    reasons = Counter()
    for guid in guids:
        reasons.update(events.exhaustion[guid])
        blocked = snapshot.get('blocked', {}).get(guid)
        if blocked:
            lines.append(f'Сессия персонажа с GUID {guid} заблокирована, '
                         f'поскольку {blocked_reason(blocked)}.')
    for code, count in sorted(reasons.items()):
        reason = EXHAUSTION_REASONS.get(code, f'зафиксирована причина с кодом {code}')
        lines.append(f'Причина завершения раунда без продолжения — {reason}. Случаев {count}.')
    stalled = outcomes(events, guids)['training_stalled']
    if stalled:
        lines.append(f'Завершение раунда откладывалось из-за угрозы. Случаев {stalled}.')
    return lines + pull_timeout_details(events, guids)


CONTROL_TABLE = (
    '| Билд | Уровень | Режим | Случаи | Запросы корней | Аура подтверждена | Попытки без эффекта | '
    'Срывы корней | Бои с убийством / без | Убито целей | Отошли | Погибли | '
    'Прервано / без исхода | Средний остаток HP |'
)


def control_row(build, level, mode, counts):
    samples = counts['health_count']
    health = (f'{counts["health_sum"] / samples:.1f}'.replace('.', ',') + f'% ({samples})'
              if samples else '—')
    return (f'| {build} | {level} | {CONTROL_MODES[mode]} | {counts["cases"]} | {counts["request"]} | '
            f'{counts["confirmed"]} | {counts["failed"]} | {counts["broken"]} | '
            f'{counts["ended_with_kill"]} / {counts["ended_without_kill"]} | '
            f'{counts["kills"]} | {counts["escapes"]} | '
            f'{counts["deaths"]} | {counts["interrupted"]} / {counts["open"]} | {health} |')


def finished_trials(counts):
    return sum(counts[kind] for kind in ('ended_with_kill', 'ended_without_kill', 'escapes', 'deaths'))


def control_source_comparison(source, by_slot):
    groups = defaultdict(Counter)
    for (_, level, build, mode), group in by_slot.items():
        groups[build, level, mode].update(group)
    lines = ['', f'### {CONTROL_SOURCES.get(source, source)}', '', CONTROL_TABLE,
             '|---|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|']
    for build, level in sorted({(build, level) for build, level, _ in groups}):
        for mode in CONTROL_MODES:
            lines.append(control_row(build, level, mode, groups[build, level, mode]))

    strata = {(slot, level, build) for slot, level, build, _ in by_slot}
    matched = max(min(finished_trials(by_slot.get((*stratum, mode), Counter()))
                      for mode in CONTROL_MODES) for stratum in strata)
    if not matched:
        lines.extend(['', 'Для сравнения пока нет завершённых случаев обоих режимов '
                      'в одном слоте на одном уровне.'])
    elif matched == 1:
        lines.extend(['', 'На каждом сопоставимом уровне в одном слоте хотя бы один из режимов '
                      'пока представлен лишь одним завершённым случаем.'])
    return lines


def control_comparison(trials):
    by_source = defaultdict(dict)
    for (source, slot, level, build, mode), group in trials.counts_by_slot().items():
        if source != 'equal_pair':
            by_source[source][slot, level, build, mode] = group
    lines = ['', '## Бои с двумя противниками', '']
    for source, label in (('directed', 'Попыток вовлечь второго противника'),
                          ('staged', 'Временных противников появилось')):
        if count := trials.invites[source]:
            lines.append(f'{label} {count}. '
                         f'Без подтверждённого начала испытания {count - trials.invites_linked[source]}.')
    if not by_source:
        return lines + ['Подходящих для сравнения случаев в журнале пока нет.']
    for source, groups in sorted(by_source.items()):
        lines.extend(control_source_comparison(source, groups))
    lines.extend(['', 'Счётчики корней относятся к дополнительной тактике. Штатный автопилот '
                  'может применять корни в обоих режимах. В скобках после HP указано число замеров.'])
    return lines


def caster_selection(selection):
    lines = ['События до распределения по группам.']
    for (slot, build, level), counts in sorted(selection.items()):
        details = ', '.join(f'{label} {counts[event]}' for event, label in CASTER_SELECTION.items() if counts[event])
        lines.append(f'- Слот {slot}, {build}, уровень {level} — {details}.')
    return lines + ['']


def caster_row(profile, label, count, equal):
    slot, build, level = profile
    outcomes = f'{count["won"]} / {count["escaped"]} / {count["died"]}'
    other = f'{count["unknown"]} / {count["interrupted"]} / {count["open"]}'
    casts = f'{count["caster_hostile_cast"]} / {count["caster_hostile_release"]} / {count["caster_hostile_cancel"]}'
    stops = f'{count["caster_response"]} / {count["stop_attempts"]} / {count["caster_interrupt_confirmed"]}'
    effects = f'{count["caster_approach_confirmed"]} / {count["caster_cover_applied"]}'
    advances = count['training_equal_advance']
    checks = advances + count['training_equal_advance_rejected']
    tail = f' {advances} / {checks} |' if equal else ''
    return (f'| {slot} · {build} · {level} | {label} | {count["contacts"]} | '
            f'{outcomes} | {other} | {casts} | {stops} | {effects} |{tail}')


def caster_table(contacts, equal):
    profiles = defaultdict(Counter)
    for (slot, build, level, _, _, arm), counts in contacts.items():
        profiles[slot, build, level, arm].update(counts)
    header_tail = ' Проверка сближения принята / всего |' if equal else ''
    rule_tail = '---:|' if equal else ''
    lines = [
        '| Слот · билд · уровень | Режим | Контакты | Победы / отходы / смерти | '
        'Неясно / прервано / открыто | Касты замечены / выпущены / отменены | '
        f'Ответы / попытки остановки / подтверждённые остановки | Сближения / защита |{header_tail}',
        f'|---|---|---:|---:|---:|---:|---:|---:|{rule_tail}',
    ]
    for profile in sorted({key[:3] for key in profiles}):
        for arm, label in CASTER_ARMS.items():
            lines.append(caster_row(profile, label, profiles[*profile, arm], equal))
    return lines


def matched_caster_groups(contacts):
    strata = {key[:-1] for key in contacts if key[-2] is not None}
    return sum(all(contacts.get((*stratum, arm)) for arm in CASTER_ARMS) for stratum in strata)


def caster_comparison(trials, enabled, source='caster'):
    contacts = {key[1:]: value for key, value in trials.groups().items() if key[0] == source}
    if not enabled and not contacts:
        return []
    lines = ['', '## Бои с вражескими заклинателями', '']
    if source == 'caster' and trials.selection:
        lines.extend(caster_selection(trials.selection))
    if not contacts:
        return lines + ['Подтверждённых контактов с назначенным режимом пока нет.']
    equal = source == 'equal_caster'
    if equal:
        lines[1] = '### Одиночные заклинатели равного уровня'
    lines.extend(caster_table(contacts, equal))
    matched = matched_caster_groups(contacts)
    lines.extend([
        '', f'Групп с контактами в обоих режимах при одинаковых профиле, типе и уровне цели — {matched}.',
        'Победа подтверждается убийством выбранной цели. Отмена каста фиксируется сервером. '
        'Подтверждённая остановка требует эффекта ответа друида и отмены этого каста. '
        'Выпущенный каст сам по себе не подтверждает нанесение урона.',
    ])
    return lines


def equal_comparison(equal, pairs, casters, enabled):
    if not enabled and not equal.groups:
        return []
    lines = ['', '## Постановочные бои с противниками равного уровня', '']
    if not equal.groups:
        return lines + ['Попыток пока нет.']
    lines.extend([
        '| Упражнение | Слот · билд · уровень | Попытки / поставлено / боевой контакт | '
        'До постановки отказано | Тайм-ауты контакта / поставлено | Иные без допуска / смерти / прервано / открыто |',
        '|---|---|---:|---:|---:|---:|',
    ])
    for (source, slot, build, level), count in sorted(equal.groups.items()):
        opened = max(0, count['staged'] - count['admitted'] - count['unadmitted'])
        no_outcome = count['unqualified'] + count['unknown']
        lines.append(f'| {EQUAL_SOURCES[source]} | {slot} · {build} · {level} | '
                     f'{count["attempts"]} / {count["staged"]} / {count["admitted"]} | '
                     f'{count["attempts"] - count["staged"]} | {count["timeout"]} / {count["staged"]} | '
                     f'{no_outcome} / {count["died"]} / {count["interrupted"]} / {opened} |')
    lines.extend(['', 'В боевую группу попадают подтверждённые контакты. Тайм-аут означает 12 секунд без контакта.'])
    paired = {key[1:]: count for key, count in pairs.counts_by_slot().items() if key[0] == 'equal_pair'}
    if paired:
        lines.extend(['', '### Пары равного уровня', '',
                      '| Слот · билд · уровень | Режим | Контакты | Корни запрос / подтверждение / срыв | '
                      'Убиты обе цели / одна | Отходы / смерти | Неясно / прервано / открыто |',
                      '|---|---|---:|---:|---:|---:|---:|'])
        for (slot, level, build, arm), count in sorted(paired.items()):
            lines.append(f'| {slot} · {build} · {level} | {CONTROL_MODES[arm]} | {count["cases"]} | '
                         f'{count["request"]} / {count["confirmed"]} / {count["broken"]} | '
                         f'{count["both_killed"]} / {count["one_killed"]} | {count["escapes"]} / {count["deaths"]} | '
                         f'{count["ended_without_kill"]} / {count["interrupted"]} / {count["open"]} |')
    lines.extend(caster_comparison(casters, True, 'equal_caster'))
    return lines


def druid_slots(snapshot, profiles, events):
    mage_guids = {guid for guid, kind in events.character_class.items() if kind == 8}
    mage_guids.update(int(guid) for guid, player in snapshot['players'].items() if player.get('character_class') == 8)
    attempts_by_slot = defaultdict(list)
    for _, slot, _, guid in snapshot['attempts']:
        if guid not in mage_guids:
            attempts_by_slot[slot].append(guid)
    for slot, (guid, profile) in enumerate(zip(snapshot['roster'], profiles), 1):
        guids = attempts_by_slot[slot]
        if guid not in mage_guids:
            yield slot, guid, profile, guids
        elif guids:
            yield slot, guids[-1], profile, guids


def mage_duel_comparison(trials, enabled):
    groups = trials.groups()
    if not enabled and not groups:
        return []
    lines = ['', '## Дуэли мага', '',
             '| Режим | Начато | Победы | Смерти | Отходы | Сорвано / тайм-аут / без контакта | Открыто |',
             '|---|---:|---:|---:|---:|---:|---:|']
    for arm, name in DUEL_ARMS.items():
        count = groups[arm]
        lines.append(f'| {name} | {sum(count.values())} | {count["won"]} | {count["died"]} | {count["escaped"]} | '
                     f'{count["interrupted"]} / {count["timed_out"]} / {count["no_contact"]} | {count["open"]} |')
    return lines


def render(snapshot, profiles, events, talents, run, status, spell_names):
    if snapshot.get('exercise') == 'mass':
        return mass_report.summary(snapshot, profiles, events, run, status, speed(snapshot['clock']))
    players = snapshot['players']
    druids = list(druid_slots(snapshot, profiles, events))
    attempts = sum(len(guids) for _, _, _, guids in druids)
    rounds = sum(outcomes(events, guids)['round_end'] for _, _, _, guids in druids)
    mage = mage_duel_comparison(events.duel_trials, snapshot.get('mage_duel', False))
    title = 'Учебные сессии' if mage else 'Учебные сессии друидов'
    lines = [f'# {title} · {run}', '',
             f'{status} Снимок от {snapshot["utc"]}, PID {snapshot["pid"]}.',
             f'Всего попыток{" друидов" if mage else ""} {attempts}, '
             f'завершённых раундов {rounds}. {speed(snapshot["clock"])}', '',
             '| Слот | Билд | Уровень в мире / БД | Попытки | Раунды | Убийства | Выходы из боя | Решения об отходе | Подтверждённые отходы | Смерти | Сбои подготовки | Раунды без продолжения |',
             '|---:|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|']
    for slot, guid, profile, guids in druids:
        observed = events.level.get(guid, '—')
        saved = players.get(guid, {}).get('level', '—')
        count = outcomes(events, guids)
        lines.append(f'| {slot} | {profile.build} | {observed} / {saved} | {len(guids)} | '
                     f'{count["round_end"]} | {count["kill"]} | {count["combat_end"]} | '
                     f'{count["escape_decision"]} | {count["escaped"]} | {count["death"]} | '
                     f'{count["training_setup_failed"]} | {count["training_exhausted"]} |')
    lines.extend(control_comparison(events.control_trials))
    lines.extend(caster_comparison(events.caster_trials, snapshot.get('exercise') == 'caster'))
    lines.extend(equal_comparison(events.equal_trials, events.control_trials, events.caster_trials,
                                  snapshot.get('exercise') == 'equal'))
    lines.extend(mage)
    lines.extend(druid_slot_sections(druids, snapshot, events, talents, spell_names))
    return '\n'.join(lines) + '\n'


def druid_slot_sections(druids, snapshot, events, talents, spell_names):
    players = snapshot['players']
    lines = []
    for slot, guid, profile, guids in druids:
        role = ROLE_NAMES[profile.role]
        lines.extend(['', f'## Слот {slot} · {profile.build} · {role} · стартовый уровень {profile.level}', ''])
        extra = ', '.join(str(prior) for prior in guids if prior != guid)
        details = slot_details(guid, profile, players.get(guid, {}), events, talents)
        details.extend(ability_details(events.abilities.get(guid), spell_names))
        details.append(cast_details(events, guids, spell_names))
        details.extend(druid_action_details(events, guids, spell_names))
        details.extend(combat_quality(events, guids))
        details.append(f'В завершённых раундах проведено боёв {sum(events.round_fights[g] for g in guids)}.')
        details.extend(session_outcomes(snapshot, events, guids))
        progress = snapshot['progress'].get(guid)
        if progress and progress['idle'] >= 120 and not events.counts[guid]['death']:
            details.append(f'За {progress["idle"]} игровых секунд не изменились '
                           'уровень, опыт, число убийств и закрытых раундов.')
        if extra:
            details.append(f'Текущий персонаж имеет GUID {guid}. В прежних попытках использовались {extra}.')
        lines.extend(f'- {detail}' for detail in details)
    return lines


def current_attempts(rows, roster, baseline):
    offset, since = baseline
    current = rows[offset:]
    if not offset:
        return current
    retained = []
    for slot, guid in enumerate(roster, 1):
        original = next((old for _, index, old, _ in current if index == slot), guid)
        if original:
            retained.append((since, slot, 0, original))
    return retained + current


def progress_state(previous, players, clock, events):
    game = clock.get('game', 0)
    if not game:
        return previous
    result = {}
    for guid, player in players.items():
        counts = events.counts[guid]
        marker = (player['level'], player['xp'], counts['kill'], counts['round_end'])
        old = previous.get(guid, {})
        changed = old.get('since', game) if tuple(old.get('marker', ())) == marker else game
        result[guid] = dict(marker=marker, since=changed, idle=max(0, (game - changed) // 1000))
    return result


def blocked_states(guids):
    reasons = {}
    for guid in sorted(guids):
        path = checked_path(ROOT / f'blocked-{guid}')
        if path.is_file():
            with path.open(encoding='utf-8', errors='replace') as source:
                reasons[guid] = source.readline(512).strip()
    return reasons


def capture(pid, events, folder, baseline, previous):
    raw_roster = text(ROOT / 'roster')
    raw_attempts = text(ROOT / 'attempts.tsv')
    roster = list(map(int, raw_roster.split()))
    attempts = [tuple(map(int, row.split())) for row in raw_attempts.splitlines()]
    exercise = text(folder / 'control-exercise').strip()
    size = 25 if exercise == 'mass' else 5
    if len(roster) != size or len(attempts) < max(1, baseline[0]) or any(len(row) != 4 for row in attempts):
        raise ValueError('Roster or attempt history has not been fully published')
    attempts = current_attempts(attempts, roster, baseline)
    events.read()
    guids = set(roster) | {row[3] for row in attempts}
    players = db_state(guids)
    clock = clock_state(pid)
    progress = progress_state(previous, players, clock, events)
    snapshot = dict(utc=datetime.now(timezone.utc).isoformat(timespec='seconds'),
                    pid=pid, roster=roster, attempts=attempts, players=players,
                    clock=clock, clockRate=text(ROOT / 'clock.rate').strip(),
                    progress=progress, blocked=blocked_states(roster),
                    exercise=exercise,
                    mage_duel=(folder / 'duel.tsv').is_file())
    atomic_write(folder / 'roster', raw_roster)
    atomic_write(folder / 'attempts.tsv', ''.join('\t'.join(map(str, row)) + '\n' for row in attempts))
    atomic_write(folder / 'snapshot.json', json.dumps(snapshot, ensure_ascii=False, indent=2) + '\n')
    with checked_path(folder / 'snapshots.jsonl').open('a', encoding='utf-8') as stream:
        stream.write(json.dumps(snapshot, ensure_ascii=False) + '\n')
    return snapshot


def publish(folder, run, report):
    atomic_write(folder / 'summary.md', report)
    if text(ROOT.parent / '.training-run').strip() == run:
        current = report.replace('](mass_encounters.jsonl)', f']({run}/mass_encounters.jsonl)')
        current = current.replace('](mass_open.jsonl)', f']({run}/mass_open.jsonl)')
        current = current.replace('](mass_quality.json)', f']({run}/mass_quality.json)')
        current = current.replace('](mass_run.json)', f']({run}/mass_run.json)')
        atomic_write(DATASETS / 'current.md', current)


def baseline():
    offsets = list(map(int, text(ROOT.parent / '.training-baseline').split()))
    if offsets and (len(offsets) not in (2, 3) or min(offsets) < 0):
        raise ValueError('Invalid checkpoint history offsets')
    return (offsets + [0, 0, 0])[:3]


def copy_watch_inputs(pid, folder, run, is_mass):
    mass_inputs = ('mass-opponents.tsv', 'mass-neighbors.tsv', 'mass-elites.tsv', 'elite-supplies.tsv',
                   'mass.json', 'field-trials', 'field-b5-run', 'field-b5.json', 'field-trial-travel-form', 'field-trial-midfight') if is_mass else ()
    optional = {'control-exercise', 'duel.tsv', *mass_inputs}
    for name in ('profiles.json', 'profiles.tsv', 'clock.rate', 'objectives.tsv', 'control-exercise', 'duel.tsv', *mass_inputs):
        path = checked_path(ROOT / name)
        target = folder / name
        if (name not in optional or path.is_file()) and not target.exists():
            atomic_write(target, path.read_bytes())
    if is_mass:
        mass_report.archive_provenance(folder, run, pid, ('profiles.json', 'profiles.tsv', *mass_inputs),
                                       atomic_write, checked_path)


def read_report_profiles(is_mass):
    if is_mass:
        return mass_report.load_profiles(ROOT / 'profiles.json'), {}, {}
    talents = druid_talents()
    return read_profiles(ROOT / 'profiles.json', talents), talents, dbc_spell_names()


def finish_mass_archive(events):
    try:
        events.read()
    except (OSError, ValueError) as error:
        events.mass_trials.note_export_error('final_read_errors')
        print(f'Финальный журнал прочитан не полностью: {error}', flush=True)
    if events.trailing_bytes:
        events.mass_trials.note_export_error('incomplete_tail_bytes', events.trailing_bytes)


def archive_matches(folder):
    for source in (*ROOT.glob('field-match-*.jsonl'), *ROOT.glob('trace-*.jsonl')):
        if not re.fullmatch(r'(?:field-match|trace)-[0-9]+\.jsonl', source.name):
            continue
        mark = checked_path(ROOT.parent / ('.' + source.name + '.offset'))
        start = int(mark.read_text()) if mark.is_file() else 0
        dest = checked_path(folder / source.name)
        offset = start + (dest.stat().st_size if dest.exists() else 0)
        with checked_path(source).open('rb') as stream:
            stream.seek(offset)
            chunk = stream.read()
        end = chunk.rfind(b'\n') + 1
        if end:
            with dest.open('ab') as out:
                out.write(chunk[:end])


def watch_running(pid, folder, run):
    is_mass = text(ROOT / 'control-exercise').strip() == 'mass'
    profiles, talents, spell_names = read_report_profiles(is_mass)
    copy_watch_inputs(pid, folder, run, is_mass)
    event_offset, attempt_offset, since = baseline()
    events = Events(folder, event_offset)
    snapshot = None
    previous = {}
    if is_mass:
        from field_study import StudyWriter
        study = StudyWriter(folder)

    def publish_snapshot(status, final=False):
        if is_mass:
            try:
                events.mass_trials.publish(folder, run, atomic_write, checked_path)
                archive_matches(folder)
            except OSError as error:
                events.mass_trials.note_export_error('artifact_write_errors')
                print(f'Массовая выгрузка будет повторена: {error}', flush=True)
            else:
                # A delayed branch has a common treatment prefix. It cannot
                # be used as a baseline from the start of the pull.
                if not (folder / 'field-trial-midfight').exists():
                    study.update(len(events.mass_trials.finished), final)
        if snapshot:
            publish(folder, run, render(snapshot, profiles, events, talents, run, status, spell_names))

    while world_running(pid):
        try:
            snapshot = capture(pid, events, folder, (attempt_offset, since), previous)
        except (OSError, ValueError, subprocess.SubprocessError) as error:
            print(f'Снимок пропущен: {error}', flush=True)
            if is_mass:
                events.mass_trials.note_export_error('snapshot_errors')
            publish_snapshot('Последнее чтение снимка завершилось ошибкой.')
        else:
            previous = snapshot['progress']
            if not world_running(pid):
                break
            publish_snapshot('Мир запущен.')
        time.sleep(10)
    if is_mass:
        finish_mass_archive(events)
    publish_snapshot('Процесс мира завершён.', final=True)


def watch(pid):
    if not world_running(pid):
        raise ValueError(f'PID {pid} is not the isolated training world')
    run = text(ROOT.parent / '.training-run').strip()
    if not re.fullmatch(r'[a-zA-Z0-9][a-zA-Z0-9_.-]{0,95}', run):
        raise ValueError('Invalid training run identifier')
    folder = checked_path(DATASETS / run)
    folder.mkdir(parents=True, exist_ok=True)
    with checked_path(folder / '.watch.lock').open('a', encoding='utf-8') as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        watch_running(pid, folder, run)
