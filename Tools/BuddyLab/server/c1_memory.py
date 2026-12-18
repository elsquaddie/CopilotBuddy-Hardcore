"""Local, read-only evidence from closed B/B5 trials. All times are game seconds."""
from hashlib import sha256
import json
from math import atan2, dist
from pathlib import Path
import re

from a1_trace import key, signals
from trial_archive import IDS, require_closed
from c1_space import Fact


# A path failure says where the planner lacked an exit, not that the floor is blocked.
ALERTS = {"b1_no_route", "blocked_approach", "no_escape_path", "escape_b_none", "b_extra"}
DAY = 86400
MOVEMENT = re.compile(rb'"event"\s*:\s*"(?:sent|displaced)"')


def _archive(root, run):
    if not IDS.fullmatch(run):
        raise ValueError("Invalid training ID")
    folder = root / "training" / run
    require_closed(folder)
    report = (root / "b5" / run / "report.json" if (folder / "field-b5-run").exists()
              else root / "b4" / (run + "-final") / "manifest.json")
    manifest = json.loads(report.read_bytes())
    if manifest["run"] != run:
        raise ValueError("Foreign training manifest")
    hashes = manifest["sha256"]
    paths = sorted(folder.glob("trace-*.jsonl"))
    if not paths or {p.name for p in paths} != {s for s in hashes if s.startswith("trace-")}:
        raise ValueError("Incomplete training traces")
    return folder, paths, hashes


def _verified(path, hashes):
    raw = path.read_bytes()
    if sha256(raw).hexdigest() != hashes.get(path.name) or not raw.endswith(b"\n"):
        raise ValueError(f"Unverified archive member {path.name}")
    return raw


def _incident(event, source, serial, index, epoch):
    kind = event["event"]
    if kind == "mass_end" and event["before"] == 2 and event["hp"] == 0:
        kind = "death"
    elif kind not in ALERTS:
        return None
    details = dict(kind=kind, serial=serial)
    if kind == "b_extra":
        details["entry"] = event["before"]
    return Fact("incident", f"{source}:{serial}:{index}", event["map"],
                event["x"], event["y"], event["z"], source,
                epoch + event["world"], 7 * DAY, radius=3, value=details, rank=1)


def _steps(path, hashes, events):
    pending = {}
    for line in _verified(path, hashes).splitlines():
        if not MOVEMENT.search(line):
            continue
        row = json.loads(line)
        hero = key(row)
        if (row["source"] != "core" or row["schema_version"] != 2
                or row["run"] != path.parent.name or hero not in events):
            raise ValueError("Foreign training movement")
        if row["event"] == "sent":
            pending[hero] = row
        else:
            start = pending.pop(hero, None)
            if start and start["command_id"] == row["command_id"]:
                yield events[hero], start, row


def _continuous(start, end):
    # TraceV2 signals displacement at two yards. Bound the short measured chord
    # to one half-second of active spline motion and reject vertical-only jumps.
    ms = end["ms"] - start["ms"]
    if not 0 < ms <= 500 or not end["moving"] or not end["spline_active"]:
        return False
    a, b = start["pos"], end["pos"]
    return dist(a[:2], b[:2]) >= 1 and 1.99 <= dist(a, b) <= min(4, ms * .016)


def _passage(rows, start, end, source, epoch):
    first, last = rows[0], rows[-1]
    if first["map"] != last["map"] or end["ms"] > last["after"] or not _continuous(start, end):
        return None
    a, b = start["pos"], end["pos"]
    serial, command = first["id"], start["command_id"]
    return Fact("passage", f"{source}:{serial}:{command}", first["map"], *a, source,
                epoch + first["world"] + end["ms"] / 1000, DAY, radius=.5,
                heading=atan2(b[1] - a[1], b[0] - a[0]), end=tuple(b), rank=1,
                value=dict(walkable=True, serial=serial, command=command))


def facts(root: Path, run: str, seen: float):
    """Rebase the first logged world second to seen. Validate before publishing any facts."""
    folder, paths, hashes = _archive(root, run)
    raw = _verified(folder / "events.jsonl", hashes)
    epoch = seen - json.loads(raw[:raw.index(b"\n")])["world"]
    counts, events = signals(folder)
    if counts["open"] or not counts["starts"]:
        raise ValueError("Incomplete training feedback")
    source = f"training:{run}"
    result = []
    for (serial, _), rows in events.items():
        for index, row in enumerate(rows):
            incident = _incident(row, source, serial, index, epoch)
            if incident:
                result.append(incident)
    for path in paths:
        for rows, start, end in _steps(path, hashes, events):
            fact = _passage(rows, start, end, source, epoch)
            if fact:
                result.append(fact)
    return result
