// Share the R01 field fixture. Its two observed actors are 27 and 10 yards
// from the hero. All subsequent actions run against a fresh TrialWorld.
internal static partial class AutoTargets
{
    internal static TrialWorld CostScene(bool reverse=false,bool dual=false,bool miss=false)=>
        Scene(748,761,reverse,dual:dual,miss:miss);
    internal static Director CostDirector(Snapshot s)=>Start(s,748);
}

internal static class EncounterCostTests
{
    private const int Primary=748,Side=761;

    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("M04-03 "+why);
    }

    private static LocalHunt.Option[] Rank(Snapshot s,Terrain? floor,int[]? allowed=null)=>
        new LocalHunt().Rank(s,s.Units,allowed??[Primary,Side],Primary,null,
            CombatExperience.Empty(),floor,true,false,0);

    private static void Fourth(Terrain terrain)
    {
        var world=Detour(true);
        var test=world.Observe(0);
        var far=test.Units.MaxBy(u=>test.Pos.Distance(u.Pos))!;
        Check(test.Units.Length==4 && test.Units.All(u=>test.CanEngage(u)),"blocked fixture failed tactical checks");
        var raw=Rank(test,null);
        var hunt=new LocalHunt();
        LocalHunt.Option[] Screen(Snapshot frame)=>hunt.Rank(frame,frame.Units,[Primary],Primary,null,
            CombatExperience.Empty(),terrain,true,false,0);
        var actual=Screen(test);
        int first=hunt.RouteQueries;
        Check(first==4 && Screen(test with {Time=.1,Units=test.Units.Reverse().ToArray()}).Single().Mob.Id==far.Id &&
            hunt.RouteQueries==0,"unbounded or order-dependent route checks");
        Console.WriteLine($"fourth geometric={string.Join(',',raw.Select(o=>o.Mob.Id))} routed={string.Join(',',actual.Select(o=>o.Mob.Id))} probes={first} repeat={hunt.RouteQueries}");
        Check(raw.Take(3).All(o=>o.Mob.Id!=far.Id) && raw.Length>=3 &&
            actual is [var only] && only.Mob.Id==far.Id,"fourth reachable candidate discarded");
        PrimaryOutcome(world,true);
    }

    private static void Approach(Snapshot s,Terrain terrain)
    {
        var a=s.Units.Single(u=>u.Entry==2956);
        var position=terrain.Ground(s.Pos with {X=s.Pos.X+s.OpeningRange+2.75f});
        var walk=s with {Units=[a with {Pos=position}]};
        var choice=new LocalHunt().Rank(walk,walk.Units,[Primary],Primary,null,
            CombatExperience.Empty(),terrain,true,true,0).Single();
        double yards=EncounterCost.Yards(s.Pos,position,terrain);
        var cost=choice.Cost;
        Check(!choice.Shot && Rank(walk,terrain).Length==0 && cost.ApproachYards is >2 and <4 &&
            Math.Abs(cost.ApproachYards+cost.PickupYards-yards)<.01 && cost.Recovery>0 &&
            Math.Abs(choice.Seconds-(cost.Fighting+cost.Recovery+cost.Setup+2+yards/7))<.01,
            "approach skipped, double counted or allowed when suppressed");
        var off=position with {Z=position.Z+40};
        Check(!double.IsFinite(EncounterCost.ExtraReturn(s.Pos,off,a.Pos,terrain)) &&
            !double.IsFinite(EncounterCost.ExtraReturn(s.Pos,a.Pos,off,terrain)),
            "an unavailable directed return or reference path became free");
        Console.WriteLine($"approach={cost.ApproachYards:F2} pickup={cost.PickupYards:F2} route={yards:F2} recovery={cost.Recovery:F2}s blockedReturn=refused");
    }

    private static void Duplicates(Snapshot s,Terrain terrain)
    {
        var near=s.Units.Single(u=>u.Entry==2969);
        var pending=s.Work!.Single(p=>p.Quest==Side) with {Current=3};
        var one=s with {Units=[near],Work=[pending]};
        var single=Rank(one,terrain).Single();
        var repeated=Rank(one with {Units=[near,near],Work=[pending,pending]},terrain);
        Console.WriteLine($"one={single.Value:F2} duplicate={repeated.Single().Value:F2}");
        Check(repeated is [var unique] && unique.Value==single.Value && single.Value>=23,
            "repeated evidence changed the near-finish bonus");
    }

    private static TrialWorld Detour(bool fourth=false)
    {
        // A measured bend on map 1. B is 10 yards from the hero but returning
        // from B to A costs significantly more than the difference of radii.
        Point p=new(-2567.1753f,-291.4362f,-12.969118f);
        Point a=new(-2548.0835f,-272.3443f,-13.386207f);
        Point b=new(-2574.2463f,-298.50726f,-12.11927f);
        List<Spawn> spawns=[new(2956,a,9,9,0,false,false)];
        if(fourth)
            for(int i=1;i<=3;i++)
                spawns.Add(new(2956,p with {X=p.X+i,Z=p.Z+8+i},9,9,0,false,false));
        else spawns.Add(new(2969,b,9,9,0,false,false));
        var map=new AreaIndex(spawns.ToArray());
        TrialSpec spec=new("return",1,215,10,200,300,fourth?[Primary]:[Primary,Side],[],
            [new(5176,5177,20,1500,30),new(5185,5185,25,1500,40)],35,6,Start:p);
        TrialTables tables=new([new(2956,1,1,1,4,2),new(2969,1,2,1,4,2)],[new(1,9,65)],[],[]);
        QuestPart[] work=[new(Primary,0,0,4,[2956],[],[a],true),new(Side,0,0,4,[2969],[],[b],true)];
        var world=new TrialWorld(new TrialData(spec,tables,work,map),1201,new Pathfinder());
        world.StartWith(spec.Quests);
        return world;
    }

    private static void ReturnRoute(Terrain terrain)
    {
        var world=Detour();
        var s=world.Observe(0);
        var a=s.Units.Single(u=>u.Entry==2956).Pos;
        var b=s.Units.Single(u=>u.Entry==2969).Pos;
        double direct=terrain.Route(s.Pos,a,false).Yards;
        double near=terrain.Route(s.Pos,b,false).Yards;
        double back=terrain.Route(b,a,false).Yards;
        double old=near+Math.Max(0,b.Distance(a)-s.Pos.Distance(a));
        var raw=Rank(s,null);
        var measured=Rank(s,terrain);
        Check(Math.Abs(s.Pos.Flat(a)-27)<.01 && Math.Abs(s.Pos.Flat(b)-10)<.01 &&
            old<direct && near+back-direct>direct && raw[0].Quest==Side &&
            measured is [{Quest:Primary},{Quest:Side}] && measured[0].Value==measured[1].Value &&
            Math.Abs(measured[1].Cost.ExtraReturnYards-(back-direct))<.1 &&
            measured[0].Seconds<measured[1].Seconds,"MMAP return did not change the winner");
        Console.WriteLine($"return originA={direct:F2} originB={near:F2} BA={back:F2} old={old:F2} "+
            $"charged={near+back-direct:F2} secondsA={measured[0].Seconds:F2} secondsB={measured[1].Seconds:F2}");
        PrimaryOutcome(world,false);
    }

    private static void PrimaryOutcome(TrialWorld world,bool fourth)
    {
        var start=world.Observe(0);
        var player=AutoTargets.CostDirector(start);
        var primary=start.Units.MaxBy(u=>start.Pos.Distance(u.Pos))!;
        int opens=0;
        for(int tick=1;tick<=450 && !world.Dead;tick++)
        {
            world.Advance(tick*.1,.1);
            var s=world.Observe(tick);
            var cmd=player.Step(s);
            if(cmd is {Op:Op.Cast,Forecast:not null})
            {
                Check(cmd.Id==primary.Id && FieldSafety.Allowed(s,cmd),"opened on a discarded target");
                opens++;
            }
            var effect=world.Apply(s,cmd);
            if(effect!="loot") continue;
            var end=world.Observe(tick+1);
            Check(opens==1 && cmd.Id==primary.Id && world.Kills==1 && world.BadCommands==0 &&
                end.Work!.Single(p=>p.Quest==Primary).Current==1 &&
                (fourth || end.Work!.Single(p=>p.Quest==Side).Current==0),"first A did not produce a confirmed result");
            Console.WriteLine($"closed fourth={fourth} costlyReturn={!fourth} first=A kills=1 A=1 B=0 loot=1 elapsed={s.Time:F1}s minHp={world.MinHp}");
            return;
        }
        throw new InvalidDataException($"no primary outcome fourth={fourth} kills={world.Kills} opens={opens}");
    }

    private static void Evidence(Snapshot s,Terrain terrain)
    {
        QuestPart a=new(Side,501,0,4,[111],[],[]);
        QuestPart b=new(Side,502,0,4,[222],[],[]);
        var profile=new ObjectiveSpec[] {new(Side,501,4,[999],[],[s.Pos],s.Map),
            new(Side,501,4,[998],[],[s.Pos with {X=0}],s.Map+1)};
        var catalog=WorkEvidence.Catalog(profile,[a,a with {Creatures=[333]},b]);
        var inventory=new Dictionary<int,int>{{501,1},{502,2}};
        QuestPart[] Current(params Objective[] counts)=>WorkEvidence.Resolve(catalog,counts,inventory,s.Map)
            .OrderBy(p=>p.Item).ToArray();
        var parts=Current(new(Side,2,4),new(Side,1,4));
        Check(parts is [{Item:501,Current:1},{Item:502,Current:2}] &&
            parts[0].Creatures.SequenceEqual([111,333]) && parts[0].Sites.SequenceEqual([s.Pos]),
            "merged sources or map/quantity binding");
        Check(Current(new Objective(Side,1,4)).Length==0 &&
            Current(new(Side,3,4),new(Side,1,4)).Length==0,"guessed an ambiguous item counter");
        ObjectiveSpec kill=new(Side,0,4,[111],[],[]);
        var counter=new Objective(Side,1,4,true);
        Check(!WorkEvidence.Resolve([kill,kill with {Creatures=[222]}],[counter],inventory,1).Any() &&
            !WorkEvidence.Resolve([kill],[counter,counter],inventory,1).Any() &&
            !WorkEvidence.Resolve([kill],[counter with {Monster=false}],inventory,1).Any() &&
            WorkEvidence.Resolve([kill,kill],[counter],inventory,1).Single().Current==1,
            "ambiguous kill source or repeated catalog row");
        var mixed=WorkEvidence.Catalog([],[a,a with {Item=0,BasicKill=true}]);
        var distinct=WorkEvidence.Resolve(mixed,[counter,new(Side,1,4)],inventory,s.Map).OrderBy(p=>p.Item).ToArray();
        Check(distinct is [{Item:0,Current:1},{Item:501,Current:1}],
            "an independent monster counter collided with an item of the same size");
        var mob=s.Units.Single(u=>u.Entry==2969);
        var p=a with {Creatures=[mob.Entry]};
        var second=b with {Creatures=[mob.Entry]};
        var same=s with {Units=[mob,mob],Work=[second,p,p]};
        var first=Rank(same,terrain).Single();
        var reverse=Rank(same with {Work=[p,second]},terrain).Single();
        Check(first==reverse && first.Credits==2 && first.Basis=="unknown-drop=.25+unknown-drop=.25" &&
            first.Value==Rank(same with {Work=[p]},terrain).Single().Value+3.5,
            "uncertain drop, duplicate GUID or same-need item conflation");
        Check(Rank(same with {Work=[p,p with {Current=1}]},terrain).Length==0,
            "conflicting snapshots of one objective supplied a credit");
        var additional=second with {Quest=Primary};
        var both=same with {Work=[p,additional]};
        var limited=Rank(both,terrain,[Side]).Single();
        Check(limited.Quest==Side && limited.Credits==2 && Rank(both,terrain).Single().Quest==Primary &&
            Rank(both with {Work=[additional]},terrain,[Side]).Length==0,
            "incidental credit changed eligibility or was omitted");
        Console.WriteLine($"evidence independent={parts.Length} conflicting=0 assumedCredits={first.Credits} expectedItemValue=7");
    }

    private static void Closed(bool reverse=false,bool dual=false,bool miss=false)
    {
        var world=AutoTargets.CostScene(reverse,dual,miss);
        var start=world.Observe(0);
        var player=AutoTargets.CostDirector(start);
        var options=Rank(start,player.Ground(start),[Primary,Side,766]);
        var first=options.First();
        var other=options.Last();
        Check(options.Length==2 && first.Quest==Side && other.Quest==Primary &&
            first.Seconds<other.Seconds && (dual || miss || first.Value==other.Value),"27/10 price order");
        Check(LocalHunt.EquivalentShot(first,first) &&
            !LocalHunt.EquivalentShot(first,first with {Cost=other.Cost}) &&
            !LocalHunt.EquivalentShot(first,first with {Risk=first.Risk+.01}) &&
            !LocalHunt.EquivalentShot(first,first with {Quest=other.Quest}),
            "learned choice could switch goals, add return time or increase risk");
        List<int> opened=[];
        List<ulong> taken=[];
        double resumed=0;
        int tick=0;
        while(++tick<=450 && !world.Dead && taken.Count<2)
        {
            world.Advance(tick*.1,.1);
            var s=world.Observe(tick);
            var cmd=player.Step(s);
            var effect=world.Apply(s,cmd);
            if(cmd is {Op:Op.Cast,Forecast:not null} && effect=="cast")
            {
                Check(FieldSafety.Allowed(s,cmd),"unsafe opening");
                opened.Add(cmd.Quest);
                if(cmd.Quest==Primary && taken.Count==1) resumed=s.Time;
            }
            if(effect=="loot") taken.Add(cmd.Id);
        }
        var end=world.Observe(tick);
        int Count(int q,int item)=>end.Work!.Single(p=>p.Quest==q && p.Item==item).Current;
        int itemCount=dual || miss?Count(dual?766:Side,101):0;
        Check(!world.Dead && world.BadCommands==0 && world.Kills==2 && player.Agenda.Primary==Primary &&
            opened.SequenceEqual([Side,Primary]) && taken.Distinct().Count()==2 && resumed>0 &&
            Count(Primary,0)==1 && Count(Side,0)==1 && itemCount==(dual?1:0),
            "closed loop lacked a confirmed primary kill, loot or independent item result");
        Console.WriteLine($"closed reverse={reverse} dual={dual} miss={miss} priceA={other.Seconds:F2}s priceB={first.Seconds:F2}s "+
            $"resume={resumed:F1}s end={end.Time:F1}s A=1 B=1 item={itemCount} loot={taken.Count} minHp={world.MinHp}");
    }

    private static void Opening()
    {
        var p=new Point(-3169.694f,-23.518673f,60.05427f);
        var quarry=new Actor(1,2961,p with {X=p.X-24},3,Health:71);
        var terrain=new Pathfinder().Map(p,quarry.Pos,1);
        var s=new Snapshot(1,1,p,Stage.Absent,Stage.Absent,[quarry],new(),Level:3,
            Journal:[new(750,Stage.Active)],Work:[new(750,4742,0,10,[2961],[],[])],
            Vitals:new(93,93,[new(5176,5176,5,1500,30),new(5185,5185,11,1500,40)],
                false,false,false,0,false,MaxHealth:120));
        LocalHunt.Option[] Shots(Snapshot frame,int primary=750)=>new LocalHunt().Rank(frame,frame.Units,
            [750],primary,null,CombatExperience.Empty(),terrain,true,false,0);
        var ranked=Shots(s);
        var wolf=new Actor(3,9,p with {X=p.X+37},6,Hostile:true,Aggro:20,Health:120);
        Check(!double.IsFinite(EncounterCost.Yards(p,quarry.Pos,terrain)) &&
            ranked is [{Shot:true,Credits:0,Value:0,Basis:"shot-only/body-unknown"}] &&
            Shots(s with {Units=[quarry,wolf]}).Length==0 && Shots(s with {Level=5}).Length==0 &&
            Shots(s,761).Length==0 && Shots(s with {Moving=true}).Length==0 &&
            Shots(s with {Units=[quarry with {Sight=false}]}).Length==0,
            "unmapped body authorized an approach, extra credit or unsafe opening");
        Console.WriteLine("unmapped isolated primary shot=1 itemCredit=0 unsafe=0 detour=0");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        var s=AutoTargets.CostScene().Observe(0);
        var floor=new Pathfinder().Map(s.Pos,s.Pos,s.Map);
        Opening();
        Fourth(floor);
        Approach(s,floor);
        Duplicates(s,floor);
        ReturnRoute(floor);
        Evidence(s,floor);
        Closed();
        Closed(reverse:true);
        Closed(reverse:true,dual:true);
        Closed(miss:true);
    }
}





