using System.Text.Json;

internal static class RoadWorkTests
{
    public static void Run(string path)
    {
        Pilot.UseLocalIndex();
        var frames=JsonSerializer.Deserialize<Snapshot[]>(File.ReadAllText(path))!;
        if(frames.Length!=4) throw new InvalidDataException("Missing recorded encounters");
        foreach(var f in frames)
        {
            var s=f with {Last=null};
            var d=AutoSafetyReplayTests.Player(s);
            d.Agenda.Commit(s,756,"road replay");
            // Replay the carried state from Seq 7866. A new Director with no
            // history chooses the ordinary hunt and never exercises this case.
            var tracker=typeof(Director).GetField("progress",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(d)!;
            typeof(FieldProgress).GetProperty(nameof(FieldProgress.SeekReward))!.SetValue(tracker,true);
            var u=s.Units.Where(u=>!u.Dead && u.Free && s.Wants(756,u.Entry)).MinBy(u=>s.Pos.Distance(u.Pos))!;
            var cost=BattleForecast.Estimate(s,u,CombatExperience.Empty());
            var a=d.Step(s);
            var stopped=s with {Seq=s.Seq+1,Time=s.Time+.3,Moving=false};
            var b=d.Step(stopped);
            if(a.Op!=Op.Halt || a.Quest!=756 || b.Op!=Op.Cast || b.Id!=u.Id || b.Quest!=756 ||
               d.Agenda.Primary!=756 || b.RoadEnd!=null || b.ExperiencePull || !FieldSafety.Allowed(stopped,b))
                throw new InvalidDataException($"missed quest shot {f.Seq}: {a.Op}, {b.Op} {b.Reason}");
            foreach(var changed in new[]{stopped with {Mana=5},stopped with {LinkRecovering=true},
                stopped with {Slots=0},stopped with {Units=[u with {Elite=true}]}})
                if(FieldSafety.Allowed(changed,b))throw new InvalidDataException($"stale approval {s.Seq}: {changed.Mana}/{changed.Slots}/{changed.LinkRecovering}");
            Console.WriteLine($"after stop {b.Op} {b.Quest} {b.Reason}");
            Console.WriteLine($"Seq {s.Seq} primary={d.Agenda.Primary} entry={u.Entry} dist={s.Pos.Distance(u.Pos):F1} neighbors={s.Neighbors(u)} engage={s.CanEngage(u)} forecast={BattleForecast.Refuse(s,u,cost)??"ok"} decision={a.Op}/{a.Quest} {a.Reason}");
        }
    }
}
