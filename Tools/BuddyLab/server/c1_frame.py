"""Session-scoped aggro observations from local agent frames, in frame clock seconds."""
from hashlib import sha256
from typing import Iterable

from c1_space import Fact, finite


def _positive(value):
    return finite(value) and value > 0


def _enemy(unit):
    return (unit.get("Hostile") is True and unit.get("Dead") is False
            and type(unit.get("Id")) is int and unit["Id"] > 0
            and _positive(unit.get("Health")) and _positive(unit.get("Aggro"))
            and _positive(unit.get("Level")))


def facts(frame: dict, source: str) -> Iterable[Fact]:
    """Pass the session token as source. No actor or session identifier leaves this adapter."""
    if not isinstance(source, str) or not source.strip():
        raise ValueError("Missing frame session")
    seen = frame["Time"]
    if not finite(seen) or seen < 0:
        raise ValueError("Invalid frame time")
    # Runtime IDs are not catalog spawn IDs. Death and disappearance never erase catalog risk.
    session = sha256(source.encode()).digest()
    provenance = "frame:" + sha256(session).hexdigest()[:24]
    result = {}
    for unit in frame["Units"]:
        if not _enemy(unit):
            continue
        key = "unit:" + sha256(session + str(unit["Id"]).encode()).hexdigest()[:32]
        if key in result:
            raise ValueError("Duplicate unit in one frame")
        pos = unit["Pos"]
        state = {name.lower():True for name in ("Rooted","Stunned") if unit.get(name) is True}
        result[key] = Fact("aggro", key, frame["Map"], pos["X"], pos["Y"], pos["Z"],
                           provenance, seen, 1.0, radius=unit["Aggro"], rank=2,
                           value=dict(level=unit["Level"], attacker=unit.get("Attacker") is True,**state))
    return result.values()
