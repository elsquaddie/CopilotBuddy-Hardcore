internal static partial class ExpeditionTests
{
    private static (TrialWorld World,Director D,ExpeditionPlanner Planner) OneOrder(int variant,int seed,
        Func<Snapshot,TripMetric>? geometry=null)
    {
        var f=Create(variant);
        int q=f.Quests[0];
        var spec=f.Data.Spec with {Quests=[q]};
        QuestPart part=new(q,88005,0,1,[],f.Objects,[f.West,f.East]);
        var data=new TrialData(spec,new([],[],[],[]),[part],f.Data.Map,placements:[f.Data.Contacts[0]],
            rewards:new Dictionary<int,int>{{q,120}});
        var world=new TrialWorld(data,seed,f.Paths,true){Outdoors=true};
        world.StartWith(q);
        var planner=new ExpeditionPlanner(TripMethods.Trial(data),new(24,350,12,5),geometry);
        var d=new Director(1,data.Contacts,data.Map,new(),CombatExperience.Empty(),null,trialRules:f.Rules)
            {FieldQuests=true,Expedition=planner};
        var initial=world.Observe(0);
        d.Agenda.Commit(initial,q,"accepted journey");
        Require(SpinWait.SpinUntil(()=>{d.Warm(initial);return d.Ground(initial)!=null;},TimeSpan.FromSeconds(8)),"MMAP");
        return (world,d,planner);
    }

    internal static void Repair()
    {
        Pilot.UseLocalIndex();
        foreach(bool physical in new[]{false,true})
        foreach(int variant in new[]{0,1})
        foreach(int seed in new[]{1301,1302})
        {
            var f=Create(variant);
            var (world,d,engine)=OneOrder(variant,seed);
            using var planner=engine;
            // A third placement of an existing source arrives from observation.
            // The world index still contains only the two original placements.
            var fresh=f.Paths.Map(f.Camp,f.Camp).Ground(f.Camp with {X=f.Camp.X+34,Y=f.Camp.Y+12});
            world.ScheduleSpawn(new(-f.Objects[1],fresh,0,0,0,false,false),9);
            List<TripSite> failed=[];
            TripLeaf? receiver=null;
            bool reused=false;
            int reroute=0,max=0,staleWalks=0,late=0,after=0;
            double lastClosure=-1,time=0,maxElapsed=0;
            var timing=new DecisionTiming();
            for(int tick=1;tick<=550 && !world.Won;tick++)
            {
                time=.1*tick;
                world.Advance(time,.1);
                var s=world.Observe(tick);
                if(world.Won) break;
                if(physical && s.Motion is {State:"blocked"})
                {
                    Require(s.Last is {Issued:true,Command.Op:Op.Walk} && failed.Count==reroute+1,
                        "collision without a new delivery");
                    world.OpenLane();
                    reroute++;
                }
                if(s.Resources!.Any(r=>r.Pos.Distance(fresh)<.1f)) late++;
                var cmd=timing.Decide(d,s);
                if(planner.Calculation is {} background) Require(background.Wait(TimeSpan.FromSeconds(4)),"repair deadline");
                if(planner.Last is {} stats)
                {
                    max=Math.Max(max,stats.Expanded);
                    maxElapsed=Math.Max(stats.Elapsed,maxElapsed);
                    Require(stats.Expanded<=24 && stats.Measures<=12,"repair exploded");
                }
                var effect=world.Apply(s,cmd);
                timing.Applied(s,cmd,effect);
                if(cmd.Op==Op.Walk && effect=="walk")
                {
                    if(failed.Any(x=>d.Destination?.Target.Distance(x.At)<2) || failed.Count==2 && s.Time<9)
                        staleWalks++;
                    if(failed.Count<2)
                    {
                        var target=planner.Active??throw new InvalidDataException("movement without an active method");
                        Require(target.Leaf.Kind==TripKind.Gather && d.Destination?.Target.Distance(target.Site.At)<1,
                            "wrong destination during repair");
                        if(failed.Count==0) receiver=planner.Last!.Best!.Stops.Last().Leaf;
                        else reused=planner.Last is {End:"reconnected",Retained:1} &&
                            ReferenceEquals(receiver,planner.Last.Best!.Stops.Last().Leaf);
                        // A verified local closure arrives after the first
                        // accepted movement, not as a hint to the heuristic.
                        failed.Add(target.Site);lastClosure=time;
                        Console.WriteLine($"closure t={time:F1} entry={target.Site.Entry} x={target.Site.At.X:F1} version={planner.Version}");
                        if(physical)
                            world.BlockLane(s.Pos.Toward(cmd.Point!.Value,1.0f),.6f);
                        else
                        {
                            planner.Reject(s,target.Site,"blocked approach");
                            reroute++;
                        }
                    }
                }
                if(effect=="gather")
                {
                    Require(s.Time>=9 && s.Resources!.Single(u=>u.Id==cmd.Id).Pos.Distance(fresh)<.1f,"gather on a closed candidate");
                    after++;
                }
                if(cmd.Op==Op.Stop) break;
            }
            Console.WriteLine($"repair physical={physical} hits={world.BlockedSteps} v={variant} seed={seed} t={time:F1} yards={world.Distance:F1} planned={planner.Plans} applied={planner.Applied} "+
                $"failures={failed.Count} retained={planner.Retained} maxStates={max}/24 maxMs={maxElapsed:F2}/350 seen={late} "+
                $"stale={staleWalks} work={world.Progress} paid={world.Paid.Length} after={after} hp={world.MinHp} errors={world.BadCommands} {timing.Report()}");
            Require(world.Won && after==1 && late>0 && failed.Count==2 && reroute==2 && lastClosure<5 &&
                world.BlockedSteps==(physical?2:0) && !failed[0].Matches(failed[1]) && reused &&
                planner.Retained>0 && maxElapsed<350 && planner.Plans<20 &&
                staleWalks==0 && world.Progress==1 && world.Paid.Length==1 && world.Inventory?.Received==1 &&
                world.BadCommands==0 && world.MinHp==100,"failed to recover after two closures");
        }
    }
}
