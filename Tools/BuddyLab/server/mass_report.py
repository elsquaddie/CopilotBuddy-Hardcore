"""Read encounter-boundary events without folding later observations into features."""
import hashlib
import json
import os
from collections import Counter, defaultdict
from dataclasses import dataclass, field
from pathlib import Path


COMPOSITIONS = {1: 'melee', 2: 'caster', 3: 'pair', 4: 'mixed_pair', 5: 'triple', 6: 'reinforcement',
                7: 'elite', 8: 'elite_caster'}
ELITE_LAYOUTS = {'elite', 'elite_caster'}
SUPPLY_EVENTS = {'elite_supply_granted', 'elite_supply_use', 'elite_supply_effect',
                 'elite_supply_unconfirmed', 'elite_supply_ready', 'elite_supply_active',
                 'elite_supply_potion_consumed', 'elite_supply_potion_unattributed'}
ARMS = {1: 'usual', 2: 'active_control', 3: 'stand'}
OUTCOMES = {1: 'won', 2: 'died', 3: 'escaped', 4: 'interrupted', 5: 'timeout', 6: 'no_contact'}
COMPOSITION_NAMES = {
    'melee': 'один ближний', 'caster': 'заклинатель', 'pair': 'пара',
    'mixed_pair': 'смешанная пара', 'triple': 'тройка', 'reinforcement': 'подкрепление',
    'elite': 'элитный боец', 'elite_caster': 'элитный заклинатель',
}
ARM_NAMES = {'usual': 'штатная', 'active_control': 'активный контроль', 'stand': 'без отхода'}
REPORT_OUTCOMES = ('won', 'died', 'escaped', 'interrupted', 'timeout', 'no_contact', 'open', 'unverified')
ADMISSION_EVENTS = {'mass_setup_failed', 'mass_rejected', 'mass_slot_blocked', 'mass_cohort_skipped'}
BETWEEN_ENCOUNTERS = {'mass_match_wait', 'mass_match_admission_timeout',
                      'mass_marker_failed', 'mass_add_unavailable', 'mass_cleanup_wait',
                      'mass_slot_retry', 'mass_recovery_exit', 'mass_recovery_unsafe', 'mass_recovery_rebase'}
INTERRUPTIONS = {1: 'extra_attacker', 2: 'missing_npc', 3: 'uncredited_death',
                 4: 'other_victim', 5: 'other_attacker', 6: 'add_unavailable',
                 7: 'no_separation', 8: 'other_killer', 9: 'logout'}
INITIAL_EVENTS = {'mass_layout', 'mass_enemy', 'mass_features'}
ELITE_SNAPSHOT_EVENTS = {'mass_elite_opponent', 'mass_elite_stats', 'mass_elite_hero', 'mass_elite_aura',
                         'mass_elite_auras'}
CONFIRMED_CONTROL_EVENTS = {'trial_root_confirmed', 'caster_interrupt_confirmed', 'grasp_root'}


def load_profiles(path):
    profiles = json.loads(path.read_text(encoding='utf-8-sig'))
    if (not isinstance(profiles, list) or not all(isinstance(profile, dict) for profile in profiles)
        or [p.get('level') for p in profiles] != list(range(6, 31))):
        raise ValueError('Mass training requires 25 ordered profiles, one per level 6–30')
    return profiles


def actor_state(row, hp=None):
    return dict(hp=row.get('hp') if hp is None else hp, max_hp=row.get('max_hp'),
                mana=row.get('mana', row.get('hostiles')), max_mana=row.get('max_mana'),
                form=row.get('form'), map=row.get('map'),
                position=[row.get(axis) for axis in ('x', 'y', 'z')])


def sha256(path):
    with path.open('rb') as source:
        return hashlib.file_digest(source, 'sha256').hexdigest()


def archive_provenance(folder, run, pid, names, atomic_write, checked_path):
    path = checked_path(folder / 'mass_run.json')
    manifest = json.loads(path.read_text(encoding='utf-8')) if path.is_file() else {
        'schema_version': 1, 'run': run, 'inputs': {}, 'world_binaries': [],
    }
    for name in names:
        source = checked_path(folder / name)
        if source.is_file():
            manifest['inputs'][name] = sha256(source)
    if not any(entry['pid'] == pid and entry.get('sha256') for entry in manifest['world_binaries']):
        try:
            version = {'pid': pid, 'sha256': sha256(Path(f'/proc/{pid}/exe'))}
        except OSError as error:
            version = {'pid': pid, 'error': str(error)}
        manifest['world_binaries'].append(version)
    atomic_write(path, json.dumps(manifest, ensure_ascii=False, indent=2) + '\n')


def enemy_record(row):
    return dict(template=row['id'], level=row['before'], distance_yards=row['after'],
                hp=row.get('hostiles'))


def supply_record(row):
    result = dict(event=row['event'], id=row['id'], before=row['before'], after=row['after'],
                  world=row.get('world'))
    if 'hostiles' in row:
        result['aux'] = row['hostiles']
    if row.get('target_guid'):
        result['target_guid'] = row['target_guid']
    supply_details(result, row)
    return result


def supply_details(result, row):
    match row['event']:
        case 'elite_supply_granted' | 'elite_supply_unconfirmed' | 'elite_supply_potion_consumed' | 'elite_supply_potion_unattributed':
            result.update(quantity_before=row['before'], quantity_after=row['after'])
        case 'elite_supply_use':
            result.update(quantity_before=row['before'], expected_spell=row['after'], expected_aura=row.get('hostiles'))
        case 'elite_supply_effect':
            aura = row.get('hostiles')
            result.update(hp_before=row['before'], hp_after=row['after'],
                          effect='aura' if aura else 'healing', observed_aura=aura or None)
        case 'elite_supply_active':
            result['observed_aura'] = row.get('hostiles')
        case 'elite_supply_ready':
            result.update(potion_count=row['before'], buff_groups=row['after'], potion_spell=row.get('hostiles'))
        case 'potion_request':
            result['hp_at_request'] = row['before']


@dataclass
class Encounter:
    guid: int
    slot: int
    serial: int
    arm: str
    level: int
    build: str
    role: str
    started: dict
    primary: int | None
    layout: str | None = None
    planned: int | None = None
    natural_neighbors: bool | None = None
    initial: dict = field(default_factory=dict)
    reinforcements: dict = field(default_factory=dict)
    kills: set = field(default_factory=set)
    controls: Counter = field(default_factory=Counter)
    confirmed_controls: Counter = field(default_factory=Counter)
    hostile_casts: Counter = field(default_factory=Counter)
    native_spells: dict = field(default_factory=dict)
    decisions: list = field(default_factory=list)
    issues: set = field(default_factory=set)
    seal: dict | None = None
    terminal: dict | None = None
    interruption: dict = field(default_factory=dict)
    elite_opponents: dict = field(default_factory=dict)
    elite_base_damage: dict = field(default_factory=dict)
    elite_hero: dict | None = None
    starting_auras: list = field(default_factory=list)
    starting_aura_count: int | None = None
    prepared_supplies: list = field(default_factory=list)
    combat_supplies: list = field(default_factory=list)

    @classmethod
    def begin(cls, row):
        state = actor_state(row, row['after'])
        state.update(utc=row.get('utc'), world=row.get('world'))
        return cls(row['guid'], row['slot'], row['id'], ARMS.get(row['before'], 'unknown'),
                   row['level'], row.get('build'), row.get('role'), state, row.get('target_guid'))

    def add_enemy(self, row, late):
        target = row.get('target_guid')
        if not target:
            self.issues.add('missing_enemy_identity')
            return
        if target in self.initial or target in self.reinforcements:
            self.issues.add('duplicate_enemy_record')
            return
        if late:
            self.reinforcements[target] = enemy_record(row)
        elif self.seal is None:
            self.initial[target] = enemy_record(row)
        else:
            self.issues.add('initial_enemy_after_decision')

    def feature_issues(self):
        if self.seal is None:
            return {'missing_before_decision_seal'}
        issues = set()
        if not all((self.layout, self.build, ARM_NAMES.get(self.arm))):
            issues.add('missing_layout_or_profile')
        if len(self.initial) != self.seal['opponents_observed'] or self.primary not in self.initial:
            issues.add('initial_opponent_mismatch')
        hero = self.seal['hero']
        if not hero.get('max_hp') or hero.get('mana') is None:
            issues.add('missing_resource_snapshot')
        if not self.opponents_measured():
            issues.add('incomplete_opponent_snapshot')
        if self.layout in ELITE_LAYOUTS:
            issues.update(self.elite_feature_issues())
        return issues

    def opponents_measured(self):
        return all(item['level'] and item['hp'] is not None for item in self.initial.values())

    def elite_feature_issues(self):
        elite = self.elite_opponents.get(self.primary, {})
        opponent = self.initial.get(self.primary, {})
        issues = set()
        if (elite.get('rank') != 1 or elite.get('level') != opponent.get('level')
            or elite.get('template') != opponent.get('template')):
            issues.add('elite_rank_not_confirmed')
        if not elite.get('max_hp') or not self.elite_hero or self.primary not in self.elite_base_damage:
            issues.add('incomplete_elite_stats')
        if self.starting_aura_count is None:
            issues.add('elite_aura_scan_missing')
        elif self.starting_aura_count != len(self.starting_auras):
            issues.add('elite_aura_count_mismatch')
        return issues

    def elite_features(self):
        return {
            'opponents': [self.elite_opponents[guid] | self.elite_base_damage.get(guid, {})
                          for guid in self.initial if guid in self.elite_opponents],
            'hero': self.elite_hero,
            'active_auras': self.starting_auras,
            'aura_scan_verified': self.starting_aura_count is not None
                and self.starting_aura_count == len(self.starting_auras),
        }

    def matches_terminal_target(self, row):
        target = row.get('target_guid')
        return not self.primary or not target or self.primary == target

    def cohort(self):
        ordinal = self.serial - self.slot * 1_000_000
        return self.serial - (ordinal - 1) % 3 if 1 <= ordinal < 1_000_000 else None

    def outcome(self):
        if not self.terminal:
            return {'status': 'open'}
        result = self.terminal.copy()
        if result['status'] == 'won':
            expected = self.initial.keys() | self.reinforcements.keys()
            if (not self.seal or len(self.initial) != self.seal['opponents_observed'] or not expected
                or expected != self.kills or (self.planned and len(expected) < self.planned)):
                result.update(status='unverified', reason='incomplete_exact_kill_evidence')
        return result

    def as_example(self, run):
        issues = self.issues | self.feature_issues()
        result = self.outcome()
        features = None
        if self.seal is not None:
            features = {
                'level': self.level, 'build': self.build, 'role': self.role,
                'initial_opponents': list(self.initial.values()), **self.seal,
            }
            if self.layout in ELITE_LAYOUTS:
                features['elite'] = self.elite_features()
        example = {
            'schema_version': 1, 'run': run, 'encounter_id': self.serial,
            'player_guid': self.guid, 'slot': self.slot,
            'assignment': {'level': self.level, 'build': self.build, 'role': self.role,
                           'tactic': self.arm, 'planned_composition': self.layout,
                           'native_neighbor_group': self.natural_neighbors, 'cohort': self.cohort()},
            'start': self.started,
            'features': features,
            'later_decision_observations': self.decisions,
            'outcome': result,
            'evidence': {
                'primary_guid': self.primary, 'planned_opponents': self.planned,
                'initial_opponent_guids': list(self.initial), 'exact_kill_guids': sorted(self.kills),
                'reinforcements': [{'guid': guid, **enemy} for guid, enemy in self.reinforcements.items()],
                'control_actions': dict(sorted(self.controls.items())),
                'confirmed_control_effects': dict(sorted(self.confirmed_controls.items())),
                'observed_hostile_spells': dict(sorted(self.hostile_casts.items())),
                'native_spells_by_opponent': dict(sorted(self.native_spells.items())),
            },
            'quality': {'features_complete': not issues, 'issues': sorted(issues),
                        'usable_for_binary_win': not issues and result['status'] in {'won', 'died', 'escaped'}},
        }
        if self.layout in ELITE_LAYOUTS:
            example['evidence']['elite_supplies'] = {'before_pull': self.prepared_supplies, 'during_bout': self.combat_supplies}
        return example


class MassTrials:
    def __init__(self):
        self.encounters = {}
        self.by_serial = {}
        self.active = {}
        self.open_cases = {}
        self.retreat_ends = set()
        self.finished = []
        self.pending_supplies = defaultdict(list)
        self.supply_events = Counter()
        self.supply_requests = {}
        self.late_supply_results = []
        self.quality = Counter()
        self.rejected = Counter()
        self.revision = 0
        self.saved_revision = None
        self.finished_written = 0
        self.finished_bytes = None

    def begin(self, row):
        key = row['guid'], row['id']
        if key in self.encounters:
            self.quality['duplicate_begin'] += 1
            return
        if previous := self.active.get(row['guid']):
            previous.issues.add('new_begin_without_terminal')
        trial = Encounter.begin(row)
        self.encounters[key] = trial
        self.open_cases[key] = trial
        self.by_serial[trial.serial] = trial
        self.active[row['guid']] = trial

    def closing_encounter(self, row, restart):
        trial = self.encounters.get((row['guid'], row['id']))
        if not trial and restart:
            prior = self.by_serial.get(row['id'])
            if prior and prior.slot == row['slot']:
                trial = prior
        return trial

    def finish(self, row):
        restart = row['event'] == 'mass_restart_interrupted'
        trial = self.closing_encounter(row, restart)
        if not trial:
            self.quality['restart_without_begin' if restart else 'end_without_begin'] += 1
            return
        if trial.terminal:
            if trial.terminal.get('reason') != 'world_restart':
                self.quality['duplicate_terminal'] += 1
            return
        if not trial.matches_terminal_target(row):
            trial.issues.add('end_target_mismatch')
            return
        if restart:
            self.quality['restarted_encounters'] += 1
            trial.terminal = {'status': 'interrupted', 'reason': 'world_restart'}
        else:
            trial.terminal = {'status': OUTCOMES.get(row['before'], 'unverified'),
                              'server_code': row['before'], 'elapsed_game_ms': row['after'],
                              'hero': actor_state(row), **trial.interruption}
        if self.active.get(trial.guid) is trial:
            self.active.pop(trial.guid)
        self.open_cases.pop((trial.guid, trial.serial))
        self.finished.append(trial)

    def retreat_end(self, row):
        # EndMass posts this readback after the terminal record, never as a new encounter.
        key = row['guid'], row['id']
        trial = self.encounters.get(key)
        terminal = trial.terminal if trial else None
        if not terminal or (terminal.get('server_code'), terminal.get('elapsed_game_ms')) != (row['before'], row['after']):
            self.quality['unmatched_retreat_end'] += 1
        elif key in self.retreat_ends:
            self.quality['duplicate_retreat_end'] += 1
        else:
            self.retreat_ends.add(key)
            self.quality['mass_field_retreat_end'] += 1

    def take(self, row):
        self.revision += 1
        event = row['event']
        if event == 'mass_begin':
            self.begin(row)
        elif event in {'mass_end', 'mass_restart_interrupted'}:
            self.finish(row)
        elif event == 'mass_field_retreat_end':
            self.retreat_end(row)
        elif event in ADMISSION_EVENTS:
            self.quality[event] += 1
            code = row['after'] if event in {'mass_setup_failed', 'mass_cohort_skipped'} else row['before']
            self.rejected[row['level'], event, code] += 1
            if event == 'mass_cohort_skipped':
                self.quality['cohort_attempts_skipped'] += row['before']
        elif event in BETWEEN_ENCOUNTERS:
            self.quality[event] += 1
        elif trial := self.active.get(row['guid']):
            self.observe(trial, row)
        else:
            self.quality['event_without_active_encounter'] += 1

    def supply(self, row):
        event = row['event']
        guid = row['guid']
        trial = self.active.get(guid)
        if event == 'potion_request' and (not trial or trial.layout not in ELITE_LAYOUTS):
            return
        self.revision += 1
        self.supply_events[event] += 1
        entry = supply_record(row)
        if event == 'potion_request':
            self.link_potion_request(guid, trial, entry)
        if self.link_supply_result(guid, event, entry, trial):
            return
        if not trial or trial.layout not in ELITE_LAYOUTS:
            self.pending_supplies[guid].append(entry)
        elif trial.seal is None:
            trial.prepared_supplies.append(entry)
        else:
            trial.combat_supplies.append(entry)

    def link_potion_request(self, guid, trial, entry):
        ready = next((row for row in reversed(trial.prepared_supplies) if row['event'] == 'elite_supply_ready'), None)
        if ready and ready['id']:
            entry['prepared_potion'] = ready['id']
            self.supply_requests[guid, ready['id']] = ('during_bout', trial)

    def link_supply_result(self, guid, event, entry, trial):
        key = guid, entry['id']
        if event == 'elite_supply_use':
            during = trial and trial.layout in ELITE_LAYOUTS and trial.seal
            self.supply_requests[key] = ('during_bout', trial) if during else ('before_pull', None)
        if event not in {'elite_supply_effect', 'elite_supply_unconfirmed'}:
            return False
        phase, origin = self.supply_requests.pop(key, (None, None))
        if phase:
            entry['request_phase'] = phase
        if not origin:
            return False
        entry['requested_in_encounter'] = origin.serial
        if not origin.terminal:
            return False
        self.late_supply_results.append({'guid': guid, **entry})
        return True

    def observe(self, trial, row):
        event = row['event']
        if event in {'mass_layout', 'mass_features', 'mass_decision', 'mass_interrupt'} and row['id'] != trial.serial:
            trial.issues.add('wrong_snapshot_serial')
            return
        if event == 'mass_interrupt':
            reason = INTERRUPTIONS.get(row['before'], 'unknown')
            trial.interruption = dict(reason=reason, npc_guid=row.get('target_guid'),
                                      actor_template=row['after'], actor_guid=row.get('hostiles'))
            self.quality[f'interrupt_{reason}'] += 1
        elif event in ELITE_SNAPSHOT_EVENTS:
            self.observe_elite(trial, row)
        elif event in INITIAL_EVENTS:
            self.observe_initial(trial, row)
        else:
            self.observe_combat(trial, row)

    def observe_initial(self, trial, row):
        match row['event']:
            case 'mass_layout' if trial.seal is None:
                trial.layout, trial.planned = COMPOSITIONS.get(row['before']), row['after']
                if 'hostiles' in row:
                    trial.natural_neighbors = bool(row['hostiles'])
                if trial.layout in ELITE_LAYOUTS:
                    trial.prepared_supplies.extend(self.pending_supplies.pop(trial.guid, []))
            case 'mass_enemy':
                trial.add_enemy(row, False)
            case 'mass_features' if trial.seal is None:
                trial.seal = dict(opponents_observed=row['before'], ambient_hostiles=row['after'],
                                  utc=row.get('utc'), world=row.get('world'), hero=actor_state(row))

    @staticmethod
    def elite_snapshot_issue(trial, row):
        if trial.seal is not None:
            return 'elite_snapshot_after_decision'
        event = row['event']
        if event in {'mass_elite_hero', 'mass_elite_auras'} and row['id'] != trial.serial:
            return 'wrong_elite_snapshot_serial'
        if row.get('target_guid') != trial.primary:
            return 'elite_snapshot_target_mismatch'
        return None

    def observe_elite(self, trial, row):
        if issue := self.elite_snapshot_issue(trial, row):
            trial.issues.add(issue)
            return
        target = row.get('target_guid')
        match row['event']:
            case 'mass_elite_opponent' if target:
                trial.elite_opponents[target] = dict(template=row['id'], rank=row['before'], level=row['after'],
                                                     max_hp=row.get('hostiles'))
            case 'mass_elite_stats' if target:
                trial.elite_base_damage[target] = dict(base_melee_min=row['before'], base_melee_max=row['after'])
            case 'mass_elite_hero':
                trial.elite_hero = dict(max_hp=row['before'], armor=row['after'], max_mana=row.get('hostiles'))
            case 'mass_elite_aura':
                trial.starting_auras.append(dict(spell=row['id'], remaining_ms=row['before'], stacks=row['after']))
            case 'mass_elite_auras':
                trial.starting_aura_count = row['before']

    def observe_combat(self, trial, row):
        match row['event']:
            case 'mass_add':
                trial.add_enemy(row, True)
            case 'mass_kill':
                self.observe_kill(trial, row)
            case 'mass_control':
                trial.controls[f'{row["before"]}:{row["id"]}'] += 1
            case 'mass_enemy_spell':
                self.observe_native_spell(trial, row)
            case 'mass_hostile_cast':
                trial.hostile_casts[str(row['id'])] += 1
            case 'mass_decision':
                trial.decisions.append(dict(kind={1: 'roots', 2: 'caster_response'}.get(row['before'], 'unknown'),
                                            world=row.get('world'), target_guid=row.get('target_guid'),
                                            target_hp=row['after'], hero=actor_state(row)))

    @staticmethod
    def observe_kill(trial, row):
        if row.get('hostiles') != trial.serial:
            trial.issues.add('kill_serial_mismatch')
        elif target := row.get('target_guid'):
            trial.kills.add(target)

    @staticmethod
    def observe_native_spell(trial, row):
        if target := row.get('target_guid'):
            trial.native_spells[target] = row['id']

    def confirm_control(self, row):
        if (trial := self.active.get(row['guid'])) and row['event'] in CONFIRMED_CONTROL_EVENTS:
            trial.confirmed_controls[f'{row["event"]}:{row["id"]}'] += 1
            self.revision += 1

    def quality_summary(self):
        counts = Counter(self.quality)
        for trial in self.encounters.values():
            counts.update(trial.issues | trial.feature_issues())
            counts[f'outcome_{trial.outcome()["status"]}'] += 1
        counts['encounters'] = len(self.encounters)
        return dict(sorted(counts.items()))

    def note_export_error(self, key, count=1):
        self.quality[key] += count
        self.revision += 1

    def publish_finished(self, path, run, atomic_write):
        # The first publication after a watcher restart is always rebuilt from its replay of events.jsonl.
        # A short write in this watcher is detected by file length on retry and also forces a rebuild.
        if self.finished_bytes is None or not path.is_file() or path.stat().st_size != self.finished_bytes:
            data = encode_rows(self.finished, run)
            atomic_write(path, data)
            self.finished_bytes = len(data)
            self.finished_written = len(self.finished)
            return
        if self.finished_written == len(self.finished):
            return
        data = encode_rows(self.finished[self.finished_written:], run)
        with path.open('ab') as stream:
            if os.fstat(stream.fileno()).st_size != self.finished_bytes:
                self.finished_bytes = None
                raise OSError('Mass encounter export size changed before append')
            if stream.write(data) != len(data):
                raise OSError('Incomplete mass encounter append')
        self.finished_bytes += len(data)
        self.finished_written = len(self.finished)

    def publish(self, folder, run, atomic_write, checked_path):
        if self.saved_revision == self.revision:
            return
        self.publish_finished(checked_path(folder / 'mass_encounters.jsonl'), run, atomic_write)
        atomic_write(checked_path(folder / 'mass_open.jsonl'), encode_rows(self.open_cases.values(), run))
        failures = [dict(level=level, event=event, code=code, count=count)
                    for (level, event, code), count in sorted(self.rejected.items())]
        strata = count_by(self.encounters.values(), lambda t: (t.level, t.build or '', t.layout or 'unknown', t.arm))
        grouped = [dict(level=level, build=build, composition=composition, tactic=arm, counts=dict(counts))
                   for (level, build, composition, arm), counts in sorted(strata.items())]
        metadata = dict(schema_version=1, run=run, features_sealed_by='mass_features',
                        finished_rows=self.finished_written, finished_file_bytes=self.finished_bytes,
                        open_rows=len(self.open_cases), quality=self.quality_summary(), rejected=failures, strata=grouped,
                        reader=dict(accept_newline_terminated_rows_only=True, finished_overrides_open=True))
        if self.supply_events:
            metadata['elite_supplies'] = {
                'events': dict(sorted(self.supply_events.items())),
                'not_linked_to_started_elite': sum(map(len, self.pending_supplies.values())),
                'observed_after_encounter_end': self.late_supply_results,
            }
        atomic_write(checked_path(folder / 'mass_quality.json'), json.dumps(metadata, ensure_ascii=False, indent=2) + '\n')
        self.saved_revision = self.revision


def encode_rows(trials, run):
    return ''.join(json.dumps(trial.as_example(run), ensure_ascii=False) + '\n' for trial in trials).encode('utf-8')


def count_by(trials, key):
    groups = defaultdict(Counter)
    for trial in trials:
        group = groups[key(trial)]
        group['encounters'] += 1
        group[trial.outcome()['status']] += 1
    return groups


def outcome_cells(count):
    return ' | '.join(str(count[kind]) for kind in REPORT_OUTCOMES)


def elite_summary(trials):
    elites = [trial for trial in trials if trial.layout in ELITE_LAYOUTS]
    if not elites:
        return []
    groups = count_by(elites, lambda trial: (trial.layout, trial.arm))
    for trial in elites:
        count = groups[trial.layout, trial.arm]
        count['verified_rank'] += 'elite_rank_not_confirmed' not in trial.elite_feature_issues()
        count['auras_before_pull'] += len(trial.starting_auras)
        for entry in trial.prepared_supplies + trial.combat_supplies:
            count[entry['event']] += 1
            if entry['event'] == 'elite_supply_effect':
                count[entry['effect']] += 1
    lines = [
        '', '## Элитные противники', '',
        '| Состав | Тактика | Боёв / ранг подтверждён | Победы | Смерти | Отходы | Прервано | Тайм-аут | Нет контакта | Открыто | Не подтверждено | Ауры до боя | Баффы запрошены / подтверждены | Зелья запрошены / потрачены / с лечением | Не подтверждены расходники |',
        '|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|',
    ]
    for (layout, arm), count in sorted(groups.items()):
        lines.append(f'| {COMPOSITION_NAMES[layout]} | {ARM_NAMES.get(arm, "неизвестна")} | '
                     f'{count["encounters"]} / {count["verified_rank"]} | {outcome_cells(count)} | '
                     f'{count["auras_before_pull"]} | {count["elite_supply_use"]} / {count["aura"]} | '
                     f'{count["potion_request"]} / {count["elite_supply_potion_consumed"]} / {count["healing"]} | '
                     f'{count["elite_supply_unconfirmed"] + count["elite_supply_potion_unattributed"]} |')
    return lines


def summary(snapshot, profiles, events, run, status, clock):
    trials = list(events.mass_trials.encounters.values())
    levels = count_by(trials, lambda trial: trial.level)
    tactics = count_by(trials, lambda trial: (trial.layout or 'unknown', trial.arm))
    quality = events.mass_trials.quality_summary()
    totals = count_by(trials, lambda _: 'all')['all']
    complete = sum(not (trial.issues or trial.feature_issues()) for trial in trials)
    setup_failed = quality.get('mass_setup_failed', 0) + quality.get('mass_rejected', 0)
    online = sum(snapshot['players'].get(guid, {}).get('online', False) for guid in snapshot['roster'])
    replacements = sum(bool(old) for _, _, old, _ in snapshot['attempts'])
    lines = [
        f'# Массовая тренировка друидов · {run}', '',
        f'{status} Снимок от {snapshot["utc"]}. {clock}',
        f'В мире {online}/{len(profiles)}. Замен персонажей {replacements}, сигналов сбоя подготовки {setup_failed}. '
        f'Заблокировано слотов {quality.get("mass_slot_blocked", 0)}, пропущено когорт {quality.get("mass_cohort_skipped", 0)}.',
        f'Зарегистрировано боёв {len(trials)}, с полным снимком до решения {complete}. '
        f'Подтверждённых побед {totals["won"]}, открытых {totals["open"]}, '
        f'исходов без достаточного подтверждения {totals["unverified"]}.',
        f'Подтверждённых прерываний при перезапуске {quality.get("restarted_encounters", 0)}, '
        f'перезапусков без начальной записи {quality.get("restart_without_begin", 0)}.',
        '', '[Завершённые бои](mass_encounters.jsonl) · [Открытые бои](mass_open.jsonl) · '
        '[Контроль качества](mass_quality.json) · [Версия и входные данные](mass_run.json)',
        '', '## Уровни и билды', '',
        '| Уровень | Билд | Боёв | Победы | Смерти | Отходы | Прервано | Тайм-аут | Нет контакта | Открыто | Не подтверждено |',
        '|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|',
    ]
    for profile in profiles:
        level, build = profile['level'], profile['build']
        counts = levels[level]
        lines.append(f'| {level} | {build} | {counts["encounters"]} | {outcome_cells(counts)} |')
    lines.extend([
        '', '## Состав противников и тактика', '',
        '| Состав | Тактика | Боёв | Победы | Смерти | Отходы | Прервано | Тайм-аут | Нет контакта | Открыто | Не подтверждено |',
        '|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|',
    ])
    for (composition, arm), counts in sorted(tactics.items()):
        lines.append(f'| {COMPOSITION_NAMES.get(composition, "неизвестен")} | {ARM_NAMES.get(arm, "неизвестна")} | '
                     f'{counts["encounters"]} | {outcome_cells(counts)} |')
    lines.extend(elite_summary(trials))
    return '\n'.join(lines) + '\n'
