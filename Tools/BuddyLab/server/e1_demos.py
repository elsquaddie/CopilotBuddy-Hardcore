"""Read-only E1 observations. A cast beginning proves neither intent nor a hit.

TrailCoach/Lesson.cs exports passive HardcoreManual routes. A choice row
links a change of target to a prior NPC scan, not a command or a cast.
For an expert require a cast receipt and a later matching casting state.
"""
from collections import Counter
from dataclasses import dataclass
from hashlib import sha256
import json
import math
from pathlib import Path


WRATH = (5176, 5177, 5178, 5179, 5180)
WINDOW = .5


@dataclass(frozen=True)
class Start:
    region: tuple
    entry: int
    spell: int
    combat: bool
    hp: float
    mana: float
    slots: int
    ms: int

    @property
    def context(self):
        return self.region, self.entry, self.spell, self.combat


def _percent(n):
    return type(n) in (int, float) and 0 <= n <= 100


def _validate_context(region, entry, spell, combat, hp, mana):
    if type(region[0]) is not int or region[0] < 0:
        raise ValueError("Invalid map")
    if not all(type(n) is int and n > 0 for n in (region[1], entry, spell)):
        raise ValueError("Invalid zone, target entry or spell")
    if type(combat) is not bool or not _percent(hp) or not _percent(mana):
        raise ValueError("Invalid pre-cast vitals")


def _start(region, entry, spell, combat, hp, mana, slots, time):
    _validate_context(region, entry, spell, combat, hp, mana)
    if type(slots) is not int or slots < 0 or not math.isfinite(time) or time < 0:
        raise ValueError("Invalid slots or time")
    return Start(region, entry, spell, combat, hp, mana, slots, round(time * 1000))


def screen(row):
    """Observable subset of Contract.Snapshot.CanEngage for voluntary pulls."""
    if row.combat:
        return "already_in_combat"
    if row.hp < 85:
        return "low_health"
    if row.mana < 75:
        return "low_mana"
    if row.slots <= 1:
        return "bag_space"
    return "no_visible_veto"


def _transition(before, after):
    x, y = before["data"], after["data"]
    a, b = x["state"], y["state"]
    if before["episode"] != after["episode"] or not 0 < y["elapsed"] - x["elapsed"] <= WINDOW:
        return
    if a["casting"] != 0 or b["casting"] not in WRATH:
        return
    region = x["map"], x["zone"]
    if (y["map"], y["zone"]) != region or not a.get("target") or not b.get("target"):
        return
    entry = a["target"]["id"]
    if entry == b["target"]["id"]:
        return _start(region, entry, b["casting"], a["combat"], a["hp"], a["mana"],
                      a["freeSlots"], y["elapsed"])


def manual(frames):
    previous = None
    for frame in frames:
        if frame["kind"] != "Route":
            raise ValueError("Expected TrailCoach route")
        event = _transition(previous, frame) if previous else None
        if event:
            yield event
        previous = frame


def _confirmed(row, frame, cmd, last):
    answer = row.get("answer") or {}
    return (cmd["Op"] == "Cast" and cmd["Spell"] in WRATH and cmd["Id"] == frame.get("Target")
            and answer.get("Seq") == last["Seq"] and answer.get("Action") == cmd
            and 0 <= last["At"] - frame["Time"] <= WINDOW)


def _issued(row, frame):
    last = frame.get("Last") or {}
    if last.get("Effect") != "cast" or row["mode"] not in ("auto", "level", "rite"):
        return
    cmd = last["Command"]
    if not _confirmed(row, frame, cmd, last):
        return
    mob = [u for u in frame["Units"] if u["Id"] == cmd["Id"]]
    if len(mob) == 1:
        return _start((frame["Map"], frame["Zone"]), mob[0]["Entry"], cmd["Spell"],
                      frame["Combat"], frame["Hp"], frame["Mana"], frame["Slots"], last["At"])


def _linked(prev, frame):
    if frame["Seq"] <= prev["Seq"] or not 0 < frame["Time"] - prev["Time"] <= WINDOW:
        return False
    return all(frame.get(k) == prev.get(k) for k in ("Target", "Map", "Zone"))


def _observed_cast(frame, pending, issued_at):
    return (pending and frame["Vitals"].get("CastingId") == pending.spell
            and 0 < frame["Time"] - issued_at <= WINDOW)


def _session_frame(key, frame):
    return frame and key[0] and frame.get("Vitals")


def expert(rows):
    pending = previous = scope = None
    frame_time = 0.0
    for row in rows:
        frame = row.get("frame")
        key = row.get("session"), row.get("mode")
        if not _session_frame(key, frame):
            pending = previous = None
            continue
        if scope != key or not previous or not _linked(previous, frame):
            pending = None
        scope, previous = key, frame
        spell = frame["Vitals"].get("CastingId")
        if spell == 0:
            issued = _issued(row, frame)
            if issued:
                pending, frame_time = issued, frame["Last"]["At"]
            continue
        if _observed_cast(frame, pending, frame_time):
            yield pending
        pending = None


def _read(path, hashes):
    content = path.read_bytes()
    digest = sha256(content).hexdigest()
    hashes.append(digest)
    return content


def _choices(lines, frames, events):
    seen = set()
    for line in lines:
        c = json.loads(line)
        a, b = c["eventLine"], c["frameLine"]
        if not (1 <= a <= len(events) and 1 <= b <= len(frames)) or b in seen:
            raise ValueError("Invalid choice link")
        seen.add(b)
        _check_choice(c, events[a-1], frames[b-1])
    return len(seen)


def _check_choice(c, event, frame):
    if event["kind"] != "Npcs" or not c["episode"] == frame["episode"] == event["episode"]:
        raise ValueError("Cross-episode choice")
    scan, data = event["data"]["scan"], frame["data"]
    age = data["elapsed"] - event["data"]["elapsed"]
    if not 0 < age <= 1 or abs(c["age"] - age) > .00051:
        raise ValueError("Stale choice")
    if any(scan[k] != data[k] for k in ("map", "zone")):
        raise ValueError("Cross-region choice")
    entry = data["state"]["target"]["id"]
    matches = sum(n["id"] == entry for n in scan["npcs"])
    if not matches or entry != c["targetEntry"] or matches != c["matches"]:
        raise ValueError("Unverified choice")


def _lesson(folder, hashes):
    summary = json.loads(_read(folder / "summary.json", hashes))
    raw = _read(folder / "frames.jsonl", hashes)
    frames = [json.loads(line) for line in raw.splitlines()]
    events = [json.loads(line) for line in _read(folder / "events.jsonl", hashes).splitlines()]
    counts = Counter(r["kind"] for r in frames + events)
    if summary["schema"] != 1 or counts != Counter(summary["counts"]):
        raise ValueError("Unexpected TrailCoach schema or counts")
    path = folder / "choices.jsonl"
    choices = _choices(_read(path, hashes).splitlines(), frames, events) if path.exists() else 0
    if summary.get("targetChangesWithContext", choices) != choices:
        raise ValueError("Missing contextual choices")
    return sha256(raw).digest(), frames, choices


def _lessons(data, hashes):
    unique = {}
    paths = sorted((data / "lessons").glob("*/frames.jsonl"))
    for path in paths:
        digest, frames, choices = _lesson(path.parent, hashes)
        if digest not in unique or choices > unique[digest][1]:
            unique[digest] = frames, choices
    counts = dict(files=len(paths), unique=len(unique),
                  frames=sum(len(f) for f, _ in unique.values()),
                  choices=sum(n for _, n in unique.values()))
    return counts, [x for frames, _ in unique.values() for x in manual(frames)]


def _experts(data, hashes):
    files = json.loads(_read(data / "a4/archive/examples.json", hashes))["files"]
    if not files or len(set(files.values())) != len(files):
        raise ValueError("Empty or repeated expert source")
    samples = []
    for name, digest in sorted(files.items()):
        if name != Path(name).name or not name.startswith("field-") or not name.endswith(".jsonl"):
            raise ValueError("Unexpected expert source")
        source = _read(data / "agent" / name, hashes)
        if hashes[-1] != digest:
            raise ValueError("Changed expert recording")
        samples.extend(expert(map(json.loads, source.splitlines())))
    return len(files), samples


def _summary(rows):
    veto = {"low_health", "low_mana", "bag_space"}
    examples = [dict(ms=r.ms, entry=r.entry, spell=r.spell, hp=r.hp, mana=r.mana,
                     slots=r.slots, reason=screen(r)) for r in rows if screen(r) in veto]
    return dict(observed=len(rows), gate=dict(Counter(map(screen, rows))), examples=examples[:4])


def analyze(root: Path) -> dict:
    data, hashes = root / "datasets", []
    counts, player = _lessons(data, hashes)
    files, policy = _experts(data, hashes)
    common = set(r.context for r in player) & set(r.context for r in policy)
    return dict(
        mode="observed_wrath_onset", max_gap_ms=round(WINDOW * 1000),
        manual=dict(**counts, **_summary(player)),
        expert=dict(files=files, **_summary(policy)),
        comparison=dict(context=["map_zone", "target_entry", "spell_rank", "prior_combat"],
                        contexts=len(common), overlap_manual=sum(r.context in common for r in player),
                        overlap_expert=sum(r.context in common for r in policy),
                        paired_actions=None, reason="no_shared_decision_state",
                        gate="CanEngage_partial_only_unknown_level_threats_and_intent"),
        sha256=hashes,
    )
