internal static class TripTerrainTests
{
    private static readonly Point Start=new(-2052.4893f,-358.84998f,-6.420806f);
    private static readonly Point Across=new(-2054.6f,-344.8f,-6.6f);
    private static readonly Point Bank=new(-2042.49f,-378.85f,-6.68f);
    private static readonly Point End=new(-2032.49f,-368.85f,-4.95f);
    private static readonly Point Bridge=new(-2052,-352,-5.5f);
    private const int Seed=2117;

    private static void Check(bool condition,string reason)
    {
        if(!condition) throw new InvalidDataException("M06-02 "+reason);
    }

    private static Snapshot Scene()=>new(1,10,Start,Stage.Unknown,Stage.Unknown,[],new(),Level:8,
        Journal:[new(81,Stage.Active),new(82,Stage.Active),new(83,Stage.Active)],
        Work:[new(81,0,0,1,[],[],[]),new(82,0,0,1,[],[],[]),new(83,0,0,3,[],[],[])]);

    private static Snapshot Closed(Snapshot s)=>s with
    {
        Motion=new(Across,null,"blocked",s.Time,null,
            Enumerable.Range(-4,9).Select(i=>Bridge with {X=Bridge.X+i}).ToArray(),2)
    };

    private static Snapshot Patrol(Snapshot s)=>s with
    {
        Units=[new(1,1,new(-2054,-290,-6),Hostile:true,Aggro:15)],
        ForecastPositions=new Dictionary<ulong,Point>{{1,new(-2054,-325,-6)}}
    };

    private static FieldTasks Tasks(Snapshot s)
    {
        var tasks=new FieldTasks();
        var main=new AtlasStop("Work",81,End,0,0);
        tasks.Apply(s,main);
        tasks.Offer(s,[(main,5),(new("Work",82,Across,0,0),6),(new("Work",83,Bank,0,0),7)],false);
        return tasks;
    }

    private static void Score(FieldTasks tasks,Snapshot s,bool force=true)
    {
        tasks.Journey.Update(s,tasks,new(),[],new(true),new(false,false),null,force);
        Check(tasks.Journey.Main?.Stop==tasks.Selected,"manual choice lost");
    }

    private static SideTask[] Survey(FieldTasks tasks,Snapshot s)
    {
        tasks.Journey.TerrainEnabled=true;
        Score(tasks,s);
        var work=tasks.Journey.TerrainPending??throw new InvalidDataException("survey missing");
        work.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        Score(tasks,s);
        return tasks.Journey.Along;
    }

    private static void BridgeAndPatrol()
    {
        var s=Scene();
        var closed=Closed(s);
        var patrol=Patrol(s);
        var tasks=Tasks(s);
        var finder=new Pathfinder();
        Check(Start.Distance(Across)<Start.Distance(Bank),"cross-bank stop must appear closer");
        foreach(var frame in new[]{closed,patrol})
        {
            tasks.Journey.TerrainEnabled=false;
            Score(tasks,frame);
            Check(tasks.Journey.Along is [{Stop.Quest:82},..],"control no longer shows the chord error");
            var reason=frame.Motion!=null?"obstacle":"patrol";
            Check(TripTerrain.Measure(finder,frame,Start,Across) is {Pass:false} denied &&
                denied.Reason==reason,"crossing was not rejected by "+reason);
            var after=Survey(tasks,frame);
            Check(after is [{Stop.Quest:83}],"unreachable stop retained for "+reason);
            var open=Survey(tasks,s with {Seq=2,Time=10.1});
            Check(open is [{Stop.Quest:82,ExtraYards:19},{Stop.Quest:83,ExtraYards:22}],
                "route was not reevaluated on both legs after "+reason);
            Score(tasks,Closed(s with {Seq=3,Time=10.2}),false);
            Check(tasks.Journey.Along.Length==0,"closed bridge held a bonus until the next scan");
            Console.WriteLine($"MMAP {reason} chord={Start.Distance(Across):F2}/{Start.Distance(Bank):F2} "+
                $"control=82 restricted=83 extra={after[0].ExtraYards} clear=82 extra={open[0].ExtraYards}");
        }
        Check(TripTerrain.Measure(finder,closed with {Motion=closed.Motion! with {State="stale"}},Start,Across)
            is {Pass:true},"dropped movement was interpreted as a physical obstacle");
        Check(TripTerrain.Measure(finder,patrol with {ForecastPositions=null},Start,Across) is {Pass:true},
            "forecast control rejected a distant stationary sentry");
        Check(TripTerrain.Measure(finder,patrol,Start,Bank) is {Pass:true,Exposure:>0},
            "no warning margin on the safe route past a patrol");
        Check(TripTerrain.Measure(finder,s,Start,End with {Z=End.Z+90})==null,
            "missing floor counted as a confirmed or prohibited path");
    }

    private static void River()
    {
        var finder=new Pathfinder();
        var town=new Point(-2341.4f,-445.449f,-6.4173f);
        var river=Scene() with {Pos=new(-2218.5f,-22.2f,7),Travel=new(true,true,false,false,false,0,0,0,0,0)};
        var outbound=TripTerrain.Measure(finder,river,river.Pos,town);
        var back=TripTerrain.Measure(finder,river,town,river.Pos);
        Check(outbound is {Pass:true,Yards:>430 and <540,WaterYards:>35 and <85,Rise:>8} &&
            back is {Pass:true,WaterYards:>35 and <85} && back.Value.Rise>outbound.Value.Rise+9,
            "water length, accumulated ascent or exit on either bank lost");
        var dry=TripTerrain.Measure(finder,river with {Hp=84},river.Pos,town);
        Check(dry is {Pass:true,WaterYards:0,Yards:>600},"hurt character lost the dry alternative");
        var wet=outbound!.Value;
        Check(TripDetours.Cost(wet)>wet.Yards+25 &&
            TripDetours.Cost(wet)>TripDetours.Cost(wet with {Rise=0}) &&
            TripDetours.Cost(wet with {Exposure=2})>TripDetours.Cost(wet)+13,
            "terrain penalties did not reach the comparison");
        Console.WriteLine($"MMAP river yards={wet.Yards:F2} ascent={wet.Rise:F2} wet={wet.WaterYards:F2} "+
            $"reverse={back!.Value.Yards:F2}/{back.Value.Rise:F2}/{back.Value.WaterYards:F2} dry={dry?.Yards:F2}");
    }

    private static void Revisions()
    {
        var s=Scene();
        var tasks=Tasks(s);
        var plan=tasks.Journey;
        plan.TerrainEnabled=true;
        Score(tasks,s);
        Check(plan.Along.Length==0,"a pending chord received a bonus");
        var first=plan.TerrainPending!;
        first.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        // Complete, but not yet delivered. Validate current inputs before
        // allowing the completed task to publish a choice.
        plan.TerrainRevision++;
        Score(tasks,s);
        Check(plan.Along.Length==0 && first!=plan.TerrainPending,"old world revision accepted");
        Survey(tasks,s);
        var ready=plan.TerrainPending;
        for(int i=0;i<20;i++) Score(tasks,s);
        Check(ready==plan.TerrainPending,"stable comparisons queued duplicate searches");
        Score(tasks,s with {Map=0});
        Check(plan.Along.Length==0 && ready!=plan.TerrainPending,"map changed but route survived");
        plan.TerrainPending!.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        Survey(tasks,s);
        var manual=tasks.Selected! with {At=End with {X=End.X+2}};
        tasks.Apply(s,manual);
        tasks.Offer(s,[(manual,1),(new("Work",82,Across,0,0),6)],false);
        Score(tasks,s);
        Check(plan.Along.Length==0 && plan.Main?.Stop==manual,"moved target reused old corridor");
        Score(tasks,s with {Combat=true});
        Check(plan.Along.Length==0 && tasks.Selected==manual,"attack discarded manual work");
        plan.TerrainEnabled=false;
        Score(tasks,s);
        Check(plan.Along is [{Stop.Quest:82}] && plan.Main?.Stop==manual,"rollback lost a commitment");
        Console.WriteLine("Delayed result rejected for revision/map/target, reuse=20, attack and rollback retained manual task");
    }

    private static TrialWorld World(bool closed)
    {
        var spec=new TrialSpec("crossing",1,215,8,220,340,[81,82,83],[],[],36,5,Start:Start);
        var camp=new Contact(70201,false,Start);
        var contacts=spec.Quests.Select(q=>new Listing(1,q,6,0,camp,camp,215,215)).ToArray();
        var nodes=new[]{End,Across,Bank}.Select((p,i)=>new Spawn(-72001-i,p,0,0,0,false,false)).ToArray();
        var work=nodes.Select((node,i)=>new QuestPart(spec.Quests[i],73001+i,0,i==2?3:1,[],
            [-node.Entry],[node.Pos])).ToArray();
        var data=new TrialData(spec,new([],[],[],[]),work,new(nodes),placements:contacts);
        var world=new TrialWorld(data,Seed,new());
        world.StartWith(spec.Quests);
        if(closed) world.BlockLane(Bridge,4);
        return world;
    }

    // The only independent variable is the first side choice. Normal travel,
    // collision, interaction range and item credit belong to the simulator.
    private static void Walk(bool closed,bool enabled)
    {
        var world=World(closed);
        var start=world.Observe(0);
        var s=closed?Closed(start):start;
        var tasks=Tasks(s);
        var timing=new DecisionTiming();
        var travel=new Travel(true);
        var watch=System.Diagnostics.Stopwatch.StartNew();
        if(enabled) Survey(tasks,s);
        else Score(tasks,s);
        double survey=watch.Elapsed.TotalMilliseconds;
        var side=tasks.Journey.Along.First().Stop;
        Check(side.Quest==(enabled && closed?83:82),"unexpected choice at simulated start");
        var target=side;
        ActionPlan Decide(Snapshot frame)
        {
            if(frame.Ui.Pane==Pane.Loot) return new(Op.TakeLoot,"loot",target.Quest,frame.Ui.LootId);
            var item=frame.Work!.Single(w=>w.Quest==target.Quest).Objects.Single();
            var node=frame.Resources!.Single(r=>r.Entry==item);
            if(!node.Reach)
                return travel.Go(frame,[new(Job.Gather,target.Quest,node.Pos,node.Id,target.Key,3,0,item)]);
            travel.Complete();
            return frame.Moving?new(Op.Halt,"stop"):new(Op.Gather,"gather",target.Quest,node.Id);
        }
        bool away=false;
        int left=0,empty=0;
        for(int i=1;i<=200;i++)
        {
            world.Advance(i*.1,.1);
            s=world.Observe(i);
            if(!away && s.Pos.Flat(start.Pos)>8){away=true;left=world.Progress;}
            if(away && s.Pos.Flat(start.Pos)<4){if(left==world.Progress) empty++;away=false;}
            if(world.Progress==2) break;
            if(world.Progress==1) target=tasks.Selected!;
            var action=timing.Decide(Decide,s);
            timing.Applied(s,action,world.Apply(s,action));
        }
        Console.WriteLine($"TrialWorld seed={Seed} closed={closed} survey={enabled} side={side.Quest} "+
            $"seconds={s.Time:F1} yards={world.Distance:F1} work={world.Progress} reward={world.Paid.Length} "+
            $"empty={empty} minHp={world.MinHp} blocked={world.BlockedSteps} denied={world.Denied} "+
            $"surveyWallMs={survey:F2} {timing.Report()}");
        Check(world.Denied==0 && world.BadCommands==0 && world.MinHp==100 && world.Paid.Length==0,
            "invalid command, damage or unearned reward");
        if(enabled || !closed)
            Check(world.Progress==2 && s.CanTurnIn(81) && world.BlockedSteps==0,
                "side and main items not physically gathered");
        else Check(world.BlockedSteps>0 && world.Progress<2,"old crossing did not reproduce the blockage");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        BridgeAndPatrol();
        River();
        Revisions();
        foreach(bool closed in new[]{true,false})
            foreach(bool enabled in new[]{false,true}) Walk(closed,enabled);
        Console.WriteLine("M06-02 PASS");
    }
}
