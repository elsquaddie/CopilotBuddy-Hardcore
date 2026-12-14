"""Prepare and observe the isolated BuddyLab druid world."""
import argparse
from dataclasses import dataclass
import grp
import json
import math
import os
from pathlib import Path
import re
import stat
import struct
import subprocess
import tempfile
import time


LAB = Path('/opt/buddylab/druid-training')
ROOT = LAB / 'core/hardcore'
WORLD = LAB / 'worldserver'
SOCKET = LAB / 'socket/mysql.sock'
TALENT_DBC = Path('/opt/buddylab/playerbots/runtime/leveling-assets/dbc/Talent.dbc')
DATASETS = Path(__file__).resolve().parents[1] / 'datasets/training'
DB_GUARD = f"@@datadir='{LAB}/data/' AND @@skip_networking=1"
MYSQL = ['mysql', '--no-defaults', '--protocol=socket', f'--socket={SOCKET}', '-uroot', '-BN']
RESERVE = ("c.class=11 AND c.race=6 AND c.level=1 AND c.xp=0 AND c.totaltime=0 "
           "AND c.health>0 AND c.online=0 AND a.online=0 AND a.username LIKE 'labpb%'")


def checked_path(path):
    for component in (*reversed(path.parents), path):
        if component.is_symlink():
            raise ValueError(f'Symbolic link refused: {component}')
    return path


def mysql(sql, *, mutation=False):
    checked_path(LAB / 'data')
    if not stat.S_ISSOCK(checked_path(SOCKET).stat().st_mode):
        raise ValueError(f'Expected a local MySQL socket at {SOCKET}')
    identity = subprocess.run(
        MYSQL, input='SELECT @@datadir,@@skip_networking;\n',
        text=True, capture_output=True, check=True, timeout=15,
    ).stdout.strip()
    if identity != f'{LAB}/data/\t1':
        raise ValueError('Training MySQL identity check failed')
    if mutation:
        require_stopped()
    return subprocess.run(MYSQL, input=sql, text=True, encoding='utf-8',
                          capture_output=True, check=True, timeout=30).stdout


def world_running(pid):
    try:
        return Path(f'/proc/{pid}/exe').readlink() == WORLD
    except (FileNotFoundError, PermissionError, ProcessLookupError):
        return False


def require_stopped():
    if any(world_running(entry.name) for entry in Path('/proc').iterdir()
           if entry.name.isdecimal()):
        raise ValueError('Stop the training world before preparing a roster')
    roster = checked_path(ROOT / 'roster')
    if roster.exists():
        raise ValueError(f'Training roster already exists: {roster}')


def atomic_write(path, data, *, world_writable=False):
    binary = isinstance(data, bytes)
    with tempfile.NamedTemporaryFile(mode='wb' if binary else 'w', dir=path.parent,
                                     encoding=None if binary else 'utf-8',
                                     delete=False) as stream:
        pending = Path(stream.name)
        try:
            stream.write(data)
            stream.flush()
            if world_writable:
                os.fchown(stream.fileno(), -1, grp.getgrnam('buddylab').gr_gid)
            os.fchmod(stream.fileno(), 0o664 if world_writable else 0o644)
            pending.replace(path)
        finally:
            pending.unlink(missing_ok=True)


@dataclass(frozen=True)
class Talent:
    tab: int
    row: int
    spells: tuple
    requires: tuple


def druid_talents(path=TALENT_DBC):
    data = path.read_bytes()
    magic, count, columns, record_size, strings = struct.unpack_from('<4s4I', data)
    if (magic, columns, record_size, len(data)) != (b'WDBC', 23, 92, 20 + count * 92 + strings):
        raise ValueError('Unexpected Talent.dbc schema')
    return {
        r[0]: Talent(r[1], r[2], r[4:9], tuple((prereq, rank + 1)
                    for prereq, rank in zip(r[13:16], r[16:19]) if prereq))
        for r in struct.iter_unpack('<23I', data[20:20 + count * 92])
        if r[1] in (281, 282, 283)
    }


@dataclass(frozen=True)
class Profile:
    level: int
    build: str
    role: str
    spawn: int
    zone: int
    points: tuple


def valid_number(value, low, high):
    return type(value) is int and low <= value <= high


def checked_talent(pair, talents, spent):
    if not isinstance(pair, list) or len(pair) != 2:
        raise ValueError(f'Invalid talent allocation: {pair!r}')
    talent_id, ranks = pair
    if not valid_number(talent_id, 1, 2**32 - 1) or not valid_number(ranks, 1, 5):
        raise ValueError(f'Invalid talent or rank: {pair!r}')
    talent = talents.get(talent_id)
    if not talent or talent_id in spent or not all(talent.spells[:ranks]):
        raise ValueError(f'Invalid druid talent: {pair!r}')
    return talent_id, ranks, talent


def learning_order(pairs, level, talents):
    if not isinstance(pairs, list):
        raise ValueError('Talent allocation must be a list of [ID, ranks]')
    spent = {}
    tabs = {}
    for pair in pairs:
        talent_id, ranks, talent = checked_talent(pair, talents, spent)
        if tabs.get(talent.tab, 0) < talent.row * 5:
            raise ValueError(f'Talent {talent_id} needs more points in its tree')
        if any(spent.get(key, 0) < rank for key, rank in talent.requires):
            raise ValueError(f'Talent {talent_id} has an unmet prerequisite')
        spent[talent_id] = ranks
        tabs[talent.tab] = tabs.get(talent.tab, 0) + ranks
    budget = max(0, level - 9)
    if sum(spent.values()) != budget:
        raise ValueError(f'Level {level} must spend exactly {budget} points')
    return tuple(spent.items())


def read_profile(row, talents):
    level, build, role, spawn = (row[key] for key in ('level', 'build', 'role', 'spawn'))
    zone = row.get('zone', 0)
    if not valid_number(level, 6, 30) or not valid_number(spawn, 1, 2**32 - 1):
        raise ValueError(f'Invalid profile level or spawn: {row!r}')
    if not valid_number(zone, 0, 2**16 - 1):
        raise ValueError(f'Invalid fallback zone for creature {spawn}: {zone!r}')
    if not isinstance(build, str) or not re.fullmatch('[a-z]+(?:-[a-z]+)*', build):
        raise ValueError(f'Invalid profile build: {build!r}')
    min_level = {'caster': 6, 'bear': 10, 'cat': 20}.get(role)
    if min_level is None or level < min_level:
        raise ValueError(f'Invalid role for level {level}: {role!r}')
    return Profile(level, build, role, spawn, zone, learning_order(row['points'], level, talents))


def read_profiles(path, talents, *, mass=False):
    rows = json.loads(path.read_text(encoding='utf-8-sig'))
    count = 25 if mass else 5
    if not isinstance(rows, list) or len(rows) != count:
        raise ValueError(f'Expected exactly {count} druid profiles')
    profiles = [read_profile(row, talents) for row in rows]
    if len({p.spawn for p in profiles}) != count:
        raise ValueError(f'Expected {count} distinct spawn GUIDs')
    if mass and [p.level for p in profiles] != list(range(6, 31)):
        raise ValueError('Mass profiles must cover levels 6 through 30 in order')
    if not mass and any(p.level < 10 for p in profiles):
        raise ValueError('Five-slot training profiles start at level 10')
    return profiles


@dataclass(frozen=True)
class Spawn:
    map_id: int
    zone: int
    x: float
    y: float
    z: float
    orientation: float


def lookup_spawns(profiles):
    fallback = {p.spawn: p.zone for p in profiles}
    ids = ','.join(map(str, fallback))
    lines = mysql(f"""SELECT guid,map,zoneId,position_x,position_y,position_z,orientation
                      FROM acore_world.creature WHERE guid IN ({ids}) AND spawnMask & 1;""")
    spawns = {}
    for line in lines.splitlines():
        guid, map_id, zone, *position = line.split('\t')
        xyz_o = tuple(map(float, position))
        if not all(map(math.isfinite, xyz_o)):
            raise ValueError(f'Invalid position for creature {guid}')
        guid = int(guid)
        zone = int(zone) or fallback[guid]
        if not zone:
            raise ValueError(f'Creature {guid} needs a fallback zone in the profile')
        spawns[guid] = Spawn(int(map_id), zone, *xyz_o)
    if len(spawns) != len(profiles):
        raise ValueError('Some configured creature GUIDs lack normal-difficulty spawns')
    return spawns


def reserves(count):
    rows = mysql(f"""SELECT MIN(c.guid) FROM acore_characters.characters c
                     JOIN acore_auth.account a ON a.id=c.account
                     WHERE {RESERVE} GROUP BY c.account ORDER BY MIN(c.guid) LIMIT {count};""")
    guids = [int(row) for row in rows.splitlines()]
    if len(guids) != count:
        raise ValueError(f'Expected {count} unused reserve druids on separate accounts, found {len(guids)}')
    return guids


def place_druids(placements):
    ids = ','.join(str(guid) for guid, _ in placements)
    sql = [f"""START TRANSACTION;
        SET @eligible = (SELECT COUNT(DISTINCT c.account) FROM acore_characters.characters c
                         JOIN acore_auth.account a ON a.id=c.account
                         WHERE c.guid IN ({ids}) AND {RESERVE}) = {len(placements)} AND {DB_GUARD};
        DELETE FROM acore_playerbots.playerbots_random_bots WHERE event='add' AND owner=0 AND @eligible;"""]
    for guid, spawn in placements:
        sql.append(f"""UPDATE acore_characters.characters SET
            map={spawn.map_id}, zone={spawn.zone}, position_x={spawn.x}, position_y={spawn.y},
            position_z={spawn.z}, orientation={spawn.orientation} WHERE guid={guid} AND @eligible;
            INSERT INTO acore_characters.character_homebind (guid,mapId,zoneId,posX,posY,posZ)
            SELECT {guid},{spawn.map_id},{spawn.zone},{spawn.x},{spawn.y},{spawn.z} WHERE @eligible
            ON DUPLICATE KEY UPDATE mapId={spawn.map_id}, zoneId={spawn.zone},
                posX={spawn.x},posY={spawn.y},posZ={spawn.z};""")
    sql.append('COMMIT; SELECT @eligible;')
    if mysql('\n'.join(sql), mutation=True).strip() != '1':
        raise ValueError('Training DB or druid reserves changed before prepare')


def format_profile(profile, spawn):
    fields = (profile.level, profile.build, profile.role, spawn.map_id,
              spawn.x, spawn.y, spawn.z, len(profile.points),
              *(value for pair in profile.points for value in pair))
    return '\t'.join(map(str, fields)) + '\n'


def scenario_placements(config, *, mass):
    profiles = read_profiles(checked_path(config), druid_talents(), mass=mass)
    spawns = lookup_spawns(profiles)
    if mass:
        positions = list(spawns.values())
        for index, here in enumerate(positions):
            for there in positions[:index]:
                if here.map_id == there.map_id and math.hypot(here.x - there.x, here.y - there.y) < 120:
                    raise ValueError('Mass training positions must be at least 120 yards apart')
    guids = reserves(len(profiles))
    return profiles, spawns, guids


def prepare(config, *, mass=False):
    if not config.is_absolute():
        raise ValueError('Prepare requires an absolute profile path')
    checked_path(ROOT)
    require_stopped()
    if not checked_path(LAB / 'ready').is_file():
        raise ValueError('Initialize the isolated training DB first')
    for name in ('clock.rate', 'objectives.tsv'):
        if not checked_path(ROOT / name).is_file():
            raise ValueError(f'Training runtime has not staged {name}')
    profiles, spawns, guids = scenario_placements(config, mass=mass)
    placements = [(guid, spawns[p.spawn]) for guid, p in zip(guids, profiles)]
    place_druids(placements)
    world = int(time.time())
    atomic_write(ROOT / 'profiles.tsv', ''.join(format_profile(p, spawns[p.spawn]) for p in profiles))
    atomic_write(ROOT / 'profiles.json', config.read_bytes())
    atomic_write(ROOT / 'attempts.tsv', ''.join(f'{world}\t{slot}\t0\t{guid}\n'
                 for slot, guid in enumerate(guids, 1)), world_writable=True)
    atomic_write(ROOT / 'roster', ''.join(f'{guid}\n' for guid in guids), world_writable=True)
    print('Учебные слоты подготовлены: ' + ', '.join(map(str, guids)))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='command', required=True)
    for command in ('prepare', 'validate'):
        scenario = commands.add_parser(command)
        scenario.add_argument('config', type=Path)
        scenario.add_argument('--mass', action='store_true')
    commands.add_parser('watch').add_argument('pid', type=int)
    options = parser.parse_args()
    try:
        if options.command == 'prepare':
            prepare(options.config, mass=options.mass)
        elif options.command == 'validate':
            profiles, _, guids = scenario_placements(options.config, mass=options.mass)
            print(f'Validated {len(profiles)} profiles and {len(guids)} distinct reserve accounts')
        else:
            from training_report import watch
            watch(options.pid)
    except (OSError, ValueError, KeyError, TypeError, struct.error, subprocess.SubprocessError) as error:
        parser.exit(1, f'{error}\n{getattr(error, "stderr", "") or ""}')


if __name__ == '__main__':
    main()
