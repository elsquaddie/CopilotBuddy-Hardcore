"""Resolve outdoor spawns using the installed 3.3.5a client's ADT and AreaTable."""
from collections import defaultdict
import ctypes
from functools import cache
import re
from struct import unpack_from

WORLD_MAPS = {0: "Azeroth", 1: "Kalimdor", 530: "Expansion01", 571: "Northrend"}


class Archive:
    def __init__(self, dll, path, files):
        self.dll = dll
        self.handle = ctypes.c_void_p()
        if not dll.SFileOpenArchive(ctypes.c_wchar_p(str(path)), 0, 0x100, ctypes.byref(self.handle)):
            raise OSError(f"Cannot open {path}")
        files.callback(dll.SFileCloseArchive, self.handle)

    def read_file(self, name):
        handle = ctypes.c_void_p()
        if not self.dll.SFileOpenFileEx(self.handle, name.encode("ascii"), 0, ctypes.byref(handle)):
            return None
        try:
            size = self.dll.SFileGetFileSize(handle, None)
            if size < 0:
                raise OSError(f"Invalid size for {name}")
            data = ctypes.create_string_buffer(size)
            read = ctypes.c_uint32()
            if not self.dll.SFileReadFile(handle, data, size, ctypes.byref(read), None) or read.value != size:
                raise OSError(f"Incomplete MPQ file: {name}")
            return data.raw
        finally:
            self.dll.SFileCloseFile(handle)


class WorldZones:
    def __init__(self, data, directory, library, files):
        dll = ctypes.WinDLL(str(library.resolve()))
        for func in (dll.SFileOpenArchive, dll.SFileOpenFileEx, dll.SFileReadFile):
            func.restype = ctypes.c_bool
        self.archives = [Archive(dll, data / (stem + ".MPQ"), files) for stem in
                         ("patch-3", "patch-2", "patch", "lichking", "expansion", "common-2", "common")]
        locale = next(iter(sorted(data.glob("*/locale-*.MPQ"))))
        lang = locale.parent.name
        archives = [Archive(dll, path, files) for name in (f"patch-{lang}-3", f"patch-{lang}-2", f"patch-{lang}", f"locale-{lang}")
                    if (path := locale.parent / (name + ".MPQ")).is_file()]
        self.parents = {}
        for row in dbc_records(archives, "AreaTable"):
            area, _, parent = unpack_from("<3I", row)
            self.parents[area] = parent
        # Cities built from world models can have another zone underneath them.
        cities = {1497, 1519, 1537, 1637, 1638, 1657, 3487, 3557, 3703, 4395}
        floors = {}
        for row in dbc_records(archives, "DungeonMap"):
            floor, _, _, right, left, bottom, top = unpack_from("<3I4f", row)
            floors[floor] = left, right, top, bottom
        bounds = {}
        for row in dbc_records(archives, "WorldMapArea"):
            _, map_id, area = unpack_from("<3I", row)
            if area in cities:
                rect = unpack_from("<4f", row, 16)
                if not any(rect):
                    rect = floors[unpack_from("<I", row, 36)[0]]
                bounds[area] = (map_id, *rect)
        self.city_points = defaultdict(list)
        for label, kind in (("units", "Npc"), ("objects", "Object")):
            for suffix in ("", "-tbc", "-wotlk"):
                raw = (directory / (label + suffix + ".lua")).read_text(encoding="utf-8")
                for match in re.finditer(r"^  \[(\d+)\] = \{\n(.*?)^  \},", raw, re.M | re.S):
                    for px, py, area in re.findall(r"\{\s*([\d.]+),\s*([\d.]+),\s*(\d+),", match[2]):
                        if int(area) in bounds:
                            map_id, left, right, top, bottom = bounds[int(area)]
                            x = top + (bottom - top) * float(py) / 100
                            y = left + (right - left) * float(px) / 100
                            self.city_points[kind, match[1], map_id].append((x, y, int(area)))

    @cache
    def tile(self, map_id, tx, ty):
        world = WORLD_MAPS[map_id]
        path = fr"World\Maps\{world}\{world}_{tx}_{ty}.adt"
        for archive in self.archives:
            if data := archive.read_file(path):
                break
        else:
            return {}
        cells = {}
        offset = 0
        while offset + 8 <= len(data):
            tag, size = unpack_from("<4sI", data, offset)
            start = offset + 8
            if tag == b"KNCM":
                x, y = unpack_from("<2I", data, start + 4)
                area, = unpack_from("<I", data, start + 0x34)
                while self.parents.get(area):
                    area = self.parents[area]
                cells[x, y] = area
            offset = start + size
        return cells

    def at(self, map_id, x, y, kind, entry):
        city = min((((px-x)**2 + (py-y)**2, area) for px, py, area in
                    self.city_points.get((kind, entry, map_id), ())), default=None)
        if city and city[0] <= 80**2:
            return city[1]
        # ADT X grows westward along world Y, ADT Y southward along world X.
        cx, cy = (int(512 - p * 3 / 100) for p in (y, x))
        return self.tile(map_id, cx // 16, cy // 16).get((cx % 16, cy % 16), 0)


def dbc_records(archives, name):
    for archive in archives:
        if data := archive.read_file(fr"DBFilesClient\{name}.dbc"):
            count, _, size = unpack_from("<3I", data, 4)
            for i in range(count):
                yield memoryview(data)[20 + i * size:20 + (i + 1) * size]
            return
    raise ValueError(f"Missing {name}.dbc")
