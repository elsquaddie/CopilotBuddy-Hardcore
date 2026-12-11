using System.IO;
using System.Text.Json;

namespace Bots.Hardcore;

internal sealed record LevelingGoal(uint QuestId, string Profile, uint Map, uint Zone, int Class)
{
    public static bool CheckUnmarkedGiver(bool catalogOffer, bool unmarked, double distance, bool checkedAlready) =>
        catalogOffer && unmarked && distance <= 12 && !checkedAlready;

    public static CatalogQuestCandidate? ExperienceCandidate(int level, IEnumerable<CatalogQuestCandidate> candidates, bool opportunity) =>
        !opportunity || candidates.Any(q => q.Ready) ? null : candidates
            .Where(q => q.CanWork && q.WorkOrder != int.MaxValue && q.MinimumLevel <= level + 1 && q.QuestLevel > Math.Max(2, level) && q.QuestLevel <= level + 1)
            .OrderBy(q => q.WorkOrder).ThenBy(q => q.Id).Select(q => (CatalogQuestCandidate?)q).FirstOrDefault();

    public bool Valid(string profile, uint map, uint zone, int playerClass, IEnumerable<CatalogQuestCandidate> candidates) =>
        QuestId != 0 && Profile == profile && Map == map && Zone == zone && Class == playerClass &&
        candidates.Any(q => q.Id == QuestId && (q.Ready || q.CanWork));

    public static uint? Pick(int level, IReadOnlyCollection<CatalogQuestCandidate> candidates, LevelingGoal? goal)
    {
        var ready = CatalogQuestSelection.Choose(level, candidates.Where(q => q.Ready));
        if (ready != null) return ready;
        if (goal != null && candidates.Any(q => q.Id == goal.QuestId && q.CanWork &&
            level >= q.MinimumLevel && EasyContent.QuestAllowed(level, q.QuestLevel))) return goal.QuestId;
        return CatalogQuestSelection.Choose(level, candidates);
    }

    public static LevelingGoal? Load(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<LevelingGoal>(File.ReadAllText(path)) : null;

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
}
