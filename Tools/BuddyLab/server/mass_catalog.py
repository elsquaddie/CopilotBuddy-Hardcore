"""Build reproducible level pools from the private training DB and pinned Wrath DBCs."""
import argparse
from collections import Counter, defaultdict
from itertools import product
import math
from pathlib import Path
import struct

from training import TALENT_DBC, atomic_write, mysql


OUTPUT = Path(__file__).resolve().parent / 'training'
LEVELS = range(6, 31)
RADIUS = 45

# Ground-based world spawns only. Do not reproduce instance/quest scripts,
# seasonal spawns, combat-immune actors, vehicles or service NPCs in the arena.
SPAWNS = """
SELECT c.map, c.position_x, c.position_y, c.position_z,
       t.entry, t.minlevel, t.maxlevel, t.faction, t.AIName='SmartAI', t.rank
FROM creature c JOIN creature_template t ON t.entry=c.id
LEFT JOIN creature_template_movement m ON m.CreatureId=t.entry
WHERE c.map IN (0,1,530) AND c.spawnMask & 1 AND c.phaseMask & 1
  AND t.rank IN (0,1) AND t.minlevel<=30 AND t.maxlevel>=6 AND t.maxlevel-t.minlevel BETWEEN 0 AND 3
  AND t.type IN (1,2,3,4,5,6,7,9) AND t.npcflag=0 AND c.npcflag=0 AND t.VehicleId=0
  AND t.ScriptName='' AND c.ScriptName='' AND t.AIName IN ('','SmartAI')
  AND (t.unit_flags | c.unit_flags) & 0x02010182 = 0
  AND COALESCE(m.Ground,1)>0 AND COALESCE(m.Flight,0)=0 AND COALESCE(m.Rooted,0)=0
  AND NOT EXISTS (SELECT 1 FROM game_event_creature e WHERE e.guid=c.guid)
ORDER BY c.map,c.guid
"""
CASTS = """
SELECT entryorguid, action_param1, event_type, event_param1, target_type
FROM smart_scripts
WHERE source_type=0 AND entryorguid>0 AND action_type=11 AND event_chance>0
ORDER BY entryorguid,id
"""


def records(name, width):
    raw = (TALENT_DBC.parent / (name + '.dbc')).read_bytes()
    signature, count, fields, size, strings = struct.unpack_from('<4s4I', raw)
    if (signature, fields, size, len(raw)) != (b'WDBC', width, width * 4, 20 + size * count + strings):
        raise ValueError(f'Unexpected DBC layout for {name}')
    return struct.iter_unpack(f'<{fields}I', memoryview(raw)[20:20 + size * count])


def offensive_spells():
    durations = {row[0]: row[1] for row in records('SpellCastTimes', 4)}
    # SPELL_EFFECT_SCHOOL_DAMAGE in an actual non-instant spell.
    return {row[0] for row in records('Spell', 234)
            if 500 <= durations.get(row[28], 0) <= 8000 and 2 in row[71:74]}


def target_factions():
    # Tauren faction template 6. Exclude friendly and guard factions.
    factions = {f[0]: f for f in records('FactionTemplate', 14)}
    own = factions[6]
    return {i for i, f in factions.items()
            if (f[3] == 8 or i in (7, 189)) and not f[4] & own[3]
            and own[1] not in f[10:14] and f[1] not in own[10:14]}


def sql_rows(query):
    for line in mysql('USE acore_world;\n' + query + ';\n').splitlines():
        yield line.split('\t')


def cast_profiles():
    damage = offensive_spells()
    casts = {}
    for entry, spell, event, delay, target in (map(int, r) for r in sql_rows(CASTS)):
        casts.setdefault(entry, 0)
        # A timed combat event on victim/random hostile, not a buff or a death trigger.
        if event == 0 and delay <= 8000 and target in (2, 5, 6) and spell in damage:
            casts[entry] = spell
    return casts


def level_rows(entry, lo, hi, scripts, casts):
    spell = casts.get(entry, 0) if scripts else 0
    kind = 2 if spell else 3 if scripts and entry in casts else 1
    for level in range(max(6, lo), min(30, hi) + 1):
        yield level, kind, entry, lo, hi, spell


def nearby_pairs(spawns):
    grid = defaultdict(list)
    for world, pos, entry in spawns:
        x, y = (math.floor(v / RADIUS) for v in pos[:2])
        for dx, dy in product((-1, 0, 1), repeat=2):
            for other, template in grid.get((world, x + dx, y + dy), ()):
                if abs(pos[2] - other[2]) <= 6 and 2 <= math.dist(pos, other) <= RADIUS:
                    yield entry, template
                    yield template, entry
        grid[world, x, y].append((pos, entry))


def build():
    factions, casts = target_factions(), cast_profiles()
    templates, elites, spawns = {}, {}, []
    for world, x, y, z, *rest in sql_rows(SPAWNS):
        entry, lo, hi, faction, scripts, rank = map(int, rest)
        if faction in factions:
            if rank == 1:
                elites[entry] = lo, hi, scripts
                continue
            templates[entry] = lo, hi, scripts
            spawns.append((int(world), (float(x), float(y), float(z)), entry))
    levels = sorted(row for entry, data in templates.items() for row in level_rows(entry, *data, casts))
    pairs = sorted(set(nearby_pairs(spawns)))
    elite_levels = sorted(row for entry, data in elites.items() for row in level_rows(entry, *data, casts))
    return levels, pairs, elite_levels


def validate(levels, pairs, elites):
    counts = Counter(row[:2] for row in levels)
    missing = sorted(set(product(LEVELS, (1, 2, 3))) - counts.keys())
    if missing or not pairs:
        raise ValueError(f'Missing pools {missing}, neighbor count {len(pairs)}')
    casters = {r[2] for r in levels if r[1] == 2}
    print(f'{len(levels)} level rows, {len({r[2] for r in levels})} NPCs, '
          f'{len(casters)} casters, {len(pairs)} directed neighbor pairs')
    print('Smallest pools per level', [min(counts[lv, kind] for lv in LEVELS) for kind in (1, 2, 3)])
    if not elites or {r[2] for r in elites} & {r[2] for r in levels}:
        raise ValueError('Expected a separate, nonempty elite pool')
    print('Elite templates', len({r[2] for r in elites}), 'timed casters', len({r[2] for r in elites if r[1] == 2}),
          'missing levels', sorted(set(LEVELS) - {r[0] for r in elites}))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    levels, pairs, elites = build()
    validate(levels, pairs, elites)
    for name, rows in (('opponents', levels), ('neighbors', pairs), ('elites', elites)):
        path = OUTPUT / f'mass-{name}.tsv'
        data = ''.join('\t'.join(map(str, row)) + '\n' for row in rows)
        if args.check:
            if path.read_text() != data:
                raise ValueError(f'Outdated catalog {path.name}')
        else:
            atomic_write(path, data)


if __name__ == '__main__':
    main()
