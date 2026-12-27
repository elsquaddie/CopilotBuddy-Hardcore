using System.Globalization;
using System.Text.Json;

internal sealed partial class DurationBench
{
    private sealed record PointEstimate(DurationRow Row,double? Rule,double? Simple,double? Candidate,int Prior)
    {
        internal bool Common=>Rule!=null && Simple!=null && Candidate!=null;
        internal bool Danger=>Row.Result is {MinHp:<25} or {Added:>0} or {End:"death" or "manual" or "escape"};
    }
    private static string F(double? value)=>value?.ToString("F6",CultureInfo.InvariantCulture)??"";
    private static string Band(int level)=>level<=5?"01-05":level<=10?"06-10":"11+";
    private static string Quality(int n)=>n>=10?"measured":"insufficient";

    private static string Statistics(string population,string group,PointEstimate[] all,string method,
        Func<PointEstimate,double?> prediction)
    {
        var results=all.Where(p=>Label(p.Row) && prediction(p).HasValue)
            .Select(p=>new {p.Row.Session,Delta=p.Row.Result.Seconds!.Value-prediction(p)!.Value}).ToArray();
        var bySession=results.GroupBy(x=>x.Session).ToArray();
        var errors=results.Select(x=>Math.Max(0,x.Delta)).ToArray();
        var available=all.Where(p=>prediction(p).HasValue).ToArray();
        string head=string.Join(",",population,group,method,all.Length,available.Length,all.Count(p=>Label(p.Row)),
            results.Length,bySession.Length,Quality(bySession.Length));
        if(results.Length==0) return head+",,,,,,";
        var perSession=bySession.Select(g=>g.Average(t=>Math.Abs(t.Delta))).ToArray();
        return head+","+string.Join(",",F(perSession.Average()),F(Quantile(perSession,.95)),
            F(results.Average(t=>Math.Abs(t.Delta))),F(Quantile(errors,.95)),F(errors.Max()),
            F(Quantile(bySession.Select(g=>g.Max(t=>Math.Max(0,t.Delta))),.95)));
    }

    private static void WriteGroup(List<string> summary,string pop,string group,PointEstimate[] cases)
    {
        void Emit(string name,Func<PointEstimate,double?> prediction)=>
            summary.Add(Statistics(pop,group,cases,name,prediction));
        Emit("rule",p=>p.Rule);
        Emit("quartile",p=>p.Simple);
        Emit("ridge",p=>p.Candidate);
        Emit("quartile-or-rule",p=>p.Simple??p.Rule);
        Emit("ridge-or-rule",p=>p.Candidate??p.Rule);
    }

    private static PointEstimate[] Score(DataSet data,DurationBench bench)
    {
        // No history from the laboratory is attached to an archived character.
        var known=data.Train.Where(r=>Label(r) && Known(r.ActorGroup) && Known(r.Version))
            .ToLookup(r=>(r.ActorGroup,r.Version,r.Input.Map,r.Input.Zone,r.Input.Level,r.Input.Entry));
        return data.Test.Select(r=>{
            double? rule=r.Input.RuleSeconds>0?r.Input.RuleSeconds:null;
            var x=r.Input;
            var prior=known[(r.ActorGroup,r.Version,x.Map,x.Zone,x.Level,x.Entry)].Count();
            return new PointEstimate(r,rule,bench.Simple(r),bench.Predict(r),prior);
        }).ToArray();
    }

    private static void Describe(DataSet data,PointEstimate[] points,List<string> table,List<string> individual)
    {
        string pop=data.Population;
        void Group(string group,Func<PointEstimate,bool> test)=>WriteGroup(table,pop,group,points.Where(test).ToArray());
        Group("all",_=>true);
        Group("common",x=>x.Common);
        Group("rare",x=>x.Prior<5);
        Group("danger",x=>x.Danger);
        Group("below25",x=>x.Row.Result.MinHp<25);
        Group("extra",x=>x.Row.Result.Added>0);
        Group("interrupted",x=>x.Row.Result.Interrupted);
        foreach(var end in new[]{"kill","death","manual","escape","gap","cut","unknown"})
            Group("end-"+end,x=>x.Row.Result.End==end);
        var zones=data.Train.Select(r=>(r.Input.Map,r.Input.Zone)).ToHashSet();
        var levels=data.Train.Select(r=>Band(r.Input.Level)).ToHashSet();
        var versions=data.Train.Select(r=>r.Version).Where(Known).ToHashSet();
        var actors=data.Train.Select(r=>r.ActorGroup).Where(Known).ToHashSet();
        Group("new-zone",x=>!zones.Contains((x.Row.Input.Map,x.Row.Input.Zone)));
        Group("new-level-band",x=>!levels.Contains(Band(x.Row.Input.Level)));
        Group("new-version",x=>Known(x.Row.Version) && !versions.Contains(x.Row.Version));
        Group("new-owner",x=>Known(x.Row.ActorGroup) && !actors.Contains(x.Row.ActorGroup));
        Group("unknown-version",x=>!Known(x.Row.Version));
        foreach(var band in points.Select(p=>Band(p.Row.Input.Level)).Distinct())
            Group("level-"+band,x=>Band(x.Row.Input.Level)==band);
        foreach(var level in points.Select(p=>p.Row.Input.Level).Distinct().Order())
            Group("exact-"+level,x=>x.Row.Input.Level==level);
        foreach(var session in points.GroupBy(p=>p.Row.Session))
            WriteGroup(table,pop,session.Key,session.ToArray());
        foreach(var p in points)
        {
            var r=p.Row;
            var y=r.Result;
            individual.Add(string.Join(",",pop,r.Session,r.Episode,r.ActorGroup,r.Version,r.Seq,r.Input.Level,
                r.Input.Map,r.Input.Zone,r.Input.Entry,p.Prior,y.End,y.Reason,y.Interrupted?1:0,y.MinHp,y.Added,
                F(y.Observed),F(y.Seconds),F(p.Rule),F(p.Simple),F(p.Candidate),p.Common?1:0,
                y.Interrupted && p.Rule.HasValue?F(Math.Max(0,y.Observed-p.Rule.Value)):""));
        }
        Console.WriteLine($"M08 {pop} test_sessions={points.DistinctBy(p=>p.Row.Session).Count()} " +
            $"rows={points.Length} kills={points.Count(p=>Label(p.Row))} interrupted={points.Count(p=>p.Row.Result.Interrupted)} " +
            $"danger={points.Count(p=>p.Danger)} comparable={points.Count(p=>p.Common)}");
        foreach(var line in table.Where(r=>r.StartsWith(pop+",all,",StringComparison.Ordinal))) Console.WriteLine(line);
    }

    internal static void Evaluate()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        var trial=Read(true);
        var archive=Read(false);
        var bench=LoadTrial();
        if(bench.model==null || bench.model.Training!=TrainingId(trial.Train,trial.Tune))
            throw new InvalidDataException("M08 data drift or unavailable candidate");
        // Warm up the deserialized implementation without scoring any test row.
        foreach(var row in trial.Train.Take(8)) _=bench.Predict(row);
        var sample=Score(trial,bench);
        var archived=Score(archive,bench);
        if(sample.Count(p=>p.Common && Label(p.Row))<10 || archived.Any(p=>p.Simple!=null || p.Candidate!=null))
            throw new InvalidDataException("M08 insufficient trial coverage or cross-population prediction");
        var summary=new List<string>{"Population,Group,Method,Openings,Forecasts,Kills,Scored,Sessions,Status,"+
            "SessionMae,P95SessionMae,EpisodeMae,P95Under,MaxUnder,P95SessionMaxUnder"};
        var rows=new List<string>{"Population,Session,Episode,Owner,Version,Seq,Level,Map,Zone,Entry,TrainCount,"+
            "End,Reason,Interrupted,MinHp,Added,Observed,Seconds,Rule,Simple,Ridge,Common,ElapsedOverRule"};
        Describe(archive,archived,summary,rows);
        Describe(trial,sample,summary,rows);
        File.WriteAllLines(Evidence("Groups.csv"),summary);
        File.WriteAllLines(Evidence("HeldOut.csv"),rows);
        File.WriteAllText(Evidence("Episodes.json"),JsonSerializer.Serialize(new {
            schema=DurationFeatures.Schema,features=DurationFeatures.Names,
            inputs=new[]{archive,trial}.Select(d=>new {d.Population,d.File,d.Checksum,d.Bytes,
                partitions=new[]{d.Train,d.Tune,d.Test}.Select((set,i)=>new {
                    part=new[]{"train","tune","test"}[i],sessions=set.DistinctBy(r=>r.Session).Count(),
                    openings=set.Length,kills=set.Count(Label),interrupted=set.Count(r=>r.Result.Interrupted),
                    missing=set.Count(r=>r.Input.Missing.Length>0),eligible=set.Count(Trainable)
                })}),model=bench.model.Revision,training=bench.model.Training,loss="seconds",
            budgetMs=BudgetMs,liveEnabled=false},new JsonSerializerOptions{WriteIndented=true}));
    }
}
