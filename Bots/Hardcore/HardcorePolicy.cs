using System.Numerics;

namespace Bots.Hardcore;

internal record RadiusSample(uint Map, uint Entry, int LevelDelta, double Clear, double Alert, double Speed, double Delay)
{
    public bool IsValid => Entry > 0 && LevelDelta is >= -80 and <= 80 &&
        double.IsFinite(Clear) && double.IsFinite(Alert) && Alert >= 0 && Alert <= Clear && Clear <= 100 &&
        Speed is > 0 and <= 30 && Delay is >= 0 and <= 2;
    public double Upper => Math.Max(Clear, Alert + Speed * Delay);
}

// AzerothCore Creature::GetAggroRange: detection_range (default 20) + level difference, 5..45 yd, times Rate.Creature.Aggro.
internal sealed record AggroPrior(double Rate = 1, double Margin = 5, IReadOnlyDictionary<uint, double>? Detection = null)
{
    public double Radius(uint entry, int levelDelta)
    {
        double detection = Detection != null && Detection.TryGetValue(entry, out var custom) ? custom : 20;
        return Math.Clamp(detection + Math.Min(levelDelta, 25), 5, 45) * Rate + Margin;
    }
}

internal sealed class RadiusBook(IEnumerable<RadiusSample> samples, int minimum = 3, double margin = 5, AggroPrior? prior = null)
{
    private readonly List<RadiusSample> _samples = samples.Where(s => s.IsValid).ToList();
    private readonly AggroPrior _prior = prior ?? new AggroPrior();
    public IReadOnlyList<RadiusSample> Samples => _samples;
    public bool Add(RadiusSample sample)
    {
        if (!sample.IsValid) return false;
        _samples.Add(sample);
        return true;
    }

    // Reuse a fully sampled harder bracket as a conservative estimate for easier mobs.
    // Never extrapolate to a harder bracket or to a different template/map.
    public double? Radius(uint map, uint entry, int delta)
    {
        var groups = _samples.Where(s => s.Map == map && s.Entry == entry && s.LevelDelta >= delta)
            .GroupBy(s => s.LevelDelta).ToArray();
        if (!groups.Any(g => g.Count() >= minimum)) return null;
        return groups.Max(g => g.Max(s => s.Upper)) + margin;
    }

    // The formula is the floor; observer samples can only widen it.
    public double Planning(uint map, uint entry, int delta) =>
        Math.Max(_prior.Radius(entry, delta), Radius(map, entry, delta) ?? 0);
}

internal record ThreatTrack(ulong Guid, uint Entry, int Level, Vector2 Position, Vector2? Velocity);
internal record TravelPoint(Vector2 Position, double Seconds);

internal static class Corridor
{
    public static ulong? Blocker(IReadOnlyList<TravelPoint> points, IEnumerable<ThreatTrack> tracks,
        RadiusBook book, uint map, int level, IReadOnlySet<ulong> allowed, double unknownRadius)
    {
        foreach (var mob in tracks)
        {
            if (allowed.Contains(mob.Guid)) continue;
            double radius = mob.Level > 0 ? book.Planning(map, mob.Entry, mob.Level - level) : unknownRadius;
            var speed = mob.Velocity ?? Vector2.Zero;
            double drift = mob.Velocity.HasValue ? 3 : 8;
            for (int i = 0; i < points.Count; i++)
            {
                var a = points[Math.Max(0, i - 1)];
                var b = points[i];
                var start = a.Position - mob.Position - (float)a.Seconds * speed;
                var end = b.Position - mob.Position - (float)b.Seconds * speed;
                var diff = end - start;
                var norm = diff.LengthSquared();
                var k = norm > 0 ? Math.Clamp(-Vector2.Dot(start, diff) / norm, 0, 1) : 0;
                if ((start + k * diff).Length() <= radius + drift * b.Seconds) return mob.Guid;
            }
        }
        return null;
    }
}

internal enum CombatAction { YieldToQuest, Wait, Attack, Root, Retreat, Stop, Recover }
internal record Threat(ulong Guid, bool CanRoot, double RootLeft, bool Unsafe);
internal record FightFrame(bool Alive, int Level, bool InCombat, double Health, double Mana,
    IReadOnlyList<Threat> Engaged, ulong? Candidate = null, bool PullClear = false);
internal record FightDecision(CombatAction Action, ulong? Target, string Reason);

internal sealed class FightPolicy(int stopLevel = 30)
{
    private ulong? _kill;
    private ulong? _control;
    private bool _retreat;
    private bool _dead;

    public FightDecision Decide(FightFrame frame)
    {
        bool busy = frame.InCombat || frame.Engaged.Count != 0;
        if (!frame.Alive) _dead = true;
        if (_dead) return new(CombatAction.Stop, null, "death: no release or restart");
        if (frame.Level >= stopLevel)
            return busy ? Retreat("level cap; leave combat") : new(CombatAction.Stop, null, "level cap reached");
        if (!busy)
        {
            _retreat = false;
            _kill = _control = null;
            if (frame.Health < 90 || frame.Mana < 65) return new(CombatAction.Recover, null, "recover before moving/pulling");
            if (frame.Candidate is not { } candidate) return new(CombatAction.YieldToQuest, null, "quest task");
            if (!frame.PullClear) return new(CombatAction.Wait, null, "pull not cleared");
            _kill = candidate;
            return new(CombatAction.Attack, _kill, "isolated single pull");
        }
        if (_retreat) return Retreat("retreat until combat ends");
        if (frame.Engaged.Count is 0 or > 2) return Retreat("unexpected combat or third NPC");
        if (frame.Health <= 55 || frame.Mana <= 25 || frame.Engaged.Any(e => e.Unsafe))
            return Retreat("low resources or unsafe enemy");
        if (frame.Engaged.Count == 1)
        {
            _kill = frame.Engaged[0].Guid;
            _control = null;
            return new(CombatAction.Attack, _kill, "one enemy remains");
        }
        if (frame.Level < 8) return Retreat("roots not learned yet");
        var add = _control is { } controlGuid ? frame.Engaged.FirstOrDefault(x => x.Guid == controlGuid) :
            frame.Engaged.FirstOrDefault(x => x.CanRoot && x.Guid != _kill);
        if (add == null && _kill == null) add = frame.Engaged.FirstOrDefault(x => x.CanRoot);
        if (add == null || !add.CanRoot) return Retreat("no confirmed rootable melee add");
        _control = add.Guid;
        _kill = frame.Engaged.First(x => x.Guid != _control).Guid;
        return add.RootLeft < 3.5 ? new(CombatAction.Root, _control, "root or refresh the add first") :
            new(CombatAction.Attack, _kill, "damage only the unrooted target");
    }

    public FightDecision Retreat(string reason)
    {
        _retreat = true;
        return new(CombatAction.Retreat, null, reason);
    }
}

internal enum StallKind { Pull, Travel }
internal enum StallStep { Hold, SkipTarget, ClearBlocker, Park }
internal record StallDecision(StallStep Step, ulong? Target, string Reason);

// Out-of-combat escalation when a pull or a step stays unsafe: wait, skip the target, pull a lone blocker, then park.
internal sealed class StallLadder(double hold = 12, double park = 75, int maxSkips = 4, double window = 300)
{
    private readonly Queue<double> _skips = new();
    private double? _since;
    private ulong? _cleared;

    public void Reset() => _since = null;

    public StallDecision Next(double now, StallKind kind, ulong? target, ulong? blocker, bool blockerPullable)
    {
        while (_skips.Count > 0 && now - _skips.Peek() > window) _skips.Dequeue();
        if (_skips.Count >= maxSkips)
            return new(StallStep.Park, null, $"{_skips.Count} targets skipped within {window / 60:0} min");
        _since ??= now;
        double waited = now - _since.Value;
        if (waited < hold) return new(StallStep.Hold, null, "waiting for the area to clear");
        if (kind == StallKind.Pull && target is { } skip)
        {
            _skips.Enqueue(now);
            _since = null;
            return new(StallStep.SkipTarget, skip, "pull stayed unsafe; skip this target");
        }
        if (kind == StallKind.Travel && blocker is { } lone && blockerPullable && _cleared != lone)
        {
            _cleared = lone;
            _since = null;
            return new(StallStep.ClearBlocker, lone, "single safe mob blocks the path; pull it");
        }
        return waited >= park ? new(StallStep.Park, null, $"blocked for {waited:0}s with no safe option") :
            new(StallStep.Hold, null, "no safe option yet");
    }
}
