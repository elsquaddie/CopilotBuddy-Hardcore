using Bots.Hardcore;

internal static class CatalogQuestMechanicTests
{
    public static void Run(Action<bool, string> check)
    {
        check(CatalogQuestMechanics.Find(754) is QuestUseAt { Item: 5411, Focus: 2913 },
            "Winterhoof Cleansing uses the quest-provided totem at the correct focus");
        check(CatalogQuestMechanics.Find(11865) is QuestUseNearby trap &&
            trap.Item == 35127 && trap.Targets.Contains(187982u) && !trap.Targets.Contains(25835u),
            "Unfit for Death visits traps and never treats the journal credit as a creature to kill");
        check(CatalogQuestMechanics.Find(6127) is QuestUseAt { Item: 15842, Focus: 177745, RequireVisibleFocus: true },
            "the Dreadmist Peak sampler requires its live spell focus before item use");
        check(CatalogQuestMechanics.IsUnsupported(12886) && CatalogQuestMechanics.Find(12886) == null,
            "the harpoon encounter cannot fall back to a normal kill objective");

        var attempt = new CatalogQuestAttempt(CatalogQuestMechanics.Find(11865)!, 100);
        check(attempt.Observe(active: true, completed: false, failed: false, 0, 100) == QuestAttemptState.Running,
            "an active scripted quest begins with its journal state");
        attempt.RecordAction(44, 101);
        check(!attempt.CanAct(102) && !attempt.CanUseTarget(44, 107) && attempt.CanUseTarget(45, 107),
            "item use waits for the client and avoids repeating the same target");
        check(attempt.Observe(true, false, false, 0, 101 + CatalogQuestAttempt.NoProgressSeconds) == QuestAttemptState.Deferred,
            "sending an item command never counts as quest credit");

        attempt = new CatalogQuestAttempt(CatalogQuestMechanics.Find(11865)!, 100);
        check(attempt.Observe(true, false, false, 1, 139) == QuestAttemptState.Running && attempt.Progress == 1 &&
            attempt.Observe(true, false, false, 1, 141) == QuestAttemptState.Running,
            "a journal counter change refreshes the progress deadline");
        check(attempt.Observe(true, true, false, 1, 142) == QuestAttemptState.Complete &&
            attempt.Observe(false, false, false, 0, 142) == QuestAttemptState.Deferred &&
            attempt.Observe(true, false, true, 1, 142) == QuestAttemptState.Deferred,
            "the client quest journal controls completion, abandonment and failure");

        attempt = new CatalogQuestAttempt(CatalogQuestMechanics.Find(898)!, 0);
        attempt.ObserveEscortMovement(179);
        check(attempt.Observe(true, false, false, 0, 200) == QuestAttemptState.Running &&
            attempt.Observe(true, false, false, 0, 219) == QuestAttemptState.Deferred,
            "following an observed escort can continue without journal credit until movement stops");
    }
}
