using Styx.Logic.Questing;

internal static class CompletedQuestHistoryTests
{
    public static void Run(Action<bool, string> check)
    {
        var history = new CompletedQuestHistory();
        var start = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        check(history.TryBeginRefresh(start), "a new character queries completed quests");
        history.Confirm(start, []);
        check(!history.TryBeginRefresh(start.AddSeconds(10)), "a confirmed empty quest history is cached");
        history.Invalidate();
        check(history.TryBeginRefresh(start.AddSeconds(11)) && history.Ids.Count == 0 &&
            !history.TryBeginRefresh(start.AddSeconds(12)), "turn-in invalidation waits for a reply and rate-limits retries");
        history.Confirm(start.AddSeconds(12), [747]);
        history.Invalidate();
        check(history.TryBeginRefresh(start.AddSeconds(17)) && history.Ids.SequenceEqual([747u]),
            "an unanswered refresh retains the last verified quest history");
        history.RefreshFailed(start.AddSeconds(22));
        check(!history.TryBeginRefresh(start.AddSeconds(23)) && history.TryBeginRefresh(start.AddSeconds(27)),
            "an unanswered client query backs off from the end of the timeout");
        check(new CompletedQuestHistory().Ids.Count == 0, "quest history does not leak between character objects");
    }
}
