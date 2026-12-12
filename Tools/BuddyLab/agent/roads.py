"""Build the local Mulgore road mask from the client's terrain, without exporting textures."""
from collections import defaultdict
from itertools import groupby
import json
from pathlib import Path
from struct import unpack_from
import sys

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


def road_cells(data, col, row):
    textures = set()
    for tag, block in chunks(data):
        if tag == b"MTEX":
            textures = {i for i, name in enumerate(block.lower().split(b"\0"))
                        if any(k in name.rsplit(b"\\", 1)[-1] for k in (b"road", b"path", b"trail"))}
        if tag != b"MCNK" or not textures:
            continue
        # Terrain rows run south, columns east. Layer offsets include the 8-byte chunk header.
        _, x, y, n, _, _, _, layer, _, alpha, size = unpack_from("<11I", block)
        if block[layer-8:layer-4] != b"YLCM":
            raise ValueError("Unexpected terrain layer format")
        layers = [unpack_from("<4I", block, layer + i * 16) for i in range(n)]
        if not any(tid in textures for tid, *_ in layers):
            continue
        # This 3.3.5a map stores two alpha nibbles per byte. Do not guess on another format.
        if n > 1 and (block[alpha-8:alpha-4] != b"LACM" or size-8 != 2048*(n-1)
                      or any(flags & 0x300 != 0x100 for _, flags, _, _ in layers[1:])):
            raise ValueError("Unsupported terrain alpha format")
        for py in range(16):
            for px in range(16):
                hits = 0
                for iy in (1, 3):
                    for ix in (1, 3):
                        pixel = (py*4+iy)*64 + px*4+ix
                        road = float(layers[0][0] in textures)
                        for tid, _, offset, _ in layers[1:]:
                            packed = block[alpha + offset + pixel//2]
                            weight = ((packed >> (4*(pixel % 2))) & 15) / 15
                            road = road*(1-weight) + (tid in textures)*weight
                        hits += road >= .4
                if hits >= 2:
                    yield (row-32)*256+y*16+py, (col-32)*256+x*16+px


def build(directory):
    archives = [mpyq.MPQArchive(str(directory/name), listfile=False) for name in
                ("patch-3.MPQ", "patch-2.MPQ", "patch.MPQ", "lichking.MPQ",
                 "expansion.MPQ", "common-2.MPQ", "common.MPQ") if (directory/name).exists()]
    cells = defaultdict(set)
    for row in range(35, 40):
        for col in range(30, 35):
            name = fr"World\Maps\Kalimdor\Kalimdor_{col}_{row}.adt"
            data = next((d for archive in archives if (d := archive.read_file(name))), None)
            if data:
                for x, y in road_cells(data, col, row):
                    cells[x].add(y)
    if not cells:
        raise ValueError("No road data in local client")
    runs = []
    for x, columns in sorted(cells.items()):
        for _, items in groupby(enumerate(sorted(columns)), lambda p: p[1]-p[0]):
            group = [y for _, y in items]
            runs.append([x, group[0], group[-1]])
    path = Path(__file__).resolve().parents[1] / "datasets/local-terrain/roads-001.json"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(runs, separators=(",", ":")) + "\n", encoding="utf-8")
    print(f"{len(runs)} spans, {sum(map(len, cells.values()))} road cells, {path.name}")


if __name__ == "__main__":
    build(Path(sys.argv[1]))
