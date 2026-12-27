internal static class LostImageTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("Image outage: "+reason);
    }

    private static readonly Vision image=new(200,30,15,0,0,0,0,0,0,false);
    private static readonly Point home=new(3364.88f,1014.62f,3.40704f);
    private static Snapshot Other()=>new(1,1,home,Stage.Absent,Stage.Absent,
        [new(81,52,home with {X=home.X+4},5,Attacker:true,Melee:true,Health:80)],new(),
        Level:5,Zone:331,Combat:true,Target:81,
        Vitals:new(92,100,[new(5176,5177,12,1500,30),new(5185,5186,14,1500,40),
            new(774,1058,15,0,40),new(20549,20549,0,500,0)],false,false,false,0,false,MaxHealth:150),
        Sources:[],Journal:[],Completed:[],Work:[],Form:0,View:image);

    private static (FieldPlayer player,FieldSafety gate) Start(Snapshot s)
    {
        var player=new FieldPlayer();
        var gate=new FieldSafety();
        var prior=s with {Seq=s.Seq-1,Time=s.Time-.1,View=image};
        var warm=player.Step(prior);
        Check(warm.Op!=Op.Stop && gate.Reject(prior,new(prior.Seq,warm,1,image),0,15)==null && !gate.Drop,"startup");
        return (player,gate);
    }

    private static ActionPlan Replay(Snapshot s,Op op)
    {
        var (player,gate)=Start(s);
        var action=player.Step(s);
        Check(action.Op==op,$"seq {s.Seq} expected {op}, got {action.Op} {action.Reason}");
        var answer=new Answer(s.Seq,action,1,s.View);
        Check(gate.Reject(s,answer,.1,25)==null && !gate.Drop,"defense dispatch");
        var next=s with {Seq=s.Seq+1,Time=s.Time+.025};
        using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
        int calls=0;
        Receipt Dispatch(Snapshot fresh,bool stop=false)=>lane.Run(s,fresh,answer,25,gate.Drop,
            a=>{calls++;return a.Op.ToString().ToLowerInvariant();},cancelled:()=>stop);
        Check(Dispatch(next with {Dead=true}).Effect=="stale" && calls==0,"death");
        Check(Dispatch(next).Issued && calls==1,"send once");
        Check(Dispatch(next,true).Effect=="stopped" && calls==1,"stop wins");
        Check(Dispatch(next).Effect=="stopped" && calls==1,"no restart");
        Check(gate.Reject(s,answer,.3,250)==null && gate.Drop,"late observation");
        return action;
    }

    internal static void Simulate(Snapshot source)
    {
        var index=AreaIndex.Load(source.Map);
        var paths=new Pathfinder();
        var spec=GroupTrials.FromSnapshot(source);
        int wins=0,heals=0,hits=0,lowest=100;
        foreach(int seed in Enumerable.Range(3310,8))
        {
            var world=new TrialWorld(new TrialData(spec,new([],[],[],[]),[],index),seed,paths);
            world.RestoreFight(source,0,5);
            var player=new FieldPlayer();
            var gate=new FieldSafety();
            using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
            for(int tick=1;tick<=900 && !world.Dead && !world.Won;tick++)
            {
                world.Advance(tick*.1,.1);
                if(world.Won || world.Dead) break;
                // TrialWorld omits stance. These archived spells require the observed caster form.
                var s=world.Observe(tick) with {Form=source.Form,View=tick==1?image:null};
                var plan=player.Step(s);
                var answer=new Answer(tick,plan,1,s.View);
                Check(gate.Reject(s,answer,s.Time,20)==null && !gate.Drop,"combat held at "+tick+" "+plan.Reason);
                var next=s with {Seq=tick+1,Time=s.Time+.02};
                var receipt=lane.Run(s,next,answer,20,false,cmd=>world.Apply(s,cmd));
                Check(receipt.Effect is not ("invalid-step" or "unknown" or "unsafe" or "form" or "stale"),
                    $"invalid simulated command {plan.Op} -> {receipt.Effect}");
                world.RecordCombat(s,plan,false,receipt.Effect);
                if(tick>1 && receipt.Effect=="cast") hits++;
                if(tick>1 && receipt.Effect=="heal") heals++;
            }
            Check(world.BadCommands==0,"unsafe action in simulation");
            if(world.Won && !world.Dead && world.Kills>0) wins++;
            lowest=Math.Min(lowest,world.MinHp);
        }
        Console.WriteLine($"Outage simulation HP {source.Hp} wins {wins}/8 lowest={lowest} casts={hits} heals={heals}");
        Check(wins==8 && hits>0,"fight completes without video");
    }

    private static void Boundaries()
    {
        var s=Other() with {Seq=2,View=null};
        var (player,gate)=Start(s);
        var action=player.Step(s);
        Check(action.TelemetryDefense && action.Op==Op.Cast,"explicit telemetry action");
        var answer=new Answer(s.Seq,action,1);
        bool Reject(ActionPlan candidate)=>gate.Reject(s,answer with {Action=candidate},1,20)==null && gate.Drop;
        Check(Reject(action with {TelemetryDefense=false}) && Reject(action with {Op=Op.Walk,Point=home}) &&
            Reject(action with {Op=Op.Escape,Point=home}) && Reject(action with {Op=Op.Accept}) &&
            Reject(action with {Op=Op.Interact}) && Reject(action with {Id=99}),"no outbound activity");
        Check(gate.Reject(s,answer,1,20)==null && !gate.Drop,"valid after dropping invalid actions");
        var next=s with {Seq=3,Time=1.05};
        var enemy=next.Units[0];
        foreach(var changed in new[]{enemy with {Sight=false},enemy with {Dead=true},enemy with {Attacker=false},
            enemy with {Id=82},enemy with {Pos=home with {X=home.X+50}}})
            Check(!ExecutionLane.Current(s,next with {Units=[changed]},answer),"attacker changed before dispatch");
        Check(!ExecutionLane.Current(s,next with {Vitals=s.Vitals! with {Silenced=true}},answer),"silenced after decision");
        var fresh=image with {Frames=201};
        var held=player.Step(next with {Time=12,View=fresh});
        Check(held.TelemetryDefense && held.Op==Op.Cast,"defense during verification");
        var back=player.Step(next with {Seq=4,Time=12.1,View=fresh with {Frames=202}});
        Check(!back.TelemetryDefense && back.Op==Op.Cast,"resume after two fresh captures");
        var calm=next with {Seq=5,Time=13,Combat=false,Units=[]};
        Check(player.Step(calm) is {Op:Op.Wait,TelemetryDefense:false},"no new combat while blind");
        Check(player.Step(calm with {Seq=6,Time=14,Combat=true,Hp=35}) is {Op:Op.Heal,TelemetryDefense:true},"self-heal without target");
        Check(player.Step(calm with {Seq=7,Time=15,Combat=true,Hp=100}).Op==Op.Wait,"never infer target");
        Check(player.Step(calm with {Seq=8,Time=16,Blocked=true}).Op==Op.Stop &&
            player.Step(next with {Seq=9,Time=17,View=image with {Frames=203}}).Op==Op.Stop,"stop latches");
        var cold=new FieldSafety();
        Check(cold.Reject(s,answer,0,10)==null && cold.Drop,"cannot start blind");
        var retry=new CaptureContinuity();
        retry.Read(image,0,out _);
        retry.Read(null,1.3,out bool first);
        retry.Read(null,1.4,out bool overlap);
        retry.Read(null,3.4,out bool second);
        Check(first && !overlap && second && retry.Attempts==2,"bounded capture retry");
        var recovered=retry.Read(image with {Frames=2},3.5,out bool more);
        Check(!more && recovered?.Frames==202 && retry.Attempts==0,"renewed stream confirmed");
    }

    private static void Recorded()
    {
        string file=Path.Combine(Paths.Root,"datasets","agent","field-20261219-162428.jsonl");
        if(!File.Exists(file)) return;
        int[] seqs=[20574,20937,21073];
        var observed=FieldReview.Lines(file).Where(l=>seqs.Any(n=>l.Contains("\"Seq\":"+n+",")))
            .Select(FieldRow.Read).Where(x=>seqs.Contains((int)x.Frame.Seq)).ToArray();
        Check(observed.Length==3,"missing recorded samples");
        foreach(var row in observed)
        {
            var s=row.Frame with {View=row.Reply?.View,Last=null};
            Check(row.Effect=="stale" && !FieldSafety.Fresh(s.View),"recorded freeze");
            var a=Replay(s,s.Hp>80?Op.Cast:Op.Heal);
            if(s.Seq!=21073) Simulate(s);
            Console.WriteLine($"Recorded {s.Seq} HP {s.Hp} {row.Effect} -> {a.Op} {a.Spell}");
        }
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        Recorded();
        Boundaries();
        var s=Other() with {Seq=2,View=null};
        Check(Replay(s,Op.Cast).Id==81,"other attacker");
        Check(Replay(s with {Hp=38},Op.Heal).Spell==5186,"other heal rank");
    }
}
