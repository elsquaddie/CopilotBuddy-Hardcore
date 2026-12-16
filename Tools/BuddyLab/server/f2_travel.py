"""Export verified local service candidates for a Tauren druid, levels 1 to 30.

Run in the dedicated WSL distribution. Use --write to update the local index. NPC visibility,
discounts and service availability must still be confirmed at interaction time.
"""
import argparse
from collections import Counter, defaultdict
from functools import lru_cache
import json
import math
from pathlib import Path
import struct
import subprocess
from tempfile import NamedTemporaryFile

BASE = Path("/opt/buddylab/baseline")
ASSETS = BASE / "assets"
SOCKET = BASE / "runtime/mysql/mysql.sock"
RACE, CLASS, HORDE = 32, 1024, 4
CAPITAL = 0x100
GRID = 1600 / 3
MAPS = (0, 1, 530)
INDEX = Path(__file__).resolve().parents[1] / "datasets" / "world-index" / "local-services.json"


def dbc(name, columns):
    data = (ASSETS / "dbc" / (name + ".dbc")).read_bytes()
    magic, n, cols, size, strings = struct.unpack_from("<4s4I", data)
    if (magic, cols, size, len(data)) != (b"WDBC", columns, 4 * columns, 20 + n * size + strings):
        raise ValueError("Wrong DBC layout: " + name)
    return struct.iter_unpack(f"<{cols}I", data[20:20+n*size])


def query(select):
    args = ["mysql", "--no-defaults", "--protocol=socket", "--socket=" + str(SOCKET),
            "--user=root", "-BN", "acore_world", "-e", "START TRANSACTION READ ONLY; " + select]
    rows = subprocess.check_output(args, text=True).splitlines()
    return (line.split("\t") for line in rows)


def race_class(race, cls):
    return (not race or race & RACE) and (not cls or cls & CLASS)


def proficiency():
    # Player::IsSpellFitByClassAndRace checks both DBC tables.
    skills = {r[0] for r in dbc("SkillLine", 56) if r[1] == 6}
    levels = {r[1]: r[5] for r in dbc("SkillRaceClassInfo", 8)
              if r[1] in skills and race_class(r[2], r[3])}
    return {r[2]: (r[1], levels[r[1]]) for r in dbc("SkillLineAbility", 14)
            if r[1] in levels and race_class(r[3], r[4])}


def lessons():
    book = proficiency()
    rows = query("""SELECT d.CreatureId, s.SpellId, s.ReqLevel, s.MoneyCost
        FROM creature_default_trainer d JOIN trainer t ON t.Id=d.TrainerId
        JOIN trainer_spell s ON d.TrainerId=s.TrainerId
        WHERE t.Type=2 AND t.Requirement=0 AND s.ReqLevel<=30 AND s.ReqSkillLine=0
        AND s.ReqSkillRank=0 AND s.ReqAbility1=0 AND s.ReqAbility2=0 AND s.ReqAbility3=0
        ORDER BY d.CreatureId,s.SpellId""")
    by_entry = defaultdict(list)
    for row in rows:
        entry, spell, level, cost = map(int, row)
        if spell in book:
            skill, minimum = book[spell]
            by_entry[entry].append(dict(Spell=spell, Skill=skill, Level=max(level, minimum, 1), Cost=cost))
    return by_entry


def network():
    # DBCStores.cpp removes nodes served solely by scripted taxi spells.
    scripted = {r[i+39] for r in dbc("Spell", 234) for i in range(71, 74) if r[i] == 123}
    paths = defaultdict(list)
    for path, src, _, price in dbc("TaxiPath", 4):
        paths[src].append(price or path not in scripted)
    by_map = {world: {} for world in MAPS}
    for r in dbc("TaxiNodes", 24):
        node, world = r[:2]
        if world in by_map and r[22] not in (0, 32981) and (node not in paths or any(paths[node])):
            by_map[world][node] = struct.unpack("<3f", struct.pack("<3I", *r[2:5]))
    return by_map


def nearest_node(point, nodes):
    # ObjectMgr::GetNearestTaxiNode uses 3-D distance on the same map.
    # A remote match is not evidence for a standard taxi service.
    nearby = sorted((math.dist(point, pos), node) for node, pos in nodes.items())
    if not nearby or nearby[0][0] > 40:
        return 0
    if len(nearby) > 1 and nearby[0][0] == nearby[1][0]:
        return 0
    return nearby[0][1]


def grid(value):
    return int(16 * (32 - value / GRID))


@lru_cache(maxsize=128)
def tile(world, tx, ty):
    # GridTerrainData::getArea. Baseline creature.zoneId and areaId are empty.
    path = ASSETS / "maps" / f"{world:03}{tx:02}{ty:02}.map"
    data = path.read_bytes()
    magic, version, build, offset = struct.unpack_from("<4s3I", data)
    tag, flags, area = struct.unpack_from("<4sHH", data, offset)
    if (magic, version, build, tag) != (b"MAPS", 9, 12340, b"AREA"):
        raise ValueError("Wrong terrain format")
    if flags & 1:
        return (area,) * 256
    return struct.unpack_from("<256H", data, offset + 8)


def terrain(world, gx, gy):
    return tile(world, gx // 16, gy // 16)[16 * (gx % 16) + gy % 16]


def axis_cells(value, radius):
    # Distance to the closest point of each interval, not its centre. A camp
    # can be in range even when the centre of the player's cell is outside.
    for index in range(grid(value + radius), grid(value - radius) + 1):
        high = (32 - index / 16) * GRID
        yield index, max(value - high, high - GRID / 16 - value, 0)


def site_cells(site, zones):
    radius = 1200 if site["City"] else 160
    ys = list(axis_cells(site["Y"], radius))
    for gx, dx in axis_cells(site["X"], radius):
        for gy, dy in ys:
            if dx * dx + dy * dy <= radius * radius:
                zone = zones.get(terrain(1, gx, gy))
                if zone == site["Zone"]:
                    yield gx, gy, zone


def campaign_cells(services):
    zones = {r[0]: r[2] or r[0] for r in dbc("AreaTable", 36) if r[1] == 1}
    cells = set()
    for site in services:
        if site["Map"] != 1:
            continue
        cells.update(site_cells(site, zones))
        if (grid(site["X"]), grid(site["Y"]), site["Zone"]) not in cells:
            raise ValueError(f"Service outside its terrain zone: {site['Entry']}")
    return compress_cells(cells)


def compress_cells(cells):
    runs = []
    for gx, gy, zone in sorted(cells):
        if runs and runs[-1][0] == gx and runs[-1][2] + 1 == gy and runs[-1][3] == zone:
            runs[-1][2] = gy
        else:
            runs.append([gx, gy, gy, zone])
    return runs


def model_records(path):
    data = path.read_bytes()
    magic, count = struct.unpack_from("<8sI", data)
    if magic != b"VMAP_4.8":
        raise ValueError("Unknown VMAP layout")
    offset = 12
    for _ in range(count):
        flags, adt = struct.unpack_from("<IH", data, offset)
        offset += 38
        bounds = struct.unpack_from("<6f", data, offset) if flags & 4 else None
        offset += 24 if bounds else 0
        length, = struct.unpack_from("<I", data, offset)
        name = data[offset+4:offset+4+length].decode()
        offset += length + 8
        if bounds and name.lower().endswith(".wmo") and name == Path(name).name:
            yield name, bounds, adt


def city_models(world, x, y, z):
    # The ground directly above an underground city reports the surface zone.
    # Use only enclosing WMO bounds and unambiguous capital associations.
    point = (32 * GRID - x, 32 * GRID - y, z)
    tx, ty = [int(v / GRID) for v in point[:2]]
    path = ASSETS / "vmaps" / f"{world:03}_{ty:02}_{tx:02}.vmtile"
    for name, bounds, adt in model_records(path):
        if not all(bounds[i] <= v <= bounds[i+3] for i, v in enumerate(point)):
            continue
        with path.with_name(name + ".vmo").open("rb") as f:
            fmt, root = struct.unpack("<12s4xI", f.read(20))
        if fmt != b"VMAP_4.8WMOD":
            raise ValueError("Unexpected WMO header")
        yield root, adt


def interior(world, x, y, z, areas):
    models = set(city_models(world, x, y, z))
    zones = {areas[r[10]][2] or r[10] for r in dbc("WMOAreaTable", 28)
             if (r[1], r[2]) in models and r[10] in areas}
    if len(zones) == 1:
        zone = zones.pop()
        if areas[zone][1] == world and areas[zone][4] & CAPITAL:
            return zone
    return 0


def actors(trainers):
    ids = ",".join(map(str, sorted(trainers)))
    # Creature overrides take precedence. Base phase excludes scripted duplicates.
    return query(f"""SELECT c.id,c.map,c.position_x,c.position_y,c.position_z,t.faction,
        IF(c.npcflag,c.npcflag,t.npcflag) AS flags
        FROM creature c JOIN creature_template t ON t.entry=c.id
        WHERE c.spawnMask&1 AND c.phaseMask&1 AND c.map IN {MAPS}
        HAVING (flags&8192) OR (flags&16 AND c.id IN ({ids}))
        ORDER BY c.map,c.id,c.guid""")


def horde_actors(trainers):
    factions = {r[0]: r for r in dbc("FactionTemplate", 14)}
    for entry, world, x, y, z, faction, flags in actors(trainers):
        template = factions[int(faction)]
        if template[5] & HORDE or template[3] & 2:
            continue
        yield int(entry), int(world), tuple(map(float, (x, y, z))), int(flags)


def location(world, point, areas):
    area = terrain(world, grid(point[0]), grid(point[1]))
    zone = areas[area][2] or area
    if areas[zone][1] != world:
        raise ValueError("Terrain zone on a different map")
    if areas[zone][4] & CAPITAL:
        return zone, area, zone
    city = interior(world, *point, areas)
    return (city, city, city) if city else (zone, area, 0)


def candidates():
    trainers, nodes = lessons(), network()
    areas = {r[0]: r for r in dbc("AreaTable", 36)}
    for entry, world, point, flags in horde_actors(trainers):
        zone, area, city = location(world, point, areas)
        node, offers = 0, []
        if flags & 8192:
            node = nearest_node(point, nodes[world])
            if not node:
                continue
        elif city:
            offers = trainers[entry]
        else:
            continue
        yield dict(Entry=entry, Map=world, Zone=zone, Area=area, City=city,
                   X=point[0], Y=point[1], Z=point[2], Node=node, Lessons=offers)


def local_services():
    rows = list(candidates())
    counts = Counter(s["Node"] for s in rows)
    # Multiple masters in the same base phase require a live observation.
    return [s for s in rows if not s["Node"] or counts[s["Node"]] == 1]


def export(write):
    services = local_services()
    if {s["Map"] for s in services if s["Node"]} != set(MAPS) or not any(s["Lessons"] for s in services):
        raise ValueError("Incomplete service data")
    catalog = dict(Version=1, Services=services, Cells=campaign_cells(services))
    data = json.dumps(catalog, indent=2, allow_nan=False)
    if not write:
        print(data)
        return
    INDEX.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=INDEX.parent, mode="w", encoding="utf-8", delete=False) as f:
        f.write(data + "\n")
    Path(f.name).replace(INDEX)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--write", action="store_true")
    export(parser.parse_args().write)
