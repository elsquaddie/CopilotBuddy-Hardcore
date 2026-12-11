using System.Numerics;

namespace Bots.Hardcore;

internal sealed class QuestRoute
{
    private const float ArrivalYards = 1.15f, CorridorYards = 2.5f;
    private const float StepProgressYards = .75f;
    private const double StallSeconds = 4, StaleAfterSeconds = 2, RetrySeconds = 45;

    private readonly record struct IssuedStep(Vector3 Start, Vector3 End, float BestProgress, double ProgressAt, double ObservedAt);
    private readonly record struct BlockedPassage(Vector3 Point, Vector2 Direction, double Until);

    private readonly List<BlockedPassage> _blocked = [];
    private Vector3[] _corners = [];
    private Vector3 _previousCorner, _goal;
    private int _next;
    private uint? _map;
    private IssuedStep? _step;

    public Vector3? PendingStep => _step?.End;

    public void EnterMap(uint map)
    {
        if (_map == map) return;
        Clear();
        _map = map;
    }

    public void Clear()
    {
        Stop();
        _blocked.Clear();
        _map = null;
    }

    public void Stop()
    {
        ForgetPath();
        _step = null;
    }

    public void ForgetPath() => _corners = [];

    public void SetPath(Vector3 start, Vector3 goal, IEnumerable<Vector3> corners)
    {
        _previousCorner = start;
        _goal = goal;
        _corners = corners.ToArray();
        _next = 0;
    }

    public Vector3? NextCorner(Vector3 position, Vector3 goal)
    {
        if (Vector3.DistanceSquared(_goal, goal) > 4)
        {
            ForgetPath();
            return null;
        }

        while (_next < _corners.Length)
        {
            var corner = _corners[_next];
            if (Vector3.DistanceSquared(position, corner) > ArrivalYards * ArrivalYards)
            {
                if (InCorridor(position, _previousCorner, corner)) return corner;
                ForgetPath();
                return null;
            }
            _previousCorner = corner;
            _next++;
        }
        return null;
    }

    public void NoteStep(Vector3 start, Vector3 end, double now)
    {
        if (Vector3.DistanceSquared(start, end) <= ArrivalYards * ArrivalYards) return;
        if (_step is { } pending && Vector3.DistanceSquared(pending.End, end) <= .25f) return;
        _step = new(start, end, 0, now, now);
    }

    // True only when observations of an issued step establish a new local obstruction.
    public bool Observe(Vector3 position, double now)
    {
        if (_step is not { } step) return false;
        if (Vector3.DistanceSquared(position, step.End) <= ArrivalYards * ArrivalYards ||
            !InCorridor(position, step.Start, step.End))
        {
            _step = null;
            return false;
        }

        var direction = Vector3.Normalize(step.End - step.Start);
        float forward = Vector3.Dot(position - step.Start, direction);
        bool newEvidence = now < step.ObservedAt || now - step.ObservedAt > StaleAfterSeconds ||
            forward - step.BestProgress >= StepProgressYards;
        if (newEvidence)
        {
            _step = step with { BestProgress = forward, ProgressAt = now, ObservedAt = now };
            return false;
        }
        _step = step with { ObservedAt = now };
        if (now - step.ProgressAt < StallSeconds) return false;

        var horizontal = new Vector2(direction.X, direction.Y);
        Stop();
        if (horizontal.LengthSquared() < .04f) return false;
        horizontal = Vector2.Normalize(horizontal);
        _blocked.RemoveAll(passage => now >= passage.Until);
        if (_blocked.Count >= 24) _blocked.RemoveAt(0);
        _blocked.Add(new(position + new Vector3(horizontal * .45f, 0), horizontal, now + RetrySeconds));
        return true;
    }

    public bool Allows(Vector3 start, Vector3 end, double now) =>
        !_blocked.Any(passage => now < passage.Until && Crosses(passage, start, end));

    public double? RouteLength(IEnumerable<Vector3> points, double now)
    {
        using var path = points.GetEnumerator();
        if (!path.MoveNext()) return null;
        var previous = path.Current;
        double distance = 0;
        while (path.MoveNext())
        {
            var point = path.Current;
            if (!Allows(previous, point, now)) return null;
            distance += Vector3.Distance(previous, point);
            previous = point;
        }
        return distance;
    }

    private static bool InCorridor(Vector3 point, Vector3 start, Vector3 end)
    {
        var offset = end - start;
        float lengthSquared = offset.LengthSquared();
        float fraction = lengthSquared > 0
            ? Math.Clamp(Vector3.Dot(point - start, offset) / lengthSquared, 0, 1)
            : 0;
        return Vector3.DistanceSquared(point, start + offset * fraction) <= CorridorYards * CorridorYards;
    }

    // Model the failed crossing as a small band ahead of the observed position on this floor.
    private static bool Crosses(BlockedPassage passage, Vector3 start, Vector3 end)
    {
        var from = start - passage.Point;
        var to = end - passage.Point;
        float entry = Vector2.Dot(new(from.X, from.Y), passage.Direction);
        float exit = Vector2.Dot(new(to.X, to.Y), passage.Direction);
        if (entry > 0 || exit < 0 || exit <= entry) return false;

        var intersection = Vector3.Lerp(from, to, -entry / (exit - entry));
        var lateral = new Vector2(-passage.Direction.Y, passage.Direction.X);
        return Math.Abs(intersection.Z) <= 1.25f &&
            Math.Abs(Vector2.Dot(new(intersection.X, intersection.Y), lateral)) <= 1.5f;
    }
}
