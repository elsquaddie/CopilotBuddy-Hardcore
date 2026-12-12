using System.Numerics;
using Bots.Hardcore;

internal static class PlayerbotsQuestPlannerTests
{
    public static void Run(Action<bool, string> check)
    {
        CatalogQuestCandidate current = new(747, false, true, 1, 2, 400);
        CatalogQuestCandidate handIn = new(3094, true, false, 1, 1, 18);
        CatalogQuestCandidate next = new(750, false, true, 1, 3, 50);

        check(PlayerbotsQuestPlanner.Choose(3, [current, handIn], 747, true, true).QuestId == 3094,
            "Playerbots mode turns in a nearby completed quest before interrupting its route for an offer");
        check(PlayerbotsQuestPlanner.Choose(3, [current, handIn with { Distance = 400 }], 747, false, true).QuestId == 747 &&
            CatalogQuestSelection.Choose(3, [current], localOffer: true) == null,
            "Playerbots mode continues eligible journal work when Balance Questing would take the nearby offer");
        check(PlayerbotsQuestPlanner.Choose(3, [next], 747, true, true).QuestId == 750 &&
            PlayerbotsQuestPlanner.Choose(3, [next], 747, false, true).QuestId == 750,
            "Playerbots chooses another actionable journal quest before continuing a visit or inspecting a new offer");
        check(PlayerbotsQuestPlanner.Choose(3, [], 747, true, true).Action == PlayerbotsQuestAction.ContinueVisit &&
            PlayerbotsQuestPlanner.Choose(3, [], 747, false, true).Action == PlayerbotsQuestAction.InspectNearbyOffer,
            "Playerbots mode keeps a live visit before inspecting a new giver and releases a failed visit");
        check(PlayerbotsQuestPlanner.Choose(3, [current with { QuestLevel = 6 }, next], 747, false, false).QuestId == 750 &&
            PlayerbotsQuestPlanner.Choose(3, [], 747, false, false).Action == PlayerbotsQuestAction.Search,
            "Playerbots mode falls back to another eligible quest and then to ordinary world search");
        var mode = new HardcoreModeSwitch();
        mode.Reset(HardcoreMode.Questing);
        mode.Request(HardcoreMode.PlayerbotsQuesting);
        check(!mode.Apply(ready: false) && mode.Current == HardcoreMode.Questing && mode.Apply(ready: true) &&
            mode.Current == HardcoreMode.PlayerbotsQuesting,
            "a queued switch to Playerbots planning waits for a safe transition");

        CatalogVisit[] destinations = [new(new(10, false, 400), 400, 1, 5), new(new(11, false, 405), 405, 30, 700),
            new(new(12, false, 357), 357, 35, 1100), new(new(13, false, 440), 440, 40, 100),
            new(new(14, false, 406), 406, 25, 900), new(new(15, false, 406), 406, 25, 950)];
        check(PlayerbotsQuestPlanner.NextZones(destinations, 400, 36).SequenceEqual([405u, 406u, 357u]),
            "world leveling finds eligible neighboring zones beyond the starter route and never revisits the current zone");
        check(PlayerbotsQuestPlanner.NextZones(destinations, 400, 36, giver => giver.Entry != 11).First() == 406,
            "world leveling skips a previously rejected giver before choosing a zone");
        check(PlayerbotsQuestPlanner.NextExpansionMap(1, 57) == null &&
            PlayerbotsQuestPlanner.NextExpansionMap(1, 58) == 530 &&
            PlayerbotsQuestPlanner.NextExpansionMap(530, 67) == null &&
            PlayerbotsQuestPlanner.NextExpansionMap(530, 68) == 571 &&
            PlayerbotsQuestPlanner.NextExpansionMap(1, 68) == 571 &&
            PlayerbotsQuestPlanner.NextExpansionMap(571, 79) == null,
            "world leveling prefers the reachable expansion bracket instead of remaining on the starter continent");
        check(PlayerbotsQuestPlanner.NextExpansionMap(1, 58, hasNearbyHandIn: true) == null &&
            PlayerbotsQuestPlanner.NextClassicMap(1, 57, []) == 0 && PlayerbotsQuestPlanner.NextClassicMap(0, 58, []) == null,
            "a nearby quest reward takes priority and Classic travel is the pre-expansion fallback");
        var cougarQuest = new CatalogQuestCandidate(750, false, true, 2, 3, double.PositiveInfinity);
        check(PlayerbotsQuestPlanner.NextClassicMap(1, 3, [cougarQuest]) == null &&
            PlayerbotsQuestPlanner.NextClassicMap(1, 3, [cougarQuest with { CanWork = false }]) == 0,
            "a temporarily deferred but actionable Mulgore quest suppresses speculative sailing");
        check(PlayerbotsQuestPlanner.DeliveryItem(1656) == 7626 && PlayerbotsQuestPlanner.DeliveryItem(750) == 0 &&
            PlayerbotsQuestPlanner.Choose(3, [new(1656, true, false, 3, 5, 650)], null, false, true).QuestId == 1656,
            "the issued Mulgore parcel can be delivered below the quest level when ready");

        var combat = new FightPolicy();
        var frame = new FightFrame(true, 31, false, 100, 100, []);
        check(combat.Decide(frame).Action == CombatAction.Stop &&
            combat.Decide(frame, 80).Action == CombatAction.YieldToQuest &&
            combat.Decide(frame with { Level = 80 }, 80).Action == CombatAction.Stop,
            "full leveling proceeds past 30 and stops at its own cap");
        check(!ExperienceTarget.Eligible(70, 5000, 61, 2000) && ExperienceTarget.Eligible(70, 5000, 62, 2000),
            "full leveling does not farm grey mobs after the starter bracket");

        var pulls = new PullBackoff();
        var playerbots = HardcoreMode.PlayerbotsQuesting;
        check(pulls.CanHunt(21, 0, 3, 93, 3, 95, playerbots) &&
            ExperienceTarget.Eligible(3, 93, 3, 95, playerbots) &&
            !pulls.CanHunt(21, 0, 3, 93, 3, 95) && !ExperienceTarget.Eligible(3, 93, 3, 95),
            "Playerbots can choose a same-level cougar for the journal or XP even above the Hardcore HP cap");
        pulls.Defer(21, 1);
        check(!pulls.CanHunt(21, 2, 3, 93, 3, 95, playerbots) && pulls.CanHunt(22, 2, 3, 93, 3, 95, playerbots) &&
            !pulls.CanHunt(23, 2, 3, 93, 4, 95, playerbots) && !pulls.CanHunt(24, 2, 3, 93, 3, 0, playerbots),
            "Playerbots backs off an obstructed cougar and leaves other eligible spawns available");

        IReadOnlySet<ulong> ignored = new HashSet<ulong> { 21 };
        TravelPoint[] casting = [new(Vector2.Zero, 0), new(Vector2.Zero, 2)];
        var wolf = new ThreatTrack(25, 2958, 6, new(20, 0), Vector2.Zero, 20);
        var radii = new RadiusBook([]);
        bool ClearToOpen(HardcoreMode mode, ThreatTrack nearby) => PullPolicy.AllowsCastingPosition(mode,
            Corridor.Blocker(casting, [nearby], radii, 1, 3, ignored, 60).HasValue, () => false);
        check(ClearToOpen(playerbots, wolf with { Position = new(61, 0) }) &&
            !ClearToOpen(playerbots, wolf) && !ClearToOpen(HardcoreMode.Questing, wolf with { Position = new(61, 0) }),
            "Playerbots can open without a retreat route when the wolf is far, and refuses when it threatens the caster");

        var sameLevelFight = frame with { Level = 3, Candidate = 21, PullClear = true };
        check(combat.Decide(sameLevelFight with { Health = 89 }, 80).Action == CombatAction.Recover &&
            combat.Decide(sameLevelFight with { Mana = 64 }, 80).Action == CombatAction.Recover &&
            combat.Decide(sameLevelFight, 80).Action == CombatAction.Attack,
            "a cleared same-level pull starts after the druid recovers health and mana");

        Vector3 groveGoal = new(-3066, 69, 79), groveStep = new(-3087, -65, 62), groveStart = new(-3086, -71, 61);
        var waypoint = new TravelWaypoint(1, groveGoal, groveStep, Until: 12);
        check(waypoint.IsActive(1, groveGoal, groveStart, groveStep, 11) &&
            !waypoint.IsActive(1, groveGoal, groveStep, groveStep, 11) &&
            !waypoint.IsActive(1, groveGoal, groveStart, groveGoal, 11) &&
            !waypoint.IsActive(1, groveGoal + Vector3.UnitY * 3, groveStart, groveStep, 11) &&
            !waypoint.IsActive(1, groveGoal, groveStart, groveStep, 12),
            "keep a moving forest waypoint until arrival, a changed click or goal, or expiration");

        var corpseRun = new CorpseRecovery(0);
        check(corpseRun.Choose(0, false, false, false, false) == CorpseRecoveryAction.Release &&
            corpseRun.Choose(1, false, false, false, false) == CorpseRecoveryAction.Wait &&
            corpseRun.Choose(2, true, false, false, false) == CorpseRecoveryAction.Wait &&
            corpseRun.Choose(3, true, true, false, false) == CorpseRecoveryAction.Approach,
            "corpse recovery rate-limits release and only moves after observing a corpse location");
        check(corpseRun.Choose(4, true, true, true, false) == CorpseRecoveryAction.Wait &&
            corpseRun.Choose(6, true, true, true, true) == CorpseRecoveryAction.Retrieve &&
            corpseRun.Choose(7, true, true, true, true) == CorpseRecoveryAction.Wait &&
            corpseRun.Choose(601, true, true, true, true) == CorpseRecoveryAction.Expired,
            "corpse recovery requires the live retrieve conditions and never loops indefinitely");
    }
}
