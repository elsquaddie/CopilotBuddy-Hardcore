"""Prepare the local Playerbots spell-name lookup without changing the client."""
import hashlib
import json
import os
from pathlib import Path
import struct
import tempfile

SOURCE = Path('/opt/buddylab/baseline/assets')
TARGET = Path('/opt/buddylab/playerbots/runtime/leveling-assets')
TABLE = Path(__file__).resolve().parents[1] / 'repositories/bots/Xian55--WowClassicGrindBot/Json/dbc/wrath/spells.json'
TABLE_SHA = '6fefa955542434de87a3fadd2ec73865cbff37dc6a26a554c535ff2ef9042f55'
HEADER = struct.Struct('<4s4I')
U32 = struct.Struct('<I')


def store_name(key, offsets, out, base):
    if '\x00' in key or len(key) > 255:
        raise ValueError('Invalid spell name')
    if key not in offsets:
        offsets[key] = len(out) - base
        out.extend(key.encode('utf-8') + b'\0')
    return offsets[key]


def build_table(original, names):
    signature, count, fields, size, length = HEADER.unpack_from(original)
    base = HEADER.size + size * count
    if (signature, fields, size) != (b'WDBC', 234, 936) or base + length != len(original):
        raise ValueError('Expected build 12340 Spell.dbc')
    out = bytearray(original)
    offsets = {}
    found = {}
    for row in range(HEADER.size, base, size):
        spell = U32.unpack_from(original, row)[0]
        pos = row + 136 * U32.size
        offset = U32.unpack_from(original, pos)[0]
        if offset >= length:
            raise ValueError('Spell name out of bounds')
        # An existing English name always takes priority.
        key = names.get(spell)
        if not original[base + offset] and key:
            offset = store_name(key, offsets, out, base)
            U32.pack_into(out, pos, offset)
        if spell in (133, 585, 686, 5176):
            end = out.index(0, base + offset)
            found[spell] = out[base + offset:end].decode('utf-8')
    if found != {133: 'Fireball', 585: 'Smite', 686: 'Shadow Bolt', 5176: 'Wrath'}:
        raise ValueError('Missing baseline class spells')
    U32.pack_into(out, 16, len(out) - base)
    return out, len(offsets)


def lookup():
    data = TABLE.read_bytes()
    if hashlib.sha256(data).hexdigest() != TABLE_SHA:
        raise ValueError('Unexpected local Wrath spell dictionary revision')
    names = {r['Id']: r['Name'] for r in json.loads(data)}
    original = (SOURCE / 'dbc/Spell.dbc').read_bytes()
    return build_table(original, names)


def prepare():
    result, added = lookup()
    for directory in (TARGET, TARGET / 'dbc'):
        if directory.is_symlink():
            raise ValueError('Unsafe lab destination')
        directory.mkdir(exist_ok=True)
        directory.chmod(0o755)
    for directory in (SOURCE, SOURCE / 'dbc'):
        for item in directory.iterdir():
            relative = item.relative_to(SOURCE)
            if relative.as_posix() in ('dbc', 'dbc/Spell.dbc'):
                continue
            link = TARGET / relative
            if not link.is_symlink():
                link.symlink_to(item)
            if link.resolve() != item.resolve():
                raise ValueError('Unexpected overlay source')
    with tempfile.NamedTemporaryFile(dir=TARGET / 'dbc', delete=False) as tmp:
        tmp.write(result)
        os.fchmod(tmp.fileno(), 0o644)
    os.replace(tmp.name, TARGET / 'dbc/Spell.dbc')
    print(f'Playerbots English spell index ready, {added} distinct names added')


if __name__ == '__main__':
    prepare()
