"""Emit a validated mass profile for an offline Predatory Strikes experiment."""
import argparse
from dataclasses import asdict, replace
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from training import druid_talents, read_profiles

PREDATORY_STRIKES = 803
RANKS = (16972, 16974, 16975)


def cat_points(base, level):
    """Keep the 24 cat's 15 points, then buy Strikes, Survival Instincts and Furor."""
    extra = level - 24
    points = base + ((PREDATORY_STRIKES, min(extra, len(RANKS))),)
    if extra > 3:
        points += ((1162, 1),)
    if extra > 4:
        points += ((822, extra - 4),)
    return points


def generate(source, dbc):
    talents = druid_talents(dbc)
    strikes = talents.get(PREDATORY_STRIKES)
    if not strikes or strikes.spells[:len(RANKS)] != RANKS:
        raise ValueError('Unexpected Predatory Strikes ranks in Talent.dbc')
    profiles = read_profiles(source, talents, mass=True)
    base = next(p for p in profiles if p.level == 24)
    if base.role != 'cat':
        raise ValueError('Expected a cat profile at level 24')
    probe = [p if p.level <= base.level else
             replace(p, build='cat', role='cat', points=cat_points(base.points, p.level))
             for p in profiles]
    rows = (json.dumps(asdict(p), separators=(',', ':')) for p in probe)
    text = '[\n  ' + ',\n  '.join(rows) + '\n]\n'
    # The stock validator takes a path. Never stage inside the active runtime.
    with TemporaryDirectory(prefix='b-talent-') as folder:
        path = Path(folder) / 'profiles.json'
        path.write_text(text, encoding='utf-8')
        read_profiles(path, talents, mass=True)
    return text


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('mass', type=Path)
    parser.add_argument('dbc', type=Path)
    args = parser.parse_args()
    print(generate(args.mass, args.dbc), end='')
