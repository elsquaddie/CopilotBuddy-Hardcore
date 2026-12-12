using System.Numerics;
using Styx;
using Styx.Helpers;
using Styx.Logic;
using Styx.Logic.Pathing;
using Styx.Logic.POI;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;
using TreeSharp;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private sealed class WorldTravelLeg(IntercontinentalLeg leg, double now)
    {
        public IntercontinentalLeg Route { get; } = leg;
        public IntercontinentalCrossing Crossing { get; } = new(leg);
        public double Started { get; } = now;
        public double ProgressAt { get; set; } = now;
        public double ReadyAt { get; set; }
        public double BoardedAt { get; set; }
        public double PortalAt { get; set; }
        public double FallingAt { get; set; }
        public double MoveAt { get; set; }
        public double NextSearch { get; set; }
        public int SearchOffset { get; set; }
        public int PortalAttempts { get; set; }
        public float Closest { get; set; } = float.PositiveInfinity;
        public DockObservation? Dock { get; set; }
        public DockWalk? Walk { get; set; }
    }

    private readonly Queue<IntercontinentalLeg> _worldTravelRemaining = new();
    private readonly Dictionary<IntercontinentalLeg, double> _worldTravelBackoff = new();
    private WorldTravelLeg? _worldTravel;

    private bool CanQueueIntercontinentalTravel(uint targetMap, WoWPoint? destination = null) =>
        PlanWorldTravel(targetMap, destination).Length > 0;

    private IntercontinentalLeg[] PlanWorldTravel(uint targetMap, WoWPoint? destination)
    {
        var me = _scene.Me;
        if (!UsePlayerbotsQuestPlanner || _outerProfile?.ContinentId != -1 ||
            me.Race != WoWRace.Tauren || me.Level >= LevelLimit || me.IsOnTransport || _worldTravel != null)
            return [];
        return IntercontinentalRoutes.Plan(me.MapId, targetMap, me.Level, WorldVector(me.Location),
            destination is { } point ? WorldVector(point) : null,
            leg => _worldTravelBackoff.GetValueOrDefault(leg) <= _scene.Now);
    }

    private bool TryQueueIntercontinentalTravel(uint targetMap, WoWPoint? destination = null)
    {
        var plan = PlanWorldTravel(targetMap, destination);
        if (plan.Length == 0) return false;
        foreach (var leg in plan) _worldTravelRemaining.Enqueue(leg);
        BeginWorldTravelLeg();
        return true;
    }

    private void BeginWorldTravelLeg()
    {
        ResetTravel();
        WoWMovement.MoveStop();
        _experienceGoal = null;
        _worldTravel = new(_worldTravelRemaining.Dequeue(), _scene.Now);
        Logging.Write("[Hardcore] intercontinental route: {0}, map {1} to {2}",
            _worldTravel.Route.Name, _worldTravel.Route.SourceMap, _worldTravel.Route.DestinationMap);
    }

    private void ClearWorldTravel()
    {
        _worldTravel = null;
        _worldTravelRemaining.Clear();
    }

    private RunStatus TickWorldTravel()
    {
        var travel = _worldTravel!;
        var me = _scene.Me;
        if (me.IsFalling)
        {
            if (travel.FallingAt == 0) travel.FallingAt = _scene.Now;
            return _scene.Now - travel.FallingAt > 30
                ? Halt($"could not confirm a landing near {travel.Route.Name}")
                : RunStatus.Success;
        }
        travel.FallingAt = 0;
        var observed = travel.Crossing.Observe(me.MapId, WorldVector(me.Location), me.WoWMovementInfo.TransportGuid);
        if (observed == IntercontinentalArrival.Arrived)
        {
            if (travel.Route.Method == IntercontinentalMethod.Ship &&
                !TryWorldTravelFloor(me.Location, includeTransport: false, out _))
                return DeferWorldTravel(travel, "left the ship without verifying the landing in the client");
            WoWMovement.MoveStop();
            Logging.Write("[Hardcore] intercontinental arrival confirmed: {0}, map {1}, position {2}",
                travel.Route.Name, me.MapId, me.Location);
            if (_worldTravelRemaining.Count > 0) BeginWorldTravelLeg();
            else ClearWorldTravel();
            return RunStatus.Success;
        }
        if (observed == IntercontinentalArrival.Unexpected)
            return DeferWorldTravel(travel, "movement state did not confirm the expected arrival");
        if (_scene.Busy || me.IsCasting)
        {
            if (me.IsOnTransport) WoWMovement.MoveStop();
            return RunStatus.Success;
        }
        if (observed == IntercontinentalArrival.Riding) return RideWorldTransport(travel);
        if (travel.ReadyAt == 0 && !ApproachWorldTravel(travel)) return RunStatus.Success;
        return travel.Route.Method == IntercontinentalMethod.Ship ? BoardWorldTransport(travel) : CrossWorldPortal(travel);
    }

    private bool ApproachWorldTravel(WorldTravelLeg travel)
    {
        var me = _scene.Me;
        var target = WorldPoint(travel.Route.Approach);
        float distance = me.Location.Distance(target);
        if (distance <= 3.3f)
        {
            travel.ReadyAt = _scene.Now;
            ResetTravel();
            WoWMovement.MoveStop();
            return true;
        }
        if (distance + 6 < travel.Closest)
        {
            travel.Closest = distance;
            travel.ProgressAt = _scene.Now;
        }
        if (_scene.Now - travel.ProgressAt > 75 || _scene.Now - travel.Started > 45 * 60)
        {
            DeferWorldTravel(travel, "no progress to the transport approach");
            return false;
        }
        Status($"heading to {travel.Route.Name}");
        if (TryQueueLevelingTaxi(target)) return false;
        if (RecoverTravel(target, "IntercontinentalTravel", out _)) return false;
        if (_travelDetour == null && TryManualRoadStep(target, out var road) && MoveVerifiedStep(road, allowJump: false))
            return false;
        if (!StepTo(_travelDetour ?? target, NoTarget, trace: true, allowJump: false))
        {
            WoWMovement.MoveStop();
            RecoverTravel(target, "IntercontinentalTravel", out _, blockedStep: true);
        }
        return false;
    }

    private RunStatus CrossWorldPortal(WorldTravelLeg travel)
    {
        double now = _scene.Now;
        if (travel.PortalAt > 0)
        {
            if (now - travel.PortalAt < 12)
            {
                Status($"waiting for {travel.Route.Name} to change the map");
                return RunStatus.Success;
            }
            if (travel.PortalAttempts >= 2)
                return DeferWorldTravel(travel, "portal activation did not change the map");
            travel.PortalAt = travel.ReadyAt = 0;
            travel.ProgressAt = now;
            WoWMovement.MoveStop();
            return RunStatus.Success;
        }
        if (now - travel.ReadyAt > 45)
            return DeferWorldTravel(travel, "no reachable portal passage verified by the client");

        var me = _scene.Me;
        bool activated;
        if (travel.Route.Method == IntercontinentalMethod.Portal)
        {
            var portal = ObjectManager.GetObjectsOfType<WoWGameObject>(true, false)
                .FirstOrDefault(go => go.IsValid && go.Entry == travel.Route.Entry &&
                    go.SubType == WoWGameObjectType.SpellCaster && go.Location.Distance(WorldPoint(travel.Route.Passage)) < 6);
            activated = portal != null && AllowInteract(portal);
            if (activated) portal!.Interact();
            else if (portal != null) StepTo(portal.Location, NoTarget, allowJump: false);
        }
        else
        {
            var passage = WorldPoint(travel.Route.Passage);
            activated = TryWorldTravelFloor(passage, includeTransport: false, out var floor) &&
                TryWorldTravelWalk(me.Location, floor, includeTransport: false);
        }
        if (activated)
        {
            travel.Crossing.MarkPortalEntered();
            travel.PortalAt = now;
            travel.PortalAttempts++;
            Logging.Write("[Hardcore] attempting {0} ({1})", travel.Route.Name, travel.Route.Entry);
        }
        else Status($"checking the client passage at {travel.Route.Name}");
        return RunStatus.Success;
    }

    private RunStatus BoardWorldTransport(WorldTravelLeg travel)
    {
        if (_scene.Now - travel.ReadyAt > 12 * 60)
            return DeferWorldTravel(travel, "no verified boarding passage before the dock deadline");
        var dock = travel.Route.DepartureDock!;
        var ship = ObjectManager.GetObjectsOfType<WoWGameObject>(true, false)
            .FirstOrDefault(go => go.IsValid && go.Entry == travel.Route.Entry &&
                go.SubType == WoWGameObjectType.MapObjectTransport && go.Location.Distance(WorldPoint(dock.Origin)) < 4);
        if (!ObserveDockedTransport(travel, ship, dock, out var pose))
            return WaitForWorldTransport(travel, $"waiting for {travel.Route.Name} to dock");
        if (_scene.Me.IsMounted)
        {
            WoWMovement.MoveStop();
            Mount.Dismount();
            return RunStatus.Success;
        }
        if (travel.Walk == null && _scene.Now >= travel.NextSearch)
            travel.Walk = FindDockWalk(travel, dock, pose);
        if (travel.Walk is not { } walk)
        {
            Status($"checking the gangway of {travel.Route.Name}");
            return RunStatus.Success;
        }
        var here = _scene.Me.Location;
        if (here.Distance(walk.Shore) > 1.3f)
        {
            if (!TryWorldTravelWalk(here, walk.Shore, includeTransport: false))
                StepTo(walk.Shore, NoTarget, allowJump: false);
            return RunStatus.Success;
        }
        if (_scene.Now >= travel.MoveAt && TryWorldTravelWalk(here, walk.Deck, includeTransport: true))
        {
            travel.Crossing.MarkBoarding(ship!.Guid);
            travel.MoveAt = _scene.Now + 1.2;
            Status($"boarding {travel.Route.Name}");
        }
        return RunStatus.Success;
    }

    private RunStatus RideWorldTransport(WorldTravelLeg travel)
    {
        if (travel.BoardedAt == 0)
        {
            travel.BoardedAt = _scene.Now;
            Logging.Write("[Hardcore] boarded {0}; transport GUID {1:X}", travel.Route.Name, travel.Crossing.Ship);
        }
        if (_scene.Me.MapId == travel.Route.SourceMap && FinishBoardingWalk(travel)) return RunStatus.Success;
        if (_scene.Now - travel.BoardedAt > 18 * 60)
            return Halt($"intercontinental transport {travel.Route.Name} did not provide a verified exit before the ride deadline");

        var dock = travel.Route.ArrivalDock!;
        if (_scene.Me.MapId != travel.Route.DestinationMap ||
            !ObserveDockedTransport(travel, _scene.Me.Transport, dock, out var pose))
            return WaitForWorldTransport(travel, $"riding {travel.Route.Name}; waiting for the destination dock");
        if (travel.Walk == null && _scene.Now >= travel.NextSearch)
            travel.Walk = FindDockWalk(travel, dock, pose);
        if (travel.Walk is not { } walk)
        {
            Status($"checking the exit from {travel.Route.Name}");
            return RunStatus.Success;
        }
        var here = _scene.Me.Location;
        if (_scene.Now < travel.MoveAt) return RunStatus.Success;
        if (TryWorldTravelWalk(here, walk.Shore, includeTransport: true))
        {
            travel.Crossing.MarkDisembarking();
            travel.MoveAt = _scene.Now + 1.2;
            Status($"disembarking {travel.Route.Name}");
        }
        else if (here.Distance(walk.Deck) > 1.3f && TryWorldTravelWalk(here, walk.Deck, includeTransport: true))
            travel.MoveAt = _scene.Now + 1.2;
        return RunStatus.Success;
    }

    private bool FinishBoardingWalk(WorldTravelLeg travel)
    {
        if (travel.Walk is not { } walk) return false;
        var me = _scene.Me;
        if (_scene.Now - travel.BoardedAt < 5 && me.Location.Distance(walk.Deck) > 1.3f &&
            ObserveDockedTransport(travel, me.Transport, travel.Route.DepartureDock!, out _))
        {
            if (_scene.Now >= travel.MoveAt && TryWorldTravelWalk(me.Location, walk.Deck, includeTransport: true))
                travel.MoveAt = _scene.Now + 1.2;
            return true;
        }
        WoWMovement.MoveStop();
        travel.Walk = null;
        travel.Dock = null;
        return false;
    }

    private RunStatus WaitForWorldTransport(WorldTravelLeg travel, string text)
    {
        if (travel.Walk != null || _scene.Me.IsMoving) WoWMovement.MoveStop();
        travel.Walk = null;
        Status(text);
        return RunStatus.Success;
    }

    private RunStatus DeferWorldTravel(WorldTravelLeg travel, string reason)
    {
        if (_scene.Me.IsOnTransport || _scene.Me.IsSwimming)
            return Halt($"{travel.Route.Name}: {reason}");
        WoWMovement.MoveStop();
        ResetTravel();
        _worldTravelBackoff[travel.Route] = _scene.Now + 300;
        ClearWorldTravel();
        Status($"deferring {travel.Route.Name} for 300s: {reason}");
        return RunStatus.Success;
    }

    private static Vector3 WorldVector(WoWPoint point) => new(point.X, point.Y, point.Z);
    private static WoWPoint WorldPoint(Vector3 point) => new(point.X, point.Y, point.Z);
}
