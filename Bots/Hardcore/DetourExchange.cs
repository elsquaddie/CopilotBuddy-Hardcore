using System.IO;
using System.Numerics;
using System.Text.Json;

namespace Bots.Hardcore;

internal sealed record DetourOption(string Choice, double StepYards, double ForwardYards, double RiseYards = 0);
internal sealed record DetourReply(Guid Id, string Choice);
internal sealed record TravelLocation(double X, double Y, double Z);
internal sealed record TravelContext(uint Map, uint Zone, TravelLocation Origin, TravelLocation Goal,
    double GoalYards, string Task, string Blocker, uint BlockerEntry, int Attempt);
internal sealed record PriorityHint(Guid Id, DateTimeOffset ExpiresAt, string Choice, uint Map, uint Zone, int Level, TravelLocation? Goal = null)
{
    public string? Select(DateTimeOffset now, uint map, uint zone, int level) =>
        Id != Guid.Empty && ExpiresAt > now && ExpiresAt <= now.AddSeconds(15) && Map == map && Zone == zone && Level == level &&
        Choice is "visit_vendor_now" or "defer_vendor_visit" or "check_class_training" or "scan_local_vendors" or
            "check_vendor_database" or "scan_ready_turnin" or "scan_catalog_quests" or "rescan_neutral_xp" or "probe_shallow_route" or "probe_contour_route" or
            "probe_surroundings" ? Choice : null;

    public bool MatchesGoal(TravelLocation current) => Goal is { } goal &&
        Vector3.DistanceSquared(new((float)goal.X, (float)goal.Y, (float)goal.Z),
            new((float)current.X, (float)current.Y, (float)current.Z)) <= 4;
}

internal sealed record DetourRequest(Guid Id, DateTimeOffset ExpiresAt, DetourOption[] Options, TravelContext? Context = null)
{
    public string? Select(DetourReply? reply, DateTimeOffset now) =>
        now < ExpiresAt && reply?.Id == Id && Options.Any(option => option.Choice == reply.Choice)
            ? reply.Choice
            : null;
}

internal sealed class DetourExchange(string directory)
{
    private string RequestPath => Path.Combine(directory, "detour-request.json");
    private string ResponsePath => Path.Combine(directory, "detour-response.json");

    public bool Publish(DetourRequest request)
    {
        string temporary = RequestPath + "." + request.Id.ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(request));
            File.Move(temporary, RequestPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public string? Read(DetourRequest request, DateTimeOffset now) => now < request.ExpiresAt ?
        request.Select(ReadReply<DetourReply>(ResponsePath), now) : null;

    public PriorityHint? ReadPriority() => ReadReply<PriorityHint>(Path.Combine(directory, "priority-response.json"));

    private static T? ReadReply<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length is <= 0 or > 1024) return null;
            var body = new byte[(int)file.Length];
            file.ReadExactly(body);
            return JsonSerializer.Deserialize<T>(body);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

internal sealed class TravelProgress
{
    private Vector2 _anchor;
    private double? _since;

    public void Reset() => _since = null;

    public bool Stalled(Vector3 point, double now)
    {
        var position = new Vector2(point.X, point.Y);
        if (_since is not { } since || Vector2.DistanceSquared(_anchor, position) >= .64f)
        {
            _anchor = position;
            _since = now;
            return false;
        }
        return now - since >= 4;
    }
}
