using System.Collections.Concurrent;
using System.Numerics;

namespace Bots.Hardcore;

internal readonly record struct CatalogQuestCandidate(uint Id, bool Ready, bool HasObjectives, int MinimumLevel, double Distance);

internal static class CatalogQuestSelection
{
    public static uint? Choose(int level, IEnumerable<CatalogQuestCandidate> candidates) =>
        candidates.Where(quest => quest.Ready || quest.HasObjectives && level >= quest.MinimumLevel)
            .OrderByDescending(quest => quest.Ready)
            .ThenBy(quest => quest.Distance)
            .ThenBy(quest => quest.Id)
            .Select(quest => (uint?)quest.Id)
            .FirstOrDefault();
}

internal record RadiusSample(uint Map, uint Entry, int LevelDelta, double Clear, double Alert, double Speed, double Delay)
{
    public bool IsValid => Entry > 0 && LevelDelta is >= -80 and <= 80 &&
        double.IsFinite(Clear) && double.IsFinite(Alert) && Alert >= 0 && Alert <= Clear && Clear <= 100 &&
        Speed is > 0 and <= 30 && Delay is >= 0 and <= 2;
    public double Upper => Math.Max(Clear, Alert + Speed * Delay);
}

internal sealed class RadiusBook(IEnumerable<RadiusSample> samples, int minimum = 3, double margin = 5)
{
    private readonly List<RadiusSample> _samples = samples.Where(s => s.IsValid).ToList();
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
}

internal record ThreatTrack(ulong Guid, uint Entry, int Level, Vector2 Position, Vector2? Velocity);
internal record TravelPoint(Vector2 Position, double Seconds);
internal readonly record struct BodyRay(Vector3 Start, Vector3 End);

internal static class TravelStep
{
    public static bool IsCapital(uint zone) =>
        zone is 1497 or 1519 or 1537 or 1637 or 1638 or 1657 or 3487 or 3557 or 3703 or 4395;

    public static bool CanJumpInZone(uint zone) => zone != 0 && !IsCapital(zone);

    public static bool GainsDistance(Vector2 start, Vector2 step, IReadOnlyList<Vector2> threats) =>
        threats.Count > 0 && threats.Min(threat => Vector2.Distance(step, threat)) >=
        threats.Min(threat => Vector2.Distance(start, threat)) + .5f;

    public static Vector3? PlanEscape(Vector3 start, Vector3 threat, Func<Vector3, Vector3?> verify)
    {
        var away = new Vector2(start.X - threat.X, start.Y - threat.Y);
        float distance = away.Length();
        if (distance < .1f) return null;
        away /= distance;
        foreach (float angle in new[] { 0f, .65f, -.65f, 1.05f, -1.05f })
        {
            var offset = Vector2.Transform(away, Matrix3x2.CreateRotation(angle)) * 8;
            var candidate = start + new Vector3(offset, 0);
            if (verify(candidate) is not { } step) continue;
            var horizontalStep = new Vector2(step.X - start.X, step.Y - start.Y);
            var distanceFromThreat = new Vector2(step.X - threat.X, step.Y - threat.Y).Length();
            if (horizontalStep.LengthSquared() >= 36 && distanceFromThreat >= distance + 2) return step;
        }
        return null;
    }

    public static Vector3 LimitAscent(Vector3 start, Vector3 destination)
    {
        var delta = destination - start;
        var horizontal = new Vector2(delta.X, delta.Y).Length();
        return delta.Z > 3 && delta.Z <= horizontal * .6f
            ? start + delta * (2.5f / delta.Z)
            : destination;
    }

    public static Vector3? BeforeBoundary(Vector3 start, Vector3 end, Vector3 hit)
    {
        var delta = end - start;
        float length = delta.Length();
        if (!float.IsFinite(length) || length < .8f || !(Vector3.Distance(end, hit) <= .8f)) return null;
        float fromStart = Vector3.Dot(hit - start, delta) / length - .55f;
        return fromStart >= .2f ? start + delta * (fromStart / length) : null;
    }

    public static Vector3? ShortApproach(Vector3 start, Vector3 end, Vector3 hit)
    {
        var delta = end - start;
        float length = delta.Length();
        if (!float.IsFinite(length) || length < 2) return null;
        float distance = Vector3.Dot(hit - start, delta) / length;
        return distance is >= 2.5f && distance < length - .8f
            ? start + delta * (Math.Min(4, distance - 1) / length)
            : null;
    }

    public static IEnumerable<Vector2> DetourProbes(Vector2 direction, int side, bool contourFirst = false)
    {
        var lateral = new Vector2(-direction.Y, direction.X) * side;
        var shortDiagonal = direction * 3 + lateral * 4;
        var contour = lateral * 7;
        if (!contourFirst) yield return direction * 5 + lateral * 2;
        yield return contourFirst ? contour : shortDiagonal;
        yield return contourFirst ? shortDiagonal : contour;
        yield return direction * 4 + lateral * 10;
    }

    public static bool DetourAdvanced(double distanceAtStart, double distanceNow) => distanceAtStart - distanceNow >= 2;

    public static IEnumerable<(string Sector, Vector2 Offset)> SurroundingProbes(Vector2 forward)
    {
        string[] sectors = ["forward", "front_left", "left", "back_left", "back", "back_right", "right", "front_right"];
        for (int i = 0; i < sectors.Length; i++)
            yield return (sectors[i], Vector2.Transform(forward, Matrix3x2.CreateRotation(i * MathF.PI / 4)) * 4);
    }

    public static double SlopeDegrees(Vector3 origin, Vector3 end)
    {
        var delta = end - origin;
        return Math.Atan2(delta.Z, new Vector2(delta.X, delta.Y).Length()) * 180 / Math.PI;
    }

    public static bool IsLocalMeshAnchor(Vector3 origin, Vector3 candidate)
    {
        var delta = candidate - origin;
        float horizontalSquared = delta.X * delta.X + delta.Y * delta.Y;
        return horizontalSquared is >= .0004f and <= .4225f && Math.Abs(delta.Z) <= .35f;
    }

    public static IEnumerable<BodyRay> BodyRays(Vector3 start, Vector3 end, float radius, float height)
    {
        var delta = new Vector2(end.X - start.X, end.Y - start.Y);
        if (delta.LengthSquared() < .04f || !float.IsFinite(radius) || !float.IsFinite(height)) yield break;
        var direction = Vector2.Normalize(delta);
        var forward = new Vector3(direction * radius, 0);
        var side = new Vector3(-direction.Y * radius, direction.X * radius, 0);
        foreach (float level in new[] { .18f, .55f, .92f })
        {
            var up = new Vector3(0, 0, height * level);
            foreach (int lateral in new[] { 0, -1, 1 })
            {
                var offset = up + lateral * side;
                yield return new(start + offset, end + offset + forward);
            }
        }
    }

    public static Vector3? First(Vector3 start, IEnumerable<Vector3> corners) =>
        CandidateSteps(start, corners).Select(step => (Vector3?)step).FirstOrDefault();

    public static IEnumerable<Vector3> CandidateSteps(Vector3 start, IEnumerable<Vector3> corners)
    {
        const float minimumProgress = .2f;
        const float maximumStep = 9f;
        foreach (var corner in corners)
        {
            var offset = corner - start;
            if (offset.X * offset.X + offset.Y * offset.Y < minimumProgress * minimumProgress) continue;
            float length = offset.Length();
            yield return length > maximumStep ? start + offset * (maximumStep / length) : corner;
        }
    }
}

internal sealed class PullBackoff
{
    private readonly ConcurrentDictionary<ulong, double> _until = new();

    public void Defer(ulong guid, double now) => _until.AddOrUpdate(guid, now + 25, (_, until) => until > now ? until : now + 25);
    public void Clear() => _until.Clear();

    public bool Contains(ulong guid, double now)
    {
        if (!_until.TryGetValue(guid, out double until)) return false;
        if (now < until) return true;
        _until.TryRemove(new KeyValuePair<ulong, double>(guid, until));
        return false;
    }
}

internal static class Corridor
{
    public static ulong? Blocker(IReadOnlyList<TravelPoint> points, IEnumerable<ThreatTrack> tracks,
        RadiusBook book, uint map, int level, IReadOnlySet<ulong> allowed, double unknownRadius)
    {
        foreach (var mob in tracks)
        {
            if (allowed.Contains(mob.Guid)) continue;
            double radius = book.Radius(map, mob.Entry, mob.Level - level) ?? unknownRadius;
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

internal static class BalanceRotation
{
    public static bool UseDamageOverTime(double enemyHealth, double mana) => enemyHealth > 45 && mana >= 35;

    public static bool UseStarfire(bool engaged, double distance, double mana) =>
        mana >= 35 && (!engaged || distance >= 13);
}

internal static class CastReadiness
{
    public static double AcknowledgementSeconds(double latencyMs) => Math.Clamp(.04 + latencyMs / 1000, .1, .4);

    public static bool CanBegin(double castMilliseconds, bool moving, bool falling, bool clickWalking) =>
        castMilliseconds <= 0 || !(moving || falling || clickWalking);
}

internal static class CombatCastWindow
{
    public static bool CanComplete(double health, double lossPerSecond, double castMs, double latencyMs) =>
        castMs <= 0 || health - Math.Max(0, lossPerSecond) * ((castMs + 2 * latencyMs) / 1000 + .25) > 45;
}

internal static class ExperienceTarget
{
    public static bool Eligible(int playerLevel, int playerHealth, int enemyLevel, int enemyHealth)
    {
        // The Hardcore leveling cap is 30. The WotLK grey-level rule here covers that range.
        int greyLevel = playerLevel <= 5 ? 0 : playerLevel - 5 - playerLevel / 10;
        return enemyLevel > greyLevel && enemyLevel <= playerLevel && enemyHealth > 0 && enemyHealth <= playerHealth;
    }
}

internal sealed class CastingPositionHold
{
    private ulong _target;
    private double _started, _lastProgress, _closest;

    public void Reset() => _target = 0;

    public bool Continue(ulong target, double now, double distance, bool safe)
    {
        if (!safe || distance > 45) return false;
        if (_target != target)
        {
            _target = target;
            _started = _lastProgress = now;
            _closest = distance;
        }
        else if (distance <= _closest - .5)
        {
            _closest = distance;
            _lastProgress = now;
        }
        return now - _started <= 2.5 && now - _lastProgress <= 1.1;
    }
}

internal enum CombatAction { YieldToQuest, RepositionOrReselect, AwaitContact, Attack, Heal, Root, Finish, Retreat, Stop, Recover }
internal enum HardcoreMode { Questing, NeutralExperience }

internal sealed class HardcoreModeSwitch
{
    private int _requested = -1;
    public HardcoreMode Current { get; private set; }
    public bool Pending => Volatile.Read(ref _requested) >= 0;

    public void Reset(HardcoreMode mode)
    {
        Current = mode;
        Interlocked.Exchange(ref _requested, -1);
    }

    public void Request(HardcoreMode mode) => Interlocked.Exchange(ref _requested, (int)mode);

    public bool Apply(bool ready)
    {
        if (!ready) return false;
        int requested = Interlocked.Exchange(ref _requested, -1);
        if (requested < 0 || requested == (int)Current) return false;
        Current = (HardcoreMode)requested;
        return true;
    }
}
internal record Threat(ulong Guid, bool CanRoot, double RootLeft, bool Unsafe, double Health = 100,
    bool FinishingRange = false, bool MeleeRange = false, bool Aggressive = false);
internal record FightFrame(bool Alive, int Level, bool InCombat, double Health, double Mana,
    IReadOnlyList<Threat> Engaged, ulong? Candidate = null, bool PullClear = false, double Now = 0,
    bool RootsKnown = true, bool CanHeal = false, bool DamageCastAvailable = false, bool ExpectedContact = false);
internal record FightDecision(CombatAction Action, ulong? Target, string Reason);

internal sealed class FightPolicy(int stopLevel = 30)
{
    private ulong? _kill;
    private ulong? _control;
    private ulong? _finishTarget;
    private double _finishUntil;
    private double _healUntil;
    private double? _contactSince;
    private string? _retreatReason;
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
            _retreatReason = null;
            _kill = _control = _finishTarget = null;
            _healUntil = 0;
            _contactSince = null;
            if (frame.Health < 90 || frame.Mana < 65) return new(CombatAction.Recover, null, "recover before moving/pulling");
            if (frame.Candidate is not { } candidate) return new(CombatAction.YieldToQuest, null, "quest task");
            if (!frame.PullClear) return new(CombatAction.RepositionOrReselect, candidate, "pull not cleared");
            _kill = candidate;
            return new(CombatAction.Attack, _kill, "isolated single pull");
        }
        if (_retreatReason != null) return new(CombatAction.Retreat, null, _retreatReason);
        if (frame.Engaged.Count == 0)
        {
            _contactSince ??= frame.Now;
            if (frame.ExpectedContact && frame.Health >= 80 && frame.Now - _contactSince.Value < .9)
                return new(CombatAction.AwaitContact, null, "waiting for the expected enemy after the opening cast");
            return Retreat("combat flag without a confirmed enemy");
        }
        _contactSince = null;
        if (frame.Engaged.Count > 2) return Retreat($"unexpected enemy count ({frame.Engaged.Count})");
        if (frame.Engaged.Any(e => e.Unsafe)) return Retreat("unsafe enemy in combat");
        if (frame.Engaged.Count == 1) return FightSingle(frame, frame.Engaged[0]);
        _healUntil = 0;
        if (frame.Engaged.All(enemy => enemy.Aggressive)) return Retreat("two aggressive enemies engaged");
        if (frame.Health <= 55) return Retreat($"two enemies with health {frame.Health:0}%");
        if (frame.Mana <= 25) return Retreat($"two enemies with mana {frame.Mana:0}%");
        var add = frame.Level >= 8 && frame.RootsKnown ? frame.Engaged.Where(x => x.CanRoot)
            .OrderByDescending(x => x.Guid == _control)
            .ThenBy(x => x.Guid == _kill)
            .FirstOrDefault() : null;
        if (add == null) return FinishOrRetreat(frame);
        _finishTarget = null;
        _control = add.Guid;
        _kill = frame.Engaged.First(x => x.Guid != _control).Guid;
        return add.RootLeft < 3.5 ? new(CombatAction.Root, _control, "root or refresh the add first") :
            new(CombatAction.Attack, _kill, "damage only the unrooted target");
    }

    private FightDecision FightSingle(FightFrame frame, Threat enemy)
    {
        if (_kill != enemy.Guid || frame.Health > 65) _healUntil = 0;
        _kill = enemy.Guid;
        _control = _finishTarget = null;
        if (frame.Health <= 45) return Retreat($"critical health {frame.Health:0}%");
        if (frame.Health <= 65 && frame.CanHeal)
        {
            if (_healUntil == 0) _healUntil = frame.Now + 4.5;
            if (frame.Now < _healUntil) return new(CombatAction.Heal, null, "self-heal during single combat");
        }
        if (frame.Health <= 55) return Retreat($"health {frame.Health:0}%; no viable self-heal");
        if (frame.Mana <= 25 && !enemy.MeleeRange && !frame.DamageCastAvailable)
            return Retreat($"mana {frame.Mana:0}%; no affordable attack in range");
        return new(CombatAction.Attack, enemy.Guid, "continue single combat");
    }

    private FightDecision FinishOrRetreat(FightFrame frame)
    {
        if (frame.Health < 85 || frame.Mana < 45) return Retreat("two enemies without control; reserve resources to escape");
        var finish = frame.Engaged.Where(enemy => enemy.FinishingRange && enemy.RootLeft <= 0 && enemy.Health is > 0 and <= 15)
            .Where(enemy => _finishTarget == null || enemy.Guid == _finishTarget)
            .MinBy(enemy => enemy.Health);
        if (finish == null) return Retreat("two enemies without reliable control or a quick kill");
        if (_finishTarget == null)
        {
            _finishTarget = finish.Guid;
            _finishUntil = frame.Now + 3;
        }
        return frame.Now < _finishUntil ? new(CombatAction.Finish, finish.Guid, "finish the wounded enemy first") :
            Retreat("quick kill window expired; resume escape");
    }

    public FightDecision Retreat(string reason)
    {
        _retreatReason = reason;
        return new(CombatAction.Retreat, null, reason);
    }
}
