"""Point observations from AzerothCore v20/Detour 7 tiles and BuddyLab's ADT road mask.

A ground polygon supports standing at one point. It makes no claim about a
connected path, moving platforms, collision with dynamic objects or jumps.
"""
from bisect import bisect_right
from functools import lru_cache
import json
import math
import os
from pathlib import Path
import struct

from c1_space import Fact

ASSETS = Path(r'\\wsl.localhost\BuddyLab-AzerothCore\opt\buddylab\baseline\assets'
              if os.name == 'nt' else '/opt/buddylab/baseline/assets')
FLOOR_TOLERANCE = 2.0
TTL = 86400


@lru_cache(maxsize=12)
def _read(path, revision=0):
    """Limit cache lifetime to a game-day even for a missing file."""
    try:
        with path.open('rb') as stream:
            data = stream.read(8*1024*1024+1)
        return data if len(data) <= 8*1024*1024 else b''
    except (FileNotFoundError, NotADirectoryError):
        return b''


@lru_cache(maxsize=3)
def _roads(path, revision):
    data = _read(path, revision)
    if not data:
        return []
    try:
        runs = json.loads(data)
        if all(type(run) is list and len(run) == 3 and all(type(x) is int for x in run)
               and run[1] <= run[2] for run in runs):
            return sorted(map(tuple,runs))
    except (TypeError, ValueError):
        pass
    return []


def _road(path, x, y, seen):
    runs = _roads(path, seen//TTL)
    a, b = math.floor(-x*.48), math.floor(-y*.48)
    i = bisect_right(runs, (a,b,math.inf))-1
    return i >= 0 and runs[i][0] == a and b <= runs[i][2]


def _interpolate(data, offset, flags, low, high, u, v):
    if flags & 1:
        return low
    fmt, limit = {0: ('f',0), 2: ('H',65535), 4: ('B',255)}[flags & 6]
    def read(i):
        val, = struct.unpack_from('<'+fmt, data, offset + struct.calcsize(fmt)*i)
        return low + val*(high-low)/limit if limit else val
    i, j = int(u), int(v)
    k = i*129+j
    a, b = u-i, v-j
    # V9 corners and V8 centre split a grid square into four triangles.
    centre = read(129*129+i*128+j)
    if a+b > 1:
        a, b, k, step = 1-a, 1-b, k+130, -1
    else:
        step = 1
    edge = read(k + (129 if a > b else 1)*step)
    return read(k)*(1-a-b) + edge*abs(a-b) + centre*2*min(a,b)


def _ground(data, u, v):
    if data[:8] != b'MAPS\x09\0\0\0':
        return None
    offset, size, holes, length = struct.unpack_from('<II8xII',data,20)
    if length:
        row, col = int(u), int(v)
        mask, = struct.unpack_from('<H',data,holes+2*(row//8*16+col//8))
        if mask & (1 << (row%8//2*4 + col%8//2)):
            return None
    magic, flags, low, high = struct.unpack_from('<4sIff',data,offset)
    if magic != b'MHGT' or size < 16 or offset+size > len(data):
        return None
    return _interpolate(data[:offset+size],offset+16,flags,low,high,u,v)


def _height(x,y,a,b,c):
    # Detour vertex axes are world Y,Z,X. Only interpolate within a detail triangle.
    dx, dy = x-a[2], y-a[0]
    ux, uy = b[2]-a[2], b[0]-a[0]
    vx, vy = c[2]-a[2], c[0]-a[0]
    det = ux*vy-vx*uy
    if abs(det) < 1e-10:
        return None
    p, q = (dx*vy-dy*vx)/det, (dy*ux-dx*uy)/det
    if min(p,q,1-p-q) >= -1e-7:
        return a[1] + p*(b[1]-a[1]) + q*(c[1]-a[1])


def _leaves(data, offset, nodes, u, v):
    # Quantised bounds, conservative by one cell. The final BV node is padding.
    i = 0
    while i < nodes-1:
        a,_,b,c,_,d,index = struct.unpack_from('<6Hi',data,offset+i*16)
        inside = a-1 <= u <= c+1 and b-1 <= v <= d+1
        if inside and index >= 0:
            yield index
        i += 1 if inside or index >= 0 else -index


class Mesh:
    def __init__(self, data):
        if struct.unpack_from('<4sIII',data) != (b'PAMM',7,20,len(data)-56):
            raise ValueError('Unsupported MMap')
        h = struct.unpack_from('<15i10f',data,56)
        n, verts, links, details, extra, tris, nodes, off = h[6:14]
        if h[:2] != (0x444e4156,7) or min(h[6:14]) < 0 or details > n:
            raise ValueError('Invalid Detour header')
        self.data, self.h = data,h
        self.polys = 156+verts*12
        self.details = self.polys + n*32 + links*16
        self.extra = self.details + details*12
        self.tris = self.extra + extra*12
        self.tree = self.tris + tris*4
        if self.tree + nodes*16 + off*36 != len(data):
            raise ValueError('Unexpected tile layout')

    def surfaces(self, x, y):
        h = self.h
        for i in _leaves(self.data,self.tree,h[12],(y-h[18])*h[24],(x-h[20])*h[24]):
            if i < h[9]:
                yield from self._poly(i,x,y)

    def _poly(self,i,x,y):
        data = self.data
        *indices, flags, count = struct.unpack_from('<4x6H12xHB',data,self.polys+32*i)
        start, first, extra, size = struct.unpack_from('<IIBB',data,self.details+i*12)
        if not 3 <= count <= 6 or start+extra > self.h[10] or first+size > self.h[11]:
            raise ValueError('Invalid polygon')
        if max(indices[:count]) >= self.h[7]:
            raise ValueError('Invalid vertex index')
        vertices = [struct.unpack_from('<3f',data,156+12*k) for k in indices[:count]]
        vertices.extend(struct.unpack_from('<3f',data,self.extra+12*k) for k in range(start,start+extra))
        for j in range(first,first+size):
            abc = data[self.tris+4*j:self.tris+4*j+3]
            z = _height(x,y,*(vertices[k] for k in abc))
            if z is not None:
                yield z,flags
                return


def _surface(data,x,y,z):
    if not data:
        return None
    try:
        hits = [(h,f) for h,f in Mesh(data).surfaces(x,y) if abs(h-z) <= FLOOR_TOLERANCE]
    except (IndexError, ValueError, struct.error):
        return None
    if hits:
        height, flags = min(hits,key=lambda p: abs(p[0]-z))
        if all(f == flags and abs(h-height) < .5 for h,f in hits):
            return height,flags
        return False  # Several incompatible surfaces compete for the same floor.


def sample(root: Path, map_id: int, x: float, y: float, z: float, seen: float, *, assets=None):
    """Return local evidence at the specified floor. Absence means unknown."""
    assets = ASSETS if assets is None else Path(assets)
    tx, ty = 32-x*3/1600, 32-y*3/1600
    if not (0 <= tx < 64 and 0 <= ty < 64 and math.isfinite(z)):
        return []
    key = f'{map_id:03}{int(tx):02}{int(ty):02}'
    try:
        ground = _ground(_read(assets/'maps'/f'{key}.map', seen//TTL),tx%1*128,ty%1*128)
    except (KeyError,struct.error):
        ground = None
    nav = _surface(_read(assets/'mmaps'/f'{key}.mmtile', seen//TTL),x,y,z)
    return [] if nav is False else _facts(root,map_id,x,y,z,seen,key,ground,nav)


def _terrain_floor(flags,ground,height):
    return flags in (None,1) and ground is not None and abs(height-ground) <= 1


def _facts(root,map_id,x,y,z,seen,key,ground,nav):
    h, flags = nav if nav else (ground,None)
    if h is None or not abs(h-z) <= FLOOR_TOLERANCE:
        return []
    identity = f'{x:.3f}:{y:.3f}:{h:.3f}'
    def point(layer, source, **value):
        return Fact(layer, identity, map_id, x,y,h,source,seen,TTL,value=value)
    source = key + ('.mmtile' if nav else '.map')
    result = [point('height',source,height=h)]
    if nav:
        result.append(point('passage',source,walkable=flags == 1,flags=flags))
    roads = Path(root)/'local-terrain'/f'roads-{map_id:03}.json'
    if _terrain_floor(flags,ground,h) and _road(roads,x,y,seen):
        result.append(point('road',roads.name,texture=True))
    return result
