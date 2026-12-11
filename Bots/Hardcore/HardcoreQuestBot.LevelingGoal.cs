using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Styx.Helpers;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private readonly LevelingDecisionClient _levelingDecisions = new();
    private LevelingGoal? _levelingGoal;
    private string _levelingProfile = "";
    private string? _levelingGoalPath;
    private bool _waitingForLevelingDecision;
    private uint? _experienceDecisionQuest;

    private static bool HasLevelingAdvisorKey()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENAI_API_KEY")) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENAI_API_KEY", EnvironmentVariableTarget.User))) return true;
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CopilotBuddy", "Secrets", "openai-api-key.txt");
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void ResetLevelingGoal(string? profilePath)
    {
        _levelingGoal = null;
        _levelingGoalPath = _characterHistoryPath == null ? null : _characterHistoryPath + ".goal";
        try
        {
            var profileBytes = profilePath != null && File.Exists(profilePath) ? File.ReadAllBytes(profilePath) : [];
            _levelingProfile = Convert.ToHexString(SHA256.HashData(profileBytes));
            if (_levelingGoalPath != null) _levelingGoal = LevelingGoal.Load(_levelingGoalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _levelingProfile = "";
            Logging.WriteDebug("[Hardcore] Leveling goal could not be loaded: {0}", ex.GetType().Name);
        }
    }

    private void ValidateLevelingGoal(uint map, uint zone, int playerClass, CatalogQuestCandidate[] candidates)
    {
        if (_levelingGoal == null || _levelingGoal.Valid(_levelingProfile, map, zone, playerClass, candidates)) return;
        _levelingGoal = null;
        try { if (_levelingGoalPath != null) File.Delete(_levelingGoalPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Logging.WriteDebug("[Hardcore] Leveling goal could not be cleared: {0}", ex.GetType().Name); }
    }

    private void SetLevelingGoal(uint quest, uint map, uint zone, int playerClass)
    {
        var goal = new LevelingGoal(quest, _levelingProfile, map, zone, playerClass);
        if (_levelingGoal == goal) return;
        _levelingGoal = goal;
        if (_levelingGoalPath == null || _levelingProfile.Length == 0) return;
        try { goal.Save(_levelingGoalPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Logging.WriteDebug("[Hardcore] Leveling goal could not be saved: {0}", ex.GetType().Name); }
    }

    private uint? ChooseLevelingQuest(int level, uint map, uint zone, int playerClass, CatalogQuestCandidate[] candidates)
    {
        _waitingForLevelingDecision = false;
        _experienceDecisionQuest = null;
        var local = LevelingGoal.Pick(level, candidates, _levelingGoal);
        if (!_options.EnableLevelingDecisions || !HasLevelingAdvisorKey() || _levelingGoal != null || candidates.Any(q => q.Ready)) return local;
        var eligible = candidates.Where(q => q.CanWork && level >= q.MinimumLevel && EasyContent.QuestAllowed(level, q.QuestLevel))
            .OrderBy(q => q.WorkOrder).ThenBy(q => q.Id).Take(8).ToArray();
        bool opportunity = _options.EnableNeutralExperience && _options.AllowNeutralPulls && _scene.PotentialAssistants.Any(unit =>
            unit.Distance is >= 6 and <= 29 && unit.IsNeutral && !unit.IsHostile && !unit.Elite && !unit.IsPet && !unit.IsCritter &&
            !unit.IsQuestGiver && !unit.IsVendor && !unit.IsTrainer &&
            unit.CreatureType is not (Styx.WoWCreatureType.Totem or Styx.WoWCreatureType.NonCombatPet or Styx.WoWCreatureType.GasCloud) &&
            ExperienceTarget.Eligible(level, _scene.Me.MaxHealth, unit.Level, unit.MaxHealth) && AssessPull(unit) == null);
        var experience = LevelingGoal.ExperienceCandidate(level, candidates, opportunity);
        if (eligible.Length + (experience.HasValue ? 1 : 0) < 2 || eligible.Length == 0) return local;
        var journal = _scene.Me.QuestLog.GetAllQuests().ToDictionary(q => q.Id);
        var options = eligible.Select(q => new LevelingOption($"quest_{q.Id}", q.Id, q.QuestLevel, q.WorkOrder,
            DescribeQuest(q, level, journal[q.Id]))).ToList();
        if (experience is { } xp) options.Add(new($"xp_until_{xp.Id}", xp.Id, xp.QuestLevel, xp.WorkOrder,
            $"Gain experience to level {xp.QuestLevel} for route quest {xp.Id}; suitable neutral target observed nearby"));
        var state = $"{_levelingProfile}:{Path.GetFileName(_characterHistoryPath)}:{playerClass}:{level}:{map}:{zone}:" +
            string.Join(',', eligible.Select(q => $"{q.Id}-{q.QuestLevel}-{q.WorkOrder}"));
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state)));
        var chosen = _levelingDecisions.Choose(Path.Combine(Logging.ApplicationPath, "Hardcore"), key, level, map, zone, 0, options);
        if (chosen != null && options.FirstOrDefault(o => o.Choice == chosen) is { } match)
        {
            if (chosen.StartsWith("xp_until_", StringComparison.Ordinal)) { _experienceDecisionQuest = match.QuestId; return local; }
            return match.QuestId;
        }
        _waitingForLevelingDecision = _levelingDecisions.IsPending;
        return _waitingForLevelingDecision ? null : local;
    }

    private string DescribeQuest(CatalogQuestCandidate candidate, int level, Styx.Logic.Questing.PlayerQuest quest)
    {
        var objectives = quest.GetObjectives().Where(o => o.ID > 0 && o.Count > 0).Take(3)
            .Select(o => $"{o.Type} {o.ID} need {o.Count}");
        string route = _catalog.Any(p => p.Pickup.QuestId == candidate.Id) ? "route" : "journal";
        return $"{route}; level difference {candidate.QuestLevel - level}; {string.Join(", ", objectives)}";
    }
}
