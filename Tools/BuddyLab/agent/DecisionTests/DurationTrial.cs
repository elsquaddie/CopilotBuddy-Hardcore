using System.Text.Json;

// An offline intervention on one decision. There is no model reference in Player.
internal static partial class DurationTrial
{
    private const int Quest=61808,FirstHistory=808100,FirstComparison=808500;
    private static string Report(string name)=>DurationBench.Evidence("Trial-"+name);

    private static void Require(bool condition,string message)
    {
        if(!condition) throw new InvalidDataException("M08 trial "+message);
    }

    private static bool Prefer(LocalHunt.Option rule,LocalHunt.Option other,double? baseline,double? estimate)
    {
        if(baseline is not (>0 and <double.PositiveInfinity) || estimate is not (>0 and <double.PositiveInfinity))
            return false;
        var best=rule with {Cost=rule.Cost with {Fighting=baseline.Value}};
        var alternative=other with {Cost=other.Cost with {Fighting=estimate.Value}};
        return alternative.Score>best.Score && LocalHunt.EquivalentShot(best,alternative);
    }

    private static void CheckOrdering()
    {
        var scene=AutoTargets.CostScene();
        var s=scene.Observe(0);
        var picks=new LocalHunt().Rank(s,s.Units,[748,761],748,null,CombatExperience.Empty(),null,true,false,0);
        Require(picks.Length==2,"M04 controls");
        var rule=picks[0];
        var other=picks[1] with {Quest=rule.Quest};
        Require(Prefer(rule,other,20,1),"one clearly faster admissible alternative was not compared");
        Require(!Prefer(rule,picks[1],20,1) && !Prefer(rule,other with {Risk=rule.Risk+.01},20,1),
            "a prediction bypassed the task or risk constraint");
        foreach(double? missing in new double?[]{null,double.PositiveInfinity,double.NaN,0,-1})
            Require(!Prefer(rule,other,20,missing) && !Prefer(rule,other,missing,1),"invalid estimate changed a rule");
    }

    internal static void Generate()
    {
        Pilot.UseLocalIndex();
        CheckOrdering();
        foreach(int seed in new[]{808001,808002})
        {
            var test=Play(seed,Arm.Rules,null);
            Console.WriteLine(JsonSerializer.Serialize(test.Metrics));
            Require(test.Metrics is {Opened:true,Credited:1,Rewarded:true,LostBodies:0} &&
                test.Episode?.Result.End=="kill" && (test.Metrics.Added>0)==Surprise(seed),
                $"start {seed}: missing primary, receipt or emergency response");
        }
        List<string> rows=[];
        for(int seed=FirstHistory;seed<FirstHistory+360;seed++)
        {
            var run=Play(seed,Arm.Rules,null);
            if(run.Episode==null)
                throw new InvalidDataException($"No issued shot in history {seed}, end={run.Metrics.End}");
            rows.Add(JsonSerializer.Serialize(run.Episode));
            if(rows.Count%60==0) Console.WriteLine($"trial histories={rows.Count}");
        }
        File.WriteAllLines(Report("episodes.jsonl"),rows);
    }

    internal static void Compare()
    {
        Pilot.UseLocalIndex();
        CheckOrdering();
        Compare(DurationBench.ForJourneys());
    }

    private enum Arm { Rules,Shadow,Candidate }
    private static DurationRow Before(int seed,Snapshot s,Actor target)
    {
        string session=seed>=FirstComparison?$"j{seed-FirstComparison+1:D4}":
            seed<FirstHistory?$"p{seed-808000:D4}":$"s{seed-FirstHistory+1:D4}";
        var input=DurationFeatures.Read(s,target,"druid");
        Require(input.Missing.Length==0,$"unexpected missing input at {seed}");
        return new(session,"t001","trial-v1","trial",s.Seq,s.Time,input,
            new("pending",null,0,null,null,null,false,null),session+"-01");
    }

    private sealed record Proposal(LocalHunt.Option Rule,LocalHunt.Option Other,DurationRow Input);
    private sealed record Choice(ActionPlan Action,DurationRow Before,int RuleEntry,int? Alternative,
        double? RuleEstimate=null,double? OtherEstimate=null,bool Switch=false,Proposal? Pair=null);

    private static Choice Evaluate(Choice choice,Func<DurationRow,double?> predict)
    {
        if(choice.Pair is not {} pair) return choice;
        double? a=predict(choice.Before),b=predict(pair.Input);
        return choice with {RuleEstimate=a,OtherEstimate=b,Switch=Prefer(pair.Rule,pair.Other,a,b)};
    }

    private static Choice Opening(Scene scene,Snapshot s,ActionPlan rule,Arm arm,Func<DurationRow,double?>? bench)
    {
        Require(rule.Forecast is {Plan:null} && FieldSafety.Opening(s,rule) && FieldSafety.Allowed(s,rule) &&
            !FieldSafety.Defending(s),"rejected rule or voluntary group");
        var planner=new IntentPlanner(true,false,CombatExperience.Empty());
        planner.Prime(s.Map,scene.Index);
        planner.Observe(s);
        var targets=planner.Targets(s,[Quest],new Travel(true),true);
        var options=new LocalHunt().Rank(s,targets,[Quest],Quest,null,planner.Memory,
            scene.Driver.Ground(s),false,false,0);
        Require(options.Length>0 && options[0].Mob.Id==rule.Id && rule.Quest==Quest,
            $"LocalHunt and Director disagree at {scene.Seed}");
        var first=options[0];
        var result=new Choice(rule,Before(scene.Seed,s,first.Mob),first.Mob.Entry,null);
        if(options.Length!=2 || !options[1].Shot) return result;
        var second=options[1];
        var cast=Prepare(s,planner,second);
        if(cast==null) return result;
        result=result with {Alternative=second.Mob.Entry,Pair=new(first,second,Before(scene.Seed,s,second.Mob))};
        if(bench==null || arm!=Arm.Candidate) return result;
        result=Evaluate(result,bench);
        if(!result.Switch) return result;
        scene.Driver.Replaced(s.Seq,rule);
        scene.Driver.episodes.Begin(s,Quest,second.Mob,Quest,LocalHunt.Explain(second,first));
        return result with {Action=scene.Driver.Prepared(s,cast),Before=result.Pair!.Input};
    }

    private static ActionPlan? Prepare(Snapshot s,IntentPlanner planner,LocalHunt.Option option)
    {
        var druid=new Druid();
        var mob=option.Mob;
        var forecast=BattleForecast.Estimate(s,mob,planner.Memory);
        if(BattleForecast.Refuse(s,mob,forecast)!=null || forecast.Plan!=null) return null;
        var action=druid.Fight(s,mob,false);
        if(action.Op!=Op.Cast || action.Id!=mob.Id || action.Quest!=option.Quest) return null;
        var exit=druid.Prepare(s,mob,planner);
        if(exit==null) return null;
        action=action with {Forecast=forecast with {Exit=exit}};
        return FieldSafety.Opening(s,action) && FieldSafety.Allowed(s,action)?action:null;
    }
}
