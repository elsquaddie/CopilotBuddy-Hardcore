using System.Text.Json;

internal static partial class DurationTrial
{
    private static void Compare(DurationBench bench)
    {
        var rows=new List<Outcome>();
        for(int seed=FirstComparison;seed<FirstComparison+96;seed++)
        {
            var rules=Play(seed,Arm.Rules,null);
            var shadow=Play(seed,Arm.Shadow,bench.Predict);
            var candidate=Play(seed,Arm.Candidate,bench.Predict);
            Require(rules.Start==shadow.Start && rules.Start==candidate.Start,$"different start {seed}");
            VerifyMirror(rules,shadow);
            if(rules.Metrics.Selected==candidate.Metrics.Selected) VerifyMirror(rules,candidate);
            Require(candidate.Metrics.Switch==(rules.Metrics.Selected!=candidate.Metrics.Selected) &&
                candidate.Metrics.Rule==rules.Metrics.Rule && candidate.Metrics.Alternative==rules.Metrics.Alternative,
                $"intervention outside the first decision at {seed}");
            rows.AddRange([rules.Metrics,shadow.Metrics,candidate.Metrics]);
            if(rows.Count%72==0) Console.WriteLine($"matched journeys={rows.Count/3}");
        }
        var baseline=rows.Where(x=>x.Arm==nameof(Arm.Rules)).ToArray();
        var proposed=rows.Where(x=>x.Arm==nameof(Arm.Candidate)).ToArray();
        var pairs=baseline.Zip(proposed).ToArray();
        var shifts=pairs.Select(p=>p.Second.XpPerHour-p.First.XpPerHour).ToArray();
        var summary=new {
            Matched=baseline.Length,ShadowIdenticalTicks=baseline.Sum(x=>x.Ticks),
            ShadowIdenticalIssues=baseline.Sum(x=>x.Issued),ShadowPhase="after final tick",
            Arms=rows.GroupBy(x=>x.Arm).Select(Group).ToArray(),
            Paired=new {
                Changed=proposed.Count(x=>x.Switch),
                Faster=shifts.Count(d=>d>0),Slower=shifts.Count(d=>d<0),Tied=shifts.Count(d=>d==0),
                LowerHp=pairs.Count(p=>p.Second.MinHp<p.First.MinHp),
                LowerMana=pairs.Count(p=>p.Second.MinMana<p.First.MinMana),
                LessWork=pairs.Count(p=>p.Second.Credited<p.First.Credited),
                MoreMissedLoot=pairs.Count(p=>p.Second.LostBodies>p.First.LostBodies),
                DeltaXpPerHour=shifts.Average(),Interval95=Bootstrap(shifts),
                DeltaSeconds=pairs.Average(p=>p.Second.Seconds-p.First.Seconds)
            }
        };
        File.WriteAllLines(Report("journeys.jsonl"),rows.Select(row=>JsonSerializer.Serialize(row)));
        File.WriteAllText(Report("summary.json"),JsonSerializer.Serialize(summary,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(summary));
        foreach(var arm in rows.GroupBy(m=>m.Arm))
        {
            Require(arm.Count()==96 && arm.All(x=>x.Alternative!=null && x.Opened),"incomplete paired comparison");
            if(arm.Key!=nameof(Arm.Rules))
                Require(arm.Any(x=>x.RuleEstimate!=null && x.OtherEstimate!=null),"no predictions in "+arm.Key);
        }
        Require(baseline.All(x=>x.Credited==1 && x.Rewarded && x.Bodies>0 && x.LostBodies==0),
            "baseline failed to demonstrate progression or loot");
    }

    private static void VerifyMirror(Trip rules,Trip run)
    {
        var x=run.Metrics;
        var stripped=x with {Arm=nameof(Arm.Rules),RuleEstimate=null,OtherEstimate=null,Switch=false};
        Require(stripped==rules.Metrics && rules.Steps.Count==run.Steps.Count,$"different outcome {x.Seed} {x.Arm}");
        for(int i=0;i<rules.Steps.Count;i++)
        {
            var a=rules.Steps[i];
            var b=run.Steps[i];
            Require(a.Effect==b.Effect && CommandMatch.Same(a.Action,b.Action) &&
                JsonSerializer.Serialize(a.Action)==JsonSerializer.Serialize(b.Action),
                $"changed command at seed {x.Seed}, tick {i+1}, arm {x.Arm}");
        }
    }

    private static object Group(IGrouping<string,Outcome> group)
    {
        var sample=group.ToArray();
        var delays=sample.Where(t=>t.Reaction!=null).Select(t=>t.Reaction!.Value).Order().ToArray();
        var addDelays=sample.Where(t=>t.AddReaction!=null).Select(t=>t.AddReaction!.Value).Order().ToArray();
        double? P(double q)=>delays.Length==0?null:DurationBench.Quantile(delays,q);
        double? AddP(double q)=>addDelays.Length==0?null:DurationBench.Quantile(addDelays,q);
        return new {
            Arm=group.Key,N=sample.Length,Eligible=sample.Count(x=>x.Alternative!=null),
            BothPredicted=sample.Count(x=>x.RuleEstimate!=null && x.OtherEstimate!=null),
            PreferredOther=sample.Count(x=>x.Switch),FirstShots=sample.Count(x=>x.Opened),
            NoOpening=sample.Count(x=>!x.Opened),Deaths=sample.Count(x=>x.End=="death"),
            Unresolved=sample.Count(x=>x.End is "timeout" or "stop"),Critical=sample.Count(x=>x.MinHp<25),
            Retreats=sample.Count(x=>x.Retreats>0),Additional=sample.Count(x=>x.Added>0),
            ForcedGroups=sample.Count(x=>x.PeakAttackers>1),LowestHp=sample.Min(x=>x.MinHp),
            MeanMinHp=sample.Average(x=>x.MinHp),MeanEndHp=sample.Average(x=>x.EndHp),
            LowestMana=sample.Min(x=>x.MinMana),MeanMinMana=sample.Average(x=>x.MinMana),
            MeanEndMana=sample.Average(x=>x.EndMana),MeanSpentMana=sample.Average(x=>x.SpentMana),
            Bodies=sample.Sum(x=>x.Bodies),OpenedBodies=sample.Sum(x=>x.OpenedBodies),Looted=sample.Sum(x=>x.Looted),
            Refused=sample.Sum(x=>x.Refused),Credited=sample.Sum(x=>x.Credited),Rewarded=sample.Count(x=>x.Rewarded),
            TotalXp=sample.Sum(x=>x.Xp),TotalSeconds=sample.Sum(x=>x.Seconds),
            MeanFirstKill=sample.Average(x=>x.FirstKill),MeanSeconds=sample.Average(x=>x.Seconds),
            MeanXpPerHour=sample.Average(x=>x.XpPerHour),TotalXpPerHour=3600*sample.Sum(x=>x.Xp)/sample.Sum(x=>x.Seconds),
            ReactionSeconds=new {Measured=delays.Length,P50=P(.5),P95=P(.95),P99=P(.99)},
            AddReactionSeconds=new {Measured=addDelays.Length,P50=AddP(.5),P95=AddP(.95),P99=AddP(.99)}
        };
    }

    // Resample entire pairs. Every seed contributes, including failures and ties.
    private static double[] Bootstrap(double[] pairs)
    {
        var random=new Random(808900);
        var draws=new double[10000];
        for(int k=0;k<draws.Length;k++)
        {
            double total=0;
            for(int i=0;i<pairs.Length;i++) total+=pairs[random.Next(pairs.Length)];
            draws[k]=total/pairs.Length;
        }
        return [DurationBench.Quantile(draws,.025),DurationBench.Quantile(draws,.975)];
    }
}
