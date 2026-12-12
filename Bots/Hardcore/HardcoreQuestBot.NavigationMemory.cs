using System.Numerics;

namespace Bots.Hardcore;

internal readonly record struct TravelWaypoint(uint Map, Vector3 Goal, Vector3 Point, double Until)
{
    public bool IsActive(uint map, Vector3 goal, Vector3 position, Vector3 click, double now) =>
        map == Map && now < Until && Vector3.DistanceSquared(goal, Goal) <= 1 &&
        Vector3.DistanceSquared(position, Point) > 1 && Vector3.DistanceSquared(click, Point) <= .25f;
}

// Short-lived observations of steps that ended back where they began.
internal sealed class FailedDetourMemory
{
    private readonly List<(uint Map, Vector3 Origin, Vector3 Destination, double Until)> _steps = new();

    public void Remember(uint map, Vector3 origin, Vector3 destination, double now)
    {
        _steps.RemoveAll(step => step.Until <= now);
        if (_steps.Count >= 24) _steps.RemoveAt(0);
        _steps.Add((map, origin, destination, now + 60));
    }

    public bool Contains(uint map, Vector3 origin, Vector3 destination, double now) =>
        _steps.Any(step => step.Map == map && now < step.Until &&
            Vector3.DistanceSquared(step.Origin, origin) <= 2.25f &&
            Vector3.DistanceSquared(step.Destination, destination) <= 2.25f);
}
