"""Filter SQL quest-source rows through the pinned Wrath map types."""
import math
import struct
import sys
from functools import lru_cache
from pathlib import Path


def dbc_identity(path, expected_fields):
    data = path.read_bytes()
    header = struct.Struct('<4s4I')
    signature, count, fields, size, strings = header.unpack_from(data)
    if signature != b'WDBC' or fields != expected_fields or size != fields * 4 or len(data) != header.size + size * count + strings:
        raise ValueError(f'Unexpected {path.name} structure')
    return (struct.unpack_from('<3I', data, header.size + size * row) for row in range(count))


@lru_cache(maxsize=128)
def terrain_areas(path):
    try:
        with path.open('rb') as tile:
            magic, version, _, offset, size = struct.unpack('<4s4I', tile.read(20))
            if magic != b'MAPS' or version != 9:
                raise ValueError(f'Unexpected terrain tile {path.name}')
            if not size:
                return ()
            tile.seek(offset)
            marker, flags, default_area = struct.unpack('<4sHH', tile.read(8))
            if marker != b'AREA' or size != (8 if flags & 1 else 520):
                raise ValueError(f'Unexpected terrain area section {path.name}')
            return (default_area,) if flags & 1 else struct.unpack('<256H', tile.read(512))
    except FileNotFoundError:
        return ()


def terrain_area(assets, map_id, x, y):
    # Same coordinate-to-grid and area-cell formulas as GridTerrainData::getArea.
    gx, gy = 32 - x / 533.3333, 32 - y / 533.3333
    areas = terrain_areas(assets / 'maps' / f'{map_id:03}{int(gx):02}{int(gy):02}.map')
    if len(areas) < 2:
        return areas[0] if areas else 0
    return areas[(int(16 * gx) & 15) * 16 + (int(16 * gy) & 15)]


def read_source_row(row, number):
    fields = row.rstrip('\n').split('\t')
    if len(fields) != 15:
        raise ValueError(f'Unexpected quest-source row {number}')
    quest, entry, spawn, map_id, phase, zone, area, faction = map(int, fields[:8])
    if min(quest, entry, spawn, phase) <= 0 or min(map_id, zone, area, faction) < 0:
        raise ValueError(f'Invalid quest-source identity at row {number}')
    if not all(math.isfinite(float(value)) for value in fields[8:12]) or set(fields[12:14]) - {'0', '1'}:
        raise ValueError(f'Invalid quest-source position or role at row {number}')
    if any(not -32767 <= int(event) <= 32767 for event in fields[14].split(',')):
        raise ValueError(f'Invalid world event at quest-source row {number}')
    return fields, map_id, zone, area


def outdoor_sources(rows, assets):
    allowed_maps = {map_id for map_id, _, kind in dbc_identity(assets / 'dbc/Map.dbc', 66) if kind == 0}
    parents = {area: zone or area for area, _, zone in dbc_identity(assets / 'dbc/AreaTable.dbc', 36)}
    for number, row in enumerate(rows, 1):
        fields, map_id, zone, area = read_source_row(row, number)
        if map_id in allowed_maps:
            if not area:
                area = terrain_area(assets, map_id, float(fields[8]), float(fields[9]))
            fields[5:7] = [str(zone or parents.get(area, 0)), str(area)]
            yield '\t'.join(fields) + '\n'


if __name__ == '__main__':
    sys.stdout.writelines(outdoor_sources(sys.stdin, Path(sys.argv[1])))
