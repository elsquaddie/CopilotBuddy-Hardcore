internal static class TargetChoiceTests
{
    private static void Check(bool pass,string reason)
    {
        if(!pass) throw new InvalidDataException("Target selection · "+reason);
    }

    private static NeuralPolicy PreferWounded()
    {
        // Deterministic ordering to test whether a recommendation reaches dispatch.
        var hidden=Enumerable.Range(0,24).Select(_=>new double[DecisionContext.Width+1]).ToArray();
        hidden[0][21]=-4;
        hidden[0][^1]=3;
        var output=new double[25];
        output[0]=3;
        return new NeuralPolicy(new ActionNetwork(DecisionContext.Schema,"abcde01234567890",hidden,output,
            true,false,false,Enumerable.Repeat(6,11).ToArray()));
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        string file=Path.Combine(Paths.Root,"datasets","agent","field-20261219-194514.jsonl");
        var rows=FieldReview.Lines(file).Where(l=>l.Contains("\"Seq\":763,") || l.Contains("\"Seq\":15106,"))
            .Select(FieldRow.Read).Where(r=>r.Frame.Seq is 763 or 15106 && r.Reply?.Action.Forecast!=null)
            .Take(2).ToArray();
        var live=rows[1].Frame;
        var original=rows[1].Reply!.Action;
        var baseline=live.Units.Single(u=>u.Id==original.Id);
        var choices=live.Units.Where(u=>live.Wants(original.Quest,u.Entry) && u.Sight &&
            u.Pos.Distance(live.Pos)<=live.OpeningRange && live.CanEngage(u)).ToArray();
        var models=DomainModels.Load(strict:true)!;
        var deployed=new NeuralPolicy(models);
        var result=deployed.Target(live,baseline,choices,[original.Quest],original.Quest,
            new Terrain(Paths.Maps,live.Pos,live.Pos,live.Map),CombatExperience.Empty());
        Console.WriteLine($"Recorded {live.Seq} alternatives={choices.Length} field={deployed.Trace.Tag} "+
            $"compared={deployed.Trace.Comparisons} changed={deployed.Trace.Changes}");
        Check(choices.Length==2 && choices.Contains(result) && deployed.Trace is
            {Domain:"target",Enabled:true,Comparisons:1} && deployed.Trace.Tag==models.Field.Tag,
            "deployed field weights did not compare the recorded pair");
        var row=rows[0];
        var cast=row.Reply!.Action;
        var first=row.Frame.Units.Single(u=>u.Id==cast.Id);
        // Isolate the hunt from the simultaneous marked turn-in in this recording.
        var s=row.Frame with {Units=[first],Last=null,Radar=null,Sources=[],Camp=null,Local=null,
            Journal=[new(cast.Quest,Stage.Active)]};
        var second=first with {Id=first.Id+1,Hp=50,Health=first.Health/2,Pos=first.Pos with {X=first.Pos.X-4}};
        var policy=PreferWounded();
        var d=new Director(s.Map,[],AreaIndex.Load(s.Map),new QuestAgenda(),CombatExperience.Empty(),null)
            {FieldQuests=true,Neural=policy};
        d.Agenda.Commit(s,cast.Quest,"test route");
        var approach=s with {Units=[first with {Sight=false}]};
        d.Warm(approach);
        Check(SpinWait.SpinUntil(()=>{d.Warm(approach);return d.Ground(approach)!=null;},TimeSpan.FromSeconds(6)),
            "terrain");
        var route=d.Step(approach);
        Check(d.Destination?.Id==first.Id,"route not reserved "+route.Reason);
        var shot=s with {Seq=s.Seq+1,Time=s.Time+.3,Units=[first,second]};
        var pick=d.Step(shot);
        Console.WriteLine($"Approach {route.Op} then {pick.Op} {pick.Reason} changed={policy.Trace.Changes}");
        Check(pick is {Op:Op.Cast,Forecast:not null} && pick.Id==second.Id && FieldSafety.Allowed(shot,pick) &&
            policy.Trace is {Domain:"target",Changes:1,Comparisons:1},"approach reservation blocked live target choice");
        var pending=d.Step(shot with {Seq=shot.Seq+1,Time=shot.Time+.01});
        Check(pending.Op==Op.Wait && policy.Trace.Comparisons==1,"reconsidered pending shot");
        foreach(string effect in new[]{"face","target","stale","claimed"})
        {
            var picker=PreferWounded();
            var player=new Director(s.Map,[],AreaIndex.Load(s.Map),new QuestAgenda(),CombatExperience.Empty(),null)
                {FieldQuests=true,Neural=picker};
            player.Agenda.Commit(approach,cast.Quest,"fresh alternatives");
            Check(SpinWait.SpinUntil(()=>{player.Warm(approach);return player.Ground(approach)!=null;},
                TimeSpan.FromSeconds(6)),"approach terrain");
            player.Step(approach);
            var proposed=player.Step(shot);
            Check(proposed.Op==Op.Cast && proposed.Id==second.Id,"opening fixture "+effect+" "+proposed.Reason);
            // The other target takes damage between targeting and facing.
            var alternative=first with {Hp=18,Health=first.Health/5};
            var now=shot with {Time=shot.Time+.1,Seq=shot.Seq+1,Target=second.Id,
                Units=[alternative,second with {Free=effect!="claimed"}],
                Last=new(shot.Seq,proposed,effect=="claimed"?"face":effect,shot.Time+.02)};
            var retry=player.Step(now);
            if(effect=="stale")
            {
                var options=new LocalHunt().Rank(now,now.Units,[cast.Quest],cast.Quest,null,
                    CombatExperience.Empty(),player.Ground(now),true,false,0);
                foreach(var o in options) Console.WriteLine($"after stale hp={o.Mob.Hp} chosen={o.Mob.Id==retry.Id} "+
                    $"fight={o.Cost.Fighting:F3} pickup={o.Cost.PickupYards:F3} recovery={o.Cost.Recovery:F3} "+
                    $"cost={o.Seconds:F3} value={o.Value:F3} risk={o.Risk:F4} compared={picker.Trace.Comparisons}");
                Check(options.Length==2 && options[0].Mob==alternative && options[0].Seconds<options[1].Seconds &&
                    retry.Forecast?.Seconds>=options[1].Cost.Fighting,
                    "wounded ordering must not reduce the safety forecast");
            }
            bool retain=effect is "face" or "target";
            Check(retry.Op==Op.Cast && retry.Id==(retain?second.Id:first.Id) && FieldSafety.Allowed(now,retry),
                effect+" lost valid preparation or missed a veto "+retry.Op+" "+retry.Id);
            if(retain) Check(picker.Trace.Comparisons==1,"same preparation counted again");
        }
        var test=PreferWounded();
        Actor Target(Actor candidate)=>test.Target(shot,first,[first,candidate],[cast.Quest],
            cast.Quest,d.Ground(shot),CombatExperience.Empty());
        foreach(var invalid in new[]{second with {Free=false},second with {Sight=false},second with {Dead=true},
            second with {Level=first.Level+1},second with {Elite=true},second with {Pos=first.Pos with {X=first.Pos.X+10}}})
            Check(Target(invalid).Id==first.Id,"unsafe alternative");
        Check(test.Trace.Evaluations==0,"single candidate inflated counters");
        Check(Target(second).Id==second.Id,"expected alternative");
        Console.WriteLine("Target choice before cast, safety filters and pending contact passed");
    }
}
