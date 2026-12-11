using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Bots.Hardcore;

internal sealed record LevelingOption(string Choice, uint QuestId, int QuestLevel, int WorkOrder, string Description);
internal sealed record LevelingRequest(Guid Id, DateTimeOffset ExpiresAt, int Level, uint Map, uint Zone,
    uint ActiveQuest, LevelingOption[] Options);
internal sealed record LevelingReply(Guid Id, string Choice);

internal sealed class LevelingDecisionClient
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan WriteInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private string? _state;
    private string? _choice;
    private LevelingRequest? _request;
    private long _started;
    private long _lastWrite;
    private long _lastPoll;
    private bool _hasWritten;
    public bool IsPending { get; private set; }

    public string? Choose(string folder, string stateKey, int level, uint map, uint zone, uint activeQuest,
        IReadOnlyList<LevelingOption> options)
    {
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrEmpty(stateKey) || options.Count < 2 ||
            options.Any(o => o == null || string.IsNullOrWhiteSpace(o.Choice)) ||
            options.Select(o => o.Choice).Distinct(StringComparer.Ordinal).Count() != options.Count)
        {
            _state = null;
            IsPending = false;
            return null;
        }

        var snapshot = options.ToArray();
        string state = JsonSerializer.Serialize(new { folder, stateKey, level, map, zone, activeQuest, snapshot });
        long now = Stopwatch.GetTimestamp();
        if (_state != state)
        {
            _state = state;
            _choice = null;
            _request = null;
            _started = now;
            _lastPoll = 0;
            IsPending = true;
        }
        if (!IsPending) return _choice;
        if (Stopwatch.GetElapsedTime(_started, now) >= Timeout)
        {
            IsPending = false;
            return null;
        }
        if (_request == null)
        {
            if (_hasWritten && Stopwatch.GetElapsedTime(_lastWrite, now) < WriteInterval) return null;
            var request = new LevelingRequest(Guid.NewGuid(), DateTimeOffset.UtcNow + (Timeout - Stopwatch.GetElapsedTime(_started, now)),
                level, map, zone, activeQuest, snapshot);
            if (!Publish(folder, request)) { IsPending = false; return null; }
            _request = request;
            _lastWrite = now;
            _hasWritten = true;
        }
        if (_lastPoll != 0 && Stopwatch.GetElapsedTime(_lastPoll, now) < PollInterval) return null;
        _lastPoll = now;
        var reply = ReadReply(folder);
        if (reply?.Id == _request.Id && _request.Options.Any(o => o.Choice == reply.Choice))
        {
            _choice = reply.Choice;
            IsPending = false;
        }
        return _choice;
    }

    private static bool Publish(string folder, LevelingRequest request)
    {
        string path = Path.Combine(folder, "leveling-request.json");
        string temporary = path + "." + request.Id.ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(request));
            File.Move(temporary, path, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
    }

    private static LevelingReply? ReadReply(string folder)
    {
        try
        {
            using var file = File.Open(Path.Combine(folder, "leveling-response.json"), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            if (file.Length is <= 0 or > 1024) return null;
            var body = new byte[(int)file.Length];
            file.ReadExactly(body);
            return JsonSerializer.Deserialize<LevelingReply>(body);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
