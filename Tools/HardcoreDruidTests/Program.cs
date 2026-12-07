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
static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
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
Check(Corridor.Blocker([new(Vector2.Zero, 0)], [near with { Entry = 99 }], book, 1, 12, none, 60) == null &&
    Corridor.Blocker([new(Vector2.Zero, 0)], [near with { Entry = 99, Position = new(25, 0) }], book, 1, 12, none, 60) == 7,
    "unmeasured NPC uses the server formula (+2 levels: 22 + 5 yd), not the 60 yd envelope");
Check(Corridor.Blocker([new(Vector2.Zero, 0)], [near with { Entry = 99, Level = 0 }], book, 1, 12, none, 60) == 7,
    "unknown mob level still falls back to the safety envelope");
var prior = new AggroPrior();
Check(Near(prior.Radius(1, 0), 25) && Near(prior.Radius(1, -20), 10) && Near(prior.Radius(1, 30), 50),
    "formula: 20 yd at equal level, floor 5, cap 45, plus margin");
Check(Near(new AggroPrior(Rate: 1.5).Radius(1, 0), 35), "Rate.Creature.Aggro scales before the margin");
var custom = new AggroPrior(Detection: new Dictionary<uint, double> { [7] = 30 });
Check(Near(custom.Radius(7, 0), 35) && Near(custom.Radius(8, 0), 25), "per-entry detection_range overrides only its entry");
var low = new RadiusSample(1, 50, 0, 10, 9, 7, .2);
Check(Near(new RadiusBook([low, low, low]).Planning(1, 50, 0), 25) && Near(book.Planning(1, 42, 2), 27.4),
    "samples can widen the formula radius but never shrink it");
var settingsRoot = Path.Combine(Path.GetTempPath(), "hardcore-druid-tests-" + Guid.NewGuid().ToString("N"));
Styx.Helpers.Logging.ApplicationPath = settingsRoot;
Check(Near(HardcoreSettings.Load().LoadBook().Planning(1, 1234, 0), 25), "fresh settings plan with the formula before any observer run");
var settingsFile = Path.Combine(settingsRoot, "Hardcore", "settings.json");
File.WriteAllText(settingsFile, """{"AggroRate": 1.5, "AggroMargin": 4, "DetectionRange": {"1234": 30}}""");
var tuned = HardcoreSettings.Load().LoadBook();
Check(Near(tuned.Planning(1, 1234, 0), 49) && Near(tuned.Planning(1, 99, 0), 34),
    "settings.json tunes rate, margin and per-entry detection_range");
File.WriteAllText(settingsFile, """{"AggroRate": 9}""");
bool rejected = false;
try { HardcoreSettings.Load(); } catch (InvalidDataException) { rejected = true; }
Check(rejected, "out-of-range aggro rate is rejected");
Directory.Delete(settingsRoot, true);
var initial = new FightFrame(true, 12, false, 100, 100, [], 1, true);
var single = new Threat(1, false, 0, false);
var extra = new Threat(2, true, 0, false);
var pair = initial with { InCombat = true, Engaged = [single, extra] };
var policy = new FightPolicy();
Check(policy.Decide(initial).Target == 1, "pick the approved single pull");
Check(policy.Decide(pair) is { Action: CombatAction.Root, Target: 2 }, "root only the extra NPC");
Check(policy.Decide(pair with { Engaged = [single, extra with { RootLeft = 10 }] }) is
    { Action: CombatAction.Attack, Target: 1 }, "do not attack the rooted NPC");
Check(policy.Decide(pair with { Engaged = [extra] }) is { Action: CombatAction.Attack, Target: 2 }, "swap after kill");
Check(new FightPolicy().Decide(pair with { Level = 7 }).Action == CombatAction.Retreat, "no double combat before roots");
Check(new FightPolicy().Decide(pair with { Engaged = [single, extra with { CanRoot = false }] }).Action == CombatAction.Retreat,
    "do not trust roots on casters, immune or dotted units");
Check(policy.Decide(pair with { Engaged = [single, extra, extra with { Guid = 3 }] }).Action == CombatAction.Retreat &&
    policy.Decide(pair).Action == CombatAction.Retreat, "third add latches retreat until combat clears");
Check(policy.Decide(initial with { Level = 30 }).Action == CombatAction.Stop &&
    policy.Decide(pair with { Level = 30 }).Action == CombatAction.Retreat, "level cap stops when out of combat");
Check(policy.Decide(initial with { Alive = false }).Action == CombatAction.Stop && policy.Decide(initial).Action == CombatAction.Stop,
    "death never resumes in this session");
var ladder = new StallLadder();
Check(ladder.Next(0, StallKind.Pull, 5, null, false).Step == StallStep.Hold &&
    ladder.Next(11.9, StallKind.Pull, 5, null, false).Step == StallStep.Hold, "hold the first 12 s: patrols move on");
Check(ladder.Next(12, StallKind.Pull, 5, null, false) is { Step: StallStep.SkipTarget, Target: 5 } &&
    ladder.Next(13, StallKind.Pull, 6, null, false).Step == StallStep.Hold, "skip an unsafe pull, then give the next target a fresh hold");
var road = new StallLadder();
road.Next(0, StallKind.Travel, null, 9, true);
Check(road.Next(12, StallKind.Travel, null, 9, true) is { Step: StallStep.ClearBlocker, Target: 9 } &&
    road.Next(13, StallKind.Travel, null, 9, true).Step == StallStep.Hold &&
    road.Next(88, StallKind.Travel, null, 9, true).Step == StallStep.Park, "pull a lone safe blocker once, park if the road stays shut");
var wall = new StallLadder();
wall.Next(0, StallKind.Travel, null, 9, false);
Check(wall.Next(74.9, StallKind.Travel, null, 9, false).Step == StallStep.Hold &&
    wall.Next(75, StallKind.Travel, null, 9, false).Step == StallStep.Park, "never pull an unsafe blocker; park after 75 s");
wall.Reset();
Check(wall.Next(200, StallKind.Travel, null, null, false).Step == StallStep.Hold, "progress resets the timer");
var picky = new StallLadder();
for (ulong mob = 1; mob <= 4; mob++)
{
    picky.Next(mob * 20, StallKind.Pull, mob, null, false);
    picky.Next(mob * 20 + 12, StallKind.Pull, mob, null, false);
}
Check(picky.Next(100, StallKind.Pull, 5, null, false).Step == StallStep.Park &&
    new StallLadder().Next(0, StallKind.Pull, 5, null, false).Step == StallStep.Hold, "four skips in five minutes park the bot");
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
