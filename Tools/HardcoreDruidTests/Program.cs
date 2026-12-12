using System.Numerics;
using Bots.Hardcore;
using TreeSharp;

if (args is ["--replay", var path, var first, var last])
{
    Bots.Hardcore.Replay.CombatReplay.Run(path, int.Parse(first), int.Parse(last));
    return;
}

int count = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine($"PASS: {message}");
    count++;
}
var retreatFrame = new FightFrame(true, 5, true, 52, 60,
    [new Threat(7, false, 0, false, Health: 65)], CanHeal: true, HealCastMs: 1500,
    NearestEnemyYards: 9);
var trapped = new FightPolicy();
trapped.Retreat("patrol about to reach fight");
Check(trapped.Decide(retreatFrame).Action == CombatAction.Retreat &&
    trapped.Decide(retreatFrame with { Now = 2, NearestEnemyYards = 9.4 }).Action == CombatAction.Retreat &&
    trapped.Decide(retreatFrame with { Now = 3.1, NearestEnemyYards = 9.2 }).Action == CombatAction.Heal,
    "a stationary pursuit at nine yards gives way to a feasible heal");
var escaping = new FightPolicy();
escaping.Retreat("patrol about to reach fight");
Check(escaping.Decide(retreatFrame with { NearestEnemyYards = 3.5 }).Action == CombatAction.Retreat &&
    escaping.Decide(retreatFrame with { Now = 2, NearestEnemyYards = 5.7 }).Action == CombatAction.Retreat &&
    escaping.Decide(retreatFrame with { Now = 3.1, NearestEnemyYards = 7.0 }).Action == CombatAction.Retreat &&
    escaping.Decide(retreatFrame with { Now = 4.2, NearestEnemyYards = 8.5 }).Action == CombatAction.Retreat,
    "a verified gain in separation keeps retreating while the pursuer falls behind");
var regained = new FightPolicy();
regained.Retreat("patrol about to reach fight");
regained.Decide(retreatFrame with { NearestEnemyYards = 3.4, Health = 90 });
regained.Decide(retreatFrame with { Now = 2.1, NearestEnemyYards = 7.7, Health = 90 });
regained.Decide(retreatFrame with { Now = 4.2, NearestEnemyYards = 3.4, Health = 84 });
Check(regained.Decide(retreatFrame with { Now = 6.3, NearestEnemyYards = 7.8, Health = 84 }).Action == CombatAction.Retreat,
    "recovering a recently lost gap earns one more retreat window");
FightDecision RetreatWithPressure(bool stillMelee)
{
    var policy = new FightPolicy();
    policy.Decide(retreatFrame with { Now = 1, Health = 90 });
    policy.Retreat("patrol about to reach fight");
    var pressured = retreatFrame with
    {
        Now = 2, NearestEnemyYards = 3.5, Health = 66.2, HealthLossPerSecond = 12.7,
        Engaged = [retreatFrame.Engaged[0] with { MeleeRange = stillMelee }]
    };
    var first = policy.Decide(pressured);
    if (first.Action != CombatAction.Retreat) return first;
    policy.Decide(pressured with { Now = 4, NearestEnemyYards = 5.5, HealthLossPerSecond = 0 });
    return policy.Decide(pressured with { Now = 6, NearestEnemyYards = 7.1, Health = 59.6, HealthLossPerSecond = 3.6 });
}
Check(RetreatWithPressure(stillMelee: true).Action == CombatAction.Heal &&
    RetreatWithPressure(stillMelee: false).Action == CombatAction.Retreat,
    "a pursuer still landing blows can make the heal urgent despite an increasing gap");
var sample = new RadiusSample(1, 42, 2, 22, 21, 7, .2);
var book = new RadiusBook([sample, sample, sample]);
Check(Math.Abs(book.Radius(1, 42, 2)!.Value - 27.4) < .01, "measured radius includes lag and margin");
Check(book.Radius(1, 42, 3) == null && book.Radius(0, 42, 2) == null, "recalibrate harder levels and different maps");
Check(book.Radius(1, 42, 1) == book.Radius(1, 42, 2), "use a calibrated harder bracket conservatively");
Check(!book.Add(sample with { Delay = double.NaN }) && !book.Add(sample with { Alert = 30 }), "reject corrupt and non-approach samples");
Check(new RadiusBook([sample, sample]).Radius(1, 42, 2) == null, "one or two encounters are insufficient");
HashSet<ulong> none = [];
var stationary = new ThreatTrack(7, 42, 14, new Vector2(0, 0), Vector2.Zero);
Check(Corridor.Blocker([new(new(-32, 0), 0), new(new(32, 0), 1)], [stationary], book, 1, 12, none, 60) == 7,
    "check segment interior even if the endpoints are clear");
var near = stationary with { Position = new(40, 0), Velocity = new(-6, 0) };
Check(Corridor.Blocker([new(Vector2.Zero, 0), new(Vector2.Zero, 2)], [near], book, 1, 12, none, 60) == 7,
    "predict moving patrol at cast completion");
Check(Corridor.Blocker([new(Vector2.Zero, 0)], [near with { Entry = 99 }], book, 1, 12, none, 60) == 7,
    "unknown radius blocks local encounter using safety envelope");
var seedStep = new TravelPoint[] { new(new(-2583.36f, -387.36f), 0), new(new(-2590.62f, -392.64f), 1.5) };
var prairieMob = new ThreatTrack(7, 2969, 5, new(-2605.5063f, -442.49246f), Vector2.Zero, 20);
Check(Corridor.Blocker(seedStep, [prairieMob], book, 1, 5, none, 60) == null &&
    Corridor.Blocker(seedStep, [prairieMob with { Position = seedStep[1].Position + new Vector2(0, -24) }], book, 1, 5, none, 60) == 7 &&
    Corridor.Blocker(seedStep, [prairieMob with { Velocity = new Vector2(0, 18) }], book, 1, 5, none, 60) == 7 &&
    Corridor.Blocker(seedStep, [prairieMob with { EstimatedAggroRange = null }], book, 1, 5, none, 60) == 7,
    "an uncalibrated normal mob allows the Mulgore seed approach unless close, approaching, or missing a range estimate");
Check(book.ForTrack(stationary with { EstimatedAggroRange = 5 }, 1, 12, 60).Source == "measured" &&
    book.ForTrack(prairieMob with { EstimatedAggroRange = double.NaN }, 1, 5, 60) == (60, "unknown"),
    "prefer the server calibration and fall back conservatively on an invalid stock estimate");
var cougarStep = new TravelPoint[] { new(new(-3083.66f, -.41f), 0), new(new(-3089.48f, -7.11f), 1.5) };
var wolfPosition = new Vector2(-3144.265f, 5.312f);
double wolfDistance = Vector2.Distance(cougarStep[0].Position, wolfPosition);
var wolf = new ThreatTrack(8, 2958, 6, wolfPosition, null,
    RadiusBook.CanEstimate(wolfDistance, 3, 6, elite: false, stealthed: false) ? 20 : null);
Check(book.ForTrack(wolf, 1, 3, 60) == (25, "CopilotBuddy") &&
    Corridor.Blocker(cougarStep, [wolf], book, 1, 3, none, 60) == null &&
    Corridor.Blocker(cougarStep, [wolf with { Position = cougarStep[1].Position + new Vector2(-20, 0) }], book, 1, 3, none, 60) == 8,
    "a normal Prairie Wolf three levels higher blocks a close path but not the recorded cougar approach");
Check(!RadiusBook.CanEstimate(wolfDistance, 3, 6, elite: true, stealthed: false) &&
    !RadiusBook.CanEstimate(wolfDistance, 3, 6, elite: false, stealthed: true) &&
    !RadiusBook.CanEstimate(wolfDistance, 3, 0, elite: false, stealthed: false) &&
    !RadiusBook.CanEstimate(wolfDistance, 3, 9, elite: false, stealthed: false),
    "keep the fallback for elite, stealth, unknown-level, and much stronger encounters");

var pulled = new SocialMob(1, 2961, 20, Vector2.Zero, true);
var yellow = new SocialMob(2, 2956, 20, new(9, 0), false);
var red = new SocialMob(3, 2989, 20, new(24, 0), true);
var distant = new SocialMob(4, 2990, 20, new(48, 0), true);
var rival = new SocialMob(5, 3035, 33, new(10, 0), true);
Check(SocialAggro.Find(pulled, [yellow, rival, distant], 1, []) == null,
    "a yellow neighbor and an unrelated red do not assist by proximity alone");
Check(SocialAggro.Find(pulled, [pulled, yellow, red], 1, []) is { Additional: 1 } direct &&
    direct.Path.SequenceEqual(new uint[] { 2961, 2989 }), "an allied aggressive neighbor can join the pull");
Check(SocialAggro.Find(pulled, [distant, red, yellow], 1, []) is { Additional: 2 } chain &&
    chain.Path.SequenceEqual(new uint[] { 2961, 2989, 2990 }), "trace a chain through the first helper past the target radius");
Check(SocialAggro.Find(pulled, [yellow, distant with { Position = new(32, 0) }], 1,
    [new(1, 2961, 2956)]) is { Additional: 2 } linked &&
    linked.Path.SequenceEqual(new uint[] { 2961, 2956, 2990 }), "a confirmed yellow helper can extend the chain");
Check(SocialAggro.Find(pulled, [yellow], 0, [new(1, 2961, 2956)]) == null &&
    SocialAggro.Find(pulled, [yellow], 1, [new(1, 2956, 2961)]) == null,
    "a confirmed link is specific to its map and direction");
Check(SocialAggro.Find(pulled, [red with { FactionTemplate = 0 }], 1, []) is { Additional: 1 },
    "keep the conservative assist estimate when an aggressive mob lacks faction data");

CatalogQuestCandidate[] mulgore =
[
    new(743, false, true, 7, 9, 12),
    new(745, false, true, 7, 9, 5),
    new(771, false, true, 5, 7, 30),
    new(767, false, false, 5, 2, 1)
];
var sweep = new CatalogSweep();
var authored = new CatalogQuestCandidate(747, false, true, 1, 2, 45, 3);
var competing = new CatalogQuestCandidate(750, false, true, 1, 2, 5, 8);
Check(CatalogQuestSelection.Choose(2, [competing, authored]) == 747 &&
    CatalogQuestSelection.Choose(2, [authored, competing with { Ready = true }]) == 750 &&
    CatalogQuestSelection.Choose(2, [competing, authored], localOffer: true) == null &&
    CatalogQuestSelection.Choose(4, [authored with { QuestLevel = 4 }, competing]) == 750,
    "follow authored work order among equally easy journal goals, after hand-ins, local offers and difficulty");
var highHunt = new CatalogQuestCandidate(750, false, true, 1, 4, 100, 13);
Check(LevelingGoal.CheckUnmarkedGiver(true, true, 7.3, false) &&
    !LevelingGoal.CheckUnmarkedGiver(true, true, 66, false) &&
    !LevelingGoal.CheckUnmarkedGiver(false, true, 7, false) &&
    !LevelingGoal.CheckUnmarkedGiver(true, true, 7, true),
    "check a nearby unmarked catalog giver once per availability epoch");
Check(LevelingGoal.ExperienceCandidate(3, [highHunt, authored], true)?.Id == 750 &&
    LevelingGoal.ExperienceCandidate(3, [highHunt, authored], false) == null &&
    LevelingGoal.ExperienceCandidate(3, [highHunt with { Ready = true }, authored], true) == null &&
    LevelingGoal.ExperienceCandidate(4, [highHunt, authored], true) == null,
    "offer experience only for a real nearby opportunity and a pending higher-level route quest");
var persistedGoal = new LevelingGoal(750, "profile", 1, 215, 11);
Check(persistedGoal.Valid("profile", 1, 215, 11, [highHunt]) &&
    !persistedGoal.Valid("other", 1, 215, 11, [highHunt]) &&
    !persistedGoal.Valid("profile", 1, 17, 11, [highHunt]) &&
    !persistedGoal.Valid("profile", 1, 215, 11, []) &&
    !persistedGoal.Valid("profile", 1, 215, 11, [highHunt with { CanWork = false }]),
    "persisted quest goals must match live character, profile, location and journal");
Check(LevelingGoal.Pick(3, [highHunt with { Ready = true }], persistedGoal) == 750 &&
    LevelingGoal.Pick(3, [highHunt with { QuestLevel = 3 }, authored], persistedGoal) == 750 &&
    LevelingGoal.Pick(2, [highHunt, authored], persistedGoal) == 747,
    "resume an eligible anchored quest without delaying a ready hand-in or selecting an unsafe quest");
int xpAttempts = 0;
bool TryXp(bool found) { xpAttempts++; return found; }
Check(CatalogQuestSelection.TryExperienceBeforeGiver(2, [highHunt], false, () => TryXp(true))?.Id == 750 && xpAttempts == 1 &&
    CatalogQuestSelection.TryExperienceBeforeGiver(2, [highHunt], false, () => TryXp(false)) == null && xpAttempts == 2 &&
    CatalogQuestSelection.TryExperienceBeforeGiver(2, [highHunt], true, () => TryXp(true)) == null && xpAttempts == 2 &&
    CatalogQuestSelection.TryExperienceBeforeGiver(2, [highHunt, authored], false, () => TryXp(true)) == null && xpAttempts == 2 &&
    CatalogQuestSelection.TryExperienceBeforeGiver(2, [highHunt, highHunt with { Ready = true }], false, () => TryXp(true)) == null && xpAttempts == 2 &&
    CatalogQuestSelection.TryExperienceBeforeGiver(2, [highHunt with { WorkOrder = int.MaxValue }], false, () => TryXp(true)) == null && xpAttempts == 2 &&
    CatalogQuestSelection.TryExperienceBeforeGiver(2, [highHunt with { CanWork = false }], false, () => TryXp(true)) == null && xpAttempts == 2 &&
    CatalogQuestSelection.TryExperienceBeforeGiver(2, [highHunt with { QuestLevel = 0 }], false, () => TryXp(true)) == null && xpAttempts == 2,
    "prefer verified experience only for a too-high authored quest, preserving offers, work, turn-ins and fallback");
CatalogQuestCandidate hunt = new(747, false, true, 1, 2, 3);
CatalogQuestCandidate note = new(3094, true, false, 1, 1, 42);
Check(CatalogQuestSelection.Choose(1, [hunt], localOffer: true) == null &&
    CatalogQuestSelection.Choose(1, [hunt, note], localOffer: true) == 3094 &&
    CatalogQuestSelection.Choose(1, [hunt, note with { Distance = 400 }], localOffer: true) == null &&
    CatalogQuestSelection.Choose(1, [hunt]) == 747,
    "Camp Narache: deliver the nearby ready note, collect local offers, then work the hunt before surveying the database");
Check(CatalogQuestSelection.NextZone(1, 215, 11) == 0 &&
    CatalogQuestSelection.NextZone(1, 215, 12) == 17 &&
    CatalogQuestSelection.NextZone(1, 1638, 12) == 17 &&
    CatalogQuestSelection.NextZone(0, 215, 12) == 0,
    "open the Barrens at level twelve from Mulgore or Thunder Bluff on Kalimdor");
var nearbyGiver = new CatalogGiver(2981, false);
var secondGiver = new CatalogGiver(3054, false);
var overseas = new CatalogRule(10, 10, 215, 0, 33, 1, 0);
Check(overseas.IsLocal(1, 215, false) && overseas.IsLocal(0, 33, true) &&
    !overseas.IsLocal(1, 33, true) && !overseas.IsLocal(0, 215, false),
    "use the correct continent separately for catalog pickups and turn-ins");
Check(sweep.Next([new(secondGiver, 331, 10, 1499), new(nearbyGiver, 17, 20, 120)], null, 12, 0, 0) == secondGiver &&
    sweep.Next([new(secondGiver, 331, 10, 1501)], null, 12, 0, 0) == null,
    "consider nearby level-appropriate givers when extending beyond the current zone");
var unfinishedTaskGiver = new CatalogGiver(6775, false, 215);
var unfinishedTaskVisit = new CatalogVisit(unfinishedTaskGiver, 215, 1, 349.3, MinimumLevel: 3);
Check(sweep.Next([unfinishedTaskVisit], 215, 1, 3, 0) == null &&
    sweep.Next([unfinishedTaskVisit], 215, 3, 3, 0) == unfinishedTaskGiver,
    "leave a distant catalogue-only offer until the quest reaches its safe level");
var trackedSweep = new CatalogSweep();
CatalogVisit[] shiftingDistances = [new(nearbyGiver, 215, 1, 71), new(secondGiver, 215, 1, 70)];
Check(trackedSweep.Next(shiftingDistances, 215, 3, 3, 0, current: nearbyGiver) == nearbyGiver,
    "keep travelling to the eligible giver when another becomes a yard closer");
trackedSweep.Checked(nearbyGiver, 10);
Check(trackedSweep.Next(shiftingDistances, 215, 3, 3, 1, current: nearbyGiver) == secondGiver,
    "give up the pinned destination when the route records a failure");
trackedSweep.Refresh(4, 1);
Check(trackedSweep.Next(shiftingDistances, 215, 4, 2, 2, current: nearbyGiver) == secondGiver &&
    trackedSweep.Next(shiftingDistances, 215, 4, 2, 10, current: nearbyGiver) == nearbyGiver,
    "turning in another quest keeps an unreachable giver deferred until the retry time");
var alternateSweep = new CatalogSweep();
var thirdGiver = new CatalogGiver(3338, false);
CatalogVisit[] crossZoneOffers = [new(nearbyGiver, 215, 1, 100), new(nearbyGiver, 215, 1, 101),
    new(secondGiver, 17, 1, 150), new(thirdGiver, 17, 1, 175)];
var checkedApproaches = new List<CatalogGiver>();
Check(alternateSweep.Next(crossZoneOffers, null, 12, 0, 0, canApproach: giver =>
    {
        checkedApproaches.Add(giver);
        return giver == secondGiver;
    }) == secondGiver && checkedApproaches.SequenceEqual([nearbyGiver, secondGiver]) &&
    alternateSweep.Next(crossZoneOffers, null, 12, 0, 1) == secondGiver,
    "try a verified alternative immediately and temporarily defer the unreachable giver");
Check(alternateSweep.Next(crossZoneOffers, null, 12, 0, 2, current: secondGiver,
    canApproach: _ => throw new InvalidOperationException("the active route is already under navigation")) == secondGiver &&
    alternateSweep.Next(crossZoneOffers, null, 12, 0, 600) == nearbyGiver,
    "keep an eligible current route and reconsider the blocked offer when its deferral expires");
var cappedSweep = new CatalogSweep();
int failedApproaches = 0;
CatalogVisit[] manyOffers = [.. crossZoneOffers, new(new(3339, false), 17, 1, 190)];
Check(cappedSweep.Next(manyOffers, null, 12, 0, 0, canApproach: _ => { failedApproaches++; return false; }) == null &&
    failedApproaches == 3 && cappedSweep.Next(manyOffers, null, 12, 0, 1)?.Entry == 3339,
    "check at most three distinct approaches per catalog scan");
var visits = new[] { new CatalogVisit(nearbyGiver, 215, 1, 35), new CatalogVisit(secondGiver, 215, 3, 80),
    new CatalogVisit(new(3338, false), 17, 10, 5) };
sweep.Refresh(5, 4);
Check(sweep.Next(visits, 215, 5, 24, 0) == nearbyGiver, "collect the nearest local offer before working owned quests");
sweep.Checked(nearbyGiver);
Check(sweep.Next(visits, 215, 5, 24, 1) == secondGiver && sweep.Next(visits, 215, 5, 25, 1) == null,
    "visit the second giver before objectives unless the journal is full");
sweep.Checked(secondGiver);
Check(sweep.Next(visits, 215, 5, 24, 2) == null, "yield to objectives after surveying the zone");
sweep.Refresh(5, 5);
Check(sweep.Next(visits, 215, 5, 24, 3) == nearbyGiver, "turn-in opens another pickup pass for follow-ups");
Check(CatalogQuestSelection.Choose(5, mulgore) == null && CatalogQuestSelection.Choose(10, mulgore) == 771 &&
    CatalogQuestSelection.Choose(12, mulgore) == 745 &&
    CatalogQuestSelection.Choose(5, [.. mulgore, new(746, true, false, 8, 10, 100)]) == 746,
    "prefer green quests, skip unsupported work, and turn in ready quests of any level");
CatalogQuestCandidate[] crossroads = [new(844, false, true, 10, 12, 5), new(1492, false, true, 9, 11, 30)];
Check(CatalogQuestSelection.Choose(12, crossroads) == 1492 &&
    CatalogQuestSelection.Choose(12, [crossroads[0]]) == 844 &&
    CatalogQuestSelection.Choose(12, [.. crossroads, new(100, false, true, 6, 9, 300)]) == 100 &&
    CatalogQuestSelection.Choose(10, crossroads) == null,
    "when the Barrens has no green objectives, try the easiest solo quest up to player level before grinding");
Check(EasyContent.QuestAllowed(1, 2) && !EasyContent.QuestAllowed(1, 3) && !EasyContent.QuestAllowed(8, -1) &&
    EasyContent.QuestAllowed(15, 2) && EasyContent.QuestAllowed(15, 13) && !EasyContent.QuestAllowed(15, 16),
    "permit starter and grey quests and reject unknown or higher levels after the start");
Check(PullPolicy.AllowsTarget(HardcoreMode.Questing, 20, 100, 12, 80) && !ExperienceTarget.Eligible(20, 100, 12, 80) &&
    !PullPolicy.AllowsTarget(HardcoreMode.Questing, 20, 100, 17, 91),
    "allow grey quest targets, reserve farming for XP, and check maximum health");

var corner = new Vector3(.284f, .3982f, .084f);
var route = new[] { new Vector3(.01f, .01f, .08f), corner, new Vector3(25, 21, 2) };
Check(TravelStep.First(Vector3.Zero, route) == corner,
    "follow a half-yard corner instead of cutting across the navmesh boundary");
Check(TravelStep.First(Vector3.Zero, [new Vector3(20, 0, 0)]) == new Vector3(9, 0, 0),
    "keep navigation click-to-move steps bounded to nine yards");
Check(TravelStep.First(Vector3.Zero, [new Vector3(0, 0, .1f)]) == null,
    "ignore height-only path points");
Check(TravelStep.BeforeBoundary(Vector3.Zero, new(6, 0, 0), new(6, 0, 0)) is { X: > 5 and < 6 } &&
    TravelStep.BeforeBoundary(Vector3.Zero, new(6, 0, 0), new(3, 0, 0)) == null,
    "move the test point inward from a mesh corner while preserving an intervening barrier");
Check(TravelStep.ShortApproach(Vector3.Zero, new(8.47f, .54f, 2.98f), new(5.39f, .34f, 1.89f)) is { X: > 3 and < 5 } &&
    TravelStep.ShortApproach(Vector3.Zero, new(8, 0, 2.8f), new(1.2f, 0, .4f)) == null,
    "try a shorter uphill approach before the observed navmesh boundary without crossing it");
Check(TravelStep.DetourProbes(Vector2.UnitX, 1).SequenceEqual([new(5, 2), new(3, 4), new(0, 7), new(4, 10)]) &&
    TravelStep.DetourProbes(Vector2.UnitX, -1).All(point => point.Y < 0) &&
    TravelStep.DetourProbes(Vector2.UnitX, 1, contourFirst: true).First() == new Vector2(0, 7),
    "sample both a narrow and a wide approach on each side of a blocked slope");
Check(TravelStep.DetourAdvanced(695.5, 689.9) &&
    !TravelStep.DetourAdvanced(689.9, 689.7) && !TravelStep.DetourAdvanced(689.9, 691.5),
    "continue a verified detour on the same side only after measurable progress towards the goal");
var failedSteps = new FailedDetourMemory();
var failedOrigin = new Vector3(-3078.3f, -96.9f, 49.9f);
var failedDestination = new Vector3(-3076.5f, -100.5f, 48.1f);
failedSteps.Remember(1, failedOrigin, failedDestination, 100);
Check(failedSteps.Contains(1, new(-3078.2f, -97, 49.8f), new(-3076.6f, -100.5f, 48.1f), 118) &&
    !failedSteps.Contains(2, failedOrigin, failedDestination, 118) &&
    !failedSteps.Contains(1, failedOrigin + new Vector3(3, 0, 0), failedDestination, 118) &&
    !failedSteps.Contains(1, failedOrigin, failedDestination + new Vector3(3, 0, 0), 118) &&
    !failedSteps.Contains(1, failedOrigin, failedDestination, 161),
    "remember a returned detour across goals only near the same endpoints, map and time");
Check(Math.Round(TravelStep.SlopeDegrees(Vector3.Zero, new(8.47f, .54f, 2.98f)), 1) == 19.3 &&
    Math.Round(TravelStep.SlopeDegrees(Vector3.Zero, new(6.32f, .39f, -2.5f)), 1) == -21.5,
    "measure grade from horizontal distance and signed elevation change");
Check(TravelStep.IsLocalMeshAnchor(Vector3.Zero, new(.4f, .2f, .25f)) &&
    !TravelStep.IsLocalMeshAnchor(Vector3.Zero, new(.8f, 0, .1f)) &&
    !TravelStep.IsLocalMeshAnchor(Vector3.Zero, new(.1f, 0, 1.2f)),
    "repair an edge ray origin only with a nearby mesh anchor on the same floor");
var survey = TravelStep.SurroundingProbes(Vector2.UnitX).ToArray();
Check(survey.Length == 8 && survey[0] == ("forward", new Vector2(4, 0)) &&
    survey.Any(sample => sample.Sector == "back" && sample.Offset.X < -3.9f) &&
    survey.Any(sample => sample.Sector == "right" && sample.Offset.Y < -3.9f),
    "survey both sides and the rear when a forward path is blocked");
var bodyRays = TravelStep.BodyRays(Vector3.Zero, new(5, 0, 0), .5f, 3).ToArray();
Check(bodyRays.Length == 9 && bodyRays.Max(ray => ray.End.X) == 5.5f &&
    bodyRays.Any(ray => ray.Start.Y == .5f) && bodyRays.Any(ray => ray.Start.Y == -.5f) &&
    bodyRays.Any(ray => ray.Start.Z > 2.5f), "trace the whole body width and head clearance with forward depth");
Check(TravelStep.CandidateSteps(Vector3.Zero, [new(.45f, 0, 0), new(3, 1, 0)]).Count() == 2,
    "make a later corner available for a separate verified step after a short corner is blocked");

Check(!CastReadiness.CanBegin(1500, moving: true, falling: false, clickWalking: false),
    "a timed cast waits for actual movement to end");
Check(!CastReadiness.CanBegin(1500, moving: false, falling: false, clickWalking: true),
    "a timed cast waits for the click-to-move command to stop");
Check(!CastReadiness.CanBegin(1500, moving: false, falling: true, clickWalking: false),
    "a timed cast waits until the character lands");
Check(Math.Abs(CastReadiness.AcknowledgementSeconds(80) - .12) < .001 &&
    CastReadiness.AcknowledgementSeconds(4000) == .4,
    "wait only for cast acknowledgement and bound the wait under high latency");
Check(CastReadiness.CanBegin(1500, moving: false, falling: false, clickWalking: false) &&
    CastReadiness.CanBegin(0, moving: true, falling: false, clickWalking: true),
    "cast while stationary and keep instant escape spells available");

Check(SoloFeralRotation.Form(19, bear: true, cat: false) == 5487 &&
    SoloFeralRotation.Form(20, bear: true, cat: true) == 768 &&
    SoloFeralRotation.Form(8, bear: false, cat: false) == 0,
    "choose a trained solo melee form for the druid's level");
Check(SoloFeralRotation.CanShift(86, 100, 30, 70) &&
    !SoloFeralRotation.CanShift(86, 99, 30, 70) && !SoloFeralRotation.CanShift(65, 100, 30, 70),
    "enter form only with health and mana for the next heal");
Check(SoloFeralRotation.CatSkills(4, 75, true, false, false).First() == 1079 &&
    SoloFeralRotation.CatSkills(4, 20, true, false, false).First() == 22568 &&
    !SoloFeralRotation.CatSkills(1, 70, false, false, false).Contains(1822) &&
    !SoloFeralRotation.CatSkills(1, 70, true, true, false).Contains(1822),
    "cat spends combo points and avoids immune targets and duplicate bleeds");
Check(!BalanceRotation.UseStarfire(true, distance: 6, mana: 75) &&
    !BalanceRotation.UseStarfire(false, distance: 6, mana: 75) &&
    !BalanceRotation.UseStarfire(false, distance: 25, mana: 75, freshTarget: false) &&
    BalanceRotation.UseStarfire(false, distance: 25, mana: 75),
    "save the long Starfire cast for a distant pull rather than a close fight");
Check(BalanceRotation.UseDamageOverTime(75, 75) &&
    !BalanceRotation.UseDamageOverTime(25, 75) &&
    !BalanceRotation.UseDamageOverTime(75, 15),
    "save mana when a damage-over-time spell is unlikely to pay off");
Check(BalanceRotation.CanSpendOnDamage(mana: 22, damageCost: 7, healReserve: 15, melee: true) &&
    !BalanceRotation.CanSpendOnDamage(mana: 21, damageCost: 7, healReserve: 15, melee: true) &&
    BalanceRotation.CanSpendOnDamage(mana: 21, damageCost: 7, healReserve: 0, melee: false),
    "preserve the next heal when melee is available and mana only buys one spell");
Check(!BalanceRotation.CanSpendOnDamage(mana: 10, damageCost: 5, healReserve: 10, melee: true) &&
    BalanceRotation.CanSpendOnDamage(mana: 15, damageCost: 5, healReserve: 10, melee: true) &&
    BalanceRotation.CanSpendOnDamage(mana: 10, damageCost: 5, healReserve: 10, melee: false),
    "preserve an affordable heal at full health when melee is available, without blocking ranged combat");
Check(TravelStep.CanJumpInZone(215) && !TravelStep.CanJumpInZone(1638) &&
    !TravelStep.CanJumpInZone(4395) && !TravelStep.CanJumpInZone(0),
    "enable travel jumps in Mulgore and suppress them in capitals or unknown zones");

var targetBackoff = new PullBackoff();
// Quest 747, level-two druid with 93 HP: two different spawns of entry 2955.
Check(targetBackoff.CanHunt(21, 0, 2, 93, 2, 55) && targetBackoff.CanHunt(22, 0, 2, 93, 1, 42) &&
    targetBackoff.CanHunt(24, 0, 3, 100, 3, 71) && !targetBackoff.CanHunt(25, 0, 3, 93, 4, 71) &&
    !targetBackoff.CanHunt(26, 0, 3, 93, 3, 90),
    "allow a same-level cougar within the existing HP limit, reject stronger or over-limit targets");
targetBackoff.Defer(22, 1);
Check(!targetBackoff.CanHunt(22, 2, 2, 93, 1, 42) && targetBackoff.CanHunt(23, 2, 2, 93, 1, 42),
    "an obstructed strider leaves the next level-one strider eligible for the same objective");
targetBackoff.Defer(7, 10);
targetBackoff.Defer(7, 25);
Check(targetBackoff.Contains(7, 20) && !targetBackoff.Contains(8, 20) && !targetBackoff.Contains(7, 35),
    "temporarily defer only the rejected target and allow a later retry");
var threat = new Vector3(15, 0, 0);
int checkedEscapes = 0;
var escape = TravelStep.PlanEscape(Vector3.Zero, threat, candidate =>
{
    checkedEscapes++;
    return checkedEscapes == 1 ? null : candidate;
});
Check(escape is Vector3 retreat && retreat.X < 0 && checkedEscapes == 2,
    "validate an alternate retreat step after restart without breadcrumbs");
Check(TravelStep.PlanEscape(Vector3.Zero, threat, _ => null) == null &&
    TravelStep.PlanEscape(Vector3.Zero, threat, _ => new Vector3(8, 0, 0)) == null,
    "do not open combat when the retreat fails validation or approaches the threat");

Vector2[] twoPursuers = [new(-4, 0), new(11, 5)];
var escapeFromPair = TravelStep.PlanEscape(Vector3.Zero, new(-4, 0, 0), point => point, twoPursuers);
Check(escapeFromPair is { Y: < 0 }, "choose the verified direction with more room from both pursuers");
Check(TravelStep.PlanEscape(Vector3.Zero, new(-4, 0, 0), point => point.Y >= 0 ? point : null, twoPursuers)
    is { Y: >= 0 }, "keep another escape direction when the wider one fails geometry");
var courtyardRoute = new QuestRoute();
courtyardRoute.EnterMap(1);
var courtyard = new Vector3(0, 3, 0);
var outsideWall = new Vector3(0, -4, 0);
var cornerAroundWall = new Vector3(6, -4, 0);
courtyardRoute.SetPath(Vector3.Zero, courtyard, [outsideWall, cornerAroundWall, new(6, 3, 0), courtyard]);
Check(courtyardRoute.NextCorner(Vector3.Zero, courtyard) == outsideWall &&
    courtyardRoute.NextCorner(new(0, -2, 0), courtyard) == outsideWall &&
    courtyardRoute.NextCorner(outsideWall, courtyard) == cornerAroundWall,
    "follow the ordered courtyard bypass even while distance to the goal grows");
Check(courtyardRoute.NextCorner(cornerAroundWall + new Vector3(0, 0, 6), courtyard) == null,
    "discard a cached route when the observed player is on another floor");

var doorway = new QuestRoute();
doorway.EnterMap(1);
var farSide = new Vector3(8, 0, 0);
var collision = new Vector3(4, 0, 0);
doorway.NoteStep(Vector3.Zero, farSide, 0);
Check(!doorway.Observe(collision, 1), "movement along the issued step renews the observation window");
for (int second = 2; second < 5; second++)
{
    doorway.NoteStep(collision, farSide, second);
    if (doorway.Observe(collision, second)) throw new InvalidOperationException("block marked before the stall window");
}
doorway.NoteStep(collision, farSide, 5);
Check(doorway.Observe(collision, 5) && !doorway.Allows(Vector3.Zero, farSide, 5) &&
    !doorway.Allows(new(3, 0, 0), new(6, 0, 0), 5) && doorway.Allows(collision, Vector3.Zero, 5),
    "remember the failed crossing despite repeated clicks, while allowing backtracking");
Check(doorway.Allows(new(0, 0, 5), new(8, 0, 5), 5) &&
    doorway.RouteLength([Vector3.Zero, farSide], 5) == null &&
    doorway.RouteLength([collision, new(4, 3, 0), new(8, 3, 0), farSide], 5) is > 9,
    "prefer a reachable bypass outside the observed obstacle and leave the floor above available");
Check(doorway.Allows(Vector3.Zero, farSide, 51), "expire a learned obstruction so a reopened door can be retried");

var stale = new QuestRoute();
stale.EnterMap(1);
stale.NoteStep(Vector3.Zero, farSide, 0);
Check(!stale.Observe(Vector3.Zero, 6) && stale.Allows(Vector3.Zero, farSide, 6),
    "do not learn a blocked crossing from a gap in the observations");
var progress = new TravelProgress();
Check(!progress.Stalled(Vector3.Zero, 0) && !progress.Stalled(new(.2f, 0, 0), 3) &&
    progress.Stalled(new(.2f, 0, 0), 4) && !progress.Stalled(new(1.2f, 0, 0), 5),
    "detect a four-second stall from actual player displacement rather than issued clicks");
var offered = new DetourRequest(Guid.NewGuid(), DateTimeOffset.UnixEpoch.AddSeconds(4),
    [new("left", 6, 2), new("right", 6, 1)]);
Check(offered.Select(new(offered.Id, "left"), DateTimeOffset.UnixEpoch) == "left" &&
    offered.Select(new(Guid.NewGuid(), "left"), DateTimeOffset.UnixEpoch) == null &&
    offered.Select(new(offered.Id, "jump"), DateTimeOffset.UnixEpoch) == null &&
    offered.Select(new(offered.Id, "right"), offered.ExpiresAt) == null,
    "accept only a current offered detour for the matching request");
var priorityHint = new PriorityHint(Guid.NewGuid(), DateTimeOffset.UnixEpoch.AddSeconds(12), "visit_vendor_now", 1, 215, 4);
Check(priorityHint.Select(DateTimeOffset.UnixEpoch, 1, 215, 4) == "visit_vendor_now" &&
    (priorityHint with { Choice = "scan_ready_turnin" }).Select(DateTimeOffset.UnixEpoch, 1, 215, 4) == "scan_ready_turnin" &&
    (priorityHint with { Choice = "rescan_neutral_xp" }).Select(DateTimeOffset.UnixEpoch, 1, 215, 4) == "rescan_neutral_xp" &&
    priorityHint.Select(DateTimeOffset.UnixEpoch, 1, 215, 6) == null &&
    priorityHint.Select(priorityHint.ExpiresAt, 1, 215, 4) == null &&
    (priorityHint with { Choice = "attack" }).Select(DateTimeOffset.UnixEpoch, 1, 215, 4) == null,
    "accept a current Decisions maintenance priority only for the matching map, zone and level");
var routeHint = priorityHint with { Choice = "probe_contour_route", Goal = new(-3430.3, -139.3, 103.1) };
Check(routeHint.Select(DateTimeOffset.UnixEpoch, 1, 215, 4) == "probe_contour_route" &&
    routeHint.MatchesGoal(new(-3430.3, -139.2, 103)) && !routeHint.MatchesGoal(new(-3430.3, -139.2, 107)) &&
    !(routeHint with { Goal = null }).MatchesGoal(new(-3430.3, -139.2, 103)),
    "apply a route recovery only to the same verified objective and floor");
var profileHistory = new CharacterHistory().WithTrainingCheck(4)
    .WithMissingTrainer(1, 26324, DateTimeOffset.UnixEpoch);
Check(profileHistory.TrainingLevel == 4 && profileHistory.WithTrainingCheck(2).TrainingLevel == 4 &&
    profileHistory.MissingOn(1, DateTimeOffset.UnixEpoch).Contains(26324) &&
    !profileHistory.MissingOn(0, DateTimeOffset.UnixEpoch).Contains(26324) &&
    !profileHistory.MissingOn(1, DateTimeOffset.UnixEpoch.AddDays(2)).Contains(26324) &&
    CharacterHistory.FileName("realm", 1) != CharacterHistory.FileName("realm", 2) &&
    CharacterHistory.FileName("realm", 1) != CharacterHistory.FileName("other", 1),
    "keep training progress per character and realm, and expire missing NPC observations per map");
string savedHistory = Path.GetTempFileName();
try
{
    profileHistory.WithJump(1.5f, 4).WithJump(1.1f, 3).Save(savedHistory);
    var loadedHistory = CharacterHistory.Load(savedHistory);
    Check(loadedHistory.TrainingLevel == 4 && loadedHistory.JumpSamples == 2 &&
        loadedHistory.VerifiedJumpRise == 1.1f && loadedHistory.VerifiedJumpDistance == 3,
        "persist trainer and conservative jump observations across a character restart");
}
finally { File.Delete(savedHistory); }
Check(TravelStep.IsCapital(1638) && TravelStep.IsCapital(4395) &&
    !TravelStep.IsCapital(215) && !TravelStep.IsCapital(0),
    "limit automatic city vendor visits to known capitals");

var uphill = new Vector3(7.38f, 3.31f, 3.94f);
Check(Math.Abs(TravelStep.LimitAscent(Vector3.Zero, uphill).Z - 2.5f) < .01f &&
    TravelStep.LimitAscent(Vector3.Zero, new Vector3(2, 0, 4)).Z == 4,
    "shorten the recorded uphill step without relaxing the guard on steep climbs");

var initial = new FightFrame(true, 12, false, 100, 100, [], 1, true);
var modeChange = new HardcoreModeSwitch();
modeChange.Reset(HardcoreMode.Questing);
modeChange.Request(HardcoreMode.NeutralExperience);
Check(!modeChange.Apply(ready: false) && modeChange.Current == HardcoreMode.Questing && modeChange.Pending &&
    modeChange.Apply(ready: true) && modeChange.Current == HardcoreMode.NeutralExperience && !modeChange.Pending,
    "keep the selected mode queued through an active action and apply it once the guard is ready");
var single = new Threat(1, false, 0, false);
var extra = new Threat(2, true, 0, false);
var pair = initial with { InCombat = true, Engaged = [single, extra] };
var policy = new FightPolicy();
Check(policy.Decide(initial with { PullClear = false }) is { Action: CombatAction.RepositionOrReselect, Target: 1 },
    "a rejected pre-pull requests repositioning or reselection for the blocked target");
Check(policy.Decide(initial).Target == 1, "pick the approved single pull");
var contact = new FightPolicy();
var pendingContact = initial with { InCombat = true, ExpectedContact = true, Now = 10 };
Check(contact.Decide(pendingContact).Action == CombatAction.AwaitContact &&
    contact.Decide(pendingContact with { Engaged = [single], Now = 10.2 }).Action == CombatAction.Attack,
    "keep casting position until the enemy snapshot catches up with combat after our first spell");
var missingContact = new FightPolicy();
Check(missingContact.Decide(pendingContact).Action == CombatAction.AwaitContact &&
    missingContact.Decide(pendingContact with { Now = 11 }).Action == CombatAction.Retreat &&
    new FightPolicy().Decide(pendingContact with { ExpectedContact = false }).Action == CombatAction.Retreat,
    "retreat when combat identity remains missing or there was no expected pull");
var surprised = new FightPolicy();
Check(surprised.Decide(initial with { InCombat = true }).Action == CombatAction.Retreat &&
    surprised.Decide(initial with { InCombat = true, Engaged = [single] }).Action == CombatAction.Attack,
    "reassess a surprise contact when one manageable attacker becomes visible");
Check(policy.Decide(pair) is { Action: CombatAction.Root, Target: 2 }, "root only the extra NPC");
Check(new FightPolicy().Decide(pair with { Engaged = [single with { Aggressive = true }, extra with { Aggressive = true }] }).Action ==
    CombatAction.Retreat, "retreat from two aggressive enemies before attempting control");
Check(policy.Decide(pair with { Engaged = [single, extra with { RootLeft = 10 }] }) is
    { Action: CombatAction.Attack, Target: 1 }, "do not attack the rooted NPC");
Check(policy.Decide(pair with { Engaged = [extra] }) is { Action: CombatAction.Attack, Target: 2 }, "swap after kill");
Check(new FightPolicy().Decide(pair with { Level = 7 }).Action == CombatAction.Retreat, "no double combat before roots");
Check(new FightPolicy().Decide(pair with { Engaged = [single, extra with { CanRoot = false }] }).Action == CombatAction.Retreat,
    "do not trust roots on casters, immune or dotted units");
var focusRootable = new FightPolicy();
focusRootable.Decide(initial);
Check(focusRootable.Decide(pair with { Engaged = [single with { CanRoot = true }, extra with { CanRoot = false }] }) is
    { Action: CombatAction.Root, Target: 1 }, "root the original target when it is the only controllable enemy");
var wounded = pair with { Level = 4, Engaged = [single, extra with { CanRoot = false, FinishingRange = true, Health = 12 }] };
var finish = new FightPolicy();
Check(finish.Decide(wounded) is { Action: CombatAction.Finish, Target: 2 } &&
    finish.Decide(wounded with { Engaged = [single] }) is { Action: CombatAction.Attack, Target: 1 },
    "finish the wounded enemy first and then fight the remaining enemy alone");
var timeout = new FightPolicy();
Check(timeout.Decide(wounded with { Now = 8 }).Action == CombatAction.Finish &&
    timeout.Decide(wounded with { Now = 11.1 }).Action == CombatAction.Retreat &&
    timeout.Decide(wounded with { Now = 11.2, Engaged = [single] }).Action == CombatAction.Retreat,
    "fall back and keep retreating if a quick kill exceeds its window");
Check(new FightPolicy().Decide(wounded with { Health = 80 }).Action == CombatAction.Retreat &&
    new FightPolicy().Decide(wounded with { Mana = 40 }).Action == CombatAction.Retreat &&
    new FightPolicy().Decide(wounded with { Engaged = [single, wounded.Engaged[1] with { Unsafe = true }] }).Action == CombatAction.Retreat,
    "require enough resources and two ordinary enemies to attempt a finish in a pair");
Check(new FightPolicy().Decide(pair with { RootsKnown = false }).Action == CombatAction.Retreat &&
    new FightPolicy().Decide(wounded with { Engaged = [single, wounded.Engaged[1] with { RootLeft = 7 }] }).Action == CombatAction.Retreat,
    "use learned control and preserve roots even on a wounded enemy");
var solo = pair with { Engaged = [single with { MeleeRange = true }] };
Check(new FightPolicy().Decide(solo with { Health = 75, Mana = 18 }).Action == CombatAction.Attack &&
    new FightPolicy().Decide(solo with { Health = 75, Mana = 18, Engaged = [single] }).Action == CombatAction.Attack,
    "keep the single enemy as the target at low mana regardless of current melee range");
var healing = new FightPolicy();
var underPressure = solo with { Health = 72, CanHeal = true, HealthLossPerSecond = 3, HealCastMs = 1500 };
Check(healing.Decide(underPressure).Action == CombatAction.Heal &&
    healing.Decide(underPressure with { HealthLossPerSecond = 0 }).Action == CombatAction.Attack &&
    healing.Decide(underPressure with { CanHeal = false }).Action == CombatAction.Attack,
    "prioritize a usable self-heal before one more global cooldown would consume the healing window");
Check(healing.Decide(solo with { Health = 54, CanHeal = true, Now = 30 }).Action == CombatAction.Heal &&
    healing.Decide(solo with { Health = 40.4, CanHeal = true, Now = 35 }).Action == CombatAction.Heal &&
    healing.Decide(solo with { Health = 23.5, CanHeal = false, Now = 40 }).Action == CombatAction.Attack,
    "keep healing or attacking as health drops against the same manageable enemy");
Check(healing.Decide(solo with { Health = 23.4, CanHeal = false, Now = 41, ExitVerified = true }).Action == CombatAction.Retreat,
    "retreat when a losing single fight has a verified exit and no usable heal");
Check(new FightPolicy().Decide(solo with { Engaged = [single with { Unsafe = true }] }).Reason.StartsWith("unsafe enemy"),
    "report the reason for retreating from an unsafe enemy");
Check(CombatCastWindow.CanComplete(60, 5, 1500, 100) &&
    !CombatCastWindow.CanComplete(60, 5, 3500, 100) &&
    !CombatCastWindow.CanComplete(51, 3, 1500, 400),
    "reject a cast whose predicted health at completion crosses the retreat floor, including latency");
Check(CombatCastWindow.CanComplete(40.4, 4.3, 1500, 100, reserve: 5) &&
    !CombatCastWindow.CanComplete(8.1, 4.3, 1500, 100, reserve: 5),
    "allow an emergency heal against a single enemy only if health is forecast to last through it");
var castPosition = new CastingPositionHold();
Check(castPosition.Continue(2961, 0, 34.2, safe: true) && castPosition.Continue(2961, .8, 31.9, safe: true),
    "hold safe ground when the NPC is slightly beyond cast range but closing in");
Check(!castPosition.Continue(2961, 2, 31.9, safe: true) &&
    !new CastingPositionHold().Continue(2961, 0, 33, safe: false),
    "quit waiting for a stalled enemy or when the casting position becomes unsafe");
Check(ExperienceTarget.Eligible(7, 100, 6, 90) && ExperienceTarget.Eligible(7, 100, 7, 90) &&
    ExperienceTarget.Eligible(7, 100, 4, 90) && ExperienceTarget.Eligible(7, 100, 3, 80) &&
    !ExperienceTarget.Eligible(7, 100, 2, 80) && !ExperienceTarget.Eligible(20, 100, 13, 80) &&
    !ExperienceTarget.Eligible(7, 100, 8, 80) && !ExperienceTarget.Eligible(7, 100, 7, 140),
    "farm eligible enemies up to player level, while rejecting grey, higher-level and over-limit enemies");
Check(ExperienceTarget.Eligible(1, 100, 1, 90) && !ExperienceTarget.Eligible(1, 100, 1, 100) &&
    ExperienceTarget.Eligible(2, 100, 2, 70) && ExperienceTarget.Eligible(2, 100, 1, 70),
    "allow starter enemies up to the player's level within the HP limit");
Check(TravelStep.GainsDistance(new(2, 0), new(4, 0), [Vector2.Zero]) &&
    !TravelStep.GainsDistance(new(2, 0), new(3, 0), [Vector2.Zero, new(4, 0)]) &&
    !TravelStep.GainsDistance(new(2, 0), new(1, 0), [Vector2.Zero]),
    "a retreat step must increase the distance to the nearest enemy");
Check(policy.Decide(pair with { Engaged = [single, extra, extra with { Guid = 3 }] }).Action == CombatAction.Retreat &&
    policy.Decide(pair).Action == CombatAction.Retreat, "third add latches retreat until combat clears");
Check(policy.Decide(initial with { Level = 30 }).Action == CombatAction.Stop &&
    policy.Decide(pair with { Level = 30 }).Action == CombatAction.Retreat, "level cap stops when out of combat");
Check(policy.Decide(initial with { Alive = false }).Action == CombatAction.Stop && policy.Decide(initial).Action == CombatAction.Stop,
    "death never resumes in this session");
bool allowed = true;
var runningQuest = new QuestProbe();
var root = new PreemptiveRoot(() => allowed ? RunStatus.Failure : RunStatus.Success, runningQuest);
var context = new object();
root.Start(context);
root.Tick(context);
Check(runningQuest.Ticks == 1 && runningQuest.Starts == 1, "quest allowed after guard");
allowed = false;
root.Tick(context);
Check(runningQuest.Ticks == 1 && runningQuest.Stops == 1, "danger interrupts a still-running quest before its next tick");
root.Tick(context);
Check(runningQuest.Ticks == 1 && runningQuest.Stops == 1, "quest stays stopped while guard blocks");
allowed = true;
root.Tick(context);
Check(runningQuest.Ticks == 2 && runningQuest.Starts == 2, "quest starts a fresh tick after the guard clears");
root.Stop(context);
BagSaleBudgetTests.Run(Check);
PlayerbotsQuestPlannerTests.Run(Check);
CatalogQuestMechanicTests.Run(Check);
IntercontinentalTravelTests.Run(Check);
MammothDeliveryTests.Run(Check);
CompletedQuestHistoryTests.Run(Check);
LevelingDecisionClientTests.Run(Check);
Console.WriteLine($"{count} passed");

sealed class QuestProbe : Composite
{
    public int Ticks, Starts, Stops;
    public override void Start(object context) { Starts++; base.Start(context); }
    public override void Stop(object context) { Stops++; base.Stop(context); }
    protected override IEnumerable<RunStatus> Execute(object context)
    {
        while (true) { Ticks++; yield return RunStatus.Running; }
    }
}
