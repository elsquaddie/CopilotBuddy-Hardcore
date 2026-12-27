internal static class AutoSafetyReplayTests
{
    internal static Dictionary<long,FieldRow> Read(string date,params long[] ids)
    {
        var path=Path.Combine(Paths.Root,"datasets","agent",$"field-{date}.jsonl");
        var markers=ids.Select(id=>$"\"Seq\":{id},").ToArray();
        var rows=FieldReview.Lines(path).Where(line=>markers.Any(line.Contains)).Select(FieldRow.Read)
            .Where(r=>r.Mode=="f31" && ids.Contains(r.Frame.Seq)).Take(ids.Length).ToDictionary(r=>r.Frame.Seq);
        if(rows.Count!=ids.Length || rows.Values.Select(r=>r.Session).Distinct().Count()!=1)
            throw new InvalidDataException("Missing or mixed recording "+date);
        return rows;
    }

    internal static Director Player(Snapshot s)
    {
        var d=new Director(false,rite:true,autonomous:true,experience:CombatExperience.Empty()){FieldQuests=true};
        if(!SpinWait.SpinUntil(()=>{d.Warm(s);return d.Ground(s)!=null;},TimeSpan.FromSeconds(8)))
            throw new InvalidDataException("Missing ground for "+s.Seq);
        return d;
    }

    private static ActionPlan Decide(Director d,Snapshot s,string label)
    {
        var a=d.Step(s);
        var state=d.Agenda.Describe(s,a);
        var cooling=string.Join(',',state.Deferred.Select(r=>r.Quest));
        Console.WriteLine($"{label} frame={s.Seq} level={s.Level} {a.Op} #{a.Quest} unit={a.Id} spell={a.Spell} " +
            $"primary={state.Quest} delayed=[{cooling}] · {a.Reason}");
        return a;
    }

    private static void Verify(List<string> errors,bool valid,string reason)
    {
        if(!valid) errors.Add(reason);
    }

    private static void DispatchDefense(Snapshot frame,ActionPlan a,Snapshot invalid)
    {
        Snapshot Next(Snapshot f)=>f with {Time=frame.Time+.1,Seq=frame.Seq+1};
        int fresh=AutoTargets.Calls(frame,Next(frame),a),obsolete=AutoTargets.Calls(frame,Next(invalid),a);
        Console.WriteLine($"dispatch {frame.Seq} {a.Op} {a.Spell} telemetry={a.TelemetryDefense} fresh={fresh} obsolete={obsolete}");
        if(fresh!=1 || obsolete!=0) throw new InvalidDataException("defense dispatch "+a.Op);
    }
    internal static void GuardedSites()
    {
        Pilot.UseLocalIndex();
        var rows=Read("20261221-124132",15690,22336,22383,22446,22543,22678,22858);
        var raw=rows[15690].Frame;
        var site=raw.Sources!.Single(x=>x.Entry==2908 && x.TurnIn);
        var d=Player(raw);
        d.Agenda.BeginReturn(raw,749);
        var (a,at)=AwaitRoute(d,raw);
        if(a.Op==Op.Halt)
            (a,at)=AwaitRoute(d,at with {Seq=at.Seq+1,Time=at.Time+.14,Motion=null,Last=null,Moving=false});
        Console.WriteLine($"delivery {at.Seq} {a.Op} {a.Quest} {a.Reason} at {a.Point} -> {at.Units.FirstOrDefault(u=>u.Id==a.Id)?.Entry}");
        if(a.Op!=Op.Walk || a.GuardedSource!=site.Id || a.Quest!=749 || !FieldSafety.Allowed(at,a) ||
            d.Agenda.Cooling(749,at.Time+50)) throw new InvalidDataException("outer sentry ignored or turn-in blocked");
        if(FieldSafety.Allowed(at with {Sources=[]},a) || FieldSafety.Allowed(at with {Parking=true},a))
            throw new InvalidDataException("approach outlived target or stop");
        var guard=at.Units.Single(u=>u.Id==a.Id);
        var platform=d.Ground(at)!.Ground(GuardPosition.Vantage(at,guard)!.Value);
        var position=at with {Seq=at.Seq+30,Time=at.Time+3,Pos=platform,Moving=false,Last=null,Motion=null,
            Units=at.Units.Select(u=>u.Id==guard.Id?u with {Sight=true}:u).ToArray()};
        var attack=Decide(d,position,"simulated shooting position");
        for(int i=0;i<6 && attack.Op==Op.Walk && attack.Id==guard.Id && FieldSafety.Allowed(position,attack);i++)
        {
            position=position with {Pos=attack.Point!.Value,Seq=position.Seq+12,Time=position.Time+1};
            Console.WriteLine($"simulated range {position.Pos.Distance(guard.Pos):f1}");
            attack=Decide(d,position,"next guard angle");
            if(attack.Op==Op.Wait && attack.Reason.Contains("видимости"))
            {
                position=position with {Seq=position.Seq+4,Time=position.Time+.3};
                attack=Decide(d,position,"visibility refreshed");
            }
        }
        if(attack.Op!=Op.Cast || attack.GuardedSource!=site.Id || attack.Id!=guard.Id || !FieldSafety.Allowed(position,attack))
            throw new InvalidDataException("lost guarded hand-in on approach");
        var cache=new Resource(334,2843,guard.Pos,false,true);
        var chest=position with {Sources=[],Resources=[cache],Units=[guard with {Sight=true}],ForecastPositions=null,
            Journal=[],Work=[],Objectives=[],Completed=[],Last=null};
        var collector=Player(chest);
        var clear=Decide(collector,chest,"simulated guarded cache");
        if(clear.Op!=Op.Cast || clear.Id!=guard.Id || clear.GuardedSource!=cache.Id || clear.Quest!=0 ||
            !FieldSafety.Allowed(chest,clear) || FieldSafety.Allowed(chest with {Resources=[]},clear) ||
            FieldSafety.Allowed(chest with {Slots=1},clear) || FieldSafety.Allowed(chest with {Resources=[cache with {Cache=false}]},clear))
            throw new InvalidDataException("optional cache combat did not validate the object");
        collector.Step(chest with {Seq=chest.Seq+1,Time=chest.Time+2,Combat=true,Target=guard.Id,
            Units=[guard with {Attacker=true,Sight=true,Free=false}],Resources=[]});
        var safe=chest with {Seq=chest.Seq+2,Time=chest.Time+12,Units=[],Pos=cache.Pos,Resources=[cache with {Reach=true}]};
        collector.Step(safe);
        safe=safe with {Seq=safe.Seq+1,Time=safe.Time+1};
        if(Decide(collector,safe,"cache after fight") is not {Op:Op.Gather,Id:334})
            throw new InvalidDataException("lost cache after guard");
        MedicineCases(safe,rows[22446].Frame);
        var pair=rows[22336].Frame with {Last=null};
        var duel=Player(pair);
        if(Decide(duel,pair,"two attackers") is not {Op:Op.Heal,Spell:774})
            throw new InvalidDataException("missing preemptive HoT");
        // Old snapshots had a generic rooted flag on a moving opponent. No
        // confirmed Entangling Roots aura exists in this recording.
        Snapshot Clean(long seq)
        {
            var r=rows[seq].Frame;
            return r with {Last=null,Units=r.Units.Select(u=>u with {Rooted=false}).ToArray()};
        }
        var close=Clean(22383);
        var roots=Decide(duel,close,"second attacker in melee");
        if(roots.Op!=Op.Cast || roots.Spell!=339 || roots.Id!=close.Units.Single(u=>u.Attacker && u.Entry==2970).Id ||
            !FieldSafety.Allowed(close,roots)) throw new InvalidDataException("missed control window");
        DispatchDefense(close,roots,close with {Units=close.Units.Where(u=>u.Id==roots.Id).ToArray()});
        var split=Clean(22446);
        if(Decide(Player(split),split,"77 percent under HoT") is not {Op:Op.Cast,Spell:339})
            throw new InvalidDataException("unnecessary early direct heal");
        var rooted=split with {Units=split.Units.Select(u=>u with {Rooted=u.Id==roots.Id}).ToArray()};
        var kite=Decide(duel,rooted,"simulated confirmed roots");
        if(kite is not {Op:Op.Kite,Point:Point end} || !FieldSafety.Allowed(rooted,kite) ||
            end.Flat(rooted.Units.Single(u=>u.Id==roots.Id).Pos)<8)
            throw new InvalidDataException("no separation after roots");
        DispatchDefense(rooted,kite,split);
        var apart=rooted with {Time=rooted.Time+1.8,Seq=rooted.Seq+20,Pos=end,Moving=false,Motion=null};
        var hit=Decide(duel,apart,"resume first target after separation");
        if(hit.Op!=Op.Cast || hit.Id!=apart.Target || hit.Spell==339 || !FieldSafety.Allowed(apart,hit))
            throw new InvalidDataException("abandoned duel after separation");
        var failed=Player(close);
        failed.Step(close);
        var resisted=split with {Last=new(close.Seq,roots,"cast",close.Time)};
        if(Decide(failed,resisted,"no aura after issued roots").Op==Op.Kite)
            throw new InvalidDataException("issued spell treated as control");
        var rival=apart.Units.First(u=>u.Attacker && u.Id!=roots.Id);
        var left=apart with {Units=[apart.Units.Single(u=>u.Id==roots.Id)],Seq=apart.Seq+1,Time=apart.Time+.5};
        var finish=Decide(duel,left,"first attacker gone");
        if(finish.Id!=roots.Id || finish.Op is not (Op.Focus or Op.Cast or Op.Melee))
            throw new InvalidDataException("remaining attacker forgotten");
        var wing=apart.Pos with {X=apart.Pos.X+10};
        var opposite=apart.Pos with {X=apart.Pos.X-10};
        var patrol=rival with {Id=99,Hostile=true,Attacker=false,Pos=apart.Pos with {X=apart.Pos.X+40}};
        var corridor=apart with {Units=[rival,patrol],ForecastPositions=null};
        if(EscapeRoute.Exposure(corridor,wing)<=EscapeRoute.Exposure(corridor,opposite))
            throw new InvalidDataException("patrol ahead did not affect escape");
        if(FieldSafety.Allowed(rooted,roots) || FieldSafety.Allowed(close with {Units=close.Units.Where(u=>u.Id==roots.Id).ToArray()},roots))
            throw new InvalidDataException("stale control");
        var critical=split with {Hp=31};
        if(Decide(Player(critical),critical,"critical").Spell==339)
            throw new InvalidDataException("control displaced rescue");
    }

    private static void MedicineCases(Snapshot safe,Snapshot combat)
    {
        var bag=new MedicalStock(Potion:118,Potions:2,Bandage:1251,Bandages:2,Cloth:2589,Material:8,PotionReady:true);
        var emergency=combat with {Hp=31,Moving=true,Medicine=bag,Last=null};
        var rescue=Decide(Player(emergency),emergency,"emergency healing potion");
        if(rescue is not {Op:Op.Potion,Item:118} || !FieldSafety.Allowed(emergency,rescue) ||
            FieldSafety.Allowed(emergency with {Hp=77},rescue) || FieldSafety.Allowed(emergency with {Medicine=null},rescue))
            throw new InvalidDataException("emergency potion outside its window");
        DispatchDefense(emergency,rescue,emergency with {Medicine=null});
        var injured=safe with {Hp=59,Mana=18,Medicine=bag,Resources=[],Last=null,Moving=false};
        var bandage=Decide(Player(injured),injured,"first aid");
        if(bandage is not {Op:Op.Bandage,Item:1251} || !FieldSafety.Allowed(injured,bandage) ||
            FieldSafety.Allowed(emergency,bandage) || FieldSafety.Allowed(injured with {Medicine=bag with {Bandage=0}},bandage))
            throw new InvalidDataException("bandage misuse");
        var craft=injured with {Hp=100,Mana=100,Medicine=bag with {Recipe=1251,CanTrain=true,Open=true,Required=1,Row=1},Camp=injured.Camp! with {Skills=[129]}};
        var maker=new FieldMedicine();
        if(maker.Peace(craft with {Medicine=bag})?.Op!=Op.OpenAid) throw new InvalidDataException("did not open first aid");
        var order=maker.Peace(craft);
        if(order is not {Op:Op.MakeBandage,Item:1251} || !FieldSafety.Allowed(craft,order) ||
            FieldSafety.Allowed(craft with {Work=[new(9,2589,0,6,[],[],[])]},order) ||
            FieldSafety.Allowed(craft with {Slots=1},order)) throw new InvalidDataException("incorrect first aid materials");
        var wait=craft with {Time=craft.Time+.2,Last=new(craft.Seq,order,"MakeBandage",craft.Time)};
        if(maker.Peace(wait)?.Op!=Op.Wait || maker.Peace(wait with {Time=craft.Time+10})?.Op!=Op.CloseAid)
            throw new InvalidDataException("unconfirmed crafting repeated");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        var fatal=Read("20261220-062542",6424,6425,6507);
        var camp=Read("20261219-202445",352,597,604,610,619,629,633,638,682,45011);
        List<string> errors=[];
        ReturnFromCamp(errors);
        FieldContinuation(errors);
        PatrolOnRoute(errors);
        ServiceDetour(errors);
        QuillboarLoot(errors);
        FieldBags(errors);
        LastFight(errors);
        Morning(errors);
        NightShift(errors);
        Priorities(errors);
        RangeAndLoot(errors);
        LootAfterCombat(errors);
        SearchRefresh(errors);
        DeliveryPasses(errors);
        var s=fatal[6424].Frame;
        var reply=fatal[6425].Reply!;
        var bird=s.Units.Single(x=>x.Id==reply.Action.Id);
        if(reply.Seq!=s.Seq || s.Level!=5 || bird.Level!=7 || reply.Action is not {Op:Op.Cast,Quest:761})
            throw new InvalidDataException("Expected the original 5 vs 7 dispatch");
        Original(s,reply,bird,errors);
        Defense(fatal[6507].Frame,bird,errors);
        Menus(camp,errors);
        LocalWork(camp,errors);
        GearNearPatrol(camp[682].Frame,errors);
        SoloAndCamp(errors);
        QuestResume(errors);
        CastWindow("211012",28550,[28897,29032,29218],errors);
        CastWindow("213348",2320,[2631,2688],errors);
        VendorTrips(errors);
        Delivery(camp[45011].Frame,errors);
        Passing(s,bird,errors);
        Levels(s,bird,errors);
        if(errors.Count>0) throw new InvalidDataException("Auto replay: "+string.Join(" | ",errors));
        Console.WriteLine("Auto safety · original snapshots and modified scenarios passed");
    }

    private static void ServiceDetour(List<string> errors)
    {
        var rows=Read("20261221-122737",1046,1051,1752,1792,2097,2100);
        foreach(int seq in new[]{2097,2100})
        {
            var idle=rows[seq].Frame;
            Verify(errors,idle.Slots==11 && !idle.Calm && !FieldPlayer.StandbyReturn(idle) &&
                FieldPlayer.StandbyReturn(idle with {Hp=55}) &&
                FieldPlayer.StandbyState(idle)!=FieldPlayer.StandbyState(idle with {LinkRecovering=false}),
                "retry became an unnecessary shelter trip "+seq);
        }
        foreach(int seq in new[]{1046,1051,1752,1792})
        {
            var f=rows[seq].Frame;
            var m=f.Units.Where(u=>u.Hostile && u.Sight && !u.Dead).MinBy(u=>u.Pos.Distance(f.Pos))!;
            var road=new Goal(Job.Water,0,new(-2378.96f,-399.268f,-3.806f),0,"water",3);
            var trial=Player(f);
            var attempt=trial.OpenRoad(f,road,rows[seq].Reply!.Action,null);
            if(seq<1700)
                Verify(errors,attempt==null && f.Neighbors(m)>1,"scripted helpers ignored on water trip "+seq);
            Console.WriteLine($"crossing {seq} {m.Entry} pos={f.CanPosition(m,road.Target)} near={f.Neighbors(m)} risk={new IntentPlanner(true,false).SafeContact(f,m,new Travel(false))} road={Passage.BlocksRoad(f,m,road.Target)} action={attempt?.Op} reach={f.OpeningRange}");
            var s=f with {Last=null,Motion=null,Moving=false};
            var d=Player(s);
            d.Agenda.Commit(s,745,"active");
            var (order,here)=AwaitRoute(d,s);
            Console.WriteLine($"water priority {seq} -> {order.Op} {order.Quest} {order.Reason} dest={d.Destination?.Job} primary={d.Agenda.Primary}");
            Verify(errors,d.Destination?.Job!=Job.Water && d.Agenda.Primary==745 && order.Op!=Op.Stop,
                "left quest to top up four waters "+seq);
            if(seq<1700) continue;
            Verify(errors,order.Id==m.Id && order.HuntApproach && order.Point is Point p &&
                p.Distance(m.Pos)<=s.OpeningRange && FieldSafety.Allowed(here,order),
                "passed nearby quest target for unseen spawn "+seq);
            if(order.Point is not Point at) continue;
            var arrived=here with {Pos=at,Last=null,Seq=here.Seq+1,Time=here.Time+.5};
            var cast=Decide(d,arrived,"nearby quest target after one stride");
            Verify(errors,cast.Op==Op.Cast && cast.Id==m.Id && FieldSafety.Allowed(arrived,cast),
                "no shot at nearby quest target "+seq+" "+cast.Reason);
        }
    }

    private static void QuillboarLoot(List<string> errors)
    {
        var rows=Read("20261221-113202",35669,35729,36797,37270,37540,37750,37893,38833,53798,55811);
        var home=rows[37750].Frame with {Moving=false,Motion=null,Last=null};
        var stone=Player(home).Step(home);
        Verify(errors,stone.Op==Op.Hearth && FieldSafety.Allowed(home,stone),"parking skipped hearth "+stone.Reason);
        foreach(int seq in new[]{53798,55811})
        {
            var original=rows[seq].Frame;
            var oldWalk=rows[seq].Reply!.Action;
            var leg=new Goal(Job.Water,0,new(-2378.96f,-399.268f,-3.806f),0,"water",3);
            var d=Player(original);
            var halt=d.OpenRoad(original,leg,oldWalk,null);
            var still=original with {Last=null,Moving=false,Motion=null,Seq=seq+1,Time=original.Time+.3};
            var shot=d.Step(still);
            Console.WriteLine($"water {seq} {oldWalk.Reason} → {halt?.Op} {shot.Op} {shot.Reason}");
            Verify(errors,halt?.Op==Op.Halt && shot.Op==Op.Cast && shot.RoadEnd==leg.Target &&
                FieldSafety.Allowed(still,shot),"water loop "+seq);
        }
        var start=rows[53798].Frame with {Last=null,Moving=false,Motion=null};
        var trip=new Travel(false);
        var camp=new Camp {KeepVisits=true};
        SpinWait.SpinUntil(()=>{camp.Resupply(start,trip,false,true);return camp.Committed;},TimeSpan.FromSeconds(2));
        Verify(errors,camp.Committed && camp.NeedsWater(start),"missed water visit at 53798");
        var again=start;
        ActionPlan? change=null;
        for(int i=1;i<=10 && camp.Committed;i++)
        {
            again=start with {Time=start.Time+i*3,Seq=start.Seq+i,Pos=start.Pos with {Y=start.Pos.Y-(i%2)*18}};
            change=camp.Resume(again,trip);
        }
        Verify(errors,change?.Reason.Contains("петля")==true && !camp.Committed && !camp.NeedsWater(again) &&
            camp.NeedsWater(again with {Time=again.Time+181}) && camp.NeedsWater(again with {Bag=again.Bag! with {Water=0}}),
            "unbounded water trip or lost retry after actual backtracking");
        var empty=start with {Bag=start.Bag! with {Water=0}};
        var dry=new Camp{KeepVisits=true};
        var retry=new Travel(false);
        dry.Resupply(empty,retry,false,true);
        for(int i=1;i<=5 && dry.Committed;i++)
        {
            again=empty with {Time=empty.Time+i*3,Seq=empty.Seq+i,Pos=empty.Pos with {Y=empty.Pos.Y-(i%2)*18}};
            change=dry.Resume(again,retry);
        }
        Verify(errors,change?.Reason.Contains("нет пути за водой")==true && !dry.Committed &&
            !dry.NeedsWater(again) && dry.NeedsWater(again with {Time=again.Time+61}),"zero water permanently monopolized the route");
        foreach(int seq in new[]{37893,38833})
        {
            var saved=rows[seq].Frame;
            var s=saved with {Parking=false,Guarding=false,Returning=false,Slots=0,Last=null,Moving=false,Motion=null};
            var end=new Point(-2378.96f,-399.268f,-3.806f);
            var leg=new Goal(Job.Vendor,0,end,0,"vendor",3);
            var step=new ActionPlan(Op.Walk,"vendor",Point:s.Pos.Toward(end,5));
            float length=s.Pos.Flat(end);
            var d=Player(s);
            Verify(errors,d.OpenRoad(saved,leg,step,length+100)==null && d.OpenRoad(s,leg,step,length)==null,
                "road attack on guard or short route "+seq);
            var road=d.OpenRoad(s,leg,step,length+100);
            Console.WriteLine($"road {seq} {road?.Op} {road?.Reason} {s.Units.Count(u=>Passage.BlocksRoad(s,u,end))}");
            Verify(errors,road?.RoadEnd==end && FieldSafety.Allowed(s,road),"missed roadblock with full bags "+seq);
            if(road?.Point is not {} at) continue;
            var arrival=s with {Pos=at,Seq=s.Seq+1,Time=s.Time+1};
            var shot=d.Step(arrival);
            Verify(errors,shot.Op==Op.Cast && shot.Id==road.Id && FieldSafety.Allowed(arrival,shot) &&
                !FieldSafety.Allowed(arrival with {LinkRecovering=true},shot) &&
                !FieldSafety.Allowed(arrival with {Units=arrival.Units.Select(u=>u.Id==shot.Id?u with {Elite=true}:u).ToArray()},shot),
                "road recheck "+seq+" "+shot.Reason);
        }
        foreach(int seq in new[]{37270,37540})
        {
            var s=rows[seq].Frame with {Last=null};
            var d=Player(s);
            var pair=s.Units.Where(u=>u.OwnLoot).OrderBy(u=>u.Pos.Distance(s.Pos)).ToArray();
            var (walk,at)=AwaitRoute(d,s);
            Console.WriteLine($"shelter loot {seq}: {walk.Op} {walk.Id} {walk.Reason}");
            Verify(errors,pair.Length==2 && s.Parking && walk.Op==Op.Walk && walk.Id==pair[0].Id &&
                FieldSafety.Allowed(at,walk),"parking bypassed clear loot "+seq);
            var next=at with {Seq=at.Seq+1,Time=at.Time+4,Pos=pair[0].Pos,Units=[pair[1]],Moving=false,Motion=null};
            var (other,here)=AwaitRoute(d,next);
            Verify(errors,other.Op==Op.Walk && other.Id==pair[1].Id && FieldSafety.Allowed(here,other),
                "second clear corpse before shelter "+seq);
            var end=here with {Seq=here.Seq+1,Time=here.Time+20};
            Verify(errors,d.Step(end).Id!=pair[1].Id,"loot postponed shelter indefinitely");
        }
        foreach(int seq in new[]{35669,35729})
        {
            var s=rows[seq].Frame with {Last=null,Moving=false,Motion=null};
            var d=Player(s);
            var recover=Decide(d,s,"quillboar mana");
            var ready=s with {Seq=s.Seq+1,Time=s.Time+3,Mana=100,Vitals=s.Vitals! with {Mana=s.Vitals.Max}};
            var first=Decide(d,ready,"modified quillboar clearance");
            Verify(errors,recover.Op is Op.Wait or Op.Drink && first.Op==Op.Cast && first.Reason.Contains("добыч") &&
                FieldSafety.Allowed(ready,first),"ignored first isolated patrol "+seq);
        }
        var blocked=rows[36797].Frame with {Last=null,Parking=true,Returning=true,Guarding=true};
        var safe=Player(blocked).Step(blocked);
        Verify(errors,safe.Op!=Op.Cast && !blocked.Units.Any(u=>u.OwnLoot && u.Id==safe.Id),"parking started a risky fight");
    }

    private static void PatrolOnRoute(List<string> errors)
    {
        var rows=Read("20261221-113202",9973,10680,12425,12436,12438,20493,20494,20495,20497);
        var arrival=rows[20494].Frame with {Last=null};
        var guard=rows[20493].Reply!.Action;
        var unit=arrival.Units.Single(u=>u.Id==guard.Id);
        var source=arrival.Resources!.Single(r=>r.Id==guard.GuardedSource);
        Verify(errors,!Passage.Covers(unit,source.Pos) && arrival.GuardInRange(unit),
            "recorded guard did not cross radius on approach");
        var clearing=Player(arrival);
        clearing.Agenda.Commit(arrival,771,"guard reached");
        var stop=Decide(clearing,arrival,"arrived at guard");
        Verify(errors,stop.Op==Op.Halt && !clearing.Agenda.Cooling(771,arrival.Time),"guard lost at firing position");
        foreach(int seq in new[]{20495,20497})
        {
            var still=rows[seq].Frame with {Last=null,Motion=null};
            if(seq==20497)
            {
                Verify(errors,clearing.Step(still).Op==Op.Wait,"duplicate request during cast confirmation");
                // A delayed first stationary sample should permit the same shot independently.
                clearing=Player(still);
                clearing.Agenda.Commit(still,771,"delayed stationary observation");
            }
            var fire=Decide(clearing,still,"guard between hero and item");
            Verify(errors,fire.Op==Op.Cast && fire.Id==unit.Id && fire.GuardedSource!=0 &&
                FieldSafety.Allowed(still,fire),"could not fire past resource radius "+seq);
        }
        var aside=unit with {Pos=new(arrival.Pos.X+29,arrival.Pos.Y,arrival.Pos.Z)};
        Verify(errors,!FieldSafety.Guarded(arrival,771,source.Id,aside) &&
            !FieldSafety.Guarded(arrival with {Resources=[]},771,source.Id,unit),"unrelated guard accepted");
        var food=rows[9973].Frame;
        var receipt=new Receipt(food.Seq,rows[9973].Reply!.Action,"EatBuff",food.Time);
        var first=rows[12425].Frame with {Last=receipt};
        var d=Player(first);
        d.Agenda.Commit(food,771,"recorded route");
        d.Step(food);
        var (shot,atShot)=AwaitRoute(d,first);
        Console.WriteLine($"patrol opening {shot.Op} {shot.Id} {shot.Reason} · {d.Agenda.Priority}");
        var face=rows[12436].Frame with {Seq=atShot.Seq+11,Time=atShot.Time+.38,Last=new(atShot.Seq,shot,"target",atShot.Time)};
        var turn=d.Step(face);
        var moved=rows[12438].Frame with {Seq=face.Seq+2,Time=face.Time+.07,Last=new(face.Seq,turn,"face",face.Time)};
        var step=Decide(d,moved,"patrol drift");
        Verify(errors,shot is {Op:Op.Cast,ExperiencePull:true} && moved.Target==shot.Id &&
            moved.Units.Single(u=>u.Id==shot.Id).Pos.Distance(moved.Pos)>moved.OpeningRange &&
            step is {Op:Op.Walk,HuntApproach:true} && step.Id==shot.Id && FieldSafety.Allowed(moved,step) &&
            d.Agenda.Primary==771,"lost shot at casting boundary");
        if(step.Point is Point at)
        {
            var close=moved with {Last=null,Pos=at,Time=moved.Time+.4,Seq=moved.Seq+1,Motion=null};
            var cast=Decide(d,close,"modified patrol arrival");
            Verify(errors,cast.Op==Op.Cast && cast.Id==shot.Id && FieldSafety.Allowed(close,cast),"no shot after safe step");
        }
        var reroute=rows[10680].Frame with {Last=null,Moving=false,Motion=null};
        var route=Player(reroute);
        route.Agenda.Commit(food,771,"recorded path");
        route.Step(food);
        var (walk,baseFrame)=AwaitRoute(route,reroute with {Units=[],Last=receipt});
        Console.WriteLine($"patrol route {walk.Op} {walk.Reason} · {route.Destination?.Target}");
        var sight=reroute with {Seq=baseFrame.Seq+1,Time=baseFrame.Time+.1};
        var advance=Decide(route,sight,"patrol ahead");
        Console.WriteLine($"patrol choice {route.Agenda.Priority} target {shot.Id}");
        Verify(errors,walk.Op==Op.Walk && advance is {Op:Op.Walk,HuntApproach:true} &&
            advance.Id==shot.Id && FieldSafety.Allowed(sight,advance),"detoured before checking patrol");
        var stale=sight with {Seq=sight.Seq+1,Time=sight.Time+.04,LinkRecovering=true};
        Verify(errors,!FieldSafety.Allowed(stale,advance) && route.Step(stale).HuntApproach==false,
            "continued pursuit while reconnecting");
    }

    private static void FieldContinuation(List<string> errors)
    {
        var rows=Read("20261221-105724",3898,4043,14957,15024,22085,22136,22167,23269,23273,23316,
            23659,23664,24271,24876,25398,25400,25452,34397,34881,35006,35378,2196,13668,25968,44332,44443);
        foreach(int[] kills in new[]{new[]{3898,14957,24271,35006,35378},new[]{4043,15024,24876,34397,34881},
            new[]{2196,13668,25968,44332,44443}})
        {
            var d=Player(rows[kills[0]].Frame);
            var id=rows[kills[0]].Reply!.Action.Id;
            foreach(int seq in kills)
            {
                var f=rows[seq].Frame with {Last=null};
                if(seq==kills[3])
                {
                    Verify(errors,f.Units.Any(u=>u.Id==id && !u.Dead),"expected live respawn "+seq);
                    d.Step(f);
                    continue;
                }
                var act=Decide(d,f,"same spawn");
                Verify(errors,act.Op==Op.Interact && act.Id==id && FieldSafety.Allowed(f,act),"stale loot limit "+seq);
            }
        }
        foreach(int id in new[]{22136,22167})
        {
            var s=rows[id].Frame with {Last=null};
            var body=s.Units.Single(u=>u.OwnLoot);
            var (walk,at)=AwaitRoute(Player(s),s);
            Console.WriteLine($"body {id}: {walk.Op} {walk.Reason} · {walk.Point}");
            Verify(errors,walk.Op==Op.Walk && walk.Id==body.Id && FieldSafety.Allowed(at,walk) &&
                Passage.Unsafe(at,body.Pos),"missed reachable edge of own loot "+id);
        }
        var risky=rows[22085].Frame with {Last=null};
        var unsafeWalk=Player(risky).Step(risky);
        Verify(errors,unsafeWalk.Op!=Op.Walk || !risky.Units.Any(u=>u.OwnLoot && u.Id==unsafeWalk.Id),"approached through patrol");
        var own=risky.Units.Single(u=>u.OwnLoot);
        var wolf=risky.Units.Single(u=>u.Hostile && u.Pos.Distance(own.Pos)<24) with {Pos=risky.Pos.Toward(own.Pos,28),Sight=true};
        var ready=rows[22136].Frame.Vitals!;
        var solo=rows[22136].Frame with {Last=null,Hp=100,Mana=100,Vitals=ready with {Mana=ready.Max},Units=[own,wolf],
            Moving=false,Motion=null,ForecastPositions=null};
        var fight=Decide(Player(solo),solo,"modified loot patrol");
        Verify(errors,fight is {Op:Op.Cast,ExperiencePull:true} && fight.Id==wolf.Id &&
            FieldSafety.Allowed(solo,fight) && fight.Reason.Contains("добыч"),"no deliberate clearance for loot");
        foreach(var unsafeCase in new[]{solo with {LinkRecovering=true},solo with {Units=[own,wolf with {Elite=true}]},
            solo with {Units=[own,wolf,wolf with {Id=999}]}})
            Verify(errors,Player(unsafeCase).Step(unsafeCase).Op!=Op.Cast,"unsafe loot fight");
        foreach(int id in new[]{23659,23664})
        {
            var s=rows[id].Frame with {Moving=false,Motion=null,Last=null};
            var d=Player(s);
            d.Agenda.Commit(s,771,"recorded follow-up");
            var wait=Decide(d,s,"recover guard");
            Verify(errors,s.LinkRecovering && wait.Op is Op.Wait or Op.Halt && wait.Reason.Contains("связ") &&
                !d.Agenda.Cooling(771,s.Time),"lost guard while reconnecting "+id);
            var clear=s with {LinkRecovering=false,Time=s.Time+1,Seq=s.Seq+1};
            var (walk,at)=AwaitRoute(d,clear);
            Console.WriteLine($"next guard {id}: {walk.Op} {walk.Reason} · {walk.GuardedSource}");
            Verify(errors,walk is {Op:Op.Walk or Op.Cast,GuardedSource:>0,Quest:771} &&
                FieldSafety.Allowed(at,walk),"no safe second guard "+id);
        }
        foreach(var (open,start,finish) in new[]{(23269,23273,23316),(25398,25400,25452)})
        {
            var s=rows[open].Frame with {Last=null};
            var first=rows[open].Reply!.Action;
            var d=Player(s);
            if(first.Quest>0) d.Agenda.Commit(s,first.Quest,"recorded shot");
            Decide(d,s,"opening");
            var windup=rows[start].Frame with {Last=new(s.Seq,first,"cast",s.Time)};
            Verify(errors,d.Step(windup).Op==Op.Wait,"recast during windup "+start);
            var end=rows[finish].Frame with {Last=null};
            if(first.GuardedSource!=0)
            {
                var far=end.Units.Single(u=>u.Id==first.Id);
                Verify(errors,!end.GuardInRange(far) && !far.Sight && d.Step(end).Op!=Op.Cast,
                    "second shot after guard left casting range");
                // Keep the recorded guard at its original firing position instead.
                end=end with {Seq=end.Seq+1,Time=end.Time+.04,Units=s.Units,Resources=s.Resources};
            }
            var blocked=end with {Target=0};
            Verify(errors,d.Step(blocked).Op!=Op.Cast,"blind second shot "+finish);
            end=end with {Seq=end.Seq+1,Time=end.Time+.04};
            var again=Decide(d,end,"next wrath");
            Verify(errors,again.Op==Op.Cast && again.Spell==first.Spell && again.Id==first.Id &&
                again.GuardedSource==first.GuardedSource && again.ExperiencePull==first.ExperiencePull &&
                FieldSafety.Allowed(end,again),"delayed second wrath "+finish);
            var ack=end with {Seq=end.Seq+1,Time=end.Time+.05,Last=new(end.Seq,again,"cast",end.Time)};
            Verify(errors,d.Step(ack).Op!=Op.Cast,"duplicate second shot before receipt settled");
        }
    }

    internal static void ReturnFromCamp(List<string> errors)
    {
        long[] ids=[12300,12398,12711,12785,12800,12900,13000,13100,13200,13300,13400,13500,13600,13700,13793,16096];
        var rows=Read("20261221-101918",[..ids,4299,4355,21379,21455,33858,36911,36915,46196,46200]);
        foreach(var (from,to) in new[]{(4299,4355),(21379,21455)})
        {
            var fired=rows[from].Frame;
            var running=rows[to].Frame;
            var tracker=new CastHeading();
            tracker.Start(fired,rows[from].Reply!.Action,false);
            var enemy=running.Units.Single(u=>u.Id==fired.Target);
            Verify(errors,tracker.Turn(running)==enemy.Id && !running.Moving,"no rotation during cast "+to);
            Verify(errors,tracker.Turn(running with {Time=running.Time+.02})==0,"turn spam");
            Verify(errors,tracker.Turn(running with {Time=running.Time+.2,Target=42})==0,"followed replacement target");
            tracker.Start(fired,rows[from].Reply!.Action,false);
            Verify(errors,tracker.Turn(running with {Vitals=running.Vitals! with {CastingId=5185}})==0,"steered a heal");
        }
        var angled=rows[33858].Frame;
        var bird=angled.Units.Single(u=>u.Id==angled.Target);
        Verify(errors,!CastHeading.Aligned(angled,bird.Pos) &&
            CastHeading.Aligned(angled with {Facing=0},angled.Pos with {X=angled.Pos.X+10}),"precast heading");
        foreach(var (from,to) in new[]{(36911,36915),(46196,46200)})
        {
            var before=rows[from].Frame;
            var takeoff=rows[to].Frame;
            var exit=rows[to].Reply!.Action.JumpExit!.Value;
            Verify(errors,JumpWindow.Advancing(before.Pos,before.Time,takeoff,exit) &&
                !JumpWindow.Advancing(takeoff.Pos,before.Time,takeoff,exit) &&
                !JumpWindow.Advancing(before.Pos,before.Time,takeoff with {Facing=takeoff.Facing+3},exit),
                "must have real forward motion at takeoff "+to);
        }
        Console.WriteLine("Cast heading · 4355, 21455, 33858 · forward stride 36915, 46200");
        var start=rows[12300].Frame;
        var turn=rows[13793].Frame;
        var goal=new Goal(Job.Search,761,turn.Pos,0,"return",4);
        var progress=new FieldProgress{Primary=761,RequireObjective=true};
        var signals=ids.Take(ids.Length-1).Select(i=>progress.Measure(rows[i].Frame,goal,null,0)).OfType<FieldReview.Signal>().ToArray();
        Console.WriteLine($"Hearth replay · {start.Pos.Flat(rows[12711].Frame.Pos):F0} yd · false redirects={signals.Length} {signals.FirstOrDefault()?.Reason}");
        Verify(errors,signals.Length==0 && rows[12711].Frame.LinkRecovering && turn.Pos.Flat(start.Pos)<12,
            "return from hearth during reconnect counted as a loop");
        var loop=new FieldProgress{Primary=761,RequireObjective=true};
        var passes=Enumerable.Range(0,44).Select(i=>loop.Measure(turn with {Time=turn.Time+i,Seq=turn.Seq+i,Last=null,
            Pos=turn.Pos with {X=turn.Pos.X+Math.Abs(10-i%20)*6}},goal,null,0)).ToArray();
        Verify(errors,passes.Any(x=>x!=null),"real loop hidden by transport reset");
        var atlas=new FieldAtlas();
        foreach(long i in ids[..^1]) atlas.Observe(rows[i].Frame,false);
        Verify(errors,atlas.Trail.Select(x=>x.Leg).Distinct().Count()>1 && atlas.Cells.Any(c=>c.Work>0),
            "teleport was joined or recorded quest animal lost");
        var quest=new AtlasStop("Work",761,turn.Pos,0,0);
        atlas.Plan(turn,[quest,new("HandIn",11129,rows[16096].Frame.Pos,0,0)],761);
        Verify(errors,atlas.Route.Select(p=>p.Quest).SequenceEqual([761,11129]),"return from camp lost active hunt or reward");
        var at=rows[16096].Frame;
        atlas.Observe(at,false);
        atlas.Plan(at,[quest],0);
        Verify(errors,atlas.Route.All(p=>p.Quest!=11129),"claimed reward retained");
        var origin=turn.Pos;
        AtlasStop Site(int id,float offset,int risk=0)=>new("Work",id,origin with {X=origin.X+offset},risk,0);
        var fresh=new FieldAtlas();
        fresh.Observe(turn,false);
        fresh.Plan(turn,[Site(1,-117),Site(2,130),Site(3,210),Site(4,290),Site(5,5,3)],0);
        Verify(errors,fresh.Route.Select(x=>x.Quest).SequenceEqual([2,3,4]),
            "three-stop cluster must beat an isolated nearer site without crossing difficulty bands");
        fresh.Plan(turn,[Site(1,-117),Site(3,210),Site(4,290)],3);
        Verify(errors,fresh.Route.First().Quest==3 && fresh.Route.All(x=>x.Quest!=2),"invalid next step or active task replaced");
        fresh.Observe(turn with {Time=turn.Time+2,Pos=Site(1,-117).At},true);
        Verify(errors,fresh.Cost(Site(1,-117).At)>30,"retreat not remembered");
        fresh.Observe(turn with {Time=turn.Time+800},false);
        Verify(errors,fresh.Cost(Site(1,-117).At)==0,"expired retreat still penalized");
        fresh.Observe(turn with {Map=turn.Map+1,Time=turn.Time+801},false);
        Verify(errors,fresh.Route.Length==0 && fresh.Trail.Count()==1,"map transition leaked prior route");
        var player=Player(turn);
        var action=player.Step(turn);
        var sample=AtlasFeed.Capture("recorded",turn,player,player.Agenda.Describe(turn,action));
        Verify(errors,sample.Pins.Any(p=>p.Kind=="Target" && p.Id==2969) && sample.Seq==turn.Seq,
            "eligible observed animal missing from map");
        var saved=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(sample);
        var restored=new FieldAtlas{History=System.Text.Json.JsonSerializer.Deserialize<AtlasFrame>(saved)};
        restored.Observe(turn with {Time=1,Pos=at.Pos,Units=[],Resources=[]},false);
        Verify(errors,restored.Cells.Any(c=>c.Work>0) && restored.Route.Length==0,"restart lost sightings or revived an instruction");
        var xp=new FieldAtlas();
        xp.Observe(turn,false);
        xp.PlanHunt(turn,[Site(0,-117) with {Kind="Experience"},Site(0,130) with {Kind="Experience"},
            Site(0,210) with {Kind="Experience"},Site(0,290) with {Kind="Experience"}]);
        Verify(errors,xp.Route.Length==3 && xp.Route[0].At.X>origin.X,"XP planning ignored the next two legal sites");
        var choice=xp.Tasks.Options.Last();
        var events=new RouteJournal();
        var active=sample with {Route=xp.Route};
        events.Update(active,turn,xp.Tasks,null,false,out var initial);
        events.Update(active,turn,xp.Tasks,null,false,out var repeat);
        var log=events.Update(active with {Route=[choice.Stop]},turn,xp.Tasks,null,false,out var changed);
        Verify(errors,initial!=null && repeat==null && changed?.Before?.Stop.Key==active.Route[0].Key &&
            changed?.After==choice && changed.At==turn.Pos && log.Events.Length==2 && !string.IsNullOrWhiteSpace(changed.Why),
            "map history failed to identify a change of destination");
        events.Update(active with {Route=[choice.Stop]},turn,xp.Tasks,null,false,out var detour,"Обход препятствия");
        Verify(errors,detour?.Before?.Stop.Key==choice.Stop.Key && detour.After==choice &&
            detour.Why.Contains("Обход препятствия"),"lost change of approach on same objective");
        var request=new TaskRequest("record",turn.Map,turn.Seq,DateTimeOffset.UtcNow,"sample",choice.Stop.Key);
        var orders=xp.Tasks;
        orders.Receive(turn,"another",request);
        Verify(errors,orders.Waiting==null,"command crossed sessions");
        orders.Receive(turn,"record",request with {Key="arbitrary"});
        Verify(errors,orders.Waiting==null,"unknown task was accepted");
        orders.Receive(turn,"record",request with {Token="valid"});
        Verify(errors,orders.Pending(turn with {Combat=true})==null && orders.Pending(turn)==choice.Stop,
            "combat must defer the same request");
        orders.Apply(turn,choice.Stop);
        orders.Observe(turn with {Combat=true,Pos=choice.Stop.At});
        orders.Observe(turn with {Time=turn.Time+4,Pos=choice.Stop.At,Xp=turn.Xp+50});
        Verify(errors,orders.Selected==null && orders.Status.Contains("опыт"),"XP selection did not release after credit");
        orders.Apply(turn,quest);
        orders.Observe(turn with {Journal=turn.Journal!.Select(j=>j.Id==761?j with {Phase=Stage.Ready}:j).ToArray()});
        Verify(errors,orders.Selected==null,"ready quest still pinned");
        orders.Apply(turn,new("HandIn",11129,at.Pos,0,0));
        orders.Observe(at with {Journal=at.Journal!.Where(j=>j.Id!=11129).ToArray(),Completed=[]});
        Verify(errors,orders.Selected!=null,"dialog closure falsely confirmed reward");
        orders.Observe(at with {Completed=[11129]});
        Verify(errors,orders.Selected==null,"confirmed hand-in did not release");
        orders.Apply(turn,quest);
        orders.Observe(turn with {Time=turn.Time+125});
        Verify(errors,orders.Selected==quest,"manual quest lost on timer");
        xp.Observe(turn with {Time=turn.Time+127},true);
        Verify(errors,orders.Selected==quest && orders.Status.Contains("сохранена"),"retreat deleted mission");
        var other=Site(743,25);
        var side=turn with {Slots=5,Work=turn.Work!.Select(w=>w with {Quest=743,Current=0,Need=1}).Take(1).ToArray()};
        orders.Offer(side,[(quest,30d),(other,15d)],false);
        var planner=new IntentPlanner(false,false){Atlas=xp};
        var travel=new Travel(false);
        var agenda=new QuestAgenda();
        orders.Journey.Update(side,orders,agenda,[other],travel,planner,null,true);
        var weight=orders.Journey.Bonus("Work",743,other.At);
        Verify(errors,orders.Journey.Main?.Stop==quest && weight>0,"side task replaced main or had no weight");
        orders.Journey.Update(side with {Slots=0},orders,agenda,[other],travel,planner,null,true);
        Verify(errors,orders.Journey.Bonus("Work",743,other.At)==0 && orders.Selected==quest,"stale tactical task after bags filled");
        orders.Receive(turn,"record",request with {Token="release",Key="auto",Utc=DateTimeOffset.UtcNow});
        Verify(errors,orders.Selected==null && orders.Returning,"manual return ignored");
        orders.Apply(turn,choice.Stop);
        orders.Observe(turn with {Time=turn.Time+125});
        Verify(errors,orders.Selected==null,"expired hunt order blocked auto indefinitely");
        Console.WriteLine("Map priority · queued in combat · XP, work, hand-in, timeout and ownership passed");
        Console.WriteLine($"Atlas replay · {sample.Pins.Length} pins · {sample.Cells.Length} cells · {saved.Length} bytes · XP stops {xp.Route.Length}");
    }

    private static void CastWindow(string log,int first,int[] checks,List<string> errors)
    {
        var path=Path.Combine(Paths.Root,"datasets","agent",$"field-20261220-{log}.jsonl");
        Director? player=null;
        int seen=0;
        foreach(var line in FieldReview.Lines(path))
        {
            if(!line.Contains("\"mode\":\"f31\"")) continue;
            if(player==null && !line.Contains($"\"frame\":{{\"Seq\":{first},")) continue;
            var s=FieldRow.Read(line).Frame;
            player??=Player(s);
            if(!checks.Contains((int)s.Seq)){player.Step(s);continue;}
            var act=Decide(player,s,"strider");
            Verify(errors,s.Hp>=70 && s.Units.Count(u=>u.Attacker && !u.Dead)==1 &&
                (s.Last is {Issued:true,Command.Op:Op.Cast} ? act.Op==Op.Wait : act.Op is Op.Cast or Op.Melee)
                && FieldSafety.Allowed(s,act),"wasted cast window "+s.Seq);
            if(++seen==checks.Length) break;
        }
        Verify(errors,seen==checks.Length,"missing combat history "+log);
    }

    private static void DeliveryPasses(List<string> errors)
    {
        var rows=Read("20261220-215144",16299,16300,17243,17244,17245);
        foreach(int seq in new[]{16300,17244})
        {
            // Feed the recorded circuit alarm, since the archive doesn't
            // contain the original planner's per-stride remaining distances.
            var alarm=rows[seq].Reply!;
            var s=rows[alarm.Seq].Frame;
            var id=alarm.Action.Quest;
            Verify(errors,alarm.Action.Op==Op.Halt && s.CanTurnIn(id) &&
                alarm.Action.Reason.Contains("без прогресса"),"missing circuit alarm");
            var end=QuestCatalog.For(s.Map).First(q=>q.Quest==id && q.End!=null).End!;
            var goal=new Opportunity(end,id,true,false,null,0).Goal;
            var travel=new Travel(true);
            travel.EnterMap(s.Map);
            travel.Arrive(goal);
            var monitor=new FieldProgress {Primary=id,RequireObjective=true};
            var agenda=new QuestAgenda();
            agenda.BeginReturn(s,id);
            var retry=monitor.DeliveryLoop(s,travel,goal,alarm.Action.Reason,agenda);
            var again=s with {Seq=s.Seq+1,Time=s.Time+.1,Moving=false,Motion=null,Last=null};
            var step=travel.Go(again,[goal]);
            Console.WriteLine($"delivery loop {id} at {s.Seq} {retry.Reason} => {step.Op} {step.Quest} {step.Reason}");
            Verify(errors,retry.Quest==0 && travel.Allowed(goal.Key,s.Time) && step.Op==Op.Walk && step.Quest==id &&
                FieldSafety.Allowed(again,step),"lost destination in transit "+id);
            var repeat=monitor.DeliveryLoop(again,travel,goal,"repeat",agenda);
            Verify(errors,repeat.Quest==id && !travel.Allowed(goal.Key,again.Time) &&
                travel.Allowed(goal.Key,again.Time+21),"unbounded detour or delay");
        }
        var near=rows[17245].Frame with {Last=null};
        var player=Player(near);
        foreach(int id in new[]{763,1656})
        {
            player.Agenda.BeginReturn(near,id);
            player.Agenda.Defer(near,"alternate pass",20,routeOnly:true);
        }
        var wait=Decide(player,near,"two temporarily blocked deliveries");
        Verify(errors,wait.Op is Op.Halt or Op.Wait && player.Agenda.PendingDelivery(near),"farm during transfer");
    }

    private static void RangeAndLoot(List<string> errors)
    {
        var rows=Read("20261220-215144",5490,5559,5773,7647,9347,9348,9349,9350,9693,10527);
        var start=rows[5559].Frame;
        var hit=rows[5773].Frame;
        var enemy=start.Units.Single(u=>u.Attacker && !u.Dead);
        var quest=IntentPlanner.For(enemy,start);
        var player=Player(start);
        player.Agenda.Commit(start,quest,"field");
        var move=Decide(player,start,"shaman 31.68");
        Verify(errors,move.Op==Op.CloseRange && move.Id==enemy.Id && move.Point is not null &&
            FieldSafety.Allowed(start,move),"stayed beyond spell range");
        var late=Decide(player,hit,"delayed hit");
        Verify(errors,late.Op==Op.Escape || late.Op==Op.CloseRange,"no bounded recovery after failed movement");
        if(move.Point is { } to)
        {
            var shifted=start with {Seq=start.Seq+1,Time=start.Time+.4,Pos=to,Moving=true,
                Last=new(start.Seq,move,"walk",start.Time+.01)};
            var fresh=Player(start);
            fresh.Step(start);
            var halt=fresh.Step(shifted);
            var stopped=shifted with {Moving=false,Seq=shifted.Seq+1,Time=shifted.Time+.08,Last=null};
            var cast=Decide(fresh,stopped,"after approach");
            Verify(errors,halt.Op==Op.Halt && cast.Op==Op.Cast && cast.Id==enemy.Id &&
                FieldSafety.Allowed(stopped,cast),"did not resume fire on arrival");
            var other=enemy with {Id=42,Hostile=true,Pos=to};
            var clear=start with {Seq=start.Seq+1,Time=start.Time+.03};
            var ticket=new Answer(start.Seq,move,1,start.View);
            Verify(errors,ExecutionLane.Current(start,clear,ticket),"safe approach rejected");
            foreach(var changed in new[]{clear with {Hp=44},clear with {Units=[enemy,other]},
                clear with {Units=[enemy,other with {Attacker=false}]},clear with {Units=[enemy with {Sight=false}]},
                clear with {Units=[enemy with {Pos=to}]},clear with {Vitals=clear.Vitals! with {Rooted=true}}})
                Verify(errors,!FieldSafety.Allowed(changed,move) && !ExecutionLane.Current(start,changed,ticket),
                    "stale approach authorized");
        }
        var turned=Player(rows[9347].Frame);
        ActionPlan? result=null;
        foreach(int seq in new[]{9347,9348,9349,9350}) result=turned.Step(rows[seq].Frame);
        Verify(errors,!turned.Retiring && result?.Op!=Op.Escape,"brief held receipts forced escape");

        // Force an actual withdrawal, then replay the other reachable quest mob.
        var d=Player(start);
        d.Agenda.Commit(start,quest,"field");
        d.Step(rows[5490].Frame);
        var far=enemy with {Pos=enemy.Pos with {X=enemy.Pos.X+16}};
        d.Step(start with {Units=[far]});
        var exit=Decide(d,hit with {Units=[far]},"forced withdrawal");
        Verify(errors,exit.Op==Op.Escape && d.Retiring && d.Agenda.Primary==quest &&
            !d.Agenda.Cooling(quest,hit.Time),"retreat suspended the whole quest");
        var next=rows[7647].Frame with {Last=null};
        d.Step(next with {Seq=next.Seq-1,Time=next.Time-1});
        var shot=Decide(d,next,"alternative credit");
        Verify(errors,shot.Op==Op.Cast && shot.Quest==quest && shot.Id!=enemy.Id &&
            FieldSafety.Allowed(next,shot),"chose boar over eligible quest creature");

        foreach(int seq in new[]{9693,10527})
        {
            var s=rows[seq].Frame;
            var body=s.Units.Single(u=>u.Dead && u.OwnLoot && u.Reach);
            var looter=Player(s);
            var (a,snapshot)=AwaitRoute(looter,s);
            Console.WriteLine($"body {seq} distance={body.Pos.Distance(s.Pos):F2} {a.Op} {a.Reason}");
            Verify(errors,a.Op==Op.Walk && a.Id==body.Id && a.Point is Point step &&
                step.Distance(body.Pos)<s.Pos.Distance(body.Pos) && FieldSafety.Allowed(snapshot,a),
                "interacting from too far "+seq);
            var near=snapshot with {Seq=snapshot.Seq+1,Time=snapshot.Time+.75,
                Pos=body.Pos.Toward(s.Pos,2.5f),Moving=false,Last=null};
            var open=looter.Step(near);
            Verify(errors,open.Op==Op.Interact && open.Id==body.Id && FieldSafety.Allowed(near,open) &&
                !FieldSafety.Allowed(s,open),"failed close loot "+seq);
        }
    }

    internal static (ActionPlan action,Snapshot frame) AwaitRoute(Director d,Snapshot s)
    {
        var tick=System.Diagnostics.Stopwatch.StartNew();
        var frame=s;
        var a=d.Step(frame);
        while(a.Op==Op.Wait && tick.Elapsed.TotalSeconds<5)
        {
            Thread.Sleep(5);
            frame=s with {Seq=frame.Seq+1,Time=s.Time+tick.Elapsed.TotalSeconds,Last=null};
            a=d.Step(frame);
        }
        return (a,frame);
    }

    private static void LootAfterCombat(List<string> errors)
    {
        var rows=Read("20261220-221310",4018,4232,4233,4560,4561,4570,4619,4620,4643,4644);
        var danger=rows[4018].Frame;
        var both=rows[4619].Frame;
        var clear=rows[4643].Frame;
        var first=danger.Units.Single(u=>u.Dead && u.OwnLoot);
        var second=both.Units.Single(u=>u.Dead && u.OwnLoot && u.Id!=first.Id);
        var enemy=danger.Units.Single(u=>u.Id==second.Id);
        if(!Passage.Unsafe(danger,first.Pos) || Passage.Unsafe(clear,first.Pos) ||
            !clear.Units.Any(u=>u.Id==first.Id && u.OwnLoot) || !both.CanLoot(second) ||
            rows[4233].Reply?.Action.Op!=Op.Halt || rows[4620].Reply?.Action.Id!=second.Id ||
            rows[4644].Reply?.Action is not {Op:Op.Walk,Id:var other} || other==first.Id)
            throw new InvalidDataException("Expected interrupted loot and premature departure");

        var d=Player(danger);
        var (blocked,_)=AwaitRoute(d,danger);
        Console.WriteLine($"guarded loot {danger.Seq} {blocked.Op} {blocked.Id} {blocked.Reason}");
        Verify(errors,blocked.Id!=first.Id,"walking toward loot through a patrol");
        foreach(int seq in new[]{4232,4560,4561,4570}) d.Step(rows[seq].Frame);
        var open=Decide(d,both,"nearest after combat");
        Verify(errors,open.Op==Op.Interact && open.Id==second.Id && FieldSafety.Allowed(both,open),
            "skipped reachable second body");
        var (walk,step)=AwaitRoute(d,clear);
        Console.WriteLine($"rescan {clear.Seq} {walk.Op} {walk.Id} {walk.Reason}");
        Verify(errors,walk.Op==Op.Walk && walk.Id==first.Id && FieldSafety.Allowed(step,walk) &&
            step.Time-rows[4232].Frame.Time<45,"ignored first body once the threat died");
        var near=step with {Seq=step.Seq+1,Time=step.Time+2,Pos=first.Pos.Toward(step.Pos,2.5f),
            Units=[first with {Reach=true}],Last=null,Moving=false};
        var collect=Decide(d,near,"simulated arrival");
        Verify(errors,collect.Op==Op.Interact && collect.Id==first.Id && FieldSafety.Allowed(near,collect),
            "did not open the original corpse on arrival");

        // A fight can also interrupt a still valid approach before any sidestep.
        var early=danger with {Units=[first],Last=null};
        var interrupted=Player(early);
        Verify(errors,AwaitRoute(interrupted,early).action.Id==first.Id,"missing original approach");
        foreach(int seq in new[]{4560,4561,4570}) interrupted.Step(rows[seq].Frame);
        var closest=Decide(interrupted,both,"interrupted approach");
        Verify(errors,closest.Op==Op.Interact && closest.Id==second.Id,"old route outranked loot at feet");
        var guarded=clear with {Units=[first,enemy with {Pos=first.Pos}],Last=null};
        Verify(errors,AwaitRoute(interrupted,guarded).action.Id!=first.Id,"approach despite surviving guard");
        foreach(var skip in new[]{near with {Slots=0,Camp=near.Camp! with {Junk=[],Merge=null}},
            near with {Slots=0,Work=[]},near with {Units=[first with {Reach=true,OwnLoot=false}]}})
            Verify(errors,Player(skip).Step(skip).Id!=first.Id,"foreign loot or full bags");
    }

    private static void SearchRefresh(List<string> errors)
    {
        var rows=Read("20261220-221310",15330,15345,15346,15349,19439,19454,19455,19458);
        foreach(int i in new[]{15345,19454})
        {
            var before=rows[i-15].Frame;
            var changed=rows[i].Frame;
            const int quest=771;
            if(!before.Work!.Any(w=>w.Quest==743) || changed.Work!.Any(w=>w.Quest==743) ||
                FieldProgress.State(before,quest)!=FieldProgress.State(changed,quest) ||
                rows[i+1].Reply?.Action.Op!=Op.Halt || rows[i+4].Reply?.Action is not {Op:Op.Walk,Quest:quest})
                throw new InvalidDataException("Expected the same objective during a change in unrelated work");
            // Seed a real mesh route on the earlier snapshot. Its exact destination
            // depends on earlier observations which aren't part of a single frame.
            var start=before with {Seq=before.Seq-1200,Time=before.Time-6,Moving=false,Last=null};
            var d=Player(start);
            d.Agenda.Commit(start,quest,"recorded search");
            var (first,departure)=AwaitRoute(d,start);
            if(first is not {Op:Op.Walk,Quest:quest,Point:{ } point})
                throw new InvalidDataException("Could not seed the recorded quest route "+i);
            var remaining=d.FieldRemaining;
            // Keep the recorded work change but advance along the replay's own
            // corridor, not the old client's opposite heading or its receipt.
            var progress=changed with {Time=departure.Time+.5,Pos=start.Pos.Toward(point,3.5f),Last=null,Motion=null};
            var next=Decide(d,progress,"unrelated visibility");
            Verify(errors,next is {Op:Op.Walk,Quest:quest} && remaining is float left &&
                d.FieldRemaining is float now && now<left && left-now<6 && FieldSafety.Allowed(progress,next),
                "lost active route during area refresh "+i);
        }
    }

    private static void FieldBags(List<string> errors)
    {
        var rows=Read("20261221-084837",109981,110522,111444,117097);
        // The old feed predates the creature type field. These four entries
        // are beasts in the local creature_template records.
        var original=rows[117097].Frame;
        var loop=original with {Units=original.Units.Select(u=>u with {Beast=u.Entry is 2956 or 2958 or 2969 or 2970}).ToArray(),
            Moving=false,Last=null,Motion=null};
        var hunt=Player(loop);
        hunt.Agenda.Commit(loop,761,"recorded hunting area");
        var (fight,scene)=AwaitRoute(hunt,loop);
        Console.WriteLine($"bird loop {fight.Op} {fight.Id} {fight.Reason} {scene.Units.FirstOrDefault(u=>u.Id==fight.Id)?.Entry}");
        Verify(errors,fight is {Op:Op.Cast,ExperiencePull:true} && scene.Units.Any(u=>u.Id==fight.Id && u.Entry==2958) &&
            FieldSafety.Allowed(scene,fight),"missed reachable solo wolf during bird loop");
        var wolf=rows[110522].Frame with {Moving=false,Motion=null,Last=null};
        var body=wolf.Units.Single(u=>u.Entry==2958 && u.OwnLoot);
        Verify(errors,wolf.CanLoot(body) && QuestRanking.ReserveSpace(wolf),"wolf fixture");
        foreach(int slots in new[]{1,2,3})
        {
            var s=wolf with {Slots=slots};
            var action=Decide(Player(s),s,"wolf loot "+slots);
            Verify(errors,action.Op==Op.Interact && action.Id==body.Id && FieldSafety.Allowed(s,action),"wolf skipped "+slots);
        }
        var pair=rows[109981].Frame;
        var bodies=pair.Units.Where(u=>u.OwnLoot).OrderBy(u=>u.Pos.Distance(pair.Pos)).ToArray();
        Verify(errors,bodies.Length==2 && bodies.All(u=>u.Entry==2956),"two bodies fixture");
        var clear=pair with {Units=bodies,Moving=false,Last=null,Motion=null,ForecastPositions=null,
            Hp=100,Mana=100,Bag=pair.Bag! with {Drinking=false,Eating=false}};
        var (walk,f)=AwaitRoute(Player(clear),clear);
        Console.WriteLine($"two striders {walk.Op} {walk.Id} {walk.Reason}");
        Verify(errors,walk.Op==Op.Walk && walk.Id==bodies[0].Id && FieldSafety.Allowed(f,walk),"striders ignored with space");
        var bird=rows[111444].Frame;
        Verify(errors,Decide(Player(bird),bird,"bird loot").Id==bird.Units.Single(u=>u.OwnLoot && u.Entry==2969).Id,
            "quest loot loses priority");
        var target=bird.Units.Single(u=>u.OwnLoot && u.Entry==2969);
        var cheap=new Junk(249,12345,0,1,1,3);
        var stack=new Junk(248,12346,0,2,6,1);
        var loot=bird with {Slots=0,Moving=false,Last=null,Motion=null,Units=[target],
            Ui=new Dialog(Pane.Loot,LootId:target.Id){LootItems=[4769]},
            Camp=bird.Camp! with {Junk=[stack,cheap,cheap with {Item=4769,Price=1},cheap with {Item=159,Price=1}]}};
        var d=Player(loot);
        var unopened=loot with {Ui=new(),Units=[target with {Reach=true}]};
        Verify(errors,unopened.CanLoot(unopened.Units[0]) && !unopened.CanLoot(body),
            "full bags allow inspecting a quest source only");
        var take=d.Step(loot);
        Verify(errors,take.Op==Op.TakeLoot && take.Item==4769,"try quest loot before discarding");
        var still=loot with {Seq=loot.Seq+1,Time=loot.Time+.8,Last=new(loot.Seq,take,"loot",loot.Time)};
        var room=d.Step(still);
        Verify(errors,room.Op==Op.MakeRoom && room.Sale==cheap && FieldSafety.Allowed(still,room) &&
            !FieldSafety.Allowed(still,room with {Sale=stack}),"cheapest safe whole stack only");
        foreach(var changed in new[]{still with {Slots=1},still with {Combat=true},still with {LinkRecovering=true},
            still with {Ui=still.Ui with {LootItems=[]}},still with {Work=[]},still with {Ui=still.Ui with {LootId=18}},
            still with {Camp=still.Camp! with {Junk=[cheap with {Quality=1}]}}})
            Verify(errors,!FieldSafety.Allowed(changed,room),"discard on changed observation");
        var after=still with {Seq=still.Seq+1,Time=still.Time+.7,Last=new(still.Seq,room,"MakeRoom",still.Time),
            Slots=1,Camp=still.Camp! with {Junk=[stack]}};
        Verify(errors,d.Step(after) is {Op:Op.TakeLoot,Item:4769},"resume quest loot after free slot");
        var one=new DrinkStack(11,1179,0,5,6);
        var two=new DrinkStack(12,1179,0,6,14);
        var merge=WaterMove.Choose([two,one]);
        Verify(errors,merge==new WaterMove(one,two) && WaterMove.Choose([one,two with {Item=159}])==null &&
            WaterMove.Choose([one,two with {Count=20}])==null,"water grade and fullness");
        var water=wolf with {Units=[],Camp=wolf.Camp! with {Merge=merge}};
        var combine=Player(water).Step(water);
        Verify(errors,combine.Op==Op.MergeWater && FieldSafety.Allowed(water,combine) &&
            !FieldSafety.Allowed(wolf,combine) && !FieldSafety.Allowed(water with {Combat=true},combine),
            "merge verified partial stacks only");
        Verify(errors,!FieldSafety.Allowed(still with {Camp=still.Camp! with {Merge=merge}},room),
            "merge water before destroying junk");
    }

    internal static void LastFight(List<string> errors)
    {
        var rows=Read("20261221-055246",9733,9779,24126,24128,24189,24190,24222,24223,24262,24263,24264,24265,24266);
        var pair=rows[9733].Frame;
        var hot=pair.Vitals!.Skills.Single(k=>k.Base==774);
        var duo=pair.Units.Where(u=>u.Attacker && !u.Dead).ToArray();
        Verify(errors,duo.Length==2 && pair.Hp==100 && !pair.Vitals.Hot,"wrong pair fixture");
        foreach(var start in new[]{pair,rows[9779].Frame,pair with {Moving=true},pair with {Hp=65}})
        {
            var s=start with {Last=null,Motion=null};
            var direct=Player(s);
            var a=direct.Step(s);
            var emergency=Player(s).Defend(s);
            Console.WriteLine($"duo {s.Seq} hp={s.Hp} moving={s.Moving} {a.Op} {a.Spell} emergency={emergency.Op} {emergency.Spell}");
            Verify(errors,a.Op==Op.Heal && a.Spell==hot.Rank && a.Id==0 && FieldSafety.Allowed(s,a) &&
                emergency.Op==Op.Heal && emergency.Spell==hot.Rank && FieldSafety.DefenseAllowed(s,emergency),"second attacker hot "+s.Seq);
            var later=s with {Seq=s.Seq+1,Time=s.Time+.09};
            Verify(errors,ExecutionLane.Current(s,later,new(s.Seq,a,0)) &&
                !ExecutionLane.Current(s,later with {Vitals=later.Vitals! with {Hot=true}},new(s.Seq,a,0)),
                "second hot dispatched after aura "+s.Seq);
            var again=direct.Step(later with {Last=new(s.Seq,a,"heal",s.Time)});
            Verify(errors,again.Op!=Op.Heal || again.Spell!=hot.Rank,"hot spam before aura");
        }
        var heal=new ActionPlan(Op.Heal,"duo",Spell:hot.Rank);
        var defending=Player(pair);
        var focus=pair with {Last=null,Motion=null};
        var cast=defending.Step(focus);
        var protectedPair=focus with {Time=focus.Time+2,Seq=focus.Seq+1,Last=new(focus.Seq,cast,"heal",focus.Time),
            Vitals=focus.Vitals! with {Hot=true}};
        var covered=defending.Step(protectedPair);
        var refreshed=defending.Step(focus with {Time=focus.Time+13,Seq=focus.Seq+2});
        Verify(errors,(covered.Op!=Op.Heal || covered.Spell!=hot.Rank) && refreshed.Op==Op.Heal &&
            refreshed.Spell==hot.Rank,"refresh only after the aura ends");
        foreach(var s in new[]{pair with {Units=[duo[0],duo[0]]},pair with {Units=[duo[0],duo[1] with {Attacker=false}]},
            pair with {Units=[duo[0],duo[1] with {Dead=true}]},pair with {Vitals=pair.Vitals with {Hot=true}},
            pair with {Vitals=pair.Vitals with {Gcd=true}},pair with {Vitals=pair.Vitals with {Mana=0}},
            pair with {Vitals=pair.Vitals with {Silenced=true}},pair with {Casting=true}})
        {
            var a=Player(s).Step(s);
            Verify(errors,(a.Op!=Op.Heal || a.Spell!=hot.Rank) && !FieldSafety.DefenseAllowed(s,heal),
                "hot without second attacker or readiness");
        }
        var opening=rows[24128].Reply!.Action;
        var blind=rows[24265].Frame with {Window=FieldWindow.TelemetryPending,LinkRecovering=true};
        var exit=rows[24266].Reply!.Action;
        Verify(errors,exit.Op==Op.Escape && FieldSafety.DefenseAllowed(blind,exit) &&
            !FieldSafety.DefenseAllowed(blind with {LinkRecovering=false},exit) &&
            !FieldSafety.DefenseAllowed(blind with {Units=[]},exit) &&
            !FieldSafety.DefenseAllowed(blind,exit with {Op=Op.Walk}),"safe emergency exit on reacquisition");
        DispatchDefense(blind,exit with {TelemetryDefense=true},blind with {Units=[]});
        var before=rows[24126].Frame;
        var after=rows[24128].Frame;
        Console.WriteLine($"archived opening 24126->{after.Seq} admission={FieldSafety.Admission(before,opening)} hp={before.Hp} cost={opening.Forecast?.DamagePct} neighbors={before.Neighbors(before.Units.First(u=>u.Id==opening.Id))} action={opening.Op} spell={opening.Spell} mana={before.Mana} link={before.LinkRecovering}");
        var near=duo[0] with {Attacker=false,Hostile=true,Aggro=15};
        near=near with {Pos=before.Pos with {X=before.Pos.X+Passage.Buffer(near)+4}};
        var corridor=before with {LinkRecovering=true,Units=[near],ForecastPositions=null};
        var away=new ActionPlan(Op.Walk,"normal transit",Point:before.Pos with {X=before.Pos.X-3});
        Verify(errors,!corridor.Calm && FieldSafety.Allowed(corridor,away) &&
            !FieldSafety.Allowed(corridor,away with {Point=before.Pos with {X=before.Pos.X+3}}),
            "link settling must still permit safe travel away from a hostile");
        // With current assistance data this archived shot already has two helpers.
        // DispatchChecks independently compares a legal solo shot with link loss.
        Verify(errors,FieldSafety.Admission(before,opening)==PullAdmission.Threat &&
            !FieldSafety.Allowed(before,opening) &&
            !FieldSafety.Allowed(before with {LinkRecovering=true},opening) &&
            !ExecutionLane.Current(before,after with {LinkRecovering=true},new(before.Seq,opening,0)),
            "unstable repeat of fatal opening");
        foreach(var (id,next) in new[]{(24189,24190),(24222,24223),(24262,24263)})
        {
            var s=rows[id].Frame with {LinkRecovering=true};
            var action=Player(s).Defend(s) with {TelemetryDefense=true};
            Console.WriteLine($"fatal {id} HP {s.Hp} {action.Op} {action.Spell} {action.Reason}");
            Verify(errors,action.Op==Op.Heal && FieldSafety.DefenseAllowed(s,action) &&
                (id!=24189 || action.Spell==5186),"emergency heal "+id);
            var fresh=rows[next].Frame with {LinkRecovering=true};
            DispatchDefense(s,action,s with {Vitals=s.Vitals! with {Silenced=true}});
            Verify(errors,ExecutionLane.Current(s,fresh,new(id,action,0)) &&
                ExecutionLane.Check(fresh,action,fresh.Time,180,true,false)=="ready" &&
                ExecutionLane.Check(fresh,action,fresh.Time,308,true,false)=="stale" &&
                ExecutionLane.Check(fresh,action,fresh.Time,180,true,true)=="stopped","emergency gate "+id);
        }
    }

    private static void Morning(List<string> errors)
    {
        var live=Read("20261221-054302",262,2901,3638,3779,3791,4997,5046);
        var thirsty=live[4997].Frame;
        var working=Player(thirsty);
        working.Agenda.Commit(thirsty,771,"guard after kill");
        var (drink,beforeDrink)=AwaitRoute(working,thirsty);
        Console.WriteLine($"before drinking {drink.Op} {drink.Quest} {drink.Reason}");
        Verify(errors,drink.Op==Op.Drink && FieldSafety.Allowed(beforeDrink,drink) &&
            !working.Agenda.Cooling(771,thirsty.Time),"low mana delayed a resource");
        var replenished=live[5046].Frame with {Last=new(beforeDrink.Seq,drink,"Drink",beforeDrink.Time)};
        var (back,loaded)=AwaitRoute(working,replenished);
        Console.WriteLine($"after drinking {back.Op} {back.Quest} {back.Reason}");
        Verify(errors,back is {Op:Op.Walk,Quest:771,GuardedSource:>0} && FieldSafety.Allowed(loaded,back),
            "lost resource after confirmed full mana");
        var dining=new Readiness();
        var meal=live[3638].Frame;
        dining.Observe(meal);
        dining.Sent(meal,new(meal.Seq,new(Op.EatBuff,"eat",Item:meal.Camp!.Kitchen!.Food),"EatBuff",meal.Time));
        var patrol=live[3779].Frame;
        dining.Observe(patrol);
        var interrupted=live[3791].Frame;
        dining.Observe(interrupted);
        Verify(errors,!patrol.Calm && !dining.WantsMeal(patrol) && dining.Meal(interrupted)==null,
            "aborted meal still claims route");
        foreach(int frame in new[]{262,2901})
        {
            var snap=live[frame].Frame;
            var active=Player(snap);
            active.Agenda.Commit(snap,771,"visible resource with food");
            var (go,there)=AwaitRoute(active,snap with {Moving=false,Last=null,Motion=null});
            Console.WriteLine($"guard with food {frame} {go.Op} {go.Quest} {go.Reason}");
            Verify(errors,go is {Op:Op.Walk,GuardedSource:>0} && FieldSafety.Allowed(there,go),
                "optional food hid guarded route "+frame);
        }
        var rows=Read("20261221-005536",3461,14361,22805,30432,32902,35092);
        foreach(int id in new[]{3461,22805,30432})
        {
            var original=rows[id].Frame;
            var d=Player(original);
            d.Agenda.Commit(original,771,"morning");
            var s=original with {Last=null,Motion=null,Moving=false};
            int moves=0;
            ActionPlan a;
            do
            {
                (a,s)=AwaitRoute(d,s);
                if(a.Op==Op.Halt && s.Moving)
                {
                    s=s with {Moving=false,Time=s.Time+.1,Seq=s.Seq+1,Last=new(s.Seq,a,"halt",s.Time)};
                    (a,s)=AwaitRoute(d,s);
                }
                if(a is not {Op:Op.Walk,GuardedSource:>0,Point:Point step}) break;
                Verify(errors,FieldSafety.Allowed(s,a) && !s.Units.Any(u=>u.Hostile && !u.Dead &&
                    step.Flat(u.Pos)<u.Aggro+4),"illegal guard stride "+id);
                var there=s with {Pos=step,Time=s.Time+step.Distance(s.Pos)/7,Seq=s.Seq+1,ForecastPositions=null,
                    Moving=true,Last=new(s.Seq,a,"walk",s.Time)};
                s=there with {Units=s.Units.Select(u=>u with {Sight=there.GuardInRange(u)}).ToArray()};
                moves++;
            }while(moves<20);
            var victim=s.Units.FirstOrDefault(u=>u.Id==a.Id);
            Console.WriteLine($"morning {id} steps={moves} {a.Op} #{a.Quest} {victim?.Entry} distance={victim?.Pos.Distance(s.Pos):F1} {a.Reason}");
            Verify(errors,moves>0 && a is {Op:Op.Cast,GuardedSource:>0,Quest:771} &&
                victim!=null && s.GuardInRange(victim) && FieldSafety.Allowed(s,a),"recorded guarded approach "+id);
            if(a.Op!=Op.Cast || victim==null) continue;
            Verify(errors,!FieldSafety.Allowed(s with {Resources=[]},a) &&
                !FieldSafety.Allowed(s with {Units=[victim with {Free=false}]},a) &&
                !FieldSafety.Allowed(s with {Units=[victim with {Sight=false}]},a) &&
                !FieldSafety.Allowed(s with {Units=[victim,new(12,99,s.Pos,Hostile:true,Aggro:15)]},a),
                "changed guard scene "+id);
            foreach(var effect in new[]{"target","face"})
            {
                s=s with {Seq=s.Seq+1,Time=s.Time+.16,Target=a.Id,Last=new(s.Seq,a,effect,s.Time)};
                var follow=d.Step(s);
                Verify(errors,follow.Op==Op.Cast && follow.Id==a.Id && follow.GuardedSource==a.GuardedSource &&
                    FieldSafety.Allowed(s,follow),"lost guard after "+effect+" "+id);
                a=follow;
            }
            var windup=s with {Seq=s.Seq+1,Time=s.Time+.15,Casting=true,Last=new(s.Seq,a,"cast",s.Time)};
            Verify(errors,d.Step(windup).Op==Op.Wait,"second pull while casting "+id);
        }
        var sample=rows[3461].Frame;
        var low=rows[14361].Frame with {Moving=false,Motion=null,Last=null};
        var drinking=Player(low);
        drinking.Agenda.Commit(low,771,"morning mana");
        var rest=drinking.Step(low);
        Console.WriteLine($"low mana {rest.Op} {rest.Reason}");
        Verify(errors,rest.Op is Op.Drink or Op.Wait && !drinking.Agenda.Cooling(771,low.Time),"restore before guard");
        var guard=sample.Units.First(u=>u.Free && u.Entry==2975);
        var changing=Player(sample);
        for(int count=1;count<=4;count++)
        {
            var units=Enumerable.Range(0,5).Select(j=>guard with {Id=(ulong)j+1,
                Pos=sample.Pos with {X=sample.Pos.X+8+j},Attacker=j<count,Sight=true,Free=false}).ToArray();
            var combat=sample with {Moving=false,Motion=null,Last=null,Combat=true,Units=units,ForecastPositions=null,
                Seq=sample.Seq+count,Time=sample.Time+count*.2};
            var a=changing.Step(combat);
            Console.WriteLine($"actual attackers={count} retreat={changing.Retiring} {a.Op} {a.Reason}");
            Verify(errors,changing.Retiring==(count>3) && FieldSafety.Allowed(combat,a) &&
                (count>3 || count>1 && a.Op==Op.Heal && combat.Vitals!.Skills.Any(k=>k.Base==774 && k.Rank==a.Spell)
                    || a.Op is Op.Cast or Op.Melee or Op.Focus && units.Any(u=>u.Id==a.Id && u.Attacker)),
                "actual attackers "+count);
            if(count==3)
            {
                var weak=Player(combat);
                weak.Step(combat with {Hp=59,Mana=40});
                Verify(errors,weak.Retiring,"dangerous trio did not trigger retreat");
            }
        }
        foreach(int id in new[]{32902,35092})
        {
            var stalled=rows[id].Frame;
            Verify(errors,stalled.Window==FieldWindow.TelemetryPending && !FieldSafety.Background(stalled) &&
                FieldSafety.Background(stalled with {Window=FieldWindow.TelemetryReady}),"frozen night clock "+id);
        }
    }

    private static void NightShift(List<string> errors)
    {
        var rows=Read("20261220-224818",5201,22231,22479,39744,39751,39885,53715,53854,54127,70291,72265,72275,81675,81786,95746,95804);
        var pair=rows[39885].Frame.Units.Where(u=>u.Attacker).ToArray();
        foreach(int i in new[]{39744,39751})
        {
            var shotAt=rows[i].Frame;
            var victim=shotAt.Units.Single(u=>u.Id==rows[i].Reply!.Action.Id);
            var helper=shotAt.Units.Single(u=>u.Id!=victim.Id && pair.Any(p=>p.Id==u.Id));
            var safe=shotAt with {Units=[victim],ForecastPositions=null};
            Verify(errors,pair.Length==2 && shotAt.Neighbors(victim)>0 && !shotAt.CanEngage(victim) &&
                safe.CanEngage(victim),"incoming assistance before impact "+i);
            Console.WriteLine($"patrol {i} gap={helper.Pos.Distance(victim.Pos):F1} adds={shotAt.Neighbors(victim)}");
        }
        var afterUpdate=Read("20261221-005127",15,119);
        var camp=afterUpdate[15].Frame;
        var next=afterUpdate[119].Frame;
        var prior=rows[95746].Frame;
        Verify(errors,prior.Camp?.Kitchen is {Open:true,Owned:true} && !FieldSafety.Parked(prior) &&
            !FieldSafety.Parked(rows[95804].Frame),"scheduled shutdown abandoned our open profession window");
        var (resumeTask,observed)=AwaitRoute(Player(next),next);
        Console.WriteLine($"after kitchen restart {next.Seq} {resumeTask.Op} {resumeTask.Reason}");
        Verify(errors,next.Camp?.Kitchen is {Open:true,Owned:false} && FieldSafety.Parked(next) &&
            resumeTask.Op is not (Op.Wait or Op.Stop or Op.Done or Op.OpenKitchen or Op.CloseKitchen or Op.Cook) &&
            FieldSafety.Allowed(observed,resumeTask),"unowned profession window took over the route");
        foreach(bool sheltered in new[]{true,false})
        {
            var bridge=new FieldSafety();
            var wait=new ActionPlan(Op.Wait,"wait for video");
            var initial=new Answer(camp.Seq,wait,0);
            var reply=new Answer(next.Seq,wait,0,Advice:new(0,0,0,"rules",0,[]));
            var here=sheltered?camp:camp with {Camp=null};
            var laterCamp=sheltered?next:next with {Camp=null};
            bridge.Reject(here,initial,.2,15);
            bridge.Reject(laterCamp,reply,4,15);
            Verify(errors,bridge.NeedsTelemetry==sheltered,"video outage after camp update");
            var live=reply with {Capture=new(0,"telemetry",null)};
            bridge.Reject(laterCamp with {Window=FieldWindow.TelemetryReady},live,9,15);
            bridge.ConfirmStart(live,new(next.Seq,wait,"idle",9));
            Verify(errors,bridge.Drop!=sheltered && (bridge.StartedSeq==next.Seq)==sheltered &&
                bridge.AwaitingImage!=sheltered,"camp startup gate");
            Console.WriteLine($"camp restart {camp.Seq}..{next.Seq} shelter={sheltered} started={bridge.StartedSeq}");
        }
        foreach(var (first,held) in new[]{(22231,22479),(53854,54127)})
        {
            var start=rows[first].Frame;
            var late=rows[held].Frame;
            var bridge=new FieldSafety();
            var link=new FieldLink();
            var image=new Vision(10,30,5,0,0,0,0,0,0,false);
            var wait=new ActionPlan(Op.Wait,"observing");
            var initial=new Answer(start.Seq,wait,0,image,Advice:new(0,0,0,"rules",0,[]));
            bridge.Reject(start,initial,0,10);
            bridge.ConfirmStart(initial,new(start.Seq,wait,"idle",0));
            bridge.Reject(start,initial with {View=null},1,10);
            var reply=new Answer(late.Seq,wait,0);
            bridge.Reject(late,reply,1+late.Time-start.Time,10);
            Verify(errors,bridge.CameraHold && bridge.StartedSeq>0,"missing recorded image hold "+held);
            // The capture log has no raw heartbeat. Simulate both a live and a frozen client.
            link.Sample(100,20);
            var pending=link.Window(false,20,bridge.NeedsTelemetry);
            link.Sample(200,20.1);
            var ready=late with {Window=link.Window(false,20.1,bridge.NeedsTelemetry)};
            int calls=0;
            var worker=new FieldPlayer(planner:s=>{calls++;return wait;});
            worker.Step(start with {View=image});
            worker.Step(late with {Window=pending});
            worker.Step(ready with {Seq=late.Seq+1,Time=late.Time+.1});
            var live=reply with {Capture=new(0,"telemetry",null)};
            Verify(errors,pending==FieldWindow.TelemetryPending && calls==2 && FieldSafety.Background(ready) &&
                bridge.Reject(ready,live,21,15)==null && !bridge.Drop && !bridge.CameraHold &&
                bridge.NeedsTelemetry,"live fallback did not release recorded hold "+held);
            Verify(errors,link.Window(false,20.61,true)==FieldWindow.TelemetryPending &&
                !FieldSafety.Background(ready with {Blocked=true}) && !FieldSafety.Background(ready with {Work=null}) &&
                bridge.Reject(ready,live,22,250)==null && bridge.Drop,"telemetry freshness "+held);
            var probe=live with {View=image with {Frames=11}};
            bridge.Reject(ready,probe,23,15);
            bridge.Reject(ready,probe,23.1,15);
            Verify(errors,bridge.NeedsTelemetry,"same pixels restored camera "+held);
            bridge.Reject(ready,probe with {View=image with {Frames=12}},23.2,15);
            Verify(errors,!bridge.NeedsTelemetry && !bridge.Drop,"two fresh images restore normal mode "+held);
            Console.WriteLine($"image loss {first}..{held} simulated ticks {pending} {ready.Window} planner calls={calls}");
        }
        var meal=new Readiness();
        var eating=rows[53715].Frame;
        meal.Sent(eating,eating.Last!);
        var returned=rows[70291].Frame;
        meal.Observe(returned);
        var calm=rows[72275].Frame with {Moving=false};
        Verify(errors,calm.Calm && meal.Meal(calm)?.Op==Op.EatBuff,
            "restarted meal timeout after 49 minute gap");
        var waiting=new Readiness();
        waiting.Observe(calm);
        waiting.Sent(calm,new(calm.Seq,new(Op.EatBuff,"eat",Item:calm.Camp!.Kitchen!.Food),"EatBuff",calm.Time));
        var edge=rows[72265].Frame with {Time=calm.Time+30};
        waiting.Observe(edge);
        Verify(errors,!edge.Calm && !waiting.WantsMeal(edge) && waiting.Meal(calm with {Time=edge.Time})==null,
            "optional meal still requests a detour while suppressed");
        var pack=rows[5201].Frame;
        var d=Player(pack);
        d.Agenda.Commit(pack,771,"recorded resource search");
        var change=Decide(d,pack,"guarded resources");
        Verify(errors,d.Agenda.Cooling(771,pack.Time+180) && change.Op is Op.Halt or Op.Wait &&
            change.Op!=Op.Escape,"stayed on protected resource route");
        var later=rows[81675].Frame;
        var resume=Player(later);
        resume.Agenda.DelayGuarded(later,749);
        resume.Agenda.Commit(later,771,"later resource search");
        var leave=Decide(resume,later,"later guarded resources");
        var nearby=rows[81786].Frame;
        var seek=Decide(resume,nearby,"other XP after guards");
        var stop=nearby with {Time=nearby.Time+.1,Seq=nearby.Seq+1,Last=null,Moving=false,Motion=null};
        var xp=Decide(resume,stop,"other XP confirmed stop");
        Verify(errors,leave.Op is Op.Halt or Op.Wait && resume.Agenda.Cooling(771,stop.Time) &&
            !resume.Agenda.Cooling(771,later.Time+QuestAgenda.GuardRetry+1) &&
            seek.Op==Op.Halt && xp is {Op:Op.Cast,ExperiencePull:true} && xp.Id==seek.Id &&
            FieldSafety.Allowed(stop,xp),"guarded detour did not take other real XP target");
        var node=pack.Resources!.First(n=>n.Entry==2910);
        var enemy=pack.Units.First(u=>Passage.Covers(u,node.Pos));
        var solo=enemy with {Pos=pack.Pos.Toward(enemy.Pos,26),Free=true,Sight=true};
        var site=node with {Pos=solo.Pos};
        var scene=pack with {Moving=false,Motion=null,Last=null,Units=[solo],Resources=[site],ForecastPositions=null,
            Seq=pack.Seq+1,Time=pack.Time+1,Mana=100,Vitals=pack.Vitals! with {Mana=pack.Vitals.Max}};
        var hunter=Player(scene);
        hunter.Agenda.Commit(scene,771,"isolated guard");
        var shot=Decide(hunter,scene,"simulated isolated guard");
        Verify(errors,shot.Op==Op.Cast && shot.GuardedSource==site.Id && shot.Id==solo.Id &&
            FieldSafety.Allowed(scene,shot),"no isolated resource pull");
        var add=solo with {Id=900,Pos=solo.Pos with {X=solo.Pos.X+4}};
        foreach(var changed in new[]{scene with {Units=[solo,add]},scene with {Resources=[]},
            scene with {Units=[solo with {Free=false}]},scene with {Units=[solo with {Elite=true}]},
            scene with {Resources=[site with {Cache=true}]},scene with {Slots=1}})
            Verify(errors,!FieldSafety.Allowed(changed,shot),"unsafe resource pull after scene changed");
        var far=solo with {Sight=false,Pos=scene.Pos.Toward(enemy.Pos,48)};
        var distant=scene with {Units=[far],Resources=[site with {Pos=far.Pos}]};
        var position=Player(distant);
        position.Agenda.Commit(distant,771,"isolated approach");
        var (walk,origin)=AwaitRoute(position,distant);
        Console.WriteLine($"simulated distant guard {walk.Op} {walk.Quest} {walk.Reason}");
        Verify(errors,walk.Op==Op.Walk && walk.GuardedSource==site.Id && FieldSafety.Allowed(origin,walk) &&
            !FieldSafety.Allowed(origin with {Units=[far,add with {Pos=walk.Point!.Value}]},walk),
            "isolated approach did not recheck helper");
        var guardedAgain=scene with {Units=[solo,add]};
        d.Agenda.Observe(guardedAgain);
        Verify(errors,d.Agenda.Cooling(771,guardedAgain.Time),"still guarded yet resumed search");
        d.Agenda.Observe(scene with {Units=[]});
        Verify(errors,!d.Agenda.Cooling(771,scene.Time),"visible safe resource still cooling");
    }

    private static void Priorities(List<string> errors)
    {
        var rows=Read("20261220-223317",3090,4430,5562,5590,7860,8146,9100,10590,11025);
        Director Route(Snapshot s)
        {
            var d=Player(s);
            d.Agenda.Commit(s,771,"recorded search");
            return d;
        }
        var start=rows[3090].Frame;
        var bird=start.Units.Single(u=>u.Free && start.Wants(761,u.Entry));
        var stopped=start with {Moving=false,Last=null,Motion=null};
        var (approach,at)=AwaitRoute(Route(stopped),stopped);
        Console.WriteLine($"last objective {start.Seq} {approach.Op} {approach.Quest} {approach.Id} {approach.Reason}");
        Verify(errors,!bird.Sight && approach is {Op:Op.Walk,Quest:761,HuntApproach:true} &&
            approach.Id==bird.Id && FieldSafety.Allowed(at,approach),"missed safe last objective beyond spell sight");
        var blocked=stopped with {Units=[bird,bird with {Id=19,Pos=bird.Pos with {X=bird.Pos.X+3}}]};
        Verify(errors,Route(blocked).Step(blocked).Id!=bird.Id && !FieldSafety.Allowed(blocked,approach),
            "approach ignored new add");
        var xp=Read("20261220-221310",32034)[32034].Frame;
        var hunt=Route(xp);
        var halt=Decide(hunt,xp,"on-route XP");
        var still=xp with {Time=xp.Time+.25,Seq=xp.Seq+1,Last=null,Moving=false,Motion=null};
        var cast=Decide(hunt,still,"on-route XP stopped");
        Verify(errors,halt.Op==Op.Halt && cast is {Op:Op.Cast,ExperiencePull:true} && cast.Id==halt.Id &&
            FieldSafety.Allowed(still,cast) && hunt.Agenda.Primary==771,"passed free XP beside a gathering route");
        foreach(int i in new[]{4430,5562})
        {
            var s=rows[i].Frame;
            var d=Route(s);
            var a=Decide(d,s,"ready before remote search");
            Verify(errors,d.Agenda.Primary==761 && d.Agenda.ReturningForReward && a.Op!=Op.Escape,
                "distant search displaced earned reward "+i);
            var standing=s with {Seq=i+1,Time=s.Time+.25,Last=null,Moving=false,Motion=null};
            var (go,frame)=AwaitRoute(d,standing);
            Verify(errors,go.Op==Op.Walk && go.Quest==761 && FieldSafety.Allowed(frame,go),
                "reward not followed by legal travel "+i+" "+go.Op+" "+go.Quest);
        }
        var ready=rows[5562].Frame;
        var visible=ready with {Journal=ready.Journal!.Select(j=>j.Id==749?new JournalEntry(749,Stage.Ready):j).ToArray(),
            Work=ready.Work!.Where(w=>w.Quest!=743).ToArray()};
        Verify(errors,FieldProgress.State(ready,0)==FieldProgress.State(visible,0),
            "zero-progress visibility counted as progress");
        var trail=new FieldPriorities();
        foreach(int seq in new[]{5590,7860,8146,9100})
        {
            trail.Observe(rows[seq].Frame);
            Verify(errors,!trail.Repeating,"a single return is not a loop "+seq);
        }
        var loop=rows[10590].Frame;
        trail.Observe(loop);
        var route=Route(loop);
        var intent=new IntentPlanner(true,false,CombatExperience.Empty());
        var winner=trail.Choose(loop,route.Agenda,new Travel(true),[771],intent,new ExperienceHunt(),true);
        Console.WriteLine($"repeat {loop.Seq} {trail.Repeating} {route.Agenda.Priority}");
        Verify(errors,trail.Repeating && winner.Kind==FieldPriorities.Kind.Reward && winner.Quest==761,
            "third recorded crossing did not release fruitless search");
        var next=rows[11025].Frame;
        trail.Observe(next with {Work=next.Work!.Select(w=>w.Quest==771?w with {Current=1}:w).ToArray()});
        Verify(errors,!trail.Repeating,"real progress did not reset repeat history");
    }

    private static void QuestResume(List<string> errors)
    {
        var rows=Read("20261220-211012",13490,13566,16277,19271,37523);
        Snapshot Frame(int seq)=>rows[seq].Frame with {Last=null};
        var prior=Frame(13490);
        var quest=prior.Work!.Single().Quest;
        var here=Frame(13566);
        var after=Frame(19271);
        var agenda=new QuestAgenda();
        var rules=new QuestEligibility([new(quest,4)],1024,32);
        agenda.Commit(prior,quest,"current");
        foreach(var s in new[]{here,Frame(16277),after})
        {
            agenda.Observe(s,rules);
            Verify(errors,agenda.Primary==quest && !agenda.Cooling(quest,s.Time),"lost counter at "+s.Seq);
        }
        var player=Player(after);
        var next=after;
        var a=Decide(player,next,"after unloading");
        var timer=System.Diagnostics.Stopwatch.StartNew();
        while(timer.Elapsed.TotalSeconds<12 && a.Op==Op.Wait)
        {
            Thread.Sleep(6);
            next=after with {Seq=next.Seq+1,Time=after.Time+timer.Elapsed.TotalSeconds};
            a=player.Step(next);
        }
        Console.WriteLine($"return after sale {a.Op} {a.Quest} {player.Agenda.Primary} {player.Destination?.Job} {a.Reason}");
        Verify(errors,player.Agenda.Primary==quest && a.Op==Op.Walk && player.Destination?.Quest==quest &&
            FieldSafety.Allowed(next,a),"lost quest after selling");
        var market=Frame(37523);
        var choice=new Camp {KeepVisits=true}.Plan(market,new Travel(true),false,true,null,null);
        Verify(errors,choice?.Op!=Op.VisitVendor,"immediate second sale after only one kill");
    }

    private static void VendorTrips(List<string> errors)
    {
        foreach(var row in Read("20261220-211012",20018,20977,22095).Values)
        {
            var s=row.Frame with {Last=null};
            var travel=new Travel(true);
            var camp=new Camp {KeepVisits=true};
            var choice=camp.Plan(s,travel,false,true,null,null);
            Verify(errors,!camp.Committed && travel.Focus?.Job!=Job.Vendor && choice?.Op!=Op.VisitVendor,
                $"unnecessary seller trip with {s.Slots} slots at {s.Seq}");
            var tight=new Camp {KeepVisits=true};
            var route=new Travel(true);
            tight.Plan(s with {Slots=1},route,false,true,null,null);
            Verify(errors,tight.Committed || route.Focus?.Job==Job.Vendor,"failed to clear full bags");
        }
    }

    private static void SoloAndCamp(List<string> errors)
    {
        var path=Path.Combine(Paths.Root,"datasets","agent","field-20261220-202949.jsonl");
        var rows=FieldReview.Lines(path).Where(l=>l.Contains("\"mode\":\"f31\"") &&
                (l.Contains("\"frame\":{\"Seq\":33") || l.Contains("\"frame\":{\"Seq\":34") ||
                 l.Contains("\"frame\":{\"Seq\":459") || l.Contains("\"frame\":{\"Seq\":46") ||
                 l.Contains("\"frame\":{\"Seq\":35513,") || l.Contains("\"frame\":{\"Seq\":41029,")))
            .Select(FieldRow.Read).Where(r=>r.Frame.Seq is >=33352 and <=34311 or 35513 or 41029 or >=45944 and <=46623)
            .ToDictionary(r=>r.Frame.Seq);
        Snapshot At(int n)=>rows[n].Frame with {Last=null};
        // Receipts in each row belong to the previous request. Replay the
        // actual observed history, including the opener, up to the decision.
        foreach(var keys in new[]{new[]{33352,33731,33910,34103,34310},new[]{45944,46372,46622}})
        {
            var d=Player(At(keys[0]));
            foreach(var row in rows.Values.Where(r=>r.Frame.Seq>=keys[0] && r.Frame.Seq<=keys[^1]).OrderBy(r=>r.Frame.Seq))
            {
                var s=row.Frame;
                if(s.Seq==keys[0] || !keys.Contains((int)s.Seq)){d.Step(s);continue;}
                var answer=Decide(d,s,"single");
                var enemy=s.Units.Single(u=>u.Attacker && !u.Dead);
                bool kept=s.AutoAttacking && s.Target==enemy.Id && answer.Op==Op.Wait ||
                    answer.Op is Op.Cast or Op.Melee && answer.Id==enemy.Id;
                Verify(errors,kept && !d.Retiring && FieldSafety.Allowed(s,answer),"wasted solo action at "+s.Seq);
            }
        }
        var baseFight=At(34103);
        foreach(int hp in new[]{50,51})
        {
            var low=baseFight with {Hp=hp,HealthPoints=hp};
            Verify(errors,Player(low).Step(low).Op==Op.Heal,"missed heal at "+hp);
        }
        var finish=At(34311) with {AutoAttacking=false};
        Verify(errors,Player(finish).Step(finish).Op==Op.Melee,"lost autoattack was not restarted");
        SearchDetour(At(35513),errors);
        var village=At(41029);
        var discovery=new Discovery(){OfferAllowed=(_,_)=>true};
        var next=discovery.Choose(village,false,new Travel(true),working:true);
        Verify(errors,next is {Return:true,Live.Entry:2981} && village.CanTurnIn(next.Quest),
            "passed confirmed turn-in at camp");
        var field=Player(village);
        var act=field.Step(village);
        for(int i=1;i<=100 && field.Destination==null && act.Op==Op.Wait;i++)
        {
            Thread.Sleep(5);
            act=field.Step(village with {Seq=village.Seq+i,Time=village.Time+i*.01});
        }
        Console.WriteLine($"camp {village.Seq} {act.Op} {field.Destination?.Job} {field.Destination?.Quest}");
        Verify(errors,field.Destination is {Job:Job.HandIn} stop && village.CanTurnIn(stop.Quest),
            "field agenda left camp before local reward");
    }

    private static void SearchDetour(Snapshot frame,List<string> errors)
    {
        var part=frame.Work!.Single();
        var goal=new Goal(Job.Search,part.Quest,part.Sites.Single(),0,"local-search",5);
        var s=frame with {Moving=false,Motion=null,Last=null};
        Travel Loop(Snapshot sample)
        {
            var t=new Travel(true);
            t.EnterMap(sample.Map);
            t.Arrive(goal);
            for(int i=3;i>=0;i--) t.Reroute(sample with {Time=sample.Time-i},goal);
            return t;
        }
        var travel=Loop(s);
        var step=travel.Go(s,[goal]);
        Console.WriteLine($"detour {s.Seq} {step.Op} {step.Reason} next={step.Point} remaining={travel.Remaining}");
        Verify(errors,travel.Allowed(goal.Key,s.Time) && step.Op==Op.Walk && step.Quest==part.Quest &&
            FieldSafety.Allowed(s,step),"abandoned last local site before alternate approach");
        for(int i=1;i<=4;i++) travel.Reroute(s with {Time=s.Time+i},goal);
        Verify(errors,!travel.Allowed(goal.Key,s.Time+4),"looping on inaccessible site");
        Verify(errors,!Loop(s with {Slots=1}).Allowed(goal.Key,s.Time) &&
            !Loop(s with {Combat=true}).Allowed(goal.Key,s.Time),"unsafe detour");
    }

    private static void GearNearPatrol(Snapshot village,List<string> errors)
    {
        var recorded=Read("20261220-202949",14508)[14508].Frame;
        var hostile=recorded.Units.First(u=>u.Hostile && !u.Dead);
        var other=village with {Units=[..village.Units,hostile with {Id=901,Pos=village.Pos with {X=village.Pos.X+42}}]};
        foreach(var frame in new[]{recorded,other})
        {
            var item=frame.Bag!.Wear!.Item;
            var equip=new ActionPlan(Op.Equip,"upgrade",Item:item);
            Verify(errors,!frame.Calm && !FieldSafety.Allowed(frame,equip),"unsafe equipment fixture");
            var d=Player(frame);
            var auto=new FieldPlayer(planner:d.Step);
            var first=frame with {View=new(10,30,10,0,0,0,0,0,0,false)};
            var a=auto.Step(first);
            Console.WriteLine($"gear #{frame.Seq} item={item} calm={frame.Calm}: {a.Op} {a.Reason}");
            Verify(errors,a.Op is not (Op.Equip or Op.Stop) && FieldSafety.Allowed(first,a),"unsafe upgrade stopped Auto");
            var clear=first with {Seq=first.Seq+1,Time=first.Time+.2,View=first.View! with {Frames=11},
                Units=frame.Units.Where(u=>!u.Hostile).ToArray(),Last=null};
            Verify(errors,auto.Step(clear) is {Op:Op.Equip} swap && swap.Item==item,
                "missed upgrade on safe frame");
            var moving=first with {Moving=true};
            Verify(errors,Player(moving).Step(moving) is not {Op:Op.Halt,Reason:"готовлю смену экипировки"},
                "unsafe item stopped travel");
            var fallback=new FieldPlayer(planner:shot=>shot.Seq==first.Seq?equip:new(Op.Wait,"resumed"));
            Verify(errors,fallback.Step(first).Op!=Op.Stop && fallback.Step(clear).Reason=="resumed",
                "optional equipment veto latched terminal stop");
            var repeated=Player(first);
            repeated.Declined(first,equip);
            repeated.Declined(first with {Time=first.Time+1.1},equip);
            Verify(errors,repeated.Step(clear with {Time=first.Time+1.2}).Op is not (Op.Stop or Op.Equip),
                "repeated veto did not release the route");
            Verify(errors,repeated.Step(clear with {Seq=clear.Seq+1,Time=first.Time+14}).Op==Op.Equip,
                "temporary veto permanently removed the upgrade");
        }
    }

    private static void LocalWork(Dictionary<long,FieldRow> camp,List<string> errors)
    {
        var vendor=camp[352].Frame;
        var visit=Decide(Player(vendor),vendor,"recorded 202445 merchant");
        Verify(errors,vendor.Slots==8 && visit.Op is not (Op.VisitVendor or Op.Stop),"premature junk sale");
        var full=vendor with {Slots=1};
        var unload=Decide(Player(full),full,"modified 352 nearly full");
        Verify(errors,unload.Op==Op.VisitVendor && FieldSafety.Allowed(full,unload),"service before farming");
        var original=camp[682].Frame;
        var first=Decide(Player(original),original,"recorded 202445 transition");
        Verify(errors,first.Op==Op.Equip && FieldSafety.Allowed(original,first),"available upgrade");
        // Holding a route in isolation is independent of confirming a gear change.
        var route=original with {Bag=original.Bag! with {Wear=null}};
        var d=Player(route);
        var a=Decide(d,route,"modified 682 without upgrade");
        var frame=route;
        var timer=System.Diagnostics.Stopwatch.StartNew();
        // Only the sequence and elapsed time are advanced while area data load.
        SpinWait.SpinUntil(()=>
        {
            if(a.Op is not (Op.Wait or Op.Halt)) return true;
            frame=route with {Seq=frame.Seq+1,Time=route.Time+timer.Elapsed.TotalSeconds};
            a=d.Step(frame);
            return false;
        },TimeSpan.FromSeconds(4));
        Console.WriteLine($"Modified 682 route {a.Op} #{a.Quest} · {a.Reason}");
        Verify(errors,a is {Op:Op.Walk,Quest:763} && FieldSafety.Allowed(frame,a),"starter transition");
    }

    private static void Delivery(Snapshot observed,List<string> errors)
    {
        var s=observed with {Last=null,Level=6,Moving=false,Motion=null};
        var prey=s.Units.Single(u=>u.Sight && u.Free && !u.Dead && s.Wants(748,u.Entry));
        var d=Player(s);
        d.Agenda.BeginReturn(s,749);
        var keep=Decide(d,s,"modified 45011 returning 749");
        Verify(errors,d.Agenda.ReturningForReward && d.Agenda.Primary==749 &&
            keep.Op is not (Op.Cast or Op.Stop) && keep.Id!=prey.Id,"yellow diversion from delivery");
        var gather=Player(s);
        gather.Agenda.Commit(s,771,"collection");
        var shot=Decide(gather,s,"modified 45011 collecting 771");
        Verify(errors,gather.Agenda.Primary==771 && shot is {Op:Op.Cast,Quest:748} &&
            shot.Id==prey.Id && FieldSafety.Allowed(s,shot),"collection lost while passing safe yellow");
    }

    private static void Original(Snapshot s,Answer before,Actor bird,List<string> errors)
    {
        var d=Player(s);
        d.Agenda.Commit(s,before.Agenda!.Quest,"recorded route");
        var next=Decide(d,s,"recorded 062542");
        Verify(errors,s.CanEngage(bird) && s.CanPosition(bird),"5 vs 7 physically in range");
        var memory=CombatExperience.Load(history:Path.Combine(Paths.Root,"agent","DecisionTests","solo-prior.json"));
        var cost=BattleForecast.Estimate(s,bird,memory);
        Verify(errors,BattleForecast.Refuse(s,bird,cost)!=null &&
            !FieldSafety.Opening(s,before.Action with {Forecast=cost with {Exit=before.Action.Forecast!.Exit}}),
            "lost high-loss veto for the historical bird");
        Verify(errors,next.Op!=Op.Stop && next.Id!=bird.Id,"reopened fatal contact");
        Verify(errors,!d.Agenda.Cooling(748,s.Time) && !d.Agenda.Cooling(761,s.Time) &&
            d.Agenda.WaitingForLevel(743) && d.Agenda.Primary==before.Agenda.Quest &&
            !d.Agenda.Cooling(767,s.Time) && s.CanTurnIn(767),"delivery treated as combat work");
    }

    private static void Defense(Snapshot s,Actor bird,List<string> errors)
    {
        var a=Decide(Player(s),s,"recorded 062542 forced contact");
        Verify(errors,s.Units.Any(x=>x.Id==bird.Id && x.Attacker) && !s.Casting &&
            a.Op is Op.Cast or Op.Stomp or Op.Melee or Op.Escape or Op.Heal or Op.Kite &&
            FieldSafety.Allowed(s,a),"defense against actual higher-level attacker");
    }

    private static void Menus(Dictionary<long,FieldRow> rows,List<string> errors)
    {
        // Reconstruct dialog ownership from the corresponding interactions.
        foreach(var (start,seq,op,id) in new[]{(597,619,Op.Claim,757),(629,638,Op.Accept,763)})
        {
            var d=Player(rows[start].Frame);
            foreach(var s in rows.Values.Select(r=>r.Frame).Where(s=>s.Seq>=start && s.Seq<=seq).OrderBy(s=>s.Seq))
            {
                var a=Decide(d,s,"recorded 202445");
                if(s.Seq==start) Verify(errors,a.Op==Op.Interact && a.Quest==id,"open menu "+id);
                if(s.Seq==seq) Verify(errors,a.Op==op && a.Quest==id && FieldSafety.Allowed(s,a),"live menu "+op);
            }
        }
    }

    private static Snapshot Single(Snapshot s,Actor bird,int level,int enemyLevel)
    {
        return s with {Level=level,Last=null,ForecastPositions=null,Radar=null,Target=0,
            Units=[bird with {Level=enemyLevel,Health=102}],
            // Test the green opening rule separately from earned counters.
            Work=s.Work!.Where(p=>p.Quest==761).Select(p=>p with {Current=0}).ToArray(),Journal=[new(761,Stage.Active)],
            Objectives=s.Objectives?.Where(o=>o.Id==761).ToArray()};
    }

    private static void Passing(Snapshot s,Actor bird,List<string> errors)
    {
        var yellow=Single(s,bird,5,5);
        var d=Player(yellow);
        var shot=Decide(d,yellow,"modified 6424 equal single");
        Verify(errors,shot is {Op:Op.Cast,Quest:761,ExperiencePull:false} && shot.Id==bird.Id &&
            d.Agenda.Cooling(761,yellow.Time) && FieldSafety.Allowed(yellow,shot),
            "lost safe yellow objective");
        var harder=Single(s,bird,5,7);
        var plus=Decide(Player(harder),harder,"modified 6424 solo +2 with reserves");
        Verify(errors,plus is {Op:Op.Cast,Quest:761} && plus.Id==bird.Id && FieldSafety.Allowed(harder,plus),
            "no +2 quest opening with full reserve");
        var add=harder.Units[0] with {Id=123,Hostile=true};
        Verify(errors,!FieldSafety.Allowed(harder with {Units=[harder.Units[0],add]},plus) &&
            !FieldSafety.Allowed(harder with {Units=[harder.Units[0] with {Level=8}]},plus),"late helper or +3");
        var next=yellow with {Seq=yellow.Seq+1,Time=yellow.Time+.05};
        var dispatch=new Answer(yellow.Seq,shot,1,yellow.View);
        Verify(errors,ExecutionLane.Current(yellow,next,dispatch) &&
            !ExecutionLane.Current(yellow,next with {Units=harder.Units},dispatch),"fresh dispatch admission");
        var elite=yellow with {Units=[yellow.Units[0] with {Elite=true}]};
        Verify(errors,!FieldSafety.Allowed(elite,shot),"stale elite");
        var full=yellow with {Slots=0};
        Verify(errors,Decide(Player(full),full,"modified 6424 full bags").Op!=Op.Cast &&
            !FieldSafety.Allowed(full,shot),"full bags combat");
        var green=Single(s,bird,9,10);
        var greenShot=Decide(Player(green),green,"modified 6424 green task, solo +1");
        Verify(errors,greenShot is {Op:Op.Cast,Quest:761} && greenShot.Id==bird.Id &&
            FieldSafety.Allowed(green,greenShot),"missed higher-level solo green objective");
        var ordinary=harder with {Units=[harder.Units[0] with {Entry=2958,Hostile=false,Experience=true}]};
        var farm=Decide(Player(ordinary),ordinary,"modified 6424 non-quest solo +2");
        Verify(errors,farm is {Op:Op.Cast,Quest:0,ExperiencePull:true} && farm.Id==bird.Id &&
            FieldSafety.Allowed(ordinary,farm),"farm without a green task");
        var grey=ordinary with {Level=8,Units=[ordinary.Units[0] with {Level=Snapshot.GrayLevel(8)}]};
        Verify(errors,!FieldSafety.Allowed(grey,farm) &&
            Decide(Player(grey),grey,"modified 6424 grey non-quest prey").Id!=bird.Id,"grey prey");
    }

    private static void Levels(Snapshot s,Actor bird,List<string> errors)
    {
        var four=Single(s,bird,4,6);
        var five=four with {Level=5,Seq=four.Seq+1,Time=four.Time+.5};
        var player=Player(four);
        var starter=Decide(player,four,"modified 6424 before fifth");
        var after=Decide(player,five,"modified 6424 after fifth");
        Verify(errors,starter.Op==Op.Cast && FieldSafety.Allowed(four,starter) &&
            FieldSafety.Allowed(five,starter) && after.Op!=Op.Stop && player.Agenda.WaitingForLevel(761),
            "4 to 5 must retain legal contact while delaying dedicated route");

        var eight=Single(s,bird,8,7) with {Units=[]};
        var travel=new Director(false,offline:true,rite:true,autonomous:true,experience:CombatExperience.Empty()){FieldQuests=true};
        var route=Decide(travel,eight,"modified 6424 search without local prey");
        Verify(errors,route is {Op:Op.Walk,Quest:0,Id:0} && travel.Destination?.Key.StartsWith("xp-area/")==true &&
            FieldSafety.Allowed(eight,route),"no district route from actual field planner");
        var d=Player(eight);
        var wait=Decide(d,eight,"modified 6424 below quest +3");
        Verify(errors,d.Agenda.Primary!=761 && d.Agenda.Cooling(761,eight.Time) &&
            d.Agenda.CanFightHere(761,eight.Time) &&
            d.Agenda.Describe(eight,wait).Deferred.Any(x=>x.Quest==761 && x.Reason.Contains('9')),
            "wrong quest level boundary at 8");
        var nine=eight with {Level=9,Seq=eight.Seq+1,Time=eight.Time+1};
        var first=Decide(d,nine,"modified 6424 at quest +3");
        Verify(errors,!d.Agenda.Cooling(761,nine.Time) && first.Op!=Op.Stop,"quest not released at 9");
        var timer=System.Diagnostics.Stopwatch.StartNew();
        var next=nine;
        bool active=SpinWait.SpinUntil(()=>
        {
            if(d.Agenda.Primary==761) return true;
            next=nine with {Seq=next.Seq+1,Time=nine.Time+timer.Elapsed.TotalSeconds};
            d.Step(next);
            return d.Agenda.Primary==761;
        },TimeSpan.FromSeconds(3));
        Verify(errors,active,"green route not selected at 9");
        if(active) Decide(d,next with {Seq=next.Seq+1,Time=next.Time+.1},"modified 6424 green route");
    }
}
