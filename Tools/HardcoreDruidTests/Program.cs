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
