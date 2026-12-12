"""Build per-map road preferences from the local client's terrain without exporting textures."""
from argparse import ArgumentParser
import bz2
from collections import defaultdict
from itertools import groupby
import json
from pathlib import Path
from struct import unpack_from
import zlib

import mpyq


def chunks(data):
    pos = 0
    while pos + 8 <= len(data):
        size, = unpack_from("<I", data, pos + 4)
        end = pos + size + 8
        if end > len(data):
            raise ValueError("Incomplete ADT chunk")
        yield data[pos:pos + 4][::-1], data[pos + 8:end]
        pos = end


def alpha_map(data, compressed):
    """Expand a terrain layer to a 64x64 grid of weights, rejecting truncated runs."""
    if compressed:
        return unpack_alpha_runs(data)
    if len(data) == 4096:
        return data
    if len(data) == 2048:
        result = bytearray(4096)
        result[::2] = data.translate(LOW)
        result[1::2] = data.translate(HIGH)
        return result
    raise ValueError("Invalid raw terrain alpha size")


def unpack_alpha_runs(data):
    out = bytearray()
    offset = 0
    while offset < len(data) and len(out) < 4096:
        control = data[offset]
        offset += 1
        count = control & 127
        packed = control & 128
        size = 1 if packed else count
        if not count or offset + size > len(data) or len(out) + count > 4096:
            raise ValueError("Invalid terrain alpha run")
        value = data[offset:offset+size]
        out.extend(value*count if packed else value)
        offset += size
    if len(out) != 4096:
        raise ValueError("Incomplete compressed terrain alpha")
    return out


LOW = bytes((i & 15)*17 for i in range(256))
HIGH = bytes((i >> 4)*17 for i in range(256))


def overlays(block, layers, alpha, length, textures):
    if len(layers) > 1 and (block[alpha-8:alpha-4] != b"LACM" or alpha + length > len(block)):
        raise ValueError("Missing terrain alpha")
    result = []
    for i, (tid, flags, offset, _) in enumerate(layers[1:], 1):
        end = layers[i+1][2] if i+1 < len(layers) else length
        if not flags & 0x100 or not 0 <= offset < end <= length:
            raise ValueError("Invalid terrain layer offset")
        result.append((tid in textures, alpha_map(block[alpha+offset:alpha+end], flags & 0x200)))
    return result


def road_cells(data, col, row):
    textures = set()
    for tag, block in chunks(data):
        if tag == b"MTEX":
            textures = {i for i, name in enumerate(block.lower().split(b"\0"))
                        if any(k in name.rsplit(b"\\", 1)[-1] for k in (b"road", b"path", b"trail"))}
        elif tag == b"MCNK" and textures:
            yield from painted_cells(block, textures, col, row)


def painted_cells(block, textures, col, row):
    # Terrain rows run south, columns east. Layer offsets include the 8-byte chunk header.
    _, x, y, n, _, _, _, layer, _, alpha, size = unpack_from("<11I", block)
    if n == 0:
        return
    if layer + n*16 > len(block) or block[layer-8:layer-4] != b"YLCM":
        raise ValueError("Unexpected terrain layer format")
    layers = [unpack_from("<4I", block, layer + i * 16) for i in range(n)]
    if textures.isdisjoint(tid for tid, *_ in layers):
        return
    paints = overlays(block, layers, alpha, size-8, textures)
    base = float(layers[0][0] in textures)
    for py, px in sample_layer(base, paints):
        yield (row-32)*256+y*16+py, (col-32)*256+x*16+px


def sample_layer(base, paints):
    for py in range(16):
        for px in range(16):
            hits = 0
            for iy in (1, 3):
                for ix in (1, 3):
                    pixel = (py*4+iy)*64 + px*4+ix
                    road = base
                    for marked, weights in paints:
                        weight = weights[pixel] / 255
                        road = road*(1-weight) + marked*weight
                    hits += road >= .4
            if hits >= 2:
                yield py, px


def unpack_sector(data, expected):
    # A full-sized sector in a compressed file is stored verbatim. Compare
    # with this sector's size, not all bytes remaining in the archive entry.
    if len(data) == expected:
        return data
    if not data:
        raise ValueError("Empty archive sector")
    decoder = {2: zlib.decompress, 16: bz2.decompress}.get(data[0])
    if not decoder:
        raise ValueError(f"Unsupported MPQ compression {data[0]}")
    out = decoder(data[1:])
    if len(out) != expected:
        raise ValueError("Wrong MPQ sector length")
    return out


def unpack_sectors(data, total, size):
    count = (total + size - 1) // size
    if len(data) < (count+1)*4:
        raise ValueError("Truncated sector table")
    positions = unpack_from(f"<{count+1}I", data)
    result = bytearray()
    for i in range(count):
        start, end = positions[i:i+2]
        if not positions[0] <= start < end <= len(data):
            raise ValueError("Invalid sector boundary")
        result.extend(unpack_sector(data[start:end], min(size, total - i*size)))
    return bytes(result)


class Archive(mpyq.MPQArchive):
    """Index once per archive. mpyq otherwise walks every MPQ hash for every tile."""

    def __init__(self, path):
        super().__init__(str(path), listfile=False)
        self.entries = {}
        for entry in self.hash_table:
            if entry.block_table_index < len(self.block_table):
                self.entries.setdefault((entry.hash_a, entry.hash_b), entry)

    def read_file(self, filename, force_decompress=False):
        entry = self.get_hash_table_entry(filename)
        if entry is None:
            return None
        block = self.block_table[entry.block_table_index]
        flags = block.flags
        if (flags & (mpyq.MPQ_FILE_ENCRYPTED | mpyq.MPQ_FILE_SINGLE_UNIT)
                or not flags & mpyq.MPQ_FILE_COMPRESS or not flags & mpyq.MPQ_FILE_EXISTS
                or not block.archived_size):
            return super().read_file(filename, force_decompress)
        self.file.seek(block.offset + self.header["offset"])
        return unpack_sectors(self.file.read(block.archived_size), block.size, 512 << self.header["sector_size_shift"])

    def get_hash_table_entry(self, filename):
        return self.entries.get((self._hash(filename, 'HASH_A'), self._hash(filename, 'HASH_B')))


def read(archives, name):
    for archive in archives:
        data = archive.read_file(name)
        if data:
            return data
    return None


def localized_table(directory, locale):
    # The client table links map IDs (including 0) to the filenames in the MPQs.
    folders = [directory/locale] if locale else sorted(directory.glob("????"))
    for folder in folders:
        if not folder.is_dir():
            continue
        names = [f"{prefix}-{folder.name}{suffix}.MPQ"
                 for prefix, suffix in (("patch", "-3"), ("patch", "-2"), ("patch", ""),
                                        ("lichking-locale", ""), ("expansion-locale", ""), ("locale", ""))]
        for name in names:
            if (folder/name).is_file():
                dbc = Archive(folder/name).read_file(r"DBFilesClient\Map.dbc")
                if dbc:
                    return dbc
    return None


def map_names(directory, archives, locale):
    dbc = localized_table(directory, locale) or read(archives, r"DBFilesClient\Map.dbc")
    if not dbc or dbc[:4] != b"WDBC":
        raise ValueError("Missing Map.dbc in client archives")
    count, _, stride, length = unpack_from("<4I", dbc, 4)
    start = 20 + count*stride
    if stride < 8 or start + length != len(dbc):
        raise ValueError("Invalid Map.dbc table size")
    result = {}
    for i in range(count):
        key, offset = unpack_from("<II", dbc, 20 + i*stride)
        end = dbc.find(b"\0", start + offset)
        if end <= start + offset:
            raise ValueError(f"Invalid map name for {key}")
        result[key] = dbc[start + offset:end].decode("ascii")
    return result


def terrain(archives, name):
    base = fr"World\Maps\{name}\{name}"
    wdt = read(archives, base + ".wdt")
    if not wdt:
        return  # Map.dbc also lists transports and other entries without a terrain file.
    grid = dict(chunks(wdt)).get(b"MAIN")
    if grid is None or len(grid) != 64*64*8:
        raise ValueError("invalid WDT grid")
    for i in range(64*64):
        if grid[i*8] & 1:
            row, col = divmod(i, 64)
            data = read(archives, f"{base}_{col}_{row}.adt")
            if not data:
                raise ValueError(f"missing ADT {col}/{row}")
            yield col, row, data


def build_map(archives, key, name, output):
    cells = defaultdict(set)
    tiles = 0
    for col, row, data in terrain(archives, name):
        tiles += 1
        for x, y in road_cells(data, col, row):
            cells[x].add(y)
    runs = []
    for x, columns in sorted(cells.items()):
        for _, items in groupby(enumerate(sorted(columns)), lambda p: p[1]-p[0]):
            group = [y for _, y in items]
            runs.append([x, group[0], group[-1]])
    path = output/f"roads-{key:03d}.json"
    if runs or path.exists():
        temp = path.with_suffix(".tmp")
        temp.write_text(json.dumps(runs, separators=(",", ":")) + "\n", encoding="utf-8")
        temp.replace(path)
    return tiles, sum(map(len, cells.values()))


def build(directory, output, selected=None, locale=None):
    names = ("patch-3.MPQ", "patch-2.MPQ", "patch.MPQ", "lichking.MPQ",
             "expansion.MPQ", "common-2.MPQ", "common.MPQ")
    archives = [Archive(directory/name) for name in names if (directory/name).is_file()]
    maps = map_names(directory, archives, locale)
    if selected and not set(selected).issubset(maps):
        raise ValueError(f"Unknown map IDs {sorted(set(selected)-maps.keys())}")
    output.mkdir(parents=True, exist_ok=True)
    keys = sorted(set(selected or maps))
    failed = covered = without_tiles = 0
    for key in keys:
        try:
            tiles, count = build_map(archives, key, maps[key], output)
        except (ValueError, RuntimeError, OSError, zlib.error) as exc:
            print(f"{key} {maps[key]} unavailable: {exc}", flush=True)
            failed += 1
            continue
        covered += count > 0
        without_tiles += tiles == 0
        print(f"{key} {maps[key]} tiles={tiles} road_cells={count}", flush=True)
    print(f"maps={len(keys)} with_roads={covered} no_tiles={without_tiles} unavailable={failed}")
    return int(failed != 0)


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="Local client Data directory")
    parser.add_argument("--maps", type=int, nargs="+", help="Map IDs, default is every map in Map.dbc")
    parser.add_argument("--locale", help="Client locale, for example ruRU")
    parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parents[1] / "datasets/local-terrain")
    args = parser.parse_args()
    raise SystemExit(build(args.directory, args.output, args.maps, args.locale))
