// M06-07. Leave command, journal and deferred reward in three different states.
internal static class TripCatalogTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("M06-07 "+why);
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        var area=AreaIndex.Load(1);
        Check(TripCatalog.Find(1,749)==null,"unexpected cold lookup");
        TripCatalog.Warm(1,area);
        Check(TripCatalog.Find(0,749)==null && TripCatalog.Find(1,int.MaxValue)==null,"unknown map or quest");
        var recorded=AutoSafetyReplayTests.Read("20261221-124132",15690)[15690].Frame;
        Check(recorded.CanTurnIn(749) && recorded.Sources!.Any(c=>c.Entry==2908 && c.TurnIn),"missing recorded hand-in");
        var caravan=Quest(749);
        Check(caravan.Starts is [{Entry:2988,Object:false}] && caravan.Ends is [{Entry:2908,Object:true}] &&
            caravan.Next.Contains(751) && Quest(751).Previous.Contains(749) && caravan.Rule.Minimum==5,"caravan links");
        // Difficulty 4 gives 530 before Quest::XPValue rounds to a multiple of 25.
        Check(caravan.Xp(8)==525 && caravan.Xp(16)==210 && caravan.Xp(0)==null,"caravan XP and rounding");
        CampaignExperienceTests.Run();
        Check(Quest(4641).Next.Contains(788) && !Quest(788).Previous.Contains(4641) &&
            Quest(789).Previous.Contains(788),"chain hint is not a prerequisite");
        var legacy=Quest(781);
        Check(legacy.Starts.Length==0 && legacy.Ends is [{Entry:2981}] &&
            legacy.Leads.Single().Origin==TripOrigin.World,"SQL-only receiver");
        Check(TripCatalog.StartsWith(4850).Order().SequenceEqual([781,24857]) &&
            Quest(24857).Starts is [{Entry:3076,Object:true}] && Quest(24857).Ends is [{Entry:2981,Object:false}],
            "different quests must not borrow each other's providers");
        Console.WriteLine("links quest=749 giver=2988 end=object2908 next=751 xp8=525 xp16=210 "+
            "item4850=781/24857 receiver=2981 pickup781=unknown pickup24857=object3076");
        Check(caravan.Delivery && Quest(24857).Delivery && Quest(4641).Delivery && !Quest(844).Delivery,
            "delivery versus unknown work");
        var danger=TripCatalog.Survey(recorded,749,true).Single();
        Check(danger.Nearby>1 && danger.Origin.HasFlag(TripOrigin.Frame) &&
            danger.Reason==QuestApproach.Assess(recorded,danger.At!.Value).Reason,"recorded guard ring");
        Console.WriteLine($"recording=20261221-124132 seq=15690 status={recorded.Status(749)} "+
            $"turnIn={recorded.CanTurnIn(749)} neighbors={danger.Nearby} refusal={danger.Reason}");
        ObjectSource();
        WorkSites(recorded,area);
        Connections();
        foreach(bool planned in new[]{false,true})
        {
            Deliver(area,749,215,recorded.Level,recorded.Pos,2026,planned);
            Deliver(area,4641,14,3,Quest(4641).Starts.Single().Pos,2027,planned);
            Deliver(area,749,215,recorded.Level,caravan.Starts.Single().Pos,2026,planned,true);
            Deliver(area,4641,14,3,Quest(4641).Starts.Single().Pos,2027,planned,true);
        }
    }

    private static TripQuest Quest(int id)=>TripCatalog.Find(1,id)??throw new InvalidDataException($"Missing quest {id}");

    private static void ObjectSource()
    {
        var rows=AutoSafetyReplayTests.Read("20261219-114105",497,1017,1111,1114,1136);
        Snapshot At(int seq)=>rows[seq].Frame with {Last=null};
        TripSurvey Survey(Snapshot s,TripMetric? path=null)=>TripCatalog.Survey(s,24857,false,path).Single();
        var guarded=At(497);
        var clear=At(1017);
        var reached=At(1111);
        var reading=At(1114);
        var ready=At(1136);
        var source=guarded.Sources!.Single(o=>o.Entry==3076);
        var alternative=TripCatalog.Survey(guarded,781,false).Single();
        var watch=Survey(guarded);
        var approach=Survey(clear);
        var inspect=Survey(reached);
        Console.WriteLine($"recording=20261219-114105 quest=24857 item=4850 alternative=781 reason={alternative.Reason} "+
            $"497={watch.Reason} guards={watch.Nearby} 1017={approach.Reason} 1111={inspect.Reason} "+
            $"1114={reading.Status(24857)} 1136={ready.Status(24857)} reward={ready.Completed!.Contains(24857)}");
        Check(alternative.Reason=="no-source" && alternative.At==null && watch.Nearby==1 &&
            watch.Reason==QuestApproach.Assess(guarded,source.Pos).Reason && watch.At==source.Pos &&
            watch.At!=Quest(24857).Starts.Single().Pos,"live threat and live position override the index");
        Check(approach is {Reason:"approach",Nearby:0} && inspect.Reason=="inspect" &&
            reading.Status(24857)==Stage.Absent && ready.Status(24857)==Stage.Ready &&
            !ready.Completed.Contains(24857) && Survey(ready).Reason=="journal","inspect, read, accepted, not rewarded");

        var vanished=Survey(clear with {Sources=[],Pos=clear.Pos with {X=clear.Pos.X+500}});
        Check(vanished.Reason=="unseen" && !vanished.Origin.HasFlag(TripOrigin.Frame) &&
            vanished.At==Quest(24857).Starts.Single().Pos && Survey(clear)==approach,"absence did not erase the lead");
        Check(Survey(clear with {LinkRecovering=true}).Reason=="stale" &&
            Survey(clear with {Sources=[source,source]}).Reason=="ambiguous" &&
            Survey(clear with {Sources=[source with {Object=false}]}).Reason=="unseen" &&
            Survey(clear with {Sources=[source with {Available=false}]}).Reason=="unavailable" &&
            Survey(clear,(_,_)=>null).Reason=="unknown-route" &&
            Survey(clear,(_,_)=>new(0,0,0,0,false,"closed")).Reason=="closed","contact or route refusals");
        var paths=new Pathfinder();
        var measured=Survey(clear,(from,to)=>TripTerrain.Measure(paths,clear,from,to));
        Check(measured is {Seq:1017,Route:{Pass:true,Yards:>0}},"current approach on the navigation mesh");
        Console.WriteLine($"measured seq={measured.Seq} yards={measured.Route!.Value.Yards:F1} "+
            $"rise={measured.Route.Value.Rise:F1} wet={measured.Route.Value.WaterYards:F1}");
        var player=AutoSafetyReplayTests.Player(guarded);
        var (cast,seen)=AutoSafetyReplayTests.AwaitRoute(player,guarded);
        Check(cast.Op==Op.Cast && cast.GuardedSource==source.Id && FieldSafety.Allowed(seen,cast),"recorded guard decision");
        player=AutoSafetyReplayTests.Player(clear);
        var (walk,_)=AutoSafetyReplayTests.AwaitRoute(player,clear);
        var (open,near)=AutoSafetyReplayTests.AwaitRoute(player,reached);
        Check(walk is {Op:Op.Walk,Quest:24857} && open is {Op:Op.Interact,Quest:24857} &&
            FieldSafety.Allowed(near,open) && !FieldSafety.Allowed(near with {Sources=[]},open),"current provider required");
        Console.WriteLine($"decisions guarded={cast.Op} clear={walk.Op} inReach={open.Op} lostSource=refused "+
            "wrongKind=unseen outside=unseen duplicate=ambiguous disconnected=stale closed=refused");
    }

    private static void Connections()
    {
        var services=TripCatalog.Services(1,17).ToArray();
        var station=services.Single(s=>s.Node==25 && s.Entry==3615);
        var flights=TripCatalog.Flights(station.Map,station.Node).ToArray();
        Check(flights.Any(f=>f is {From:25,To:22,Price:110,Yards:3200}) &&
            !TripCatalog.Flights(0,25).Any() && !TripCatalog.Flights(1,142).Any(),"station and local route endpoints");
        Check(TripCatalog.Services(1,1638).Any(s=>s.Lessons.Length>0),"city lessons");
        Console.WriteLine($"services map=1 zone=17 sites={services.Length} node=25 destinations={flights.Length} "+
            "25->22=110c/3200yd missing-station=excluded client-price=unknown");
    }

    private static void WorkSites(Snapshot s,AreaIndex area)
    {
        var q=Quest(844);
        Check(q.Next.Contains(845) && Quest(845).Previous.Contains(844) && q.Work is [{Item:5087,Need:7}],
            "Barrens objectives");
        var here=s with {Zone=17,Level=12,Pos=q.Starts.Single().Pos,Units=[],Sources=[],Journal=[],Completed=[],Work=[],Last=null};
        var known=TripCatalog.Areas(here,844,1000).OrderBy(a=>a.Score).ToArray();
        Check(known.Length>1 && known.Select(r=>r.Entry).Distinct().Count()>1,"alternate Barrens sources");
        var high=area.Sources(3245).Where(p=>p.Pos.Flat(here.Pos)<1000).ToArray();
        Check(high.Length>0 && high.All(p=>p.Low>here.Level+Snapshot.QuestLevelGap) &&
            known.All(r=>r.Entry!=3245),"stronger groups cannot enter as alternatives");
        var part=q.Work.Single() with {Creatures=[known[0].Entry],Current=6};
        var active=here with {Journal=[new(844,Stage.Active)],Work=[part]};
        var sites=TripCatalog.Areas(active,844,1000).ToArray();
        Check(sites.Length>0 && sites.All(r=>r.Entry==known[0].Entry) &&
            !TripCatalog.Areas(active with {Work=[]},844,1000).Any() &&
            !TripCatalog.Areas(active with {LinkRecovering=true},844,1000).Any() &&
            !TripCatalog.Areas(here with {Completed=[844]},844,1000).Any(),"observed work supersedes templates");
        Check(QuestEligibility.Load().Reject(here,845)=="prerequisite" &&
            QuestEligibility.Load().Reject(here with {Completed=[844]},845)==null,"confirm before successor");
        Console.WriteLine($"zone=17 chain=844->845 item=5087 areas={known.Length} "+
            $"sources={string.Join(',',known.Select(r=>r.Entry).Distinct().Order())} current={known[0].Entry} "+
            $"remaining={sites.Length} rejected3245={high.Length} low={high.Min(p=>p.Low)} "+
            $"limit={here.Level+Snapshot.QuestLevelGap} successor=prerequisite->eligible");
    }

    private static void Deliver(AreaIndex area,int id,int zone,int level,Point start,int seed,bool planned,bool pickup=false)
    {
        TrialSpec setup=new("delivery",1,zone,level,1,1,[id],[id],[],1,1,Start:start);
        var spec=CampaignStats.Profile(setup,level,[5176,5185]);
        var q=Quest(id);
        int reward=q.Xp(level)??throw new InvalidDataException("Missing trial reward");
        var data=new TrialData(spec,new([],[],[],[]),q.Work,area,rewards:new Dictionary<int,int>{{id,reward}});
        var world=new TrialWorld(data,seed,new());
        world.StartWith(pickup?[]:[id]);
        var initial=world.Observe(0);
        Check(initial.Status(id)==(pickup?Stage.Absent:Stage.Ready) && world.Paid.Length==0,"unpaid start");
        using var planner=planned?new ExpeditionPlanner(TripMethods.Indexed(spec.Map,level,area,[id])):null;
        var d=new Director(spec.Map,data.Contacts,area,new(),CombatExperience.Empty(),null,
            trialRules:QuestEligibility.Load()){FieldQuests=true,Expedition=planner};
        if(!pickup) d.Agenda.BeginReturn(initial,id);
        Check(SpinWait.SpinUntil(()=>{d.Warm(initial);return d.Ground(initial)!=null;},TimeSpan.FromSeconds(8)),"terrain");
        var timing=new DecisionTiming();
        var proof=new QuestProof();
        int claims=0,visits=0;
        bool nearby=false;
        double time=0,claim=0;
        var end=data.Contacts.Single().End!;
        ActionPlan last=new(Op.Wait,"");
        for(int tick=1;tick<=1800 && !world.Dead && !world.Won;tick++)
        {
            time=tick*.1;
            world.Advance(time,.1);
            var s=world.Observe(tick);
            proof.Observe(s);
            if(s.Pos.Distance(end.Pos)<=4.2f && !nearby) {visits++;nearby=true;}
            if(s.Pos.Distance(end.Pos)>12) nearby=false;
            if(world.Won) break;
            last=timing.Decide(d,s);
            if(last.Op==Op.Wait && planner?.Calculation is {} pending)
                Check(pending.Wait(TimeSpan.FromSeconds(8)),"planning timeout");
            var effect=world.Apply(s,last);
            timing.Applied(s,last,effect);
            if(effect=="claim")
            {
                claims++;
                claim=time;
                Check(last.Quest==id && world.Paid.Length==0 && !world.Won && s.Xp==0,"claim is not a reward");
            }
            if(last.Op is Op.Stop or Op.Done) break;
        }
        var final=world.Observe(1801);
        bool rewarded=world.Won && world.Paid.SequenceEqual([id]) && final.Status(id)==Stage.Rewarded && final.Xp==reward;
        Console.WriteLine($"sim zone={zone} quest={id} level={level} seed={seed} pickup={pickup} "+
            $"htn={planned} plans={planner?.Plans??0} applied={planner?.Applied??0} "+
            $"accepted={proof.Accepted.Count} xp={final.Xp} time={time:F1}s yards={world.Distance:F1} "+
            $"work={world.Progress} claimAt={claim:F1}s claims={claims} rewarded={rewarded} "+
            $"emptyReturns={Math.Max(0,visits-1)} hpMin={world.MinHp} bad={world.BadCommands} {timing.Report()}");
        Check(rewarded && claims==1 && claim<time && visits==1 && world.BadCommands==0 && (!pickup || proof.Complete([id])),
            $"delivery {id} {last.Op} {last.Reason}");
        Check(!planned || planner!.Applied>0,$"no applied HTN choice {id} pickup={pickup}");
    }
}
