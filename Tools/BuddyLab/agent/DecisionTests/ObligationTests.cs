internal static class ObligationTests
{
    private static readonly Point Origin=Pilot.Origin;
    private static readonly Actor Body=new(31,2956,Origin,6,Reach:true,Dead:true,OwnLoot:true,Free:false);
    private static Snapshot Frame(int i,params Actor[] bodies)=>new(i,i,Origin,Stage.Active,Stage.Absent,bodies,new(),
        Level:7,Journal:[new(748,Stage.Active)],Sources:[],Completed:[],Resources:[],Slots:3,
        Vitals:new(135,135,[new(5176,5177,10,1500,30)],false,false,false,0,false,MaxHealth:165),
        Camp:new([],[],50,[]),Work:[new(748,4759,1,4,[2956],[],[Origin])])
        {ItemCounts=new(){{4759,1}},InventoryTracked=true};
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException(why);
    }
    private static ActionPlan Interact(Snapshot f,FieldEpisodes m,ulong id=31)
    {
        m.Observe(f,748);
        return m.Describe(f,new(Op.Interact,"open",748,id));
    }
    private static void Access()
    {
        var m=new FieldEpisodes();
        var f=Frame(1,Body);
        var a=Interact(f,m);
        var x=Frame(2,Body) with {Last=new(1,a,"interact",1.1),ItemCounts=new(){{4759,2}}};
        m.Observe(x,748);
        var b=m.Find(31)!;
        Check(b.State=="loot_partial" && !b.Closed,"partial owner");
        m.Note(b,"corridor",4);
        m.Note(b,"reachable");
        Check(b.State=="loot_partial","a route change erased a partial receipt");
        m.Observe(x,748);
        Check(b.Attempts==1,"duplicate readback");
        var end=x with {Seq=4,Time=4.4,Last=null,Units=[]};
        m.Observe(end,748);
        Check(b.Closed && b.State=="loot_received","missed delayed closure after a frame gap");
        m.Observe(end with {Seq=5,Time=4.8,Units=[Body],Last=x.Last},748);
        Check(b.Closed && b.Attempts==1,"duplicate proposal reused old transfer");
    }
    private static void Capacity()
    {
        var m=new FieldEpisodes();
        var batch=Enumerable.Range(1,33).Select(i=>Body with {Id=(ulong)i}).ToArray();
        var f=Frame(1,batch);
        m.Observe(f,748);
        var note=m.Describe(f,new(Op.Wait,"observe"));
        var retained=m.Bodies.Select(b=>b.Life).ToArray();
        Check(m.Bodies.Count()==32 && note.Episode?.Contains("capacity")==true &&
            note.TaskEvents?.Count(t=>t.Kind=="loot" && t.Reason=="capacity" && t.Life>0)==1,
            "33rd body exceeded the cap or its exclusion was not reported");
        m.Observe(f with {Seq=2,Time=1.1,Units=batch.Reverse().ToArray()},748);
        Check(m.Bodies.Count()==32 && retained.Order().SequenceEqual(m.Bodies.Select(b=>b.Life).Order()),
            "rescanning evicted acknowledged bodies");
    }
    private static void Foreign()
    {
        var f=Frame(1,Body);
        var a=new ActionPlan(Op.Interact,"open",748,31);
        var pane=new Dialog(Pane.Loot,LootId:31){LootItems=[4759]};
        var take=new ActionPlan(Op.TakeLoot,"take",748,31);
        var open=f with {Ui=pane};
        var fresh=open with {Seq=2,Time=1.1};
        var other=Body with {OwnLoot=false};
        Check(FieldSafety.Allowed(f,a) && FieldSafety.Allowed(open,take),"local pickup rejected");
        Check(!FieldSafety.Allowed(open with {Units=[other]},take),"window alone authorized another player's body");
        Check(!FieldSafety.Allowed(f with {Units=[other]},a),"foreign interaction");
        Check(!ExecutionLane.Current(open,fresh with {Slots=0},new(1,take,0)),"lost slot ignored before send");
        Check(ExecutionLane.Current(open,fresh with {Slots=0,OpenStacks=[4759]},new(1,take,0)),
            "room in the right stack ignored");
        var guard=new Actor(32,17,Origin with {X=Origin.X+45},8,Hostile:true,Aggro:16);
        var patrol=f with {Seq=2,Time=1.1,Units=[Body,guard],ForecastPositions=new Dictionary<ulong,Point>{{32,Origin}}};
        Check(!FieldSafety.Allowed(patrol,a) && !ExecutionLane.Current(f,patrol,new(1,a,0)),
            "predicted patrol ignored at interaction");
        var shifted=Body with {Pos=Origin with {X=Origin.X+3}};
        Check(!ExecutionLane.Current(open,fresh with {Units=[shifted]},new(1,take,0)),"body moved before dispatch");
        Check(!ExecutionLane.Current(open,fresh with {Units=[Body with {Dead=false}]},new(1,take,0)) &&
            !ExecutionLane.Current(open,fresh with {Units=[other]},new(1,take,0)),"live or foreign body");
    }
    private static void Dispatch()
    {
        var m=new FieldEpisodes();
        var f=Frame(1,Body);
        var open=Interact(f,m);
        var fresh=f with {Seq=2,Time=1.1};
        var pane=new Dialog(Pane.Loot,LootId:31){LootItems=[4759]};
        var take=new ActionPlan(Op.TakeLoot,"take",748,31){Identity=open.Identity};
        Actor foreign=Body with {OwnLoot=false};
        int ok=AutoTargets.Calls(f,fresh,open)+AutoTargets.Calls(f with {Ui=pane},
            fresh with {Ui=pane,Slots=0,OpenStacks=[4759]},take);
        int denied=0;
        foreach(var (action,ui) in new[]{(open,f.Ui),(take,pane)})
        {
            var before=f with {Ui=ui};
            var live=fresh with {Ui=ui};
            foreach(var change in new[]{live with {Units=[foreign]}, live with {Units=[]},live with {Slots=0},
                live with {LinkRecovering=true},live with {Units=[Body with {Reach=false}]}})
                denied+=AutoTargets.Calls(before,change,action);
            denied+=AutoTargets.Calls(before with {Units=[foreign]},live,action);
            denied+=AutoTargets.Calls(before with {Units=[]},live,action);
        }
        Console.WriteLine($"adapter positive={ok}/2 denied-actually-sent={denied}/14");
        Check(ok==2 && denied==0,"ownership or position not checked in both snapshots");
    }
    private static void Ambiguous()
    {
        var m=new FieldEpisodes();
        var other=Body with {Id=32};
        var f=Frame(1,Body,other);
        var open=Interact(f,m);
        var step=Frame(2,Body,other) with {Last=new(1,open,"interact",1.1)};
        var next=Interact(step,m,32);
        m.Observe(Frame(3) with {Camp=f.Camp! with {Coins=52},Last=new(2,next,"interact",2.1)},748);
        Check(!m.Bodies.Any(b=>b.State=="loot_received") && m.Bodies.Count(b=>b.State=="unknown-overlap")==2,
            "one money delta attributed twice");
        var solo=new FieldEpisodes();
        var sent=Interact(f,solo);
        var paid=Frame(2,other) with {Camp=f.Camp! with {Coins=52},Last=new(1,sent,"interact",1.1)};
        solo.Observe(paid,748);
        solo.Observe(paid,748);
        Check(solo.Bodies.Count(b=>b.State=="loot_received")==1 && solo.Find(31)!.Attempts==1 &&
            !solo.Find(32)!.Closed,"auto-loot reward or duplicate count");
    }
    private static void Life()
    {
        var m=new FieldEpisodes();
        var f=Frame(1,Body);
        var open=Interact(f,m);
        var first=m.Find(31)!;
        m.Observe(Frame(2) with {Last=new(1,open,"interact",1.1)},748);
        Check(first.Active(2),"short observation gap lost its owner");
        m.Observe(Frame(3,Body with {Dead=false,OwnLoot=false,Health=100}),748);
        var next=Interact(Frame(4,Body),m);
        Check(first.Closed && first.State=="respawn" && next.Identity!.Life!=open.Identity!.Life,"reused life");
        m.Observe(Frame(5) with {Last=new(1,open,"interact",1.1),Camp=f.Camp! with {Coins=70}},748);
        Check(!m.Find(31)!.Closed && m.Find(31)!.Attempts==0,"old receipt applied to a later life");
        m.Observe(Frame(6,Body with {OwnLoot=false}),748);
        Check(m.Find(31)!.State=="right-lost","right loss called a pickup");
    }
    private static void Hierarchy()=>CheckGraph(false);
    private static void GuardRespawn()=>CheckGraph(true);
    private static void CheckGraph(bool respawn)
    {
        var m=new FieldEpisodes();
        var guard=new Actor(32,2958,Origin with {X=Origin.X+21},6,Health:70,Experience:true);
        var source=Body with {Pos=Origin with {X=Origin.X+49},Reach=false};
        var f=Frame(1,source,guard);
        if(respawn) m.Observe(Frame(0,guard with {Dead=true,OwnLoot=true,Health=0}),0);
        m.Observe(f,748);
        var b=m.Find(source.Id)!;
        m.Note(b,"corridor",3);
        m.Begin(f,748,guard,0,"clear",b);
        var shot=m.Describe(f,new ActionPlan(Op.Cast,"clear",Id:guard.Id,Spell:5176){LootGuard=b.Unit.Id});
        var root=shot.TaskEvents!.Single(t=>t.Kind=="objective");
        var clear=shot.TaskEvents!.Single(t=>t.Kind=="clear");
        Check(root.Node==b.Source && clear.Parent==b.Node && clear.Node!=b.Node && b.Revision==root.Revision,
            "missing parent from blocked body to clearing");
        Check(shot.Identity?.Life!=null && shot.Identity.Life!=b.Life && shot.Identity.GuardLife==b.Life &&
            shot.Identity.Episode==clear.Node,
            "guard was assigned the life of the blocked body");
        var hit=Frame(2,source,guard with {Attacker=true}) with {Combat=true,Last=new(1,shot,"cast",1.1)};
        var worker=CommandMatch.ForWorker(hit);
        Check(worker.Last?.Command is {TaskEvents:null,LifeEvents:null,Progress:null} lean &&
            CommandMatch.Same(lean,shot) && shot.TaskEvents!=null,"echoed full event or lost command identity");
        m.Observe(worker,748);
        var defend=m.Describe(hit,new(Op.Melee,"protect",Id:guard.Id));
        Check(defend.TaskEvents!.Any(t=>t.Kind=="defense" && t.Parent==clear.Node && t.Priority>clear.Priority)
            && defend.LifeEvents!.Any(t=>t.State=="contact" && t.Life==shot.Identity!.Life && t.Attempt=="1"),
            "defensive interrupt lost the shot");
        var dead=Frame(3,source,guard with {Dead=true,OwnLoot=true,Health=0});
        m.Observe(dead,748);
        var c=m.Find(32)!;
        Check(c.FromClear && c.Source==clear.Node && c.Life==shot.Identity!.Life && !b.Closed,
            "second body not attached to the correct fight");
        var plan=m.Describe(dead,new(Op.Wait,"inspect"));
        Check(plan.TaskEvents!.Any(t=>t.Kind=="defense" && t.State=="released") &&
            plan.TaskEvents!.Any(t=>t.Node==c.Node && t.Parent==clear.Node),"missing return trigger");
        var done=Frame(4) with {Journal=[new(748,Stage.Ready)],Work=[]};
        m.Observe(done,748);
        var result=m.Describe(done,new(Op.Wait,"turn-in",748));
        Check(result.TaskEvents!.Any(t=>t.Node==root.Node && t.State=="advanced"),"parallel completion lost");
        var away=done with {Seq=5,Time=5,Map=0};
        m.Observe(away,748);
        var moved=m.Describe(away,new(Op.Wait,"map"));
        Check(moved.TaskEvents!.Count(t=>t.Kind=="loot" && t.Reason=="map-change")==2 && !m.Bodies.Any(),
            "silent removal on map change");
        Console.WriteLine($"graph root={root.Node} body={b.Node} clear={clear.Node} guard-body={c.Node} "+
            $"lives={b.Life}/{c.Life}, explicit map exits=2");
    }
    private static void MissedSpawn()
    {
        var m=new FieldEpisodes();
        var f=Frame(1,Body);
        var open=Interact(f,m);
        var same=f with {Time=127,Seq=2};
        m.Observe(same,748);
        Check(m.Find(31)!.State=="expired","same body renewed by time");
        var pos=f.Pos with {X=f.Pos.X+12};
        var later=f with {Time=500,Seq=3,Pos=pos,Units=[Body with {Pos=pos}]};
        var fresh=Interact(later,m);
        Check(fresh.Identity!.Life!=open.Identity!.Life && m.Find(31) is {Closed:false,Attempts:0} &&
              fresh.LifeEvents!.Any(l=>l.State=="right" && !l.Contact),
            "displaced fresh right inherited old time or invented a kill");
    }
    private static void DistantObservation()
    {
        var m=new FieldEpisodes();
        var f=Frame(1,Body);
        var old=Interact(f,m);
        var pos=f.Pos with {X=f.Pos.X+12};
        var distant=f with {Time=500,Seq=2,Units=[Body with {Reach=false,Pos=pos}]};
        m.Observe(distant,748);
        var next=distant with {Time=501,Seq=3,Pos=pos,Units=[Body with {Pos=pos}]};
        var a=Interact(next,m);
        Check(!FieldSafety.Allowed(distant,a) && FieldSafety.Allowed(next,a) &&
            m.Find(Body.Id) is {Closed:false,Attempts:0} b && b.Life!=old.Identity?.Life &&
            b.Life==a.Identity?.Life,"distant sighting erased the new right before approach");
    }
    private static void Retry()
    {
        var m=new FieldEpisodes();
        var ledger=new EffectLedger();
        var f=Frame(1,Body);
        var a=Interact(f,m);
        var opening=new Receipt(1,a,"interact",1.1);
        var early=Frame(2,Body) with {Last=opening};
        m.Observe(early,748);ledger.Start(opening,f);ledger.Observe(early).ToArray();
        var late=Frame(3,Body) with {Time=6.9};
        var retry=Interact(late,m);
        ledger.Observe(late).ToArray();
        var r=new Receipt(3,retry,"interact",6.95);
        var paid=Frame(4) with {Time=7.2,Last=r,Camp=f.Camp! with {Coins=52}};
        ledger.Start(r,late);
        var count=ledger.Observe(paid).Count(x=>x.Result=="confirmed");
        m.Observe(paid,748);
        var b=m.Find(31)!;
        Console.WriteLine($"same-life retry attempts={b.Attempts} state={b.State} confirmed={count}");
        Check(r.Command.Identity?.Life==a.Identity?.Life && count==1 &&
            b is {Closed:true,Attempts:2,State:"loot_received"},"retry borrowed first timeout");
    }
    private static void FinishPartial()
    {
        var m=new FieldEpisodes();
        var ledger=new EffectLedger();
        var f=Frame(1,Body);
        var a=Interact(f,m);
        var opening=new Receipt(1,a,"interact",1.1);
        var pane=new Dialog(Pane.Loot,LootId:31){LootItems=[4759]};
        var early=Frame(2,Body) with {Ui=pane,Last=opening,ItemCounts=new(){{4759,2}}};
        m.Observe(early,748);ledger.Start(opening,f);
        Check(ledger.Observe(early).Single().Result=="partial","no initial stack delta");
        var late=early with {Seq=3,Time=6.9,Last=null};
        m.Observe(late,748);
        ledger.Observe(late).ToArray();
        var take=m.Describe(late,new(Op.TakeLoot,"finish",748,31));
        var r=new Receipt(3,take,"loot",6.95);
        var closed=Frame(4) with {Time=7.2,Last=r,ItemCounts=early.ItemCounts};
        ledger.Start(r,late);
        var rows=ledger.Observe(closed).ToArray();
        m.Observe(closed,748);
        var b=m.Find(31)!;
        Console.WriteLine($"partial, retry, close status={b.State} ledger={string.Join('/',rows.Select(x=>x.Result))}");
        Check(b is {Closed:true,Attempts:2,State:"loot_received"} &&
            rows.Count(x=>x.Result=="confirmed")==1 && rows.Any(x=>x is {Seq:1,Previous:"partial",Late:true,Result:"confirmed"}) &&
            rows.Any(x=>x is {Seq:3,Result:"superseded"}),"lost partial owner at a delayed closing retry");
    }
    internal static void Reappear()
    {
        Pilot.UseLocalIndex();
        var rows=AutoSafetyReplayTests.Read("20261221-105724",3898,14957,4043,15024,24876);
        List<string> errors=[];
        foreach(int[] series in new[]{new[]{4043,15024,24876},new[]{3898,14957}})
        {
            var d=AutoSafetyReplayTests.Player(rows[series[0]].Frame);
            ulong id=rows[series[0]].Reply!.Action.Id;
            Actor? old=null;
            int? prior=null;
            foreach(int seq in series)
            {
                var s=rows[seq].Frame with {Last=null};
                var u=s.Units.Single(x=>x.Id==id && x.Dead && x.Reach && x.OwnLoot);
                var a=d.Step(s);
                if(s.LinkRecovering)
                {
                    var requested=new ActionPlan(Op.Interact,"pickup",Id:id);
                    Check(a.Op is Op.Wait or Op.Halt && AutoTargets.Calls(s,s with {Seq=s.Seq+1,Time=s.Time+.1},
                        requested)==0,"interaction during link loss");
                    Console.WriteLine($"seq={seq} link=lost dispatch=0 next=synthetic-fresh");
                    s=s with {LinkRecovering=false,Seq=s.Seq+1,Time=s.Time+.35};
                    a=d.Step(s);
                }
                int count=a.Op==Op.Interact && a.Id==id?AutoTargets.Calls(s,s with {Seq=s.Seq+1,Time=s.Time+.1},a):0;
                var life=a.Identity?.Life;
                Console.WriteLine($"seq={seq} shift={old?.Pos.Distance(u.Pos):F3} fresh={a.Op} life={life} calls={count}");
                if(count!=1 || life==null || prior==life || a.LifeEvents?.Any(e=>e.Contact && e.Life==life)==true)
                    errors.Add($"could not re-establish an observed right without inventing a kill at {seq}");
                prior=life;
                old=u;
            }
        }
        Check(errors.Count==0,string.Join(" | ",errors));
    }
    internal static void Run()
    {
        Pilot.UseLocalIndex();
        List<string> errors=[];
        foreach(Action test in new Action[]{Access,Capacity,Foreign,Dispatch,Ambiguous,Life,Hierarchy,MissedSpawn,
            DistantObservation,GuardRespawn,Retry,FinishPartial})
        {
            try{test();Console.WriteLine("PASS "+test.Method.Name);}
            catch(InvalidDataException e){errors.Add(test.Method.Name+" · "+e.Message);}
        }
        if(errors.Count!=0) throw new InvalidDataException(string.Join(" | ",errors));
    }
}
