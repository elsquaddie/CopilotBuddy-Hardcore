using System.Numerics;

namespace Bots.Hardcore;

internal enum IntercontinentalMethod { Ship, AreaTrigger, Portal }

internal sealed record IntercontinentalDock(Vector3 Approach, Vector3 Origin);

internal sealed record IntercontinentalLeg(uint SourceMap, uint DestinationMap, uint Entry, string Name,
    IntercontinentalMethod Method, int MinimumLevel, Vector3 Approach, Vector3 Passage, Vector3 Arrival,
    IntercontinentalDock? DepartureDock = null, IntercontinentalDock? ArrivalDock = null);

internal static class IntercontinentalRoutes
{
    // Transport gameobject entries and stationary TaxiPathNode rows (241, 285, 302, 712 and 737)
    // from client build 12340. Dock approaches use published dock-master spawns or pier mesh points.
    // Portal entrances use AreaTrigger.dbc or a fixed gameobject spawn. Arrival points use the paired
    // area-trigger or spell destination in AzerothCore 131b1e835ae38be1b089e2b901dc4de02bdb9db4.
    private static readonly IntercontinentalLeg[] Links =
    [
        .. Sailing(1, 0, 164871, "Thundercaller", 1,
            new(new(1331.11f, -4649.45f, 53.63f), new(1318.11f, -4658.05f, 71.86f)),
            new(new(2064.01f, 288.57f, 97.11f), new(2062.38f, 293, 114.97f))),
        .. Sailing(1, 0, 175080, "Iron Eagle", 1,
            new(new(1354.03f, -4642.61f, 53.63f), new(1360.85f, -4631.31f, 71.86f)),
            new(new(-12441.30f, 215.02f, 31.32f), new(-12464.01f, 231.56f, 49.53f))),
        .. Sailing(1, 0, 20808, "Maiden's Fancy", 1,
            new(new(-1004, -3822, 5.14f), new(-1005.61f, -3841.65f, 0)),
            new(new(-14280, 568, 6.5f), new(-14277.75f, 582.87f, 0))),
        .. Sailing(1, 571, 186238, "Mighty Wind", 68,
            new(new(1174.13f, -4152.37f, 51.75f), new(1185.02f, -4144.21f, 70.63f)),
            new(new(2817.72f, 6177.08f, 122.21f), new(2837.91f, 6187.44f, 140.16f))),
        .. Sailing(0, 571, 181689, "Cloudkisser", 68,
            new(new(2058.04f, 357.80f, 82.57f), new(2056.49f, 381.63f, 100.36f)),
            new(new(1975.03f, -6095.22f, 67.22f), new(1989.35f, -6082.78f, 85.60f))),
        new(0, 530, 4354, "Dark Portal to Outland", IntercontinentalMethod.AreaTrigger, 58,
            new(-11899, -3208, -14.2f), new(-11908.90f, -3209.10f, -14.79f), new(-248.15f, 921.88f, 84.39f)),
        new(530, 0, 4352, "Dark Portal to the Blasted Lands", IntercontinentalMethod.AreaTrigger, 1,
            new(-247.68f, 906, 84.36f), new(-247.68f, 895.67f, 84.36f), new(-11877.70f, -3204.49f, -18.49f)),
        new(1, 0, 195142, "Orgrimmar portal to the Blasted Lands", IntercontinentalMethod.Portal, 58,
            new(1472.55f, -4215.70f, 59.22f), new(1472.55f, -4215.70f, 59.22f), new(-11708.40f, -3168, -5.07f)),
        new(1, 0, 195142, "Thunder Bluff portal to the Blasted Lands", IntercontinentalMethod.Portal, 58,
            new(-944.06f, 274.86f, 111.71f), new(-944.06f, 274.86f, 111.71f), new(-11708.40f, -3168, -5.07f)),
        new(530, 1, 183323, "Shattrath portal to Orgrimmar", IntercontinentalMethod.Portal, 1,
            new(-1934.49f, 5453.48f, -12.43f), new(-1934.49f, 5453.48f, -12.43f), new(1469.85f, -4221.52f, 58.99f))
    ];

    private static IntercontinentalLeg[] Sailing(uint from, uint to, uint entry, string name, int minimumLevel,
        IntercontinentalDock first, IntercontinentalDock second) =>
    [
        Ship(from, to, entry, name, minimumLevel, first, second),
        Ship(to, from, entry, name, 1, second, first)
    ];

    private static IntercontinentalLeg Ship(uint from, uint to, uint entry, string name, int minimumLevel,
        IntercontinentalDock first, IntercontinentalDock second) =>
        new(from, to, entry, name, IntercontinentalMethod.Ship, minimumLevel,
            first.Approach, first.Origin, second.Approach, first, second);

    public static IntercontinentalLeg[] Plan(uint from, uint to, int level, Vector3 position,
        Vector3? destination = null, Func<IntercontinentalLeg, bool>? available = null)
    {
        if (from == to || !float.IsFinite(position.X + position.Y + position.Z)) return [];
        var links = Links.Where(leg => leg.MinimumLevel <= level && available?.Invoke(leg) != false).ToArray();
        return Paths(links, from, to, new HashSet<uint> { from })
            .MinBy(path => Cost(path, position, destination)) ?? [];
    }

    private static IEnumerable<IntercontinentalLeg[]> Paths(IntercontinentalLeg[] links, uint from, uint to, HashSet<uint> visited)
    {
        foreach (var leg in links)
        {
            if (leg.SourceMap != from || visited.Contains(leg.DestinationMap)) continue;
            if (leg.DestinationMap == to)
            {
                yield return [leg];
                continue;
            }
            var nextVisited = new HashSet<uint>(visited) { leg.DestinationMap };
            foreach (var tail in Paths(links, leg.DestinationMap, to, nextVisited))
                yield return [leg, .. tail];
        }
    }

    private static float Cost(IntercontinentalLeg[] path, Vector3 position, Vector3? destination)
    {
        float cost = 0;
        foreach (var leg in path)
        {
            cost += Vector3.Distance(position, leg.Approach) + (leg.Method == IntercontinentalMethod.Ship ? 850 : 60);
            position = leg.Arrival;
        }
        return cost + (destination is { } end ? Vector3.Distance(position, end) : 0);
    }
}

internal enum IntercontinentalArrival { Waiting, Riding, Arrived, Unexpected }

internal sealed class IntercontinentalCrossing(IntercontinentalLeg leg)
{
    private ulong _ship;
    private bool _boarded, _disembarking, _portalEntered;

    public ulong Ship => _ship;
    public bool Boarded => _boarded;
    public bool Disembarking => _disembarking;
    public bool PortalEntered => _portalEntered;

    public void MarkBoarding(ulong ship) => _ship = ship;
    public void MarkDisembarking() => _disembarking = true;
    public void MarkPortalEntered() => _portalEntered = true;

    public IntercontinentalArrival Observe(uint map, Vector3 position, ulong transport)
    {
        if (map != leg.SourceMap && map != leg.DestinationMap) return IntercontinentalArrival.Unexpected;
        return leg.Method == IntercontinentalMethod.Ship ? ObserveShip(map, position, transport) : ObservePortal(map, position, transport);
    }

    private IntercontinentalArrival ObserveShip(uint map, Vector3 position, ulong transport)
    {
        if (transport != 0)
        {
            if (transport != _ship || !_boarded && map != leg.SourceMap) return IntercontinentalArrival.Unexpected;
            _boarded = true;
            return IntercontinentalArrival.Riding;
        }
        if (map == leg.SourceMap && !_boarded) return IntercontinentalArrival.Waiting;
        return _disembarking && map == leg.DestinationMap && Vector3.Distance(position, leg.Arrival) <= 35
            ? IntercontinentalArrival.Arrived : IntercontinentalArrival.Unexpected;
    }

    private IntercontinentalArrival ObservePortal(uint map, Vector3 position, ulong transport)
    {
        if (transport != 0) return IntercontinentalArrival.Unexpected;
        if (map == leg.SourceMap) return IntercontinentalArrival.Waiting;
        return _portalEntered && Vector3.Distance(position, leg.Arrival) <= 45
            ? IntercontinentalArrival.Arrived : IntercontinentalArrival.Unexpected;
    }
}
