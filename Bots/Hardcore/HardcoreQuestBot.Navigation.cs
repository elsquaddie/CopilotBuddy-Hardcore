using System.IO;
using System.Numerics;
using Styx.Helpers;
using Styx.Logic.AreaManagement;
using Styx.Logic.Pathing;
using Styx.WoWInternals;

namespace Bots.Hardcore;

public sealed partial class HardcoreQuestBot
{
    private sealed record VerifiedDetour(DetourOption Option, WoWPoint Point);
    private sealed record PendingDetour(DetourRequest Request, VerifiedDetour[] Candidates, WoWPoint Origin);

    private readonly TravelProgress _travelProgress = new();
    private WoWPoint? _travelGoal, _travelDetour;
    private double _recoveryDistance;
    private int _recoveryAttempts;
    private PendingDetour? _pendingDetour;
    private DetourExchange? _detourExchange;
    private GrindArea? _hotspotArea;
    private readonly Dictionary<WoWPoint, double> _hotspotBackoff = new();

    private void ResetTravel()
    {
        _travelGoal = _travelDetour = null;
        _pendingDetour = null;
        _recoveryAttempts = 0;
        _travelProgress.Reset();
    }

    private bool RecoverTravel(WoWPoint goal, out string? exhausted)
    {
        exhausted = null;
        var start = _scene.Me.Location;
        if (_travelGoal is not { } tracked || tracked.Distance(goal) > 2)
        {
            ResetTravel();
            _travelGoal = goal;
            _recoveryDistance = start.Distance2D(goal);
        }
        if (_recoveryDistance - start.Distance2D(goal) >= 6)
        {
            _recoveryAttempts = 0;
            _recoveryDistance = start.Distance2D(goal);
        }
        if (_travelDetour is { } detour && start.Distance(detour) < 1.2)
        {
            _travelDetour = null;
            _travelProgress.Reset();
        }

        if (_pendingDetour is { } pending)
        {
            if (start.Distance(pending.Origin) >= 1)
            {
                _pendingDetour = null;
                _travelProgress.Reset();
                return false;
            }
            var position = HardcoreTelemetry.XY(start);
            if (!Clear([new(position, 0), new(position, 1)], NoTarget))
            {
                _pendingDetour = null;
                exhausted = "aggro threatened the waiting position before a detour";
                return true;
            }

            var now = DateTimeOffset.UtcNow;
            var choice = _detourExchange?.Read(pending.Request, now);
            if (choice == null && now < pending.Request.ExpiresAt) return true;
            _pendingDetour = null;
            BeginVerifiedDetour(pending.Candidates, choice);
            return true;
        }

        if (!_travelProgress.Stalled(new(start.X, start.Y, start.Z), _scene.Now)) return false;
        if (_recoveryAttempts >= 2)
        {
            exhausted = "no movement progress after two verified detour attempts";
            return true;
        }

        var candidates = FindLocalDetours(start, goal);
        _recoveryAttempts++;
        if (candidates.Length == 0)
        {
            exhausted = "no movement progress and no verified local detour";
            return true;
        }

        if (_detourExchange != null && candidates.Length > 1)
        {
            var request = new DetourRequest(Guid.NewGuid(), DateTimeOffset.UtcNow.AddSeconds(4),
                candidates.Select(candidate => candidate.Option).ToArray());
            if (_detourExchange.Publish(request))
            {
                WoWMovement.MoveStop();
                _pendingDetour = new(request, candidates, start);
                Status("no movement progress; waiting briefly for a Decisions detour choice");
                return true;
            }
        }

        BeginVerifiedDetour(candidates, null);
        return true;
    }

    internal MoveResult RequestHotspotMove(GrindArea area, WoWPoint destination)
    {
        if (!ReferenceEquals(_hotspotArea, area))
        {
            _hotspotBackoff.Clear();
            _hotspotArea = area;
        }
        return RequestMove(destination, Navigator.PathPrecision, area);
    }

    private bool TryAlternateHotspot(GrindArea area, WoWPoint blocked, string reason)
    {
        double now = _scene.Now;
        _hotspotBackoff[blocked] = now + 30;
        var start = _scene.Me.Location;
        var alternatives = area.CircledHotspots.Where(hotspot => HardcoreTelemetry.Valid(hotspot.Position) &&
                hotspot.Position.Distance(start) > 4 && _hotspotBackoff.GetValueOrDefault(hotspot.Position) <= now)
            .OrderBy(hotspot => hotspot.Position.DistanceSqr(start)).Take(5).ToArray();
        foreach (var alternative in alternatives)
        {
            if (!StepTo(alternative.Position, NoTarget, trace: false, allowJump: false))
            {
                _hotspotBackoff[alternative.Position] = now + 30;
                continue;
            }
            area.SelectHotspot(alternative);
            ResetTravel();
            _blockedSince = 0;
            Status($"switching to quest hotspot {alternative.Position}: {reason}");
            return true;
        }
        return false;
    }

    private VerifiedDetour[] FindLocalDetours(WoWPoint start, WoWPoint goal)
    {
        var direction = HardcoreTelemetry.XY(goal) - HardcoreTelemetry.XY(start);
        if (direction.LengthSquared() < 1) return [];
        direction = Vector2.Normalize(direction);
        var lateral = new Vector2(-direction.Y, direction.X);
        var candidates = new List<VerifiedDetour>(2);
        foreach (int side in new[] { -1, 1 })
        {
            var offset = direction * 2 + lateral * (side * 6);
            var destination = new WoWPoint(start.X + offset.X, start.Y + offset.Y, start.Z);
            if (!TryStep(destination, NoTarget, out var step)) continue;
            var displacement = HardcoreTelemetry.XY(step) - HardcoreTelemetry.XY(start);
            if (Vector2.Dot(displacement, lateral) * side < 2) continue;
            var option = new DetourOption(side == 1 ? "left" : "right",
                Math.Round(displacement.Length(), 1), Math.Round(Vector2.Dot(displacement, direction), 1));
            candidates.Add(new(option, step));
        }
        return candidates.OrderByDescending(candidate => candidate.Option.ForwardYards).ToArray();
    }

    private void BeginVerifiedDetour(VerifiedDetour[] candidates, string? preferred)
    {
        foreach (var candidate in candidates.OrderByDescending(candidate => candidate.Option.Choice == preferred))
        {
            if (!StepTo(candidate.Point, NoTarget, trace: true)) continue;
            _travelDetour = candidate.Point;
            _travelProgress.Reset();
            _blockedSince = 0;
            Status($"local detour selected: {candidate.Option.Choice} ({(candidate.Option.Choice == preferred ? "Decisions" : "local fallback")})");
            return;
        }
        Wait("detour recheck failed: " + _movementBlock);
    }
}
