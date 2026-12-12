using System.IO;
using System.Numerics;
using System.Text.Json;
using Bots.Quest.Objectives;
using Bots.Quest.QuestOrder;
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
    private readonly FailedDetourMemory _failedDetours = new();
    private (uint Map, WoWPoint Origin, WoWPoint Destination, double Started)? _issuedDetour;
    private WoWPoint? _travelGoal, _travelDetour;
    private TravelWaypoint? _travelWaypoint;
    private double _recoveryDistance;
    private double _lastDetourStartDistance;
    private int _recoveryAttempts;
    private string? _lastDetourSide;
    private bool _travelBacktracked;
    private bool _surveyTried;
    private (WoWPoint Goal, double Until)? _questRouteRetry;
    private double _nextRouteReport;
    private PendingDetour? _pendingDetour;
    private DetourExchange? _detourExchange;
    private GrindArea? _hotspotArea;
    private readonly Dictionary<WoWPoint, double> _hotspotBackoff = new();

    private void ResetTravel()
    {
        ObserveReturnedDetour();
        _issuedDetour = null;
        _travelGoal = _travelDetour = null;
        _travelWaypoint = null;
        _pendingDetour = null;
        _recoveryAttempts = 0;
        _lastDetourSide = null;
        _travelBacktracked = false;
        _surveyTried = false;
        _travelProgress.Reset();
    }

    private bool RecoverTravel(WoWPoint goal, string task, out string? exhausted, bool blockedStep = false)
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
            _travelBacktracked = false;
            _surveyTried = false;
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
            exhausted = BeginVerifiedDetour(pending.Candidates, choice);
            return true;
        }

        if (!blockedStep && !_travelProgress.Stalled(new(start.X, start.Y, start.Z), _scene.Now)) return false;
        ObserveReturnedDetour();
        _issuedDetour = null;
        bool contourFirst = false;
        bool examineSurroundings = false;
        if (IsQuestTravel(task))
        {
            examineSurroundings = TryApplyDecisionsRecovery("probe_surroundings", goal);
            contourFirst = !examineSurroundings && TryApplyDecisionsRecovery("probe_contour_route", goal);
            if (examineSurroundings || contourFirst || TryApplyDecisionsRecovery("probe_shallow_route", goal))
            {
                _recoveryAttempts = 0;
                _lastDetourSide = null;
                _travelDetour = null;
                if (!contourFirst && !examineSurroundings && StepTo(goal, NoTarget, trace: true, allowJump: false))
                {
                    _travelProgress.Reset();
                    _blockedSince = 0;
                    return true;
                }
            }
        }
        bool lastSideWorked = _lastDetourSide != null &&
            TravelStep.DetourAdvanced(_lastDetourStartDistance, start.Distance2D(goal));
        if (lastSideWorked) _recoveryAttempts = 0;
        if (_recoveryAttempts >= 2 && _surveyTried && !examineSurroundings)
        {
            exhausted = "no movement progress after local detour searches";
            return true;
        }

        string? failedSide = lastSideWorked ? null : _lastDetourSide;
        bool originBlocked = blockedStep && _movementBlockKind == "navmesh_origin";
        var candidates = examineSurroundings || _recoveryAttempts >= 2 || (originBlocked && !_surveyTried)
            ? FindSurroundingSteps(start, goal, failedSide)
            : FindLocalDetours(start, goal, contourFirst, failedSide);
        if (candidates.Length == 0 && !_surveyTried)
            candidates = FindSurroundingSteps(start, goal, failedSide);
        _recoveryAttempts++;
        if (candidates.Length == 0)
        {
            exhausted = blockedStep ? $"{_movementBlock}; no verified local detour" : "no movement progress and no verified local detour";
            return true;
        }

        if (lastSideWorked && candidates.Any(candidate => candidate.Option.Choice == _lastDetourSide))
        {
            exhausted = BeginVerifiedDetour(candidates, _lastDetourSide, localReason: "continuing after measured progress");
            return true;
        }

        if (blockedStep && _movementBlockKind is "body" or "navmesh" or "navmesh_origin")
        {
            var direct = candidates.FirstOrDefault(candidate => candidate.Option.ForwardYards >= 3 &&
                candidate.Option.ForwardYards >= candidate.Option.StepYards * .8);
            if (direct != null)
            {
                exhausted = BeginVerifiedDetour(candidates, direct.Option.Choice, localReason: "verified forward turn");
                return true;
            }
        }

        var here = HardcoreTelemetry.XY(start);
        if (_detourExchange != null && candidates.Length > 1 && Clear([new(here, 0), new(here, 1.5)], NoTarget))
        {
            var me = _scene.Me;
            var context = new TravelContext(me.MapId, me.ZoneId, Describe(start), Describe(goal), Math.Round(start.Distance2D(goal), 1),
                task,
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

        exhausted = BeginVerifiedDetour(candidates, null);
        return true;
    }

    private static TravelLocation Describe(WoWPoint point) => new(Math.Round(point.X, 1), Math.Round(point.Y, 1), Math.Round(point.Z, 1));

    private static Vector3 NavigationVector(WoWPoint point) => new(point.X, point.Y, point.Z);

    private void ObserveReturnedDetour()
    {
        if (_issuedDetour is not { } issued || !_scene.Me.IsValid || _scene.Me.MapId != issued.Map ||
            _scene.Now - issued.Started < 2 || _scene.Me.Location.Distance(issued.Origin) > 1.5) return;
        _failedDetours.Remember(issued.Map, NavigationVector(issued.Origin), NavigationVector(issued.Destination), _scene.Now);
    }

    private bool RecentlyReturned(WoWPoint origin, WoWPoint destination) =>
        _failedDetours.Contains(_scene.Me.MapId, NavigationVector(origin), NavigationVector(destination), _scene.Now);

    private static bool IsQuestTravel(string task) => task is "QuestPickUp" or "QuestTurnIn" or "QuestObjective";

    private static bool IsQuestCollectionApproach(WoWPoint destination) => BotPoi.Current.Type == PoiType.Loot &&
        BotPoi.Current.AsGameObject is { IsValid: true } source && source.Location.Distance(destination) <= 2 &&
        Quest.QuestState.Instance.Order.CurrentBehavior is ForcedQuestObjective { Objective: CollectItemObjective objective } &&
        !objective.IsCompleted && objective.IsValidGameObjectTarget(source);

    private bool TryClearQuestAggro(WoWPoint goal)
    {
        if (_movementBlockKind != "aggro") return false;
        if (TryStep(goal, NoTarget, out var step, trace: true))
        {
            if (!MoveVerifiedStep(step, allowJump: false)) return false;
            ResetTravel();
            _blockedSince = 0;
            return true;
        }
        if (_movementBlockGuid == 0 || GetUnit(_movementBlockGuid) is not { IsValid: true, IsHostile: true, Dead: false } blocker ||
            AssessPull(blocker) != null) return false;

        var here = HardcoreTelemetry.XY(_scene.Me.Location);
        if (Vector2.Dot(HardcoreTelemetry.XY(blocker.Location) - here, HardcoreTelemetry.XY(goal) - here) <= 0 ||
            !TryStep(goal, new HashSet<ulong> { blocker.Guid }, out _)) return false;

        WoWMovement.MoveStop();
        BotPoi.Current = new BotPoi(blocker, PoiType.Kill);
        ResetTravel();
        _blockedSince = 0;
        Status($"quest route blocked by isolated NPC {blocker.Entry}; engaging before resuming the objective");
        return true;
    }

    private void ReportQuestRouteBlock(WoWPoint goal, string task, string reason)
    {
        if (!IsQuestTravel(task) || _scene.Now < _nextRouteReport)
            return;
        var me = _scene.Me;
        _nextRouteReport = _scene.Now + 8;
        Logging.WriteDebug("[HardcoreRoute] " + JsonSerializer.Serialize(new
        {
            map = me.MapId, zone = me.ZoneId, level = me.Level, origin = Describe(me.Location), goal = Describe(goal),
            goalYards = Math.Round(me.Location.Distance(goal), 1), task,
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
            if (_fresh && !_paused && !_scene.Busy && _scene.Me.IsValid &&
                FindVerifiedHotspot(area, destination, nearerOnly: true) is { } nearby)
            {
                area.SelectHotspot(nearby.Hotspot);
                destination = nearby.Hotspot.Position;
                Status($"starting at nearby quest hotspot {destination}");
            }
        }
        return RequestMove(destination, Navigator.PathPrecision, area);
    }

    private bool TryAlternateHotspot(GrindArea area, WoWPoint blocked, string reason)
    {
        _hotspotBackoff[blocked] = _scene.Now + 30;
        if (FindVerifiedHotspot(area, blocked, nearerOnly: false) is not { } alternative ||
            !MoveVerifiedStep(alternative.Step, allowJump: false)) return false;

        area.SelectHotspot(alternative.Hotspot);
        ResetTravel();
        _blockedSince = 0;
        Status($"switching to quest hotspot {alternative.Hotspot.Position}: {reason}");
        return true;
    }

    private (Hotspot Hotspot, WoWPoint Step)? FindVerifiedHotspot(GrindArea area, WoWPoint current, bool nearerOnly)
    {
        double now = _scene.Now;
        var start = _scene.Me.Location;
        float limit = nearerOnly && HardcoreTelemetry.Valid(current) ? current.DistanceSqr(start) : float.PositiveInfinity;
        var alternatives = area.CircledHotspots
            .Where(hotspot => hotspot.Position != current && HardcoreTelemetry.Valid(hotspot.Position) &&
                _hotspotBackoff.GetValueOrDefault(hotspot.Position) <= now)
            .Select(hotspot => (Hotspot: hotspot, DistanceSquared: hotspot.Position.DistanceSqr(start)))
            .Where(candidate => candidate.DistanceSquared > 16 && candidate.DistanceSquared < limit)
            .OrderBy(candidate => candidate.DistanceSquared).Take(5);
        foreach (var alternative in alternatives)
        {
            if (TryStep(alternative.Hotspot.Position, NoTarget, out var step)) return (alternative.Hotspot, step);
            // A failed first step can change with the next position or patrol movement.
            _hotspotBackoff[alternative.Hotspot.Position] = now + 3;
        }
        return null;
    }

    private VerifiedDetour[] FindLocalDetours(WoWPoint start, WoWPoint goal, bool contourFirst, string? failedSide)
    {
        var direction = HardcoreTelemetry.XY(goal) - HardcoreTelemetry.XY(start);
        if (direction.LengthSquared() < 1) return [];
        direction = Vector2.Normalize(direction);
        var lateral = new Vector2(-direction.Y, direction.X);
        var candidates = new List<VerifiedDetour>(2);
        foreach (int side in new[] { -1, 1 })
        {
            string choice = side == 1 ? "left" : "right";
            if (choice == failedSide) continue;
            foreach (var offset in TravelStep.DetourProbes(direction, side, contourFirst))
            {
                var probe = start.Add(offset.X, offset.Y, 0);
                var destination = Navigator.FindNearestPoint(probe);
                if (!HardcoreTelemetry.Valid(destination) || probe.Distance2D(destination) > 1.5 ||
                    Math.Abs(destination.Z - start.Z) > 3 || !TryStep(destination, NoTarget, out var step)) continue;
                var displacement = HardcoreTelemetry.XY(step) - HardcoreTelemetry.XY(start);
                if (Vector2.Dot(displacement, lateral) * side < 1.3f || displacement.LengthSquared() < 4 ||
                    RecentlyReturned(start, step)) continue;
                var option = new DetourOption(choice, Math.Round(displacement.Length(), 1),
                    Math.Round(Vector2.Dot(displacement, direction), 1), Math.Round(step.Z - start.Z, 1));
                candidates.Add(new(option, step));
                break;
            }
        }
        return candidates.OrderByDescending(candidate => candidate.Option.ForwardYards).ToArray();
    }

    private VerifiedDetour[] FindSurroundingSteps(WoWPoint start, WoWPoint goal, string? failedSide)
    {
        _surveyTried = true;
        var direction = HardcoreTelemetry.XY(goal) - HardcoreTelemetry.XY(start);
        if (direction.LengthSquared() < 1) return [];
        direction = Vector2.Normalize(direction);
        var candidates = new List<VerifiedDetour>();
        foreach (var (sector, offset) in TravelStep.SurroundingProbes(direction))
        {
            if (sector == failedSide) continue;
            var probe = start.Add(offset.X, offset.Y, 0);
            var point = Navigator.FindNearestPoint(probe);
            if (!HardcoreTelemetry.Valid(point) || probe.Distance2D(point) > 1.5 || Math.Abs(point.Z - start.Z) > 3 ||
                !VerifyStep(start, goal, new(point.X, point.Y, point.Z), NoTarget, out var step, trace: false)) continue;
            var displacement = HardcoreTelemetry.XY(step) - HardcoreTelemetry.XY(start);
            if (displacement.LengthSquared() < 4 || RecentlyReturned(start, step)) continue;
            var option = new DetourOption(sector, Math.Round(displacement.Length(), 1),
                Math.Round(Vector2.Dot(displacement, direction), 1), Math.Round(step.Z - start.Z, 1));
            candidates.Add(new(option, step));
        }
        Logging.WriteDebug("[HardcoreSurvey] " + JsonSerializer.Serialize(new
        {
            origin = Describe(start), goal = Describe(goal), options = candidates.Select(candidate => candidate.Option)
        }));
        return candidates.OrderByDescending(candidate => candidate.Option.ForwardYards).Take(3).ToArray();
    }

    private string? BeginVerifiedDetour(VerifiedDetour[] candidates, string? preferred, string? localReason = null)
    {
        foreach (var candidate in candidates.OrderByDescending(candidate => candidate.Option.Choice == preferred))
        {
            var here = _scene.Me.Location;
            var destination = candidate.Destination;
            if (RecentlyReturned(here, destination)) continue;
            if (!VerifyStep(here, destination, new(destination.X, destination.Y, destination.Z), NoTarget,
                    out var step, trace: true) || !MoveVerifiedStep(step, trace: true, allowJump: false)) continue;
            _travelDetour = step;
            _issuedDetour = (_scene.Me.MapId, here, step, _scene.Now);
            _lastDetourSide = candidate.Option.Choice;
            _lastDetourStartDistance = _travelGoal is { } goal ? here.Distance2D(goal) : 0;
            _travelProgress.Reset();
            _blockedSince = 0;
            string source = candidate.Option.Choice == preferred ? localReason ?? "Decisions" : "local fallback";
            Status($"local detour selected: {candidate.Option.Choice} ({source})");
            return null;
        }
        return "detour recheck failed: " + _movementBlock;
    }
}
