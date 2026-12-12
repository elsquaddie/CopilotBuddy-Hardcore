using System.Collections.Concurrent;
using System.Numerics;

namespace Bots.Hardcore;

internal readonly record struct CatalogQuestCandidate(uint Id, bool Ready, bool CanWork, int MinimumLevel, int QuestLevel, double Distance, int WorkOrder = int.MaxValue);
internal readonly record struct CatalogRule(int MinimumLevel, int RequiredLevel, uint Zone, uint Previous, uint TurnInZone,
    uint Map, uint TurnInMap, int PickupOrder = int.MaxValue, int WorkOrder = int.MaxValue)
{
    public bool IsLocal(uint map, uint zone, bool ready) =>
        (map, zone) == (ready ? (TurnInMap, TurnInZone) : (Map, Zone));
}
internal readonly record struct CatalogGiver(uint Entry, bool Object, uint Zone = 0);
internal readonly record struct CatalogVisit(CatalogGiver Giver, uint Zone, int RequiredLevel, double Distance,
    int MinimumLevel = 1, int PickupOrder = int.MaxValue);

internal sealed class CatalogSweep
{
    public const int ApproachChecks = 3;
    private readonly Dictionary<CatalogGiver, double> _checkedUntil = [];
    private (int Level, int Completed) _epoch;

    public void Refresh(int level, int completed)
    {
        if (_epoch == (level, completed)) return;
        _epoch = (level, completed);
        // A level-up or turn-in can unlock offers, but does not fix a blocked route.
        foreach (var (giver, until) in _checkedUntil)
            if (double.IsPositiveInfinity(until)) _checkedUntil.Remove(giver);
    }

    public void Checked(CatalogGiver giver, double until = double.PositiveInfinity) => _checkedUntil[giver] = until;
    public bool CanVisit(CatalogGiver giver, double now) => _checkedUntil.GetValueOrDefault(giver) <= now;

    public CatalogGiver? Next(IEnumerable<CatalogVisit> visits, uint? zone, int level, int journalCount, double now,
        CatalogGiver? current = null, Func<CatalogGiver, bool>? canApproach = null)
    {
        if (journalCount >= 25) return null;
        var ordered = visits.Where(v => (zone.HasValue ? v.Zone == zone : v.Distance <= 1500) &&
                v.RequiredLevel <= level && v.MinimumLevel <= level && CanVisit(v.Giver, now))
            .OrderByDescending(v => v.Giver == current)
            .ThenBy(v => v.Distance <= CatalogQuestSelection.LocalRange ? v.PickupOrder : int.MaxValue)
            .ThenBy(v => v.Distance)
            .Select(v => v.Giver);
        if (canApproach == null) return ordered.Select(giver => (CatalogGiver?)giver).FirstOrDefault();
        foreach (var giver in ordered.Distinct().Take(ApproachChecks))
        {
            if (giver == current || canApproach(giver)) return giver;
            Checked(giver, now + 600);
        }
        return null;
    }
}

internal static class CatalogQuestSelection
{
    public const double LocalRange = 65;

    public static CatalogQuestCandidate? TryExperienceBeforeGiver(int level, IEnumerable<CatalogQuestCandidate> candidates, bool localOffer, Func<bool> tryExperience)
    {
        var quests = candidates.ToArray();
        if (localOffer || Choose(level, quests) != null) return null;
        var deferred = quests.Where(q => !q.Ready && q.CanWork && q.WorkOrder != int.MaxValue &&
                level >= q.MinimumLevel && q.QuestLevel > Math.Max(2, level))
            .OrderBy(q => q.WorkOrder).ThenBy(q => q.Id).Select(q => (CatalogQuestCandidate?)q).FirstOrDefault();
        return deferred.HasValue && tryExperience() ? deferred : null;
    }

    public static uint NextZone(uint map, uint zone, int level) => (map, zone, level) switch
    {
        (1, 215 or 1638, >= 12) => 17,
        (1, 17, >= 25) => 400,
        _ => 0
    };

    public static uint? Choose(int level, IEnumerable<CatalogQuestCandidate> candidates, bool localOffer = false) =>
        candidates.Where(quest => quest.Ready || quest.CanWork && level >= quest.MinimumLevel && EasyContent.QuestAllowed(level, quest.QuestLevel))
            .Where(quest => !localOffer || quest.Ready && quest.Distance <= LocalRange)
            .OrderByDescending(quest => quest.Ready)
            .ThenBy(quest => quest.Ready ? 0 : Math.Max(0, quest.QuestLevel - Math.Max(2, level - 3)))
            .ThenBy(quest => quest.Ready ? 0 : quest.WorkOrder)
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

    public static bool CanEstimate(double distance, int playerLevel, int creatureLevel, bool elite, bool stealthed) =>
        distance <= 80 && playerLevel > 0 && creatureLevel > 0 && creatureLevel - playerLevel <= 5 && !elite && !stealthed;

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

    public (double Radius, string Source) ForTrack(ThreatTrack mob, uint map, int playerLevel, double unknownRadius)
    {
        if (Radius(map, mob.Entry, mob.Level - playerLevel) is { } measured) return (measured, "measured");
        if (mob.EstimatedAggroRange is >= 5 and <= 45) return (mob.EstimatedAggroRange.Value + margin, "CopilotBuddy");
        return (unknownRadius, "unknown");
    }
}

internal record ThreatTrack(ulong Guid, uint Entry, int Level, Vector2 Position, Vector2? Velocity, double? EstimatedAggroRange = null);
internal record TravelPoint(Vector2 Position, double Seconds);
internal readonly record struct BodyRay(Vector3 Start, Vector3 End);

internal static class TravelStep
{
    public static bool IsCapital(uint zone) =>
        zone is 1497 or 1519 or 1537 or 1637 or 1638 or 1657 or 3487 or 3557 or 3703 or 4395;

    public static bool CanJumpInZone(uint zone) => zone != 0 && !IsCapital(zone);

    private static float Clearance(Vector2 point, IReadOnlyList<Vector2> threats) =>
        threats.Min(threat => Vector2.Distance(point, threat));

    public static bool GainsDistance(Vector2 start, Vector2 step, IReadOnlyList<Vector2> threats) =>
        threats.Count > 0 && Clearance(step, threats) >= Clearance(start, threats) + .5f;

    public static Vector3? PlanEscape(Vector3 start, Vector3 threat, Func<Vector3, Vector3?> verify,
        IReadOnlyList<Vector2>? pursuers = null)
    {
        var away = new Vector2(start.X - threat.X, start.Y - threat.Y);
        float distance = away.Length();
        if (distance < .1f) return null;
        away /= distance;
        var candidates = new[] { 0f, .65f, -.65f, 1.05f, -1.05f }
            .Select(angle => start + new Vector3(Vector2.Transform(away, Matrix3x2.CreateRotation(angle)) * 8, 0));
        if (pursuers is { Count: > 1 })
            candidates = candidates.OrderByDescending(point => Clearance(new(point.X, point.Y), pursuers));
        foreach (var candidate in candidates)
        {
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

    public bool CanHunt(ulong guid, double now, int playerLevel, int playerHealth, int enemyLevel, int enemyHealth,
        HardcoreMode mode = HardcoreMode.Questing) =>
        PullPolicy.AllowsTarget(mode, playerLevel, playerHealth, enemyLevel, enemyHealth) && !Contains(guid, now);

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
            double radius = book.ForTrack(mob, map, level, unknownRadius).Radius;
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
    public static bool CanSpendOnDamage(int mana, int damageCost, int healReserve, bool melee) =>
        mana - damageCost >= (melee ? healReserve : 0);

    public static bool UseDamageOverTime(double enemyHealth, double mana) => enemyHealth > 45 && mana >= 35;

    public static bool UseStarfire(bool engaged, double distance, double mana, bool freshTarget = true) =>
        mana >= 35 && distance >= 13 && (engaged || freshTarget);
}

internal static class SoloFeralRotation
{
    public const int BearForm = 5487, CatForm = 768;

    public static int Form(int level, bool bear, bool cat)
    {
        if (level >= 20 && cat) return CatForm;
        return level >= 10 && bear ? BearForm : 0;
    }

    public static bool CanShift(double health, int mana, int formCost, int healCost) =>
        health >= 80 && mana >= formCost + healCost;

    public static IEnumerable<int> CatSkills(int comboPoints, double enemyHealth,
        bool canBleed, bool hasRake, bool hasRip)
    {
        if (comboPoints >= 4)
        {
            if (canBleed && !hasRip && enemyHealth >= 50) yield return 1079; // Rip
            yield return 22568; // Ferocious Bite
        }
        if (comboPoints < 5 && canBleed && !hasRake && enemyHealth >= 35) yield return 1822; // Rake
        yield return 33876; // Mangle (Cat)
        yield return 1082; // Claw
    }
}

internal static class CastReadiness
{
    public static double AcknowledgementSeconds(double latencyMs) => Math.Clamp(.04 + latencyMs / 1000, .1, .4);

    public static bool CanBegin(double castMilliseconds, bool moving, bool falling, bool clickWalking) =>
        castMilliseconds <= 0 || !(moving || falling || clickWalking);
}

internal static class CombatCastWindow
{
    public static bool CanComplete(double health, double lossPerSecond, double castMs, double latencyMs, double reserve = 45) =>
        castMs <= 0 || health - Math.Max(0, lossPerSecond) * ((castMs + 2 * latencyMs) / 1000 + .25) > reserve;
}

internal static class EasyContent
{
    // Starter quests begin at level two, and there are no mobs below level one.
    public static bool QuestAllowed(int playerLevel, int questLevel) =>
        playerLevel > 0 && questLevel > 0 && questLevel <= Math.Max(2, playerLevel);
}

internal static class PullPolicy
{
    public static bool AllowsTarget(HardcoreMode mode, int playerLevel, int playerHealth, int enemyLevel, int enemyHealth) =>
        playerLevel > 0 && enemyLevel > 0 && enemyLevel <= playerLevel &&
        playerHealth > 0 && enemyHealth > 0 &&
        (mode == HardcoreMode.PlayerbotsQuesting || enemyHealth * 10L <= playerHealth * 9L);

    public static bool RequiresRetreatStep(HardcoreMode mode) => mode != HardcoreMode.PlayerbotsQuesting;

    public static bool AllowsCastingPosition(HardcoreMode mode, bool patrolThreat, Func<bool> hasRetreatStep) =>
        !patrolThreat && (!RequiresRetreatStep(mode) || hasRetreatStep());
}

internal static class ExperienceTarget
{
    public static bool Eligible(int playerLevel, int playerHealth, int enemyLevel, int enemyHealth,
        HardcoreMode mode = HardcoreMode.Questing)
    {
        int greyLevel = playerLevel switch
        {
            <= 5 => 0,
            <= 39 => playerLevel - 5 - playerLevel / 10,
            <= 59 => playerLevel - 1 - playerLevel / 5,
            _ => playerLevel - 9
        };
        return enemyLevel > greyLevel && PullPolicy.AllowsTarget(mode, playerLevel, playerHealth, enemyLevel, enemyHealth);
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

internal enum CombatAction { YieldToQuest, RepositionOrReselect, AwaitContact, Attack, Heal, Root, Finish, Retreat, Stop, Recover, Defend }
internal enum HardcoreMode { Questing, NeutralExperience, PlayerbotsQuesting }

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
    bool RootsKnown = true, bool CanHeal = false, bool ExpectedContact = false,
    double HealthLossPerSecond = 0, double HealCastMs = 0, double LatencyMs = 0, double? NearestEnemyYards = null, bool ExitVerified = false);
internal record FightDecision(CombatAction Action, ulong? Target, string Reason);

// Seconds are null when fewer than 1.5 s of samples show a measurable change.
internal readonly record struct FightOutlook(double? SecondsToKill, double? SecondsToDanger)
{
    public const double DangerHealth = 35;
    public bool Losing => SecondsToDanger is { } danger && (SecondsToKill is not { } kill || danger < kill);

    public static FightOutlook Estimate(double health, double healthLossPerSecond, double enemyHealth, double enemyLossPerSecond) =>
        new(enemyLossPerSecond >= .5 ? enemyHealth / enemyLossPerSecond : null,
            healthLossPerSecond >= .5 ? Math.Max(0, health - DangerHealth) / healthLossPerSecond : null);

    public override string ToString() =>
        $"kill {(SecondsToKill is { } kill ? $"{kill:0.0}s" : "unknown")}, danger {(SecondsToDanger is { } danger ? $"{danger:0.0}s" : "unknown")}";
}

// Percent per second over the last six seconds; null until 1.5 s of samples exist.
internal sealed class DeclineRate
{
    private readonly Queue<(double Time, double Value)> _samples = new();

    public void Clear() => _samples.Clear();

    public double? Add(double now, double value)
    {
        if (_samples.TryPeek(out var newest) && now < newest.Time) _samples.Clear();
        _samples.Enqueue((now, value));
        while (_samples.Count > 1 && now - _samples.Peek().Time > 6) _samples.Dequeue();
        var first = _samples.Peek();
        return now - first.Time >= 1.5 ? Math.Max(0, (first.Value - value) / (now - first.Time)) : null;
    }
}

// Hold a retreat while there is measurable separation, or while the pursuer is already at a distance.
internal sealed class RetreatProgress
{
    public const double TrialSeconds = 3;
    private const double ProgressYards = 2, SeparatedYards = 12;
    private double? _startedAt;
    private double? _progressDistance;
    private double _lastProgressAt;
    private double _closestSinceProgress;
    private bool _recoveredGap;
    public bool Futile { get; private set; }

    public void Clear()
    {
        _startedAt = _progressDistance = null;
        Futile = false;
    }

    public bool Stalled(double now, double? nearest, bool allowRecoveryWindow)
    {
        if (nearest is not { } gap)
        {
            _startedAt = _progressDistance = null;
            return false;
        }
        _startedAt ??= now;
        if (_progressDistance is not { } previous || gap >= previous + ProgressYards || gap > SeparatedYards)
        {
            _progressDistance = gap;
            _lastProgressAt = now;
            _closestSinceProgress = gap;
            _recoveredGap = false;
        }
        if (allowRecoveryWindow && !_recoveredGap && gap >= _progressDistance &&
            gap - _closestSinceProgress >= ProgressYards)
        {
            _lastProgressAt = now;
            _recoveredGap = true;
        }
        _closestSinceProgress = Math.Min(_closestSinceProgress, gap);
        if (now - _lastProgressAt < TrialSeconds) return false;
        _progressDistance = null;
        Futile = true;
        return true;
    }

    public bool TrialElapsed(double now) => _startedAt is { } start && now - start >= TrialSeconds;

    public void Observe(double? nearest)
    {
        if (Futile && nearest is > SeparatedYards) Futile = false;
    }
}

internal sealed class FightPolicy(int stopLevel = 30)
{
    private ulong? _kill;
    private ulong? _control;
    private ulong? _finishTarget;
    private double _finishUntil;
    private double? _contactSince;
    private string? _retreatReason;
    private bool _dead;
    private readonly RetreatProgress _retreat = new();
    private readonly DeclineRate _health = new(), _enemyHealth = new();
    private ulong? _rated;
    public FightOutlook Outlook { get; private set; }

    public FightDecision Decide(FightFrame frame) => Decide(frame, stopLevel);

    public FightDecision Decide(FightFrame frame, int levelLimit)
    {
        bool busy = frame.InCombat || frame.Engaged.Count != 0;
        if (!frame.Alive) _dead = true;
        if (_dead) return new(CombatAction.Stop, null, "death: no release or restart");
        if (frame.Level >= levelLimit)
            return busy ? Retreat("level cap; leave combat") : new(CombatAction.Stop, null, "level cap reached");
        if (!busy)
        {
            _retreatReason = null;
            _retreat.Clear();
            _health.Clear();
            _enemyHealth.Clear();
            _rated = null;
            Outlook = default;
            _kill = _control = _finishTarget = null;
            _contactSince = null;
            if (frame.Health < 90 || frame.Mana < 65) return new(CombatAction.Recover, null, "recover before moving/pulling");
            if (frame.Candidate is not { } candidate) return new(CombatAction.YieldToQuest, null, "quest task");
            if (!frame.PullClear) return new(CombatAction.RepositionOrReselect, candidate, "pull not cleared");
            _kill = candidate;
            return new(CombatAction.Attack, _kill, "isolated single pull");
        }
        UpdateOutlook(frame);
        _retreat.Observe(frame.NearestEnemyYards);
        if (_retreatReason != null)
        {
            bool canRecoverGap = frame.Health > 80 && frame.Engaged is [{ Unsafe: false, MeleeRange: false }];
            if (!_retreat.Stalled(frame.Now, frame.NearestEnemyYards, canRecoverGap))
                return ContinueRetreat(frame, _retreatReason);
            var abandoned = _retreatReason;
            _retreatReason = null;
            if (frame.Engaged is [{ Unsafe: false } enemy])
                return FightSingle(frame, enemy, $"retreat did not gain distance ({abandoned}); fighting the single enemy");
            return new(CombatAction.Defend, null, $"retreat did not gain distance ({abandoned}); defending in place");
        }
        if (frame.Engaged.Count == 0)
        {
            _contactSince ??= frame.Now;
            if (frame.ExpectedContact && frame.Health >= 80 && frame.Now - _contactSince.Value < .9)
                return new(CombatAction.AwaitContact, null, "waiting for the expected enemy after the opening cast");
            return new(CombatAction.Retreat, null, "combat flag without a confirmed enemy");
        }
        _contactSince = null;
        if (frame.Engaged.Count > 2) return Retreat($"unexpected enemy count ({frame.Engaged.Count})");
        if (frame.Engaged.Any(e => e.Unsafe)) return Retreat("unsafe enemy in combat");
        if (frame.Engaged.Count == 1) return FightSingle(frame, frame.Engaged[0]);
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

    private FightDecision ContinueRetreat(FightFrame frame, string reason)
    {
        if (_retreat.TrialElapsed(frame.Now) && frame.CanHeal && frame.Engaged is [{ Unsafe: false, MeleeRange: true } enemy] &&
            Outlook.SecondsToDanger is { } danger &&
            danger <= RetreatProgress.TrialSeconds + (frame.HealCastMs + 2 * frame.LatencyMs) / 1000)
            return new(CombatAction.Heal, enemy.Guid, "pursuer still in melee; heal before continuing retreat");
        return new(CombatAction.Retreat, null, reason);
    }

    private void UpdateOutlook(FightFrame frame)
    {
        var focus = frame.Engaged.FirstOrDefault(enemy => enemy.Guid == _kill) ?? frame.Engaged.FirstOrDefault();
        if (focus?.Guid != _rated) { _enemyHealth.Clear(); _rated = focus?.Guid; }
        double? own = _health.Add(frame.Now, frame.Health);
        double? enemy = focus == null ? null : _enemyHealth.Add(frame.Now, focus.Health);
        Outlook = FightOutlook.Estimate(frame.Health, Math.Max(own ?? 0, frame.HealthLossPerSecond),
            focus?.Health ?? 0, enemy ?? 0);
    }

    private FightDecision FightSingle(FightFrame frame, Threat enemy, string reason = "continue single combat")
    {
        _kill = enemy.Guid;
        _control = _finishTarget = null;
        // Budget one more global cooldown and the heal itself before committing to damage.
        if (frame.CanHeal && !CombatCastWindow.CanComplete(frame.Health, frame.HealthLossPerSecond,
                1500 + frame.HealCastMs, frame.LatencyMs, reserve: 65))
            return new(CombatAction.Heal, enemy.Guid, $"self-heal before another attack; {reason}");
        // The sustained rate catches bursts that the two-second window misses between swings.
        if (frame.CanHeal && frame.Health <= 80 && Outlook.Losing)
            return new(CombatAction.Heal, enemy.Guid, $"self-heal: losing the damage race ({Outlook}); {reason}");
        if (!frame.CanHeal && frame.ExitVerified && !_retreat.Futile && frame.Health <= FightOutlook.DangerHealth && Outlook.Losing)
            return Retreat($"critical health without a usable heal ({Outlook}); verified escape step");
        return new(CombatAction.Attack, enemy.Guid, reason);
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
        if (_retreat.Futile)
            return new(CombatAction.Defend, null, $"{reason}; the last retreat did not gain distance, defending in place");
        _retreatReason = reason;
        return new(CombatAction.Retreat, null, reason);
    }
}
