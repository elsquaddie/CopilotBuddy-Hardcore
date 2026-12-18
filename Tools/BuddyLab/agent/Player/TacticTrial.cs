using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class Campaign
{
    private static readonly int[] tacticLevels=[6,10,15,20,25,30];
    private static string Digest(byte[] data)=>Convert.ToHexStringLower(SHA256.HashData(data));

    internal static int Tactics(string[] args)
    {
        if(args is not ["pilot" or "series",var tag] || !Regex.IsMatch(tag,@"\A[a-z0-9][a-z0-9_-]{0,63}\z"))
            throw new ArgumentException("tactics pilot|series TAG");
        string root=Path.Combine(Paths.Root,"builds","tactics",tag);
        if(Directory.Exists(root)) throw new IOException("Use a fresh series tag");
        Directory.CreateDirectory(root);
        var timer=Stopwatch.StartNew();
        var build=Digest(File.ReadAllBytes(typeof(Campaign).Assembly.Location));
        var input=LoadInputs();
        Console.WriteLine(root);
        void Save(string name,object value)
        {
            using var output=new FileStream(Path.Combine(root,name+".json"),FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(output,value);
        }
        Save("start",new {tag,build,mode=args[0],tacticLevels,step=Step});
        var results=new List<TacticResult>();
        TacticResult Run(TacticArm arm,int seed,int level,TacticModel? model=null)
        {
            using var session=new TacticSession(arm,model);
            if(!RunOne(input,root,seed,level,true,session))
                throw new InvalidDataException($"Failed {arm} {seed} {level}");
            var r=session.Result;
            if(r.Unsafe!=0 || r.Denied!=0 || r.Hp<=0 || r.Xp<=0 || r.Kills<3 || r.Loot<3 ||
               r.Choices.Any(c=>!c.Received || c.Changed && (!c.Hit || c.Cancelled || c.End==0)))
                throw new InvalidDataException($"Unconfirmed run {r.Hero}");
            results.Add(r);
            return r;
        }

        void Progress(string phase,int row)=>Console.WriteLine(
            $"{phase} {row}, runs={results.Count}, wall={timer.Elapsed.TotalSeconds:F1}s");

        bool pilot=args[0]=="pilot";
        List<TacticExample> samples=[];
        for(int i=0;i<(pilot?1:8);i++)
        {
            foreach(int level in tacticLevels)
            {
                int seed=(pilot?310000:320000)+100*i+level;
                var baseline=Run(TacticArm.Rules,seed,level);
                var probe=Run(TacticArm.Probe,seed,level);
                if(TacticModel.Learn(baseline,probe) is { } sample) samples.Add(sample);
                else if(probe.Trace!=baseline.Trace) throw new InvalidDataException("Different controls");
            }
            Progress("train",i+1);
        }
        Save("training",results);
        if(pilot) return 0;
        Save("model",samples);
        var bytes=File.ReadAllBytes(Path.Combine(root,"model.json"));
        string hash=Digest(bytes);
        Save("frozen",new {hash,build,samples=samples.Count});
        var frozen=new TacticModel(JsonSerializer.Deserialize<TacticExample[]>(bytes)!);
        results.Clear();
        for(int i=0;i<4;i++)
        {
            foreach(int level in tacticLevels)
            {
                int seed=330000+100*i+level;
                var baseline=Run(TacticArm.Rules,seed,level);
                var variant=Run(TacticArm.Model,seed,level,frozen);
                TacticAudit.Pair(baseline,variant);
            }
            Progress("test",i+1);
        }
        Save("evaluation",results);
        var switches=results.Where(r=>r.Arm==TacticArm.Model && r.Choices.Any(c=>c.Changed)).ToArray();
        var scenarios=switches.Where(r=>r.Choices.SkipWhile(c=>!c.Changed).Skip(1).Any()).ToArray();
        var comparison=new {rules=TacticAudit.Summary(results,TacticArm.Rules),
            model=TacticAudit.Summary(results,TacticArm.Model)};
        results.Clear();
        foreach(var r in scenarios)
        {
            var once=Run(TacticArm.Once,r.Seed,r.Level,frozen);
            TacticAudit.Rollback(r,once,Run(TacticArm.Off,r.Seed,r.Level,frozen));
            TacticAudit.Rollback(r,once,Run(TacticArm.Loss,r.Seed,r.Level,frozen));
            Progress("rollback",results.Count/3);
        }
        Save("recovery",results);
        if(scenarios.Length<2 || scenarios.Select(r=>r.Level).Distinct().Count()<2)
            throw new InvalidDataException("Insufficient exercised rollbacks");
        if(hash!=Digest(File.ReadAllBytes(Path.Combine(root,"model.json"))))
            throw new InvalidDataException("Model changed");
        var evidence=new[]{"training","evaluation","recovery"}.ToDictionary(k=>k,
            k=>Digest(File.ReadAllBytes(Path.Combine(root,k+".json"))));
        var report=new {tag,build,hash,evidence,comparison,changed=switches.Length,rollbacks=scenarios.Length,seconds=timer.Elapsed.TotalSeconds};
        Save("complete",report);
        Console.WriteLine(JsonSerializer.Serialize(report));
        return 0;
    }
}

internal static class TacticAudit
{
    public static object Summary(List<TacticResult> results,TacticArm arm)
    {
        var group=results.Where(r=>r.Arm==arm).ToArray();
        int xp=group.Sum(r=>r.Xp);
        double seconds=group.Sum(r=>r.Seconds);
        return new {runs=group.Length,xp,seconds,xpHour=3600*xp/seconds,kills=group.Sum(r=>r.Kills),
            loot=group.Sum(r=>r.Loot),minHp=group.Min(r=>r.Hp),meanFloor=group.Average(r=>r.Hp),
            deaths=group.Count(r=>r.Outcome=="death"),unsafeCommands=group.Sum(r=>r.Unsafe),
            adds=group.Sum(r=>r.Adds),mana=group.Sum(r=>r.Mana),water=group.Sum(r=>r.Water),
            choices=group.SelectMany(r=>r.Choices).CountBy(c=>c.Reason).ToDictionary()};
    }

    public static void Pair(TacticResult a,TacticResult b)
    {
        if(a.Seed!=b.Seed || a.Level!=b.Level || a.Hero==b.Hero || a.Arm!=TacticArm.Rules || b.Arm!=TacticArm.Model ||
           a.Choices.Any(c=>c.Changed)) throw new InvalidDataException("Unpaired test");
        int first=b.Choices.FindIndex(c=>c.Changed);
        if(first<0 && a.Trace!=b.Trace) throw new InvalidDataException("Diverged without intervention");
        if(first>=0 && (a.Choices.Count<=first || a.Trace==b.Trace || a.Choices[first].Before!=b.Choices[first].Before))
            throw new InvalidDataException("Mismatched starting state");
    }

    public static void Rollback(TacticResult live,TacticResult once,TacticResult stopped)
    {
        var original=live.Choices.First(c=>c.Changed);
        var chosen=stopped.Choices.Single(c=>c.Changed);
        if(once.Arm!=TacticArm.Once || stopped.Arm is not (TacticArm.Off or TacticArm.Loss) ||
           live.Seed!=stopped.Seed || once.Seed!=live.Seed || once.Hero==stopped.Hero ||
           chosen.Before!=original.Before || chosen.Spell!=original.Spell || once.Trace!=stopped.Trace ||
           once.Xp!=stopped.Xp || once.Loot!=stopped.Loot || once.Kills!=stopped.Kills ||
           stopped.Failure!=(stopped.Arm==TacticArm.Off?"operator":"missing") ||
           stopped.DisabledAt!=chosen.Tick+1 || stopped.DisabledAt>=chosen.End || stopped.Fallbacks<1 ||
           !stopped.Choices.Any(c=>c.Tick>chosen.End && c.Reason=="disabled") ||
           stopped.Choices.Any(c=>c.Tick>=stopped.DisabledAt && c.Spell!=c.State.Moon))
            throw new InvalidDataException("Rollback not demonstrated");
    }
}
