"""F2 passive review of TrailCoach Route frames. Never infers a kill or player intent."""
import argparse
from collections import Counter
from itertools import pairwise
import json
import math
from pathlib import Path

import e1_demos as demos


HORIZON_MS = 8000
MAX_GAP_MS = 250
ALTERNATIVES = {"low_mana": "recover", "low_health": "recover", "bag_space": "make_space"}


def _scope(row):
    data = row["data"]
    return row["episode"], data["map"], data["zone"]


def _timestamp(row):
    elapsed = row["data"]["elapsed"]
    if type(elapsed) not in (int, float) or not math.isfinite(elapsed) or elapsed < 0:
        raise ValueError("Invalid lesson clock")
    return round(elapsed * 1000)


def _validate(frames):
    previous = None
    for row in frames:
        if row["kind"] != "Route":
            raise ValueError("Expected TrailCoach route")
        at = _timestamp(row)
        if previous and row["episode"] == previous["episode"] and at <= _timestamp(previous):
            raise ValueError("Non-monotonic lesson clock")
        state = row["data"]["state"]
        if not (demos._percent(state["hp"]) and demos._percent(state["mana"])
                and type(state["combat"]) is bool):
            raise ValueError("Invalid observed vitals")
        previous = row


def _coverage(span, max_gap):
    if HORIZON_MS - span > MAX_GAP_MS:
        return "truncated"
    return "gaps" if max_gap > MAX_GAP_MS else "dense"


def _follow(frames, start):
    """Same episode and region only. These samples may span several casts."""
    anchor = frames[start]
    first = _timestamp(anchor)
    times, states = [], []
    for i in range(start, len(frames)):
        row = frames[i]
        if _scope(row) != _scope(anchor) or _timestamp(row) - first > HORIZON_MS:
            break
        times.append(_timestamp(row))
        states.append(row["data"]["state"])
    span = times[-1] - first
    gap = max((b - a for a, b in pairwise(times)), default=0)
    return dict(samples=len(times), span_ms=span, max_gap_ms=gap,
                min_hp=min(s["hp"] for s in states), last_mana=states[-1]["mana"],
                combat_seen=any(s["combat"] for s in states), coverage=_coverage(span, gap))


def _onsets(frames, source):
    _validate(frames)
    for index, (before, now) in enumerate(pairwise(frames), 1):
        event = demos._transition(before, now)
        if event is None:
            continue
        # Only E1's previous-frame fields participate in the voluntary pull screen.
        gate = demos.screen(event)
        prior = dict(hp=event.hp, mana=event.mana, slots=event.slots, combat=event.combat,
                     age_ms=event.ms - _timestamp(before))
        yield dict(source=source, line=index+1, ms=event.ms, entry=event.entry, spell=event.spell,
                   prior=prior, gate=gate, alternative=ALTERNATIVES.get(gate),
                   observed=_follow(frames, index))


def analyze(data: Path) -> dict:
    paths = sorted((data / "lessons").glob("*/frames.jsonl"))
    if not paths:
        raise ValueError("No manual lesson found")
    unique = {}
    for path in paths:
        digest, frames, _ = demos._lesson(path.parent, [])
        unique.setdefault(digest, frames)
    rows = [event for n, (_, frames) in enumerate(sorted(unique.items()), 1)
            for event in _onsets(frames, n)]
    return dict(schema=1, mode="partial_pull_screen", horizon_ms=HORIZON_MS,
                max_gap_ms=MAX_GAP_MS, onset_limit_ms=round(1000 * demos.WINDOW),
                files=len(paths), unique=len(unique), frames=sum(map(len, unique.values())),
                gate=dict(Counter(r["gate"] for r in rows)),
                coverage=dict(Counter(r["observed"]["coverage"] for r in rows)), onsets=rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("datasets", type=Path)
    args = parser.parse_args()
    try:
        result = analyze(args.datasets)
    except (OSError, KeyError, TypeError, ValueError, OverflowError, AttributeError):
        parser.error("Invalid or incomplete manual lesson")
    print(json.dumps(result, sort_keys=True))


if __name__ == "__main__":
    main()
