using System.Diagnostics;
using System.Text.Json;

internal sealed record DurationSupport(string Key,int Count,double UpperQuartile);
internal sealed record DurationArtifact(string Schema,string Revision,string Population,string ActorGroup,
    string Version,string[] Features,DurationSupport[] Support,DurationRidge Fit,string Training,int Sessions);
internal sealed record DurationTuning(double Lambda,int N,double Mae,double P95);
// Pre-parse the six distinct contexts when loading. Comparing typed fields avoids
// serializing an entire spellbook and equipment list on every inference.
internal sealed record DurationContext(string HeroClass,int Map,int Zone,int Level,int Entry,int TargetLevel,
    int Form,int Weapon,int Chest,int[] Gear,DurationSkill[] Skills,int MaxPower,int MaxHealth,bool Hostile,
    bool Ranged,bool Dotted,bool Mark,bool Hot,bool Thorns)
{
    internal bool Matches(DurationInput x)=>x.Entry==Entry && x.Level==Level && x.Map==Map && x.Zone==Zone &&
        x.HeroClass==HeroClass && x.TargetLevel==TargetLevel && x.Form==Form &&
        x.Weapon==Weapon && x.Chest==Chest && x.MaxPower==MaxPower && x.MaxHealth==MaxHealth &&
        x.Hostile==Hostile && x.Ranged==Ranged && x.Dotted==Dotted && x.Mark==Mark && x.Hot==Hot &&
        x.Thorns==Thorns && Gear.AsSpan().SequenceEqual(x.Gear) && Skills.AsSpan().SequenceEqual(x.Skills);
}

// Offline experiment only. The only output of a scored observation is a duration or abstention.
internal sealed partial class DurationBench
{
    internal const double BudgetMs=2;
    internal const string Revision="ridge-2";
    internal const string Previous="ridge-1";
    private readonly DurationArtifact? model;
    private readonly (DurationContext Context,DurationSupport Values)[] support;
    private readonly Func<long> now;
    private readonly DurationTuning[] tuning;
    private DurationBench(DurationArtifact? candidate=null,Func<long>? ticks=null,DurationTuning[]? scores=null)
    {
        model=candidate;
        now=ticks??Stopwatch.GetTimestamp;
        support=candidate?.Support.Select(g=>(JsonSerializer.Deserialize<DurationContext>(g.Key,Strict)
            ??throw new JsonException("invalid combat profile"),g)).ToArray()??[];
        tuning=scores??[];
    }

    private static bool Known(string id)=>!string.IsNullOrWhiteSpace(id) && id!="unknown";
    private static bool Complete(DurationRow row)
    {
        var x=row.Input;
        if(row.Population!="trial" || !Known(row.ActorGroup) || !Known(row.Version) ||
            x is not {Missing.Length:0,HeroClass:"druid",Form:0,Power:>=0,MaxPower:>0,MaxHealth:>0,
                Weapon:>=0,Chest:>=0,Gear.Length:>0,Skills.Length:>0,Mark:not null,Hot:not null,Thorns:not null,
                Level:>0,Map:>=0,Zone:>0,Hp:>0 and <=100,Mana:>=0 and <=100,Entry:>0,
                TargetHp:>0 and <=100,TargetHealth:>0,TargetLevel:>0,Threats:not null,
                Free:true,Sight:true,Elite:false,Neighbors:0,InCombat:false,Casting:false,Moving:false,
                Range:>=0 and <=40,RuleSeconds:>0 and <600}) return false;
        return x.Power<=x.MaxPower && x.Gear.Length<=32 && x.Skills.Length<=128 &&
            x.Gear.All(i=>i>=0) && x.Skills.Count(k=>k.Base==5176 && k.Ready)==1 &&
            x.Threats.All(a=>!a.Attacker && !a.Joining && a.Distance>=0 && double.IsFinite(a.Distance));
    }

    // A profile is an equality constraint. Neither template ids nor learned ranks are numeric covariates.
    private static string Profile(DurationInput x)=>JsonSerializer.Serialize(new {
        x.HeroClass,x.Map,x.Zone,x.Level,x.Entry,x.TargetLevel,x.Form,x.Weapon,x.Chest,x.Gear,x.Skills,
        x.MaxPower,x.MaxHealth,x.Hostile,x.Ranged,x.Dotted,x.Mark,x.Hot,x.Thorns
    });

    internal static bool Label(DurationRow r)=>r.Result is {End:"kill",Interrupted:false,
        Seconds:>0 and <double.PositiveInfinity};
    private static bool Trainable(DurationRow r)=>Label(r) && r.Result.Added==0 && Complete(r);

    internal static double Quantile(IEnumerable<double> x,double p)
    {
        var a=x.Order().ToArray();
        return a[Math.Max(0,(int)Math.Ceiling(a.Length*p)-1)];
    }

    private DurationSupport? Find(DurationRow row)
    {
        if(model==null || row.Population!=model.Population || row.ActorGroup!=model.ActorGroup ||
            row.Version!=model.Version || !Complete(row)) return null;
        foreach(var (context,values) in support)
            if(context.Matches(row.Input)) return values;
        return null;
    }
    internal int Matches(DurationRow row)=>Find(row)?.Count??0;
    internal double? Simple(DurationRow before)=>Find(before) is {Count:>=5} g?g.UpperQuartile:null;
    internal double? Predict(DurationRow before)
    {
        long start=now();
        if(Find(before) is not {Count:>=5}) return null;
        var seconds=model!.Fit.Estimate(DurationFeatures.Vector(before.Input));
        long elapsed=now()-start;
        return seconds is >0 and <600 && elapsed>=0 && elapsed<BudgetMs*Stopwatch.Frequency/1000?seconds:null;
    }

    private static DurationTuning Tune(DurationRow[] sample,DurationRidge fit)
    {
        var delta=sample.Select(row=>row.Result.Seconds!.Value-fit.Estimate(DurationFeatures.Vector(row.Input))).ToArray();
        return new(fit.Lambda,delta.Length,delta.Average(Math.Abs),Quantile(delta.Select(v=>Math.Max(0,v)),.95));
    }
    internal static DurationBench Learn(DurationRow[] train,DurationRow[] tune)
    {
        var rows=train.Where(Trainable).ToArray();
        var select=tune.Where(Trainable).ToArray();
        if(rows.Length<50 || select.Length<10) return new();
        var first=rows[0];
        if(train.Concat(tune).Any(r=>r.Population!=first.Population || r.Version!=first.Version ||
            r.ActorGroup!=first.ActorGroup) || train.Concat(tune).DistinctBy(r=>r.Session).Count()!=train.Length+tune.Length ||
            train.Concat(tune).DistinctBy(r=>r.Episode).Count()!=train.Length+tune.Length ||
            StringComparer.Ordinal.Compare(train.Select(r=>r.Session).Max(StringComparer.Ordinal),
                tune.Select(r=>r.Session).Min(StringComparer.Ordinal))>=0)
            throw new InvalidDataException("M08 mixed, duplicate or nonchronological data");
        var context=rows.GroupBy(r=>Profile(r.Input)).OrderBy(g=>g.Key,StringComparer.Ordinal)
            .Select(g=>new DurationSupport(g.Key,g.Count(),Quantile(g.Select(r=>r.Result.Seconds!.Value),.75))).ToArray();
        var allowed=context.Where(g=>g.Count>=5).Select(g=>g.Key).ToHashSet();
        var control=select.Where(r=>allowed.Contains(Profile(r.Input))).ToArray();
        if(control.Length<10) return new();
        var fits=new[]{.1,1,10,100}.Select(lambda=>DurationRidge.Fit(rows,lambda)).ToArray();
        var scores=fits.Select(f=>Tune(control,f)).ToArray();
        var best=scores.OrderBy(s=>s.Mae+s.P95).ThenByDescending(s=>s.Lambda).First();
        var winner=fits.Single(x=>x.Lambda==best.Lambda);
        var spec=new DurationArtifact(DurationFeatures.Schema,Revision,first.Population,first.ActorGroup,first.Version,
            DurationFeatures.Names,context,winner,TrainingId(train,tune),rows.Length);
        var bench=new DurationBench(spec,null,scores);
        _=bench.Predict(rows[0]); // one warm-up on training input, no control labels
        return bench;
    }
}
