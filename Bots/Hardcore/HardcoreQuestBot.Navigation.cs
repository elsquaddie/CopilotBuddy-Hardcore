using System.IO;
using System.Numerics;
using System.Text.Json;
using Styx.Helpers;
using Styx.Logic.AreaManagement;
using Styx.Logic.Pathing;
using Styx.Logic.POI;
using Styx.WoWInternals;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private sealed record VerifiedDetour(DetourOption Option, WoWPoint Destination);
    private sealed record PendingDetour(DetourRequest Request, VerifiedDetour[] Candidates, WoWPoint Origin);

    private readonly TravelProgress _travelProgress = new();
    private WoWPoint? _travelGoal, _travelDetour;
    private double _recoveryDistance;
    private int _recoveryAttempts;
    private string? _lastDetourSide;
    private bool _travelBacktracked;
    private (WoWPoint Goal, double Until)? _questRouteRetry;
    private double _nextRouteReport;
    private PendingDetour? _pendingDetour;
    private DetourExchange? _detourExchange;
    private GrindArea? _hotspotArea;
    private readonly Dictionary<WoWPoint, double> _hotspotBackoff = new();

    private void ResetTravel()
    {
        _travelGoal = _travelDetour = null;
        _pendingDetour = null;
        _recoveryAttempts = 0;
        _lastDetourSide = null;
        _travelBacktracked = false;
        _travelProgress.Reset();
    }

    private bool RecoverTravel(WoWPoint goal, out string? exhausted, bool blockedStep = false)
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
            _lastDetourSide = null;
            _travelBacktracked = false;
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

        if (!blockedStep && !_travelProgress.Stalled(new(start.X, start.Y, start.Z), _scene.Now)) return false;
        bool contourFirst = false;
        if (BotPoi.Current.Type is PoiType.QuestPickUp or PoiType.QuestTurnIn)
        {
            contourFirst = TryApplyDecisionsRecovery("probe_contour_route", goal);
            if (contourFirst || TryApplyDecisionsRecovery("probe_shallow_route", goal))
            {
                _recoveryAttempts = 0;
                _lastDetourSide = null;
                _travelDetour = null;
                if (!contourFirst && StepTo(goal, NoTarget, trace: true, allowJump: false))
                {
                    _travelProgress.Reset();
                    _blockedSince = 0;
                    return true;
                }
            }
        }
        if (_recoveryAttempts >= 2)
        {
            exhausted = "no movement progress after two verified detour attempts";
            return true;
        }

        var candidates = FindLocalDetours(start, goal, contourFirst);
        _recoveryAttempts++;
        if (candidates.Length == 0)
        {
            exhausted = blockedStep ? $"{_movementBlock}; no verified local detour" : "no movement progress and no verified local detour";
            return true;
        }

        var here = HardcoreTelemetry.XY(start);
        if (_detourExchange != null && candidates.Length > 1 && Clear([new(here, 0), new(here, 1.5)], NoTarget))
        {
            var me = _scene.Me;
            var context = new TravelContext(me.MapId, me.ZoneId, Describe(start), Describe(goal), Math.Round(start.Distance2D(goal), 1),
                _capitalVendor != 0 || _bagVendor != null ? "Sell" :
                    ExperienceOnly && _experienceGoal == goal ? "NeutralExperience" : BotPoi.Current.Type.ToString(),
                blockedStep ? _movementBlockKind : "no_displacement",
                blockedStep ? _movementBlockEntry : 0, _recoveryAttempts);
            var request = new DetourRequest(Guid.NewGuid(), DateTimeOffset.UtcNow.AddSeconds(3.5),
                candidates.Select(candidate => candidate.Option).ToArray(), context);
            if (_detourExchange.Publish(request))
            {
                WoWMovement.MoveStop();
                _pendingDetour = new(request, candidates, start);
                Status($"no movement progress ({context.Blocker}); waiting briefly for a Decisions detour choice");
                return true;
            }
        }

        BeginVerifiedDetour(candidates, null);
        return true;
    }

    private static TravelLocation Describe(WoWPoint point) => new(Math.Round(point.X, 1), Math.Round(point.Y, 1), Math.Round(point.Z, 1));

    private void ReportQuestRouteBlock(WoWPoint goal, string reason)
    {
        if (BotPoi.Current.Type is not (PoiType.QuestPickUp or PoiType.QuestTurnIn) || _scene.Now < _nextRouteReport)
            return;
        var me = _scene.Me;
        _nextRouteReport = _scene.Now + 8;
        Logging.WriteDebug("[HardcoreRoute] " + JsonSerializer.Serialize(new
        {
            map = me.MapId, zone = me.ZoneId, level = me.Level, origin = Describe(me.Location), goal = Describe(goal),
            goalYards = Math.Round(me.Location.Distance(goal), 1), task = BotPoi.Current.Type.ToString(),
            blocker = reason.StartsWith("no movement progress", StringComparison.Ordinal) ? "no_displacement" : _movementBlockKind
        }));
    }

    private bool TryBacktrack(string reason)
    {
        if (_travelBacktracked) return false;
        _travelBacktracked = true;
        var start = _scene.Me.Location;
        foreach (var point in _breadcrumbs.AsEnumerable().Reverse().Where(point => point.Distance(start) is >= 5 and <= 18).Take(4))
        {
            if (!StepTo(point, NoTarget, allowJump: false)) continue;
            _travelDetour = point;
            _lastDetourSide = null;
            _recoveryAttempts = 0;
            _travelProgress.Reset();
            _blockedSince = 0;
            Status($"backtracking on a verified step to replan the quest route: {reason}");
            return true;
        }
        return false;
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

    private VerifiedDetour[] FindLocalDetours(WoWPoint start, WoWPoint goal, bool contourFirst)
    {
        var direction = HardcoreTelemetry.XY(goal) - HardcoreTelemetry.XY(start);
        if (direction.LengthSquared() < 1) return [];
        direction = Vector2.Normalize(direction);
        var lateral = new Vector2(-direction.Y, direction.X);
        var candidates = new List<VerifiedDetour>(2);
        foreach (int side in new[] { -1, 1 })
        {
            string choice = side == 1 ? "left" : "right";
            if (choice == _lastDetourSide) continue;
            foreach (var offset in TravelStep.DetourProbes(direction, side, contourFirst))
            {
                var probe = start.Add(offset.X, offset.Y, 0);
                var destination = Navigator.FindNearestPoint(probe);
                if (!HardcoreTelemetry.Valid(destination) || probe.Distance2D(destination) > 1.5 ||
                    Math.Abs(destination.Z - start.Z) > 3 || !TryStep(destination, NoTarget, out var step)) continue;
                var displacement = HardcoreTelemetry.XY(step) - HardcoreTelemetry.XY(start);
                if (Vector2.Dot(displacement, lateral) * side < 2) continue;
                var option = new DetourOption(choice, Math.Round(displacement.Length(), 1),
                    Math.Round(Vector2.Dot(displacement, direction), 1), Math.Round(step.Z - start.Z, 1));
                candidates.Add(new(option, destination));
                break;
            }
        }
        return candidates.OrderByDescending(candidate => candidate.Option.ForwardYards).ToArray();
    }

    private void BeginVerifiedDetour(VerifiedDetour[] candidates, string? preferred)
    {
        foreach (var candidate in candidates.OrderByDescending(candidate => candidate.Option.Choice == preferred))
        {
            if (!StepTo(candidate.Destination, NoTarget, trace: true, allowJump: false)) continue;
            _travelDetour = candidate.Destination;
            _lastDetourSide = candidate.Option.Choice;
            _travelProgress.Reset();
            _blockedSince = 0;
            Status($"local detour selected: {candidate.Option.Choice} ({(candidate.Option.Choice == preferred ? "Decisions" : "local fallback")})");
            return;
        }
        Wait("detour recheck failed: " + _movementBlock);
    }
}
