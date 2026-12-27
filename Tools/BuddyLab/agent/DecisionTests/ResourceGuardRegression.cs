// Offline regression test for BuddyLab Auto AL. No game, bridge or live input.
// Place in agent/DecisionTests. Call ResourceGuardRegression.Run() from Program.cs.
// In a diagnostic run use Run(diagnosticsOnly: true) to print violations without
// throwing. The default run deliberately fails on the unpatched AL policy.
// Requires the project's local world index, assistance-v1.json, quest data and
// map 1 MMAPs. All actors, vitals and sight flags below are synthetic.
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

internal static class ResourceGuardRegression
{
    public static void Run(bool diagnosticsOnly = false)
    {
        Pilot.UseLocalIndex();
        const int quest = 771;
        const ulong siteId = 950;
        var site = new Point(-2572.6f, -711.51f, -6.49f);
        var terrain = new Terrain(Paths.Maps, site, site, 1);
        var origin = terrain.Ground(site with { X = site.X - 26 });
        Point At(float x, float y = 0) =>
            terrain.Ground(origin with { X = origin.X + x, Y = origin.Y + y });
        var guard = new Actor(101, 2949, At(26), 8, Hostile: true, Aggro: 15, Health: 50);
        Actor Helper(ulong id, float x, float y) => guard with { Id = id, Pos = At(x, y) };
        var helpers = new[] { Helper(102, 31, 2), Helper(103, 31, -2), Helper(104, 32, 0) };
        if (Assistance.Radius(guard, helpers[0]) != 10)
            throw new InvalidDataException("Expected a 10-yard help radius for 2949. Verify the local assistance index.");

        var basis = new Snapshot(1, 100, origin, Stage.Absent, Stage.Absent, [guard], new(),
            Level: 8, Zone: 215, Journal: [new(quest, Stage.Active)],
            Work: [new(quest, 4808, 0, 2, [], [2910], [site])],
            Completed: [752, 747, 753, 3094, 755, 750, 780],
            Sources: [], Resources: [new(siteId, 2910, guard.Pos, false)],
            Vitals: new(200, 200,
                [new(5176, 5176, 10, 1500, 30), new(5185, 5185, 20, 1500, 40), new(774, 774, 10, 0, 40)],
                false, false, false, 0, false, Mark: true, MaxHealth: 200),
            Bag: new(false, "", 1179, false, null, 0, Water: 16));

        Console.WriteLine("helpers neighbors groupOK normalOK resourceOK choice risk damage reserve op exitSteps allowed openingFresh castSpy oldSoloAllowed");
        ActionPlan? solo = null;
        int violations = 0;
        for (int n = 0; n <= helpers.Length; n++)
        {
            var s = basis with { Units = [guard, .. helpers.Take(n)] };
            int potential = s.Units.Count(u => Assistance.Risk(s, guard, u, 23));
            int neighbors = s.Neighbors(guard);
            if (!s.CarefulHunt || potential != n || neighbors != n)
                throw new InvalidDataException($"Invalid fixture for n={n}. Check assistance and local world data.");

            var memory = CombatExperience.Empty();
            var planner = new IntentPlanner(true, false, memory);
            var d = new Director(false, rite: true, autonomous: true, experience: memory) { FieldQuests = true };
            d.Agenda.Commit(s, quest, "offline resource guard regression");
            var choice = new FieldPriorities().Choose(s, d.Agenda, new Travel(true), [quest],
                planner, new ExperienceHunt(), true);
            var estimate = BattleForecast.Estimate(s, guard, memory, resourceGuard: true);
            if (!SpinWait.SpinUntil(() => { d.Warm(s); return d.Ground(s) != null; }, TimeSpan.FromSeconds(10)))
                throw new InvalidDataException("No local navigation mesh for test position.");

            // The director creates the actual plan, forecast and exit. No injected forecast.
            var plan = d.Step(s);
            var fresh = s with { Seq = s.Seq + 1, Time = s.Time + .040 };
            bool allowed = FieldSafety.Allowed(s, plan);
            bool opening = plan.Op == Op.Cast && FieldSafety.Opening(fresh, plan);
            bool? oldAllowed = solo == null ? null : FieldSafety.Allowed(s, solo);
            bool ordinary = s.CanEngage(guard, blockedSource: true);
            bool resource = s.CanEngage(guard, blockedSource: true, resourceGuard: true);
            bool group = s.CanPullGroup(guard);
            int castSpy = 0;
            using var lane = new ExecutionLane("offline-review-" + Guid.NewGuid().ToString("N"));
            _ = lane.Run(s, fresh, new(s.Seq, plan, 0), 40, false, action =>
            {
                if (action.Op == Op.Cast) castSpy++;
                return "offline-spy";
            });
            int steps = plan.Forecast?.Exit?.Length ?? 0;
            Console.WriteLine(string.Join(" ", n, neighbors, group, ordinary, resource, choice.Kind,
                estimate.Risk.ToString("F2", CultureInfo.InvariantCulture), estimate.DamagePct, estimate.Reserve,
                plan.Op, steps, allowed, opening, castSpy, oldAllowed?.ToString() ?? "-"));

            if (n == 0)
            {
                if (plan.Op != Op.Cast || plan.Id != guard.Id || plan.GuardedSource != siteId ||
                    steps != 3 || !allowed || !opening || castSpy != 1)
                    throw new InvalidDataException("Even the isolated guard was not actionable. Check the fixture and local mesh.");
                solo = plan;
                continue;
            }
            // Compare helpers present before planning with helpers appearing after the solo forecast.
            if (oldAllowed == true || ordinary || group || plan.Op == Op.Cast || castSpy != 0)
                violations++;
        }
        Console.WriteLine($"Unsafe scenarios: {violations}/3");
        if (!diagnosticsOnly && violations != 0)
            throw new InvalidDataException("A voluntary pull must not bypass the no-group rule for a quest resource.");
    }
}
