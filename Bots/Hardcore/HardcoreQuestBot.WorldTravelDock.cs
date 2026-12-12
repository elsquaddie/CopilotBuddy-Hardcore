using System.Numerics;
using Styx;
using Styx.Logic.Pathing;
using Styx.WoWInternals;
using Styx.WoWInternals.World;
using Styx.WoWInternals.WoWObjects;
using HitFlags = Styx.WoWInternals.World.GameWorld.CGWorldFrameHitFlags;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private const HitFlags ShoreFloor = HitFlags.HitTestGround | HitFlags.HitTestWMO;
    private const HitFlags TransportFloor = ShoreFloor | HitFlags.HitTestMovableObjects;

    private readonly record struct DockObservation(ulong Guid, Vector3 Position, Vector2 Forward, double Since);
    private readonly record struct DockWalk(WoWPoint Shore, WoWPoint Deck);

    private bool ObserveDockedTransport(WorldTravelLeg travel, WoWGameObject? ship, IntercontinentalDock dock, out Matrix4x4 pose)
    {
        pose = default;
        if (ship is not { IsValid: true, SubType: WoWGameObjectType.MapObjectTransport } || ship.Entry != travel.Route.Entry)
        {
            travel.Dock = null;
            return false;
        }
        pose = ship.GetWorldMatrix();
        var position = pose.Translation;
        var forward = new Vector2(pose.M11, pose.M12);
        if (!float.IsFinite(position.X + position.Y + position.Z + forward.X + forward.Y) ||
            Vector3.Distance(position, dock.Origin) > 3.5f ||
            Vector3.Distance(position, WorldVector(ship.Location)) > 3.5f || Math.Abs(forward.LengthSquared() - 1) > .2f)
        {
            travel.Dock = null;
            return false;
        }
        if (travel.Dock is { } earlier && earlier.Guid == ship.Guid &&
            Vector3.DistanceSquared(earlier.Position, position) <= .09f &&
            Vector2.DistanceSquared(earlier.Forward, forward) <= .0016f)
            return _scene.Now - earlier.Since >= .9;
        travel.Dock = new(ship.Guid, position, forward, _scene.Now);
        travel.SearchOffset = 0;
        return false;
    }

    private DockWalk? FindDockWalk(WorldTravelLeg travel, IntercontinentalDock dock, Matrix4x4 pose)
    {
        travel.NextSearch = _scene.Now + 1;
        if (ObjectManager.Executor == null) return null;
        var shores = TravelFloors(ShoreCandidates(dock), ShoreFloor);
        var deckHints = DeckCandidates(travel.Route.Entry, pose).ToArray();
        var decks = TravelFloors(deckHints, TransportFloor);
        var staticDecks = TravelFloors(deckHints, ShoreFloor);
        var pairs = from shore in shores.OfType<WoWPoint>()
                    from index in Enumerable.Range(0, decks.Length)
                    let surface = decks[index]
                    where surface.HasValue && !staticDecks[index].HasValue
                    let deck = surface!.Value
                    let span = shore.Distance(deck)
                    where span is >= 3 and <= 23 && Math.Abs(shore.Z - deck.Z) <= 1.1f
                    orderby span + shore.Distance(WorldPoint(dock.Approach)) * .5f
                    select new DockWalk(shore, deck);
        var candidates = pairs.ToArray();
        if (candidates.Length == 0) return null;
        int offset = travel.SearchOffset % candidates.Length;
        foreach (var pair in candidates.Skip(offset).Take(12))
        {
            travel.SearchOffset++;
            if (WorldTravelWalkClear(pair.Shore, pair.Deck, includeTransport: true))
                return pair;
        }
        return null;
    }

    private static WoWPoint[] ShoreCandidates(IntercontinentalDock dock)
    {
        var ground = WorldPoint(dock.Approach);
        var candidates = new List<WoWPoint> { ground };
        foreach (int radius in new[] { 3, 6, 9, 12 })
            for (int direction = 0; direction < 8; direction++)
                candidates.Add(ground.RayCast(direction * MathF.PI / 4, radius));
        return candidates.ToArray();
    }

    private static IEnumerable<WoWPoint> DeckCandidates(uint entry, Matrix4x4 pose)
    {
        // Transport passenger positions locate the walkable floor in the model frame.
        bool ship = entry == 20808;
        foreach (float along in new[] { -12f, -9f, -6f, -3f, 0f, 3f, 6f, 9f, 12f, 15f })
            foreach (float across in ship ? new[] { -6f, -3f, 0f, 3f, 6f } : new[] { -12f, -8f, -4f })
                yield return WorldPoint(Vector3.Transform(new(along, across, ship ? 6.1f : -17.8f), pose));
    }

    private bool TryWorldTravelFloor(WoWPoint hint, bool includeTransport, out WoWPoint point)
    {
        point = default;
        if (ObjectManager.Executor == null || !HardcoreTelemetry.Valid(hint)) return false;
        if (TravelFloors([hint], includeTransport ? TransportFloor : ShoreFloor)[0] is not { } floor) return false;
        point = floor;
        return true;
    }

    private static WoWPoint?[] TravelFloors(IEnumerable<WoWPoint> hints, HitFlags flags)
    {
        var points = hints.ToArray();
        var rays = points.Select(point => new WorldLine(point.Add(0, 0, .9f), point.Add(0, 0, -.95f))).ToArray();
        GameWorld.MassTraceLine(rays, flags, out var hits, out var surfaces);
        var floors = new WoWPoint?[points.Length];
        if (hits.Length != floors.Length || surfaces.Length != floors.Length) return floors;
        for (int i = 0; i < points.Length; i++)
            if (hits[i] && HardcoreTelemetry.Valid(surfaces[i]) && Math.Abs(surfaces[i].Z - points[i].Z) <= .95f)
                floors[i] = surfaces[i];
        return floors;
    }

    private bool TryWorldTravelWalk(WoWPoint start, WoWPoint end, bool includeTransport)
    {
        if (!WorldTravelWalkClear(start, end, includeTransport)) return false;
        double seconds = Math.Min(3, start.Distance(end) / Math.Clamp(_scene.Me.MovementInfo.RunSpeed, 3, 12) + .25);
        if (!Clear([new(HardcoreTelemetry.XY(start), 0), new(HardcoreTelemetry.XY(end), seconds)], NoTarget)) return false;
        return MoveVerifiedStep(end, allowJump: false);
    }

    private bool WorldTravelWalkClear(WoWPoint start, WoWPoint end, bool includeTransport)
    {
        var me = _scene.Me;
        if (ObjectManager.Executor == null || !HardcoreTelemetry.Valid(start) || !HardcoreTelemetry.Valid(end) ||
            me.BoundingRadius <= 0 || me.BoundingHeight <= 0) return false;
        float distance = start.Distance2D(end);
        if (distance is < .4f or > 24 || Math.Abs(start.Z - end.Z) > 1.4f) return false;

        var from = WorldVector(start);
        var to = WorldVector(end);
        float radius = Math.Clamp(me.BoundingRadius, .18f, 1.5f);
        var ground = FootingSamples(from, to, Math.Clamp(radius, .25f, .65f));
        HitFlags floor = includeTransport ? TransportFloor : ShoreFloor;
        if (TravelFloors(ground, floor).Any(point => !point.HasValue)) return false;
        var rays = TravelStep.BodyRays(from, to, radius, Math.Clamp(me.BoundingHeight, .8f, 5f))
            .Select(ray => new WorldLine(WorldPoint(ray.Start), WorldPoint(ray.End))).ToArray();
        GameWorld.MassTraceLine(rays, floor | HitFlags.HitTestBoundingModels, out var hits);
        return hits.Length == rays.Length && !hits.Any(hit => hit);
    }

    private static IEnumerable<WoWPoint> FootingSamples(Vector3 start, Vector3 end, float width)
    {
        var direction = new Vector2(end.X - start.X, end.Y - start.Y);
        var side = new Vector3(Vector2.Normalize(new(-direction.Y, direction.X)) * width, 0);
        int samples = (int)Math.Ceiling(direction.Length() / .8f);
        for (int i = 0; i <= samples; i++)
        {
            var point = Vector3.Lerp(start, end, (float)i / samples);
            yield return WorldPoint(point);
            yield return WorldPoint(point + side);
            yield return WorldPoint(point - side);
        }
    }
}
