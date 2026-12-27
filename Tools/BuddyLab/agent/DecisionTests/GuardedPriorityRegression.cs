// Offline integration check. Add to agent/DecisionTests and call GuardedPriorityRegression.Run().
// Requires 20261221-124132, actual field MMAPs including tile 0013533, and local quest data.
// Use Run(diagnosticsOnly: true) to collect the baseline without a failing exit.
// This deliberately injects a board offer and simulates arrival + sight, as in GuardedSites.
// It tests arbitration after acceptance, not whether the real UI offered the task.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

internal static class GuardedPriorityRegression
{
    public static void Run(bool diagnosticsOnly = false)
    {
        Pilot.UseLocalIndex();
        var path = Path.Combine(Paths.Root, "datasets", "agent", "field-20261221-124132.jsonl");
        Snapshot? start = null;
        foreach (string line in File.ReadLines(path))
        {
            if (!line.Contains("\"Seq\":15690,")) continue;
            using var doc = JsonDocument.Parse(line);
            var f = doc.RootElement.GetProperty("frame");
            if (f.GetProperty("Seq").GetInt64() != 15690) continue;
            start = f.Deserialize<Snapshot>();
            break;
        }
        var raw = start ?? throw new InvalidDataException("No 15690 fixture");
        var d = new Director(false, rite: true, autonomous: true, experience: CombatExperience.Empty()) { FieldQuests = true };
        if (!SpinWait.SpinUntil(() => { d.Warm(raw); return d.Ground(raw) != null; }, TimeSpan.FromSeconds(10)))
            throw new InvalidDataException("Missing local terrain");
        d.Agenda.BeginReturn(raw, 749);
        (ActionPlan, Snapshot) Advance(Snapshot input)
        {
            var at = input;
            var watch = Stopwatch.StartNew();
            var step = d.Step(at);
            while (step.Op == Op.Wait && watch.Elapsed.TotalSeconds < 5)
            {
                Thread.Sleep(5);
                at = input with { Seq = at.Seq + 1, Time = input.Time + watch.Elapsed.TotalSeconds, Last = null };
                step = d.Step(at);
            }
            return (step, at);
        }
        var (plan, s) = Advance(raw);
        if (plan.Op == Op.Halt)
            (plan, s) = Advance(s with { Seq = s.Seq + 1, Time = s.Time + .14, Motion = null, Last = null, Moving = false });
        if (plan.Op != Op.Walk || plan.GuardedSource == 0 || plan.Quest != 749)
            throw new InvalidDataException("No active guard approach. Verify the full map tiles and initial fixture.");

        var board = d.Atlas!.Tasks;
        var offer = new AtlasStop("Work", 745, raw.Work!.First(w => w.Quest == 745).Sites[0], 0, 0);
        board.Offer(s, [(offer, 30.0)], false);
        board.Receive(s, "offline", new TaskRequest("offline", s.Map, s.Seq, DateTimeOffset.UtcNow, "new-intent", offer.Key));
        if (board.Pending(s)?.Key != offer.Key) throw new InvalidDataException("No accepted request");

        var guard = s.Units.Single(u => u.Id == plan.Id);
        var platform = d.Ground(s)!.Ground(GuardPosition.Vantage(s, guard)!.Value);
        s = s with { Seq = s.Seq + 30, Time = s.Time + 3, Pos = platform, Moving = false, Last = null, Motion = null,
            Units = s.Units.Select(u => u.Id == guard.Id ? u with { Sight = true } : u).ToArray() };
        for (int i = 0; i < 7; i++)
        {
            var pending = board.Pending(s);
            var action = d.Step(s);
            var allowed = FieldSafety.Allowed(s, action);
            Console.WriteLine($"step={i} pendingBefore={pending?.Key} op={action.Op} q={action.Quest} allowed={allowed} selected={board.Selected?.Key} waiting={board.Waiting?.Key} status={board.Status}");
            if (board.Waiting == null) return; // the request was applied or explicitly rejected
            if (pending != null && action.Op == Op.Cast && action.Quest == 749 && allowed)
            {
                Console.WriteLine("Old voluntary cast proposed before considering a pending switch");
                if (!diagnosticsOnly)
                    throw new InvalidDataException("Resolve the pending request before a new optional pull.");
                return;
            }
            s = s with { Seq = s.Seq + 12, Time = s.Time + 1, Pos = action.Point ?? s.Pos };
        }
        throw new InvalidDataException("Inconclusive fixture. The pending request was neither resolved nor followed by a cast.");
    }
}
