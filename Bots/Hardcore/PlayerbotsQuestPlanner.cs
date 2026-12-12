namespace Bots.Hardcore;

internal enum PlayerbotsQuestAction { Search, WorkJournal, ContinueVisit, InspectNearbyOffer }

internal readonly record struct PlayerbotsQuestPlan(PlayerbotsQuestAction Action, uint? QuestId = null);

internal static class PlayerbotsQuestPlanner
{
    public static uint DeliveryItem(uint questId) => questId == 1656 ? 7626u : 0;

    public static uint? NextExpansionMap(uint currentMap, int level, bool hasNearbyHandIn = false) =>
        (currentMap, level, hasNearbyHandIn) switch
        {
            (0 or 1 or 530, >= 68, false) => 571,
            (0 or 1, >= 58, false) => 530,
            _ => null
        };

    public static uint? NextClassicMap(uint currentMap, int level, IReadOnlyCollection<CatalogQuestCandidate> localJournal)
    {
        if (CatalogQuestSelection.Choose(level, localJournal).HasValue) return null;
        return (currentMap, level) switch
        {
            (0, < 58) => 1,
            (1, < 58) => 0,
            _ => null
        };
    }

    public static IEnumerable<uint> NextZones(IEnumerable<CatalogVisit> visits, uint currentZone, int level,
        Func<CatalogGiver, bool>? canVisit = null) => visits
        .Where(visit => visit.Zone != 0 && visit.Zone != currentZone && visit.Distance > 0 && double.IsFinite(visit.Distance) &&
            visit.RequiredLevel <= level && visit.MinimumLevel <= level && canVisit?.Invoke(visit.Giver) != false)
        .GroupBy(visit => visit.Zone)
        .OrderBy(zone => zone.Min(visit => visit.Distance))
        .ThenByDescending(zone => zone.Count())
        .ThenBy(zone => zone.Key)
        .Select(zone => zone.Key);

    public static PlayerbotsQuestPlan Choose(int level, IReadOnlyCollection<CatalogQuestCandidate> journal,
        uint? currentQuest, bool canContinueVisit, bool hasNearbyOffer)
    {
        if (CatalogQuestSelection.Choose(level, journal, localOffer: true) is { } nearbyHandIn)
            return new(PlayerbotsQuestAction.WorkJournal, nearbyHandIn);

        if (currentQuest is { } active && CatalogQuestSelection.Choose(level, journal.Where(q => q.Id == active && !q.Ready)) != null)
            return new(PlayerbotsQuestAction.WorkJournal, active);

        if (CatalogQuestSelection.Choose(level, journal) is { } quest)
            return new(PlayerbotsQuestAction.WorkJournal, quest);
        if (canContinueVisit) return new(PlayerbotsQuestAction.ContinueVisit);
        if (hasNearbyOffer) return new(PlayerbotsQuestAction.InspectNearbyOffer);
        return new(PlayerbotsQuestAction.Search);
    }
}
