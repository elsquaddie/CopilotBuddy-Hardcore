using System.Text.Json;

internal static class Replay
{
    public static bool Run(string directory)
    {
        var frames=new List<(DateTimeOffset instant,Point pos,Stage phase,int meat,int feathers)>();
        foreach(string file in Directory.EnumerateFiles(Path.Combine(Paths.Root,"datasets/server-observations"),
            "quest-q747-buddy-live-747-*.json"))
        {
            using var doc=JsonDocument.Parse(File.ReadAllText(file));
            var e=doc.RootElement;
            if(e.GetProperty("questId").GetInt32()!=747) continue;
            var p=e.GetProperty("character").GetProperty("position");
            var status=e.GetProperty("questStatus");
            var has=status.ValueKind==JsonValueKind.Object;
            Stage phase=e.GetProperty("rewardedRows").GetInt32()>0 ? Stage.Rewarded :
                !has ? Stage.Absent : status.GetProperty("status").GetInt32() switch
                { 1=>Stage.Ready,3=>Stage.Active,_=>Stage.Unknown };
            int Count(int i)=>has?status.GetProperty("itemCounts")[i].GetInt32():0;
            frames.Add((e.GetProperty("observedAtUtc").GetDateTimeOffset(),
                new(p[0].GetSingle(),p[1].GetSingle(),p[2].GetSingle()),phase,Count(0),Count(1)));
        }
        List<object> history=[];
        var brain=new Director(false,true);
        long seq=0;
        var first=frames.Min(r=>r.instant);
        bool done=false;
        foreach(var f in frames.OrderBy(r=>r.instant))
        {
            // DB observations have no actors or UI. Replay only the goal, never infer an interaction.
            var snapshot=new Snapshot(++seq,(f.instant-first).TotalSeconds,f.pos,f.phase,Stage.Unknown,[],new(),f.meat,f.feathers);
            var action=brain.Step(snapshot);
            done=action.Op==Op.Done;
            history.Add(new {t=snapshot.Time,f.phase,f.meat,f.feathers,f.pos,action});
        }
        File.WriteAllText(Path.Combine(directory,"history.json"),JsonSerializer.Serialize(history));
        Console.WriteLine($"historical snapshots={frames.Count} rewarded={done}");
        return done;
    }
}
