using System.Numerics;
using System.Text.Json;
using Styx.Helpers;
using Styx.Logic.Pathing;
using Styx.WoWInternals;
using Styx.WoWInternals.World;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private sealed record JumpTrial(WoWPoint Origin, double Started, float MaxZ, bool Airborne);
    private sealed record SlopeTrial(WoWPoint Origin, WoWPoint Step, double Started);
    private JumpTrial? _jumpTrial;
    private SlopeTrial? _slopeTrial;
    private double _nextSlopeTrial;
    private (WoWPoint From, WoWPoint To, double Until, bool Clear)? _lastBodyCheck;

    private WoWPoint? GroundedMeshAnchor(WoWPoint start)
    {
        if (ObjectManager.Executor == null) return null;
        var anchor = Navigator.FindNearestPoint(start);
        if (!HardcoreTelemetry.Valid(anchor) ||
            !TravelStep.IsLocalMeshAnchor(new(start.X, start.Y, start.Z), new(anchor.X, anchor.Y, anchor.Z))) return null;
        var samples = new[] { start, start + (anchor - start) * .5f, anchor };
        var rays = samples.Select(point => new WorldLine(point.Add(0, 0, .5f), point.Add(0, 0, -.5f))).ToArray();
        GameWorld.MassTraceLine(rays, GameWorld.CGWorldFrameHitFlags.HitTestGround |
            GameWorld.CGWorldFrameHitFlags.HitTestWMO, out var hits, out var ground);
        if (hits.Length != samples.Length || ground.Length != samples.Length) return null;
        for (int i = 0; i < samples.Length; i++)
            if (!hits[i] || !HardcoreTelemetry.Valid(ground[i]) || Math.Abs(ground[i].Z - samples[i].Z) > .3) return null;
        return anchor;
    }

    private bool BodyClearance(WoWPoint start, WoWPoint next)
    {
        if (_lastBodyCheck is { } recent && recent.From == start && recent.To == next && _scene.Now < recent.Until)
            return recent.Clear;
        var me = _scene.Me;
        if (ObjectManager.Executor == null || me.BoundingRadius <= 0 || me.BoundingHeight <= 0) return false;
        var rays = TravelStep.BodyRays(new(start.X, start.Y, start.Z), new(next.X, next.Y, next.Z),
                Math.Clamp(me.BoundingRadius, .18f, 1.5f), Math.Clamp(me.BoundingHeight, .8f, 5f))
            .Select(ray => new WorldLine(new(ray.Start.X, ray.Start.Y, ray.Start.Z), new(ray.End.X, ray.End.Y, ray.End.Z))).ToArray();
        if (rays.Length == 0) return false;
        var flags = Enumerable.Repeat(GameWorld.CGWorldFrameHitFlags.HitTestGround |
            GameWorld.CGWorldFrameHitFlags.HitTestWMO | GameWorld.CGWorldFrameHitFlags.HitTestBoundingModels, rays.Length).ToArray();
        GameWorld.MassTraceLine(rays, flags, out var hits, out _);
        bool clear = hits.Length == rays.Length && !hits.Any(hit => hit);
        _lastBodyCheck = (start, next, _scene.Now + .2, clear);
        return clear;
    }

    private void ObserveJumpLanding()
    {
        if (_jumpTrial is not { } trial) return;
        var me = _scene.Me;
        var location = me.Location;
        if (_scene.Busy || me.IsSwimming || _scene.Now - trial.Started > 2 || location.Distance2D(trial.Origin) > 12)
        {
            _jumpTrial = null;
            return;
        }
        if (me.IsFalling)
        {
            _jumpTrial = trial with { MaxZ = Math.Max(trial.MaxZ, location.Z), Airborne = true };
            return;
        }
        if (!trial.Airborne) return;
        _jumpTrial = null;
        float rise = trial.MaxZ - trial.Origin.Z;
        float travel = trial.Origin.Distance2D(location);
        if (rise is < .3f or > 3 || travel is < 1.5f or > 9 || Math.Abs(location.Z - trial.Origin.Z) > .5f) return;
        _characterHistory = _characterHistory.WithJump(rise, travel);
        SaveCharacterHistory();
    }

    private void WatchSlopeStep(WoWPoint step)
    {
        var me = _scene.Me;
        var start = me.Location;
        if (_travelGoal == null || _slopeTrial != null || _scene.Now < _nextSlopeTrial || _scene.Busy ||
            me.IsFalling || me.IsSwimming || start.Distance2D(step) < 2 || Math.Abs(step.Z - start.Z) < .25f) return;
        _slopeTrial = new(start, step, _scene.Now);
        _nextSlopeTrial = _scene.Now + 4;
    }

    private void ObserveSlopeStep()
    {
        if (_slopeTrial is not { } trial) return;
        var me = _scene.Me;
        if (_scene.Busy || me.IsFalling || me.IsSwimming || me.IsCasting)
        {
            _slopeTrial = null;
            return;
        }
        var here = me.Location;
        var intended = Vector2.Normalize(HardcoreTelemetry.XY(trial.Step) - HardcoreTelemetry.XY(trial.Origin));
        var actual = HardcoreTelemetry.XY(here) - HardcoreTelemetry.XY(trial.Origin);
        double forward = Vector2.Dot(intended, actual);
        double elapsed = _scene.Now - trial.Started;
        bool advanced = forward >= 1.5 && forward >= actual.Length() * .85;
        if (!advanced && elapsed < 3) return;
        _slopeTrial = null;
        if (!advanced && actual.LengthSquared() >= .25f) return;

        var origin = new Vector3(trial.Origin.X, trial.Origin.Y, trial.Origin.Z);
        Logging.WriteDebug("[HardcoreSlope] " + JsonSerializer.Serialize(new
        {
            map = me.MapId, zone = me.ZoneId, origin = Describe(trial.Origin), step = Describe(trial.Step),
            observed = Describe(here), horizontal = Math.Round(actual.Length(), 2), rise = Math.Round(here.Z - trial.Origin.Z, 2),
            headingDegrees = Math.Round(Math.Atan2(intended.Y, intended.X) * 180 / Math.PI, 1),
            plannedDegrees = Math.Round(TravelStep.SlopeDegrees(origin, new(trial.Step.X, trial.Step.Y, trial.Step.Z)), 1),
            actualDegrees = advanced ? Math.Round(TravelStep.SlopeDegrees(origin, new(here.X, here.Y, here.Z)), 1) : (double?)null,
            elapsed = Math.Round(elapsed, 2), result = advanced ? "advanced" : "no_displacement"
        }));
    }

    private void JumpFrom(WoWPoint origin)
    {
        _jumpTrial = new(origin, _scene.Now, origin.Z, false);
        _nextTravelJump = _scene.Now + 45;
        WoWMovement.Jump();
    }

    private bool TryMeasuredObstacleJump(WoWPoint step)
    {
        var me = _scene.Me;
        float rise = _characterHistory.VerifiedJumpRise * .72f;
        var start = me.Location;
        double distance = start.Distance2D(step);
        if (!_options.EnableTravelJumps || _scene.Busy || me.IsCasting || me.IsFalling || !me.IsMoving || !me.IsOutdoors ||
            !TravelStep.CanJumpInZone(me.ZoneId) || _scene.Now < _nextTravelJump || _characterHistory.JumpSamples < 2 ||
            rise is < .35f or > 1.4f || distance is < 1.5 or > 3 || distance > _characterHistory.VerifiedJumpDistance * .8 ||
            Math.Abs(step.Z - start.Z) > .35f) return false;
        var midpoint = start + (step - start) * .5f;
        midpoint.Z += rise;
        if (!BodyClearance(start, midpoint) || !BodyClearance(midpoint, step) || !MoveVerifiedStep(step, allowJump: false)) return false;
        JumpFrom(start);
        Status("crossing a short obstacle within measured jump clearance");
        return true;
    }
}
