internal static class AutoLoot
{
    static void Check(bool ok,string why) { if(!ok) throw new InvalidDataException(why); }
    static readonly Point origin=new(-2237.86f,-14.01f,12.37f);
    static Snapshot Scene(float range)
    {
        var map=new Terrain(Paths.Maps,origin,origin,1);
        var p=map.Ground(origin);
        var body=map.Ground(p with {X=p.X-range*.87f,Y=p.Y+range*.50f});
        return new(1,1,p,Stage.Active,Stage.Absent,
            [new(11,2956,body,5,Free:false,Dead:true,OwnLoot:true),
             new(22,2958,p,5,Free:false,Dead:true,OwnLoot:true,Reach:true)],
            new(),Slots:2,Level:5,Vitals:new(250,250,[new(5176,5177,15,1500,30),new(5185,5185,20,1500,40)],
            false,false,false,0,false,MaxHealth:200),Journal:[new(748,Stage.Active)],Sources:[],Resources:[],Completed:[],
            Camp:new([],[],30,[]),Work:[new(748,4759,1,4,[2956],[],[body])]);
    }
    static void Return(float range)
    {
        var s=Scene(range);
        var d=new Director(false,offline:true,rite:true,autonomous:true,experience:CombatExperience.Empty()){FieldQuests=true};
        d.Agenda.Commit(s,748,"исходная цель");
        Check(SpinWait.SpinUntil(()=>{d.Warm(s);return d.Ground(s)!=null;},TimeSpan.FromSeconds(8)),"terrain");
        int opened=0,taken=0; float walked=0;
        for(int i=0;i<100;i++)
        {
            var a=d.Step(s);
            if(i<3 || a.Op!=Op.Walk && a.Op!=Op.Wait) Console.WriteLine($"{range} t={s.Time:F1} {a.Op} {a.Id} {a.Reason} A={d.Agenda.Primary}");
            if(taken==2 && a.Quest==748 && a.Op is Op.Cast or Op.Walk)
            {
                Check(opened==2 && walked>range-5 && s.Work![0].Current==2 && d.Agenda.Primary==748,"return proof");
                Console.WriteLine($"resumed after {walked:F1} yd, {s.Time-1:F1}s, +1 work +2 coins");return;
            }
            var t=s with {Seq=s.Seq+1,Time=s.Time+.3,Last=null};
            string effect="idle";
            if(a.Op==Op.Walk && a.Point is {} p)
            {
                Check(taken==1 && d.Destination is {Job:Job.Loot,Id:11},"abandoned original body");
                var pos=s.Pos.Toward(p,Math.Min(2,s.Pos.Distance(p)));
                walked+=pos.Distance(s.Pos);
                t=t with {Pos=pos,Units=s.Units.Select(u=>u with {Reach=pos.Distance(u.Pos)<=3.5}).ToArray()};
                effect="walk";
            }
            else if(a.Op==Op.Interact)
            {
                Check(FieldSafety.Allowed(s,a) && a.Id==(opened==0?22UL:11UL),"ownership");
                opened++; t=t with {Ui=new(Pane.Loot,LootId:a.Id)};effect="interact";
            }
            else if(a.Op==Op.TakeLoot)
            {
                Check(FieldSafety.Allowed(s,a) && a.Id==s.Ui.LootId,"take");
                taken++; effect="loot";
                t=t with {Ui=new(),Camp=s.Camp! with {Coins=s.Camp.Coins+1},Units=s.Units.Where(u=>u.Id!=a.Id).ToArray()};
                if(taken==2) t=t with {Work=[s.Work![0] with {Current=2}],Units=[new(33,2956,s.Pos with {X=s.Pos.X+16},4,Health:55)]};
            }
            else Check(a.Op==Op.Wait,"unexpected "+a);
            s=t with {Last=new(s.Seq,a,effect,s.Time)};
        }
        throw new InvalidDataException($"no return range={range}, taken={taken} walked={walked}");
    }
    static void Readbacks(Snapshot s)
    {
        var u=s.Units[1];
        var open=new ActionPlan(Op.Interact,"own",Id:u.Id);
        var after=s with {Seq=2,Time=1.2,Units=[]};
        var window=after with {Units=[u],Ui=new(Pane.Loot,LootId:u.Id)};
        var take=new ActionPlan(Op.TakeLoot,"take",Id:u.Id);
        var ledger=new EffectLedger();
        Check(ExecutionLane.Current(s,s with {Seq=2,Time=1.1},new(1,open,0)) &&
            !ExecutionLane.Current(s,after,new(1,open,0)) &&
            !ExecutionLane.Current(window,window with {Seq=3,Time=1.3,Units=[]},new(2,take,0)),
            "recheck ownership on dispatch");
        ledger.Start(new(1,open,"interact",1),s);
        Check(!ledger.Observe(after).Any(),"disappearance is not a receipt");
        Check(ledger.Observe(after with {Seq=3,Time=1.4,BagUnits=6}).Count()==0,"missing baseline");
        var coins=after with {Seq=4,Time=1.5,Camp=s.Camp! with {Coins=31}};
        Check(ledger.Observe(coins).Single().Evidence=="loot_received","delayed autoloot");
        ledger=new();
        ledger.Start(new(1,open,"interact",1),s);
        Check(ledger.Observe(window).Single().Result=="opened","window");
        ledger.Start(new(2,take,"loot",1.2),window);
        Check(ledger.Observe(coins with {Ui=window.Ui,Units=[u]}).Single().Result=="partial","partial");
        var stack=window with {BagUnits=10};
        ledger=new();
        ledger.Start(new(2,take,"loot",1.2),stack);
        Check(ledger.Observe(after with {Seq=3,Time=1.5,BagUnits=11}).Single().Result=="confirmed","stack");
        ledger=new();
        ledger.Start(new(2,take,"loot",1.2),stack);
        Check(ledger.Observe(after with {Seq=3,Time=5}).Single().Result=="unknown","timeout");
        ledger=new();
        ledger.Start(new(1,open,"interact",1),s);
        ledger.Start(new(2,open with {Id=s.Units[0].Id},"interact",1.1),s with {Seq=2,Time=1.1});
        var overlap=ledger.Observe(coins).ToArray();
        Check(overlap.Length==2 && overlap.All(x=>x.Result=="unknown"),"ambiguous coin");
        ledger=new();
        ledger.Start(new(1,open,"interact",1),s);
        ledger.Start(new(2,new(Op.Claim,"reward"),"claim",1.1),s with {Seq=2,Time=1.1});
        Check(ledger.Observe(coins).Single(x=>x.Seq==1).Result=="unknown","reward confused with loot");
        ledger.End("test").ToArray();
        ledger=new();
        ledger.Start(new(2,take,"loot",1.2),window);
        Check(!ledger.Observe(after with {Time=1.5,Seq=3,Units=[u with {OwnLoot=false}]}).Any(),"lost right is not empty");
        Check(ledger.Observe(after with {Time=4.3,Seq=4,Units=[u with {OwnLoot=false,Exhausted=true}]}).Single().Evidence=="loot_empty","verified empty");
    }
    static void Lives(Snapshot s)
    {
        var memory=new FieldEpisodes();
        var body=s.Units[0];
        memory.Observe(s,748);
        var original=memory.Find(body.Id)!;
        memory.Observe(s with {Seq=2,Time=2,Units=[]},748);
        Check(original.Active(2) && original.Seen==1,"gap erased right");
        var foreign=body with {OwnLoot=false,Reach=true,Pos=s.Pos};
        var lost=s with {Seq=3,Time=3,Units=[foreign]};
        memory.Observe(lost,748);
        Check(original.Closed && original.State=="right-lost" &&
            !FieldSafety.Allowed(lost,new(Op.Interact,"",Id:body.Id)),"foreign");
        memory.Observe(s with {Seq=4,Time=4,Units=[foreign with {Dead=false}]},748);
        memory.Observe(s with {Seq=5,Time=5},748);
        Check(memory.Find(body.Id)!.Life!=original.Life,"respawn");
        memory.Observe(s with {Seq=6,Time=111},748);
        Check(memory.Find(body.Id)!.State=="expired","perpetual lease");
        memory.Observe(s with {Seq=7,Time=112,Map=0,Units=[]},748);
        Check(!memory.Bodies.Any(),"map");
        var full=s with {Slots=0};
        Check(!full.LootCapacity(body) && (full with {OpenStacks=[4759]}).LootCapacity(body) &&
            !(full with {OpenStacks=[4759]}).LootCapacity(s.Units[1]) &&
            (full with {Slots=1}).LootCapacity(body),"capacity/stack");
        var near=body with {Pos=s.Pos,Reach=true};
        var attack=s with {Combat=true,Units=[near,new(99,101,s.Pos,Attacker:true,Health:22)]};
        Check(!FieldSafety.Allowed(attack,new(Op.Interact,"own",Id:near.Id)),"defense");
        var patrol=new Actor(90,95,s.Pos.Toward(body.Pos,25),Hostile:true,Elite:true,Aggro:17);
        Check(LootRoute.Approach(s with {Units=[body,patrol]},body)==null &&
            LootRoute.Approach(s with {Units=[body]},body)!=null,"closed/released corridor");
        var edge=body with {Pos=s.Pos with {X=s.Pos.X+32}};
        var screen=patrol with {Pos=s.Pos with {X=s.Pos.X+56}};
        var angle=s with {Units=[edge,screen]};
        Check(Passage.Unsafe(angle,edge.Pos) && LootRoute.Approach(angle,edge) is Point safe &&
            safe.Distance(edge.Pos)<3.5 && !Passage.Unsafe(angle,safe),"edge");
    }
    static void GrayGuard(Snapshot basis)
    {
        var body=basis.Units[0];
        var mob=new Actor(301,2958,basis.Pos.Toward(body.Pos,26),4,Hostile:true,Aggro:14,Health:52){Blocker=true};
        var s=basis with {Units=[body,mob],Level=10};
        var director=new Director(false,offline:true,rite:true,autonomous:true,experience:CombatExperience.Empty()){FieldQuests=true};
        director.Agenda.Commit(s,748,"route");
        Check(SpinWait.SpinUntil(()=>{director.Warm(s);return director.Ground(s)!=null;},TimeSpan.FromSeconds(8)),"guard terrain");
        var shot=director.Step(s);
        Check(!s.ExperienceTarget(mob) && mob.Level<=Snapshot.GrayLevel(s.Level) &&
            shot.Op==Op.Cast && !shot.ExperiencePull && shot.Id==mob.Id && shot.LootGuard==body.Id &&
            FieldSafety.Allowed(s,shot),"gray guard "+shot.Reason);
        Check(!FieldSafety.Allowed(s with {Slots=1},shot) && !FieldSafety.Allowed(s with {Units=[mob]},shot) &&
            !FieldSafety.Allowed(s with {Units=[body,mob with {Free=false}]},shot) &&
            !FieldSafety.Allowed(s with {Units=[body,mob with {Sight=false}]},shot),"gray permission");
        var near=body with {Pos=s.Pos,Reach=true};
        var pinch=s with {Seq=2,Time=2,Units=[near],Slots=1,Last=new(1,shot,"stale",1.1)};
        Check(director.Step(pinch) is {Op:Op.Interact,Id:11},"last slot pickup");
        var defense=pinch with {Seq=3,Time=2.2,Combat=true,Units=[near,mob with {Attacker=true}]};
        Check(director.Step(defense).Op is not (Op.Interact or Op.TakeLoot or Op.Walk),"defense preemption");
    }
    static void Progress(Snapshot s)
    {
        var meter=new FieldProgress{Primary=748,RequireObjective=true};
        var goal=new Goal(Job.Search,748,s.Pos,0,"local",3);
        FieldReview.Signal? signal=null;
        for(int i=0;i<=85 && signal==null;i++)
        {
            var frame=s with {Time=1+i,Seq=1+i,Units=[],Combat=i is >=25 and <35,
                Work=[s.Work![0],new(761,0,i/15,10,[2969],[],[])]};
            signal=meter.Measure(frame,goal,null,0);
        }
        Check(signal is {Time:>=75 and <80,Elapsed:>=65 and <68},"A search vs B and combat");
    }
    internal static void Run()
    {
        Pilot.UseLocalIndex();
        HaltAttributionRegression.Run();
        Return(46); Return(38.7f);
        var s=Scene(46);Lives(s);Progress(s);Readbacks(s);GrayGuard(s);
        Console.WriteLine("PASS lives, capacity, patrol, defense, progress, effects");
    }
}
