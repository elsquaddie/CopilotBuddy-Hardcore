"""Decision prototype for a 3.3.5a Balance druid; no game I/O or input injection."""
from __future__ import annotations

from dataclasses import dataclass, field
from math import hypot, isfinite


@dataclass(frozen=True)
class AggroSample:
    entry: int
    mob_level: int
    player_level: int
    last_clear: float  # horizontal distance, just before observed aggro
    first_alert: float
    relative_speed_bound: float  # yd/s during the approach
    detection_lag_bound: float  # seconds, including snapshot interval


@dataclass
class AggroModel:
    min_samples: int = 3
    margin: float = 5.0
    samples: dict[tuple[int, int], list[float]] = field(default_factory=dict, init=False)

    def observe(self, sample: AggroSample) -> None:
        values = (sample.first_alert, sample.last_clear, sample.relative_speed_bound,
                  sample.detection_lag_bound)
        if (sample.entry <= 0 or min(sample.mob_level, sample.player_level) < 1
                or not all(isfinite(v) and v >= 0 for v in values)
                or sample.first_alert > sample.last_clear):
            raise ValueError("expected a measured inward approach")
        upper = max(sample.last_clear, sample.first_alert +
                    sample.relative_speed_bound * sample.detection_lag_bound)
        key = (sample.entry, sample.mob_level - sample.player_level)
        self.samples.setdefault(key, []).append(upper)

    def radius(self, entry: int, mob_level: int, player_level: int) -> float | None:
        values = self.samples.get((entry, mob_level - player_level), [])
        return max(values) + self.margin if values and len(values) >= self.min_samples else None


@dataclass(frozen=True)
class Track:
    guid: str
    entry: int
    level: int
    x: float
    y: float
    velocity: tuple[float, float] | None = None  # unknown != observed stationary


@dataclass(frozen=True)
class Waypoint:
    t: float  # seconds since mob positions were sampled
    x: float
    y: float


def corridor_blocker(path: tuple[Waypoint, ...], tracks: tuple[Track, ...],
                     model: AggroModel, player_level: int, *,
                     allowed: frozenset[str] = frozenset(),
                     horizon: float = 3, uncertainty_per_second: float = 2,
                     unknown_speed: float = 7) -> str | None:
    """Check a short, navmesh-approved path against moving non-target mobs in XY."""
    if (not path or path[0].t != 0 or path[-1].t > horizon
            or any(not all(isfinite(v) for v in (point.t, point.x, point.y)) for point in path)
            or any(b.t <= a.t for a, b in zip(path, path[1:]))):
        return "missing or invalid route"
    segments = tuple(zip(path, path[1:])) or ((path[0], path[0]),)
    for mob in tracks:
        if mob.guid in allowed:
            continue
        radius = model.radius(mob.entry, mob.level, player_level)
        vx, vy = mob.velocity or (0.0, 0.0)
        if radius is None or not all(isfinite(v) for v in (mob.x, mob.y, vx, vy)):
            return f"unmeasured NPC or invalid track: {mob.guid}"
        spread = uncertainty_per_second if mob.velocity is not None else unknown_speed
        for a, b in segments:
            dx, dy = a.x - (mob.x + vx * a.t), a.y - (mob.y + vy * a.t)
            ex, ey = b.x - (mob.x + vx * b.t) - dx, b.y - (mob.y + vy * b.t) - dy
            denom = ex * ex + ey * ey
            k = min(1.0, max(0.0, -(dx * ex + dy * ey) / denom)) if denom else 0.0
            if hypot(dx + k * ex, dy + k * ey) <= radius + spread * b.t:
                return f"aggro corridor intersects {mob.guid}"
    return None


@dataclass(frozen=True)
class Enemy:
    guid: str
    alive: bool = True
    engaged: bool = False  # combat/threat with this player, not generic NPC combat flag
    root_seconds: float = 0.0  # confirmed player-owned aura, not cast request
    melee_only: bool = False
    rootable: bool = False
    periodic_damage: bool = False  # any effect that could break the root
    elite: bool = False
    long_lived: bool = False  # adapter estimates enough life for a DoT
    has_moonfire: bool = False
    has_insect_swarm: bool = False


@dataclass(frozen=True)
class Snapshot:
    level: int
    hp: float  # fractions, not percent
    mana: float
    enemies: tuple[Enemy, ...] = ()
    primary: str | None = None  # selected kill GUID, kept until death is confirmed
    control: str | None = None  # optional planned root GUID
    ready: frozenset[str] = frozenset()  # trained, usable rank; form, GCD, range etc. handled by adapter
    fresh: bool = False
    alive: bool = True
    in_combat: bool = False
    pull_pending: bool = False  # adapter awaits server result of an opener/CC command
    pull_clear: bool = False  # approach, kite/retreat, assistance and respawn checks passed
    retreat_clear: bool = False  # revalidated route from current position
    stomp_safe: bool = False  # no extra targets in reach, and can finish the cast
    race: str = ""
    buffs_missing: frozenset[str] = frozenset()


@dataclass(frozen=True)
class Decision:
    action: str
    reason: str
    spell: str | None = None
    target: str | None = None


@dataclass
class HardcoreDruid:
    stop_level: int = 30
    start_hp: float = .90
    start_mana: float = .65
    retreat_hp: float = .55
    retreat_mana: float = .25
    root_headroom: float = 3.5  # covers the next short cast and room to react
    retreating: bool = field(default=False, init=False)
    death_latched: bool = field(default=False, init=False)

    def _retreat(self, s: Snapshot, reason: str) -> Decision:
        self.retreating = True
        if not s.retreat_clear:
            return Decision("alert", reason + "; no checked escape path")
        spell = None
        if s.in_combat and s.race == "tauren" and s.stomp_safe and "war_stomp" in s.ready:
            spell = "war_stomp"
        elif s.in_combat and "natures_grasp" in s.ready:
            spell = "natures_grasp"
        elif "travel_form" in s.ready:
            spell = "travel_form"
        elif "dash" in s.ready:
            spell = "dash"
        return Decision("retreat", reason, spell)

    def _damage(self, s: Snapshot, focus: Enemy, *, use_short_cast: bool) -> Decision:
        if focus.long_lived and not focus.has_moonfire and "moonfire" in s.ready:
            return Decision("cast", "DoT on kill target only", "moonfire", focus.guid)
        if focus.long_lived and not focus.has_insect_swarm and "insect_swarm" in s.ready:
            return Decision("cast", "DoT on kill target only", "insect_swarm", focus.guid)
        if not use_short_cast and "starfire" in s.ready:
            return Decision("cast", "long cast with no CC deadline", "starfire", focus.guid)
        if "wrath" in s.ready:
            return Decision("cast", "short single-target cast", "wrath", focus.guid)
        return Decision("wait", "no suitable spell ready")

    def decide(self, s: Snapshot) -> Decision:
        if s.fresh and not s.alive:
            self.death_latched = True
        if self.death_latched:
            return Decision("stop", "death: never release, revive or restart")
        if not s.fresh or not all(isfinite(v) and 0 <= v <= 1 for v in (s.hp, s.mana)):
            return Decision("hold", "stale or incomplete telemetry; cancel new actions")

        mobs = {mob.guid: mob for mob in s.enemies if mob.alive}
        active = {guid for guid, mob in mobs.items() if mob.engaged}
        busy = bool(active or s.in_combat or s.pull_pending)
        if len(active) > 2:
            return self._retreat(s, "third NPC entered combat")
        if s.level >= self.stop_level:
            return (self._retreat(s, "level cap reached; no new pulls") if busy else
                    Decision("park", "level cap reached; park and log out safely"))
        if self.retreating and busy:
            return self._retreat(s, "continue retreat until out of combat")
        if not busy:
            self.retreating = False
        if busy and (s.hp <= self.retreat_hp or s.mana <= self.retreat_mana):
            return self._retreat(s, "low health or mana")
        if s.pull_pending:
            return Decision("wait", "awaiting opener/aura confirmation")
        if s.in_combat and not active:
            return self._retreat(s, "unknown combat source")

        if not busy:
            if s.hp < self.start_hp:
                for spell in ("healing_touch", "regrowth", "rejuvenation"):
                    if spell in s.ready:
                        return Decision("cast", "heal before pull", spell, "self")
            if s.hp < self.start_hp or s.mana < self.start_mana:
                return Decision("rest", "restore health and mana before pull")
            for spell in ("mark_of_the_wild", "thorns"):
                if spell in s.buffs_missing and spell in s.ready:
                    return Decision("cast", "refresh buff out of combat", spell, "self")
            if not s.pull_clear or s.primary not in mobs or s.primary == s.control:
                return Decision("wait", "no checked pull")

        primary = mobs.get(s.primary)
        control = mobs.get(s.control)
        if active and primary is None:
            if len(active) == 1:
                primary = mobs[next(iter(active))]  # surviving target becomes the kill target
                control = None
            else:
                return self._retreat(s, "kill target lost with two enemies active")
        if primary is None or primary.elite:
            return self._retreat(s, "unexpected elite") if busy else Decision("wait", "avoid elite")
        if busy and primary.guid not in active:
            if control is None or active != {control.guid} or not s.pull_clear:
                return self._retreat(s, "planned second pull is no longer isolated")
        other = active - {primary.guid}
        if other:
            if len(other) != 1:
                return self._retreat(s, "unconfirmed kill target")
            control = mobs[next(iter(other))]
        elif busy:
            control = None  # don't intentionally add a second after combat starts

        if control is not None:
            if (s.level < 8 or control.elite or not control.melee_only or not control.rootable
                    or control.periodic_damage or control.guid == primary.guid):
                return (self._retreat(s, "second target cannot be reliably rooted") if busy else
                        Decision("wait", "pair unsuitable for control"))
            if control.root_seconds < self.root_headroom:
                if "entangling_roots" in s.ready and s.retreat_clear:
                    return Decision("cast", "root second threat before dealing damage",
                                    "entangling_roots", control.guid)
                return (self._retreat(s, "root absent/expiring and cannot refresh") if busy else
                        Decision("wait", "no ready roots or escape corridor"))
        return self._damage(s, primary, use_short_cast=control is not None)
