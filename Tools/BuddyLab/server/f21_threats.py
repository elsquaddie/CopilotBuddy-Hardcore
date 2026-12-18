"""Local SmartAI threat cues. No character reads, writes or server commands.

A candidate spell is not proof of a cast. Export only combat events that
directly target the current victim. Timers are seconds, distances yards.
"""
import argparse
from collections import defaultdict
import json
from pathlib import Path
import struct
from tempfile import NamedTemporaryFile

from f2_travel import dbc, query

INDEX = Path(__file__).resolve().parents[1] / "datasets" / "world-index" / "local-threats.json"
ROOT, STUN = 26, 12
DAMAGE = {2, 17, 31, 58, 121}


def timers():
    # SmartScriptMgr.h: UPDATE_IC, AGGRO and RANGE, ACTION_CAST, TARGET_VICTIM.
    sql = """SELECT s.entryorguid, s.action_param1, s.event_type, s.event_flags,
        s.event_param1, s.event_param2, s.event_param3, s.event_param4,
        s.event_param5, s.event_param6
        FROM smart_scripts s JOIN creature_template t ON t.entry=s.entryorguid
        WHERE s.source_type=0 AND s.event_type IN (0,4,9) AND s.event_chance>0
        AND s.event_phase_mask=0 AND (s.event_flags & 30)=0
        AND s.action_type=11 AND s.target_type=2 AND t.AIName='SmartAI' AND t.minlevel<=30
        AND EXISTS (SELECT 1 FROM creature c WHERE c.id=t.entry AND c.map IN (0,1,530)
                    AND c.phaseMask & 1 AND c.spawnMask & 1)
        ORDER BY s.entryorguid,s.action_param1,s.id"""
    for row in query(sql):
        yield tuple(map(int, row))


def bounds(ranges, event, first, last):
    low, high = ranges
    if event == 9:
        return max(low, first), min(high, last)
    return low, high


def schedule(row):
    _, _, event, flags, first, last, repeat, maximum, _, _ = row
    if event == 4:
        first = last = 0
    if event == 4 or flags & 1:
        repeat = maximum = 0
    return dict(Delay=first/1000, MaxDelay=last/1000, Repeat=repeat/1000, MaxRepeat=maximum/1000)


def decode(row, spell, ranges, casts, durations):
    _, number, event, *_, near, far = row
    minimum, reach = bounds(ranges[spell[46]], event, near, far)
    if reach <= minimum:
        return None
    auras = {spell[95+i] for i in range(3) if spell[71+i] == 6}
    hold = durations.get(spell[40], 0) if auras & {ROOT, STUN} else 0
    ranged = reach > 5 and bool(DAMAGE.intersection(spell[71:74]))
    if not (hold or ranged):
        return None
    speed, = struct.unpack("<f", struct.pack("<I", spell[47]))
    return dict(Spell=number, Range=reach, MinRange=minimum, Hold=hold,
                Ranged=ranged, Stun=STUN in auras, Speed=speed, Cast=casts.get(spell[28], 0),
                **schedule(row))


def export():
    rows = list(timers())
    ids = {r[1] for r in rows}
    spells = {r[0]: r for r in dbc("Spell", 234) if r[0] in ids}
    ranges = {r[0]: struct.unpack("<ff", struct.pack("<II", r[1], r[3]))
              for r in dbc("SpellRange", 40)}
    # Some attacks use a signed sentinel for weapon speed. The earliest
    # possible cast, rather than the unsigned sentinel, bounds exposure.
    casts = {r[0]: r[1]/1000 for r in dbc("SpellCastTimes", 4) if r[1] < 2**31}
    durations = {r[0]: r[1]/1000 for r in dbc("SpellDuration", 4) if 0 < r[1] < 2**31}
    book = defaultdict(list)
    for row in rows:
        if row[1] not in spells:
            continue
        spell = decode(row, spells[row[1]], ranges, casts, durations)
        if spell and spell not in book[row[0]]:
            book[row[0]].append(spell)
    return book


def write(book):
    if not book:
        raise ValueError("Empty local threat index")
    INDEX.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=INDEX.parent, mode="w", encoding="utf-8", delete=False) as f:
        json.dump(dict(Version=1, Entries=book), f, allow_nan=False, indent=2)
        f.write("\n")
    Path(f.name).replace(INDEX)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--write", action="store_true")
    args = parser.parse_args()
    entries = export()
    if args.write:
        write(entries)
    else:
        print(json.dumps(dict(Version=1, Entries=entries), allow_nan=False, indent=2))
