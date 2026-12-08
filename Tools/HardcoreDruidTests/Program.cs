using System.Numerics;
using Bots.Hardcore;
using TreeSharp;

int count = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine($"PASS: {message}");
    count++;
}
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
    new(743, false, true, 7, 12),
    new(745, false, true, 7, 5),
    new(771, false, true, 5, 30),
    new(767, false, false, 5, 1)
];
Check(CatalogQuestSelection.Choose(5, mulgore) == 771 && CatalogQuestSelection.Choose(7, mulgore) == 745 &&
    CatalogQuestSelection.Choose(5, [.. mulgore, new(746, true, false, 8, 100)]) == 746,
    "prefer a ready turn-in and skip unfinished catalog entries that have no safe objective at this level");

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

Check(!BalanceRotation.UseStarfire(true, distance: 6, mana: 75) &&
    BalanceRotation.UseStarfire(false, distance: 25, mana: 75),
    "save the long Starfire cast for a distant pull rather than a close fight");
Check(BalanceRotation.UseDamageOverTime(75, 75) &&
    !BalanceRotation.UseDamageOverTime(25, 75) &&
    !BalanceRotation.UseDamageOverTime(75, 15),
    "save mana when a damage-over-time spell is unlikely to pay off");
Check(TravelStep.CanJumpInZone(215) && !TravelStep.CanJumpInZone(1638) &&
    !TravelStep.CanJumpInZone(4395) && !TravelStep.CanJumpInZone(0),
    "enable travel jumps in Mulgore and suppress them in capitals or unknown zones");

var targetBackoff = new PullBackoff();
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
    new FightPolicy().Decide(solo with { Health = 75, Mana = 18, Engaged = [single], DamageCastAvailable = true }).Action == CombatAction.Attack,
    "stay in an ordinary single fight at low mana if a melee swing or affordable cast is available");
var healing = new FightPolicy();
Check(healing.Decide(solo with { Health = 54, CanHeal = true, Now = 30 }).Action == CombatAction.Heal &&
    healing.Decide(solo with { Health = 54, CanHeal = true, Now = 35 }).Action == CombatAction.Retreat,
    "try an affordable self-heal before retreating at 54 percent and bound the attempt");
Check(new FightPolicy().Decide(solo with { Health = 44, CanHeal = true }).Reason.Contains("health 44%") &&
    new FightPolicy().Decide(solo with { Engaged = [single with { Unsafe = true }] }).Reason.StartsWith("unsafe enemy"),
    "report distinct and precise reasons for critical health and unsafe targets");
Check(CombatCastWindow.CanComplete(60, 5, 1500, 100) &&
    !CombatCastWindow.CanComplete(60, 5, 3500, 100) &&
    !CombatCastWindow.CanComplete(51, 3, 1500, 400),
    "reject a cast whose predicted health at completion crosses the retreat floor, including latency");
var castPosition = new CastingPositionHold();
Check(castPosition.Continue(2961, 0, 34.2, safe: true) && castPosition.Continue(2961, .8, 31.9, safe: true),
    "hold safe ground when the NPC is slightly beyond cast range but closing in");
Check(!castPosition.Continue(2961, 2, 31.9, safe: true) &&
    !new CastingPositionHold().Continue(2961, 0, 33, safe: false),
    "quit waiting for a stalled enemy or when the casting position becomes unsafe");
Check(ExperienceTarget.Eligible(7, 100, 6, 90) && ExperienceTarget.Eligible(7, 100, 3, 80) &&
    !ExperienceTarget.Eligible(7, 100, 2, 80) && !ExperienceTarget.Eligible(20, 100, 13, 80) &&
    !ExperienceTarget.Eligible(7, 100, 8, 80) && !ExperienceTarget.Eligible(7, 100, 7, 140),
    "farm ordinary level-appropriate mobs until the 3.3.5 grey experience cutoff");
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
