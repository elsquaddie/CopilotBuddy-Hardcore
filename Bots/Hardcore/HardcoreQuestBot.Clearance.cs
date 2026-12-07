using System.Numerics;
using Styx.Logic.Pathing;
using Styx.WoWInternals;
using Styx.WoWInternals.World;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private sealed record JumpTrial(WoWPoint Origin, double Started, float MaxZ, bool Airborne);
    private JumpTrial? _jumpTrial;
    private (WoWPoint From, WoWPoint To, double Until, bool Clear)? _lastBodyCheck;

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
