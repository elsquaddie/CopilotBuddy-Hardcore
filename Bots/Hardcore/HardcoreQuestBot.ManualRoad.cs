using System.IO;
using System.Numerics;
using System.Text.Json;
using Styx.Helpers;
using Styx.Logic.Pathing;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private sealed record ManualRoadCoordinate(float? X, float? Y, float? Z);
    private sealed record ManualRoadFile(uint? Map, ManualRoadCoordinate?[]? Points);
    private (uint Map, Vector3[] Points)? _manualRoad;
    private (int Index, double Until)? _rejectedRoadAnchor;
    private double _nextRoadReport;

    private void LoadManualRoad()
    {
        _manualRoad = null;
        _rejectedRoadAnchor = null;
        _nextRoadReport = 0;
        string path = Path.Combine(Logging.ApplicationPath, "Hardcore", "manual-road.json");
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length > 64 * 1024 ||
                JsonSerializer.Deserialize<ManualRoadFile>(input) is not { Map: uint map, Points.Length: >= 2 and <= 160 } road)
                throw new InvalidDataException("Expected one map and between 2 and 160 road points.");

            var points = new Vector3[road.Points.Length];
            for (int index = 0; index < points.Length; index++)
            {
                if (road.Points[index] is not { X: float x, Y: float y, Z: float z } ||
                    !HardcoreTelemetry.Valid(new WoWPoint(x, y, z)))
                    throw new InvalidDataException("A road point has invalid coordinates.");
                points[index] = new(x, y, z);
            }
            _manualRoad = (map, points);
            Logging.WriteDebug("[Hardcore] Loaded {0} recorded road points on map {1}.", points.Length, map);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Logging.WriteDebug("[Hardcore] Recorded road could not be read: {0}", ex.Message);
        }
    }

    private void LogManualRoadStep(WoWPoint goal, WoWPoint step)
    {
        if (_scene.Now < _nextRoadReport) return;
        _nextRoadReport = _scene.Now + 5;
        Logging.WriteDebug("[HardcoreRoad] Following a verified step {0} toward {1}.", step, goal);
    }

    private bool TryManualRoadStep(WoWPoint goal, out WoWPoint step)
    {
        step = WoWPoint.Zero;
        if (_manualRoad is not { } road || _scene.Me.MapId != road.Map)
            return false;
        Vector3 here = _scene.Me.Location;
        Vector3 target = goal;
        float distanceToGoal = Vector3.DistanceSquared(here, target);
        if (distanceToGoal <= 24 * 24)
            return false;

        var (start, end) = LocateOnManualRoad(road.Points, here, target);
        if (start < 0 || end < 0 || Math.Abs(end - start) < 1)
            return false;
        int direction = end > start ? 1 : -1;
        int anchor = direction > 0 ? (int)Math.Floor(start) + 1 : (int)Math.Ceiling(start) - 1;
        int last = direction > 0 ? (int)Math.Ceiling(end) : (int)Math.Floor(end);

        // Skip points already reached, keeping the recorded order.
        while ((last - anchor) * direction >= 0 &&
            Vector3.DistanceSquared(here, road.Points[anchor]) <= 3 * 3)
            anchor += direction;

        if ((last - anchor) * direction < 0 ||
            _rejectedRoadAnchor is { } rejected && rejected.Index == anchor && _scene.Now < rejected.Until)
            return false;
        Vector3 point = road.Points[anchor];
        if (Vector3.DistanceSquared(here, point) > 20 * 20 || Vector3.DistanceSquared(point, target) >= distanceToGoal)
            return false;
        if (TryStep(new WoWPoint(point.X, point.Y, point.Z), NoTarget, out var next) &&
            Vector3.DistanceSquared(next, target) < distanceToGoal)
        {
            step = next;
            return true;
        }
        _rejectedRoadAnchor = (anchor, _scene.Now + 1);
        return false;
    }

    private static (float Here, float Goal) LocateOnManualRoad(Vector3[] points, Vector3 here, Vector3 goal)
    {
        float closestHere = 12 * 12;
        float closestGoal = 48 * 48;
        float hereIndex = -1;
        float goalIndex = -1;
        for (int index = 0; index < points.Length - 1; index++)
        {
            Vector3 origin = points[index];
            Vector3 span = points[index + 1] - origin;
            float spanSquared = span.LengthSquared();
            if (spanSquared is < .01f or > 24 * 24)
                continue;

            float alongHere = Math.Clamp(Vector3.Dot(here - origin, span) / spanSquared, 0, 1);
            float distanceHere = Vector3.DistanceSquared(here, origin + alongHere * span);
            if (distanceHere <= closestHere)
            {
                closestHere = distanceHere;
                hereIndex = index + alongHere;
            }
            float alongGoal = Math.Clamp(Vector3.Dot(goal - origin, span) / spanSquared, 0, 1);
            float distanceGoal = Vector3.DistanceSquared(goal, origin + alongGoal * span);
            if (distanceGoal <= closestGoal)
            {
                closestGoal = distanceGoal;
                goalIndex = index + alongGoal;
            }
        }
        return (hereIndex, goalIndex);
    }
}
