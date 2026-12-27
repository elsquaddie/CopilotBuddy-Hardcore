internal static partial class AutoTargets
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException(why);
    }

    // Join by answer identity. No consequence of a changed order is taken
    // from the recording. This is a geometry diagnostic, not a combat trial.
    internal static void Archive()
    {
        Pilot.UseLocalIndex();
        var path=Path.Combine(Paths.Root,"datasets","agent","field-20261221-140231.jsonl");
        var rows=FieldReview.Lines(path).Where(l=>l.Contains("\"frame\":{\"Seq\":121"))
            .Select(FieldRow.Read).TakeWhile(r=>r.Frame.Seq<=12158)
            .Where(r=>r.Mode=="f31" && r.Frame.Seq>=12120).ToArray();
        var refused=rows.Single(r=>r.Frame.Seq==12155).Reply!;
        var shot=rows.Last(r=>r.Frame.Seq<12155 && r.Reply?.Action.Forecast?.Exit!=null).Reply!;
        var patrol=new PatrolModel();
        var frames=rows.Select(r=>patrol.Update(r.Frame)).ToDictionary(s=>s.Seq);
        var planner=new IntentPlanner(true,false,CombatExperience.Empty());
        var escape=new EscapeRoute();
        var route=shot.Action.Forecast!.Exit!;
        foreach(var s in frames.Values.Where(f=>f.Seq>=shot.Seq-1 && f.Seq<=refused.Seq+2))
        {
            var u=s.Units.Single(x=>x.Id==shot.Action.Id);
            planner.Observe(s);
            escape.Observe(s);
            bool open=escape.Prepare(s,u,planner)!=null;
            bool still=new EscapeRoute().Prepare(s with {ForecastPositions=null},u,planner)!=null;
            var gates=s.Units.Where(x=>x.Hostile && !x.Dead && x.Id!=u.Id)
                .Where(x=>!open && new EscapeRoute().Prepare(s with {Units=s.Units.Where(y=>y.Id!=x.Id).ToArray()},u,planner)!=null)
                .Select(x=>$"{x.Entry}@{x.Pos.Flat(s.Pos):F1}->{s.Ahead(x).Flat(s.Pos):F1}, limit={Passage.Buffer(x)+2:F1}");
            Console.WriteLine($"input={s.Seq} previousExit={s.ClearExit(u,route)} recomputed={open} static={still} opensIfRemoved=[{string.Join(',',gates)}]");
        }
        Console.WriteLine($"dispatch=12155 input={refused.Seq} recorded={refused.Action.Op} {refused.Action.Reason}");
        Check(frames.ContainsKey(refused.Seq) && refused.Action.Op==Op.Wait && shot.Action.Op==Op.Cast,"Missing exit observations");
    }

    private const int Seed=1201;
    private static readonly Point Origin=new(-2339.1753f,-103.43618f,-9.423974f);
    private static readonly Pathfinder PathsForTrial=new();
    private static TrialWorld Scene(int a,int b,bool reverse,bool close=false,bool dual=false,bool miss=false,bool stream=false)
    {
        var terrain=PathsForTrial.Map(Origin,Origin,1);
        var hero=terrain.Ground(Origin);
        var far=terrain.Ground(hero with {X=hero.X+27});
        var near=terrain.Ground(hero with {X=hero.X+(close?-10:10)});
        Spawn first=new(2956,far,9,9,0,false,false),second=new(2969,near,9,9,0,false,false);
        var spawns=new List<Spawn>{first,second};
        if(stream)
            for(int n=1;n<=6;n++)
                spawns.Add(second with {Pos=terrain.Ground(near with {Y=near.Y+n})});
        var map=new AreaIndex(spawns.ToArray());
        var skills=new Ability[]{new(5176,5177,20,1500,30),new(5185,5185,25,1500,40)};
        var spec=new TrialSpec("detour",1,215,10,200,300,dual?[a,b,766]:[a,b],[],skills,35,6,Start:hero);
        var tables=new TrialTables([new(first.Entry,1,1,1,4,2),new(second.Entry,1,2,1,4,2)],
            [new(1,9,65)],[new(2,101,miss?.001f:100),new(2,102,100)],[]);
        List<QuestPart> work=[new(a,0,0,close?1:4,[first.Entry],[],[far],true),
            new(b,0,0,stream?10:4,[second.Entry],[],[near],true)];
        if(dual || miss) work.Add(new(dual?766:b,101,0,3,[second.Entry],[],[near]));
        var data=new TrialData(spec,tables,work.ToArray(),map);
        if(reverse) Array.Reverse(data.Spawns);
        var world=new TrialWorld(data,Seed,PathsForTrial);
        world.StartWith(spec.Quests);
        return world;
    }

    internal static Director Start(Snapshot s,int primary)
    {
        var player=new Director(false,offline:true,rite:true,autonomous:true,experience:CombatExperience.Empty()){FieldQuests=true};

        player.Agenda.Commit(s,primary,"исходная цель");
        Check(SpinWait.SpinUntil(()=>{player.Warm(s);return player.Ground(s)!=null;},TimeSpan.FromSeconds(8)),"Missing trial terrain");
        return player;
    }

    private static bool Play(int a,int b,bool reverse,bool close=false,bool dual=false,bool miss=false)
    {
        var world=Scene(a,b,reverse,close,dual,miss);
        var start=world.Observe(0);
        var player=Start(start,a);
        var near=start.Units.Single(u=>u.Entry==2969);
        var far=start.Units.Single(u=>u.Entry==2956);
        Check(start.CanEngage(near) && start.CanEngage(far) && near.Pos.Flat(start.Pos) is >9.9f and <10.1f &&
            far.Pos.Flat(start.Pos) is >26.9f and <27.1f,"Bad geometry");
        bool hit=false,looted=false,resumed=false,firstA=false;
        int ticks=0,walking=0,rest=0,wait=0,halts=0,loots=0;
        var times=new List<double>();
        double spent=0,diversionDistance=0;
        var trace=new List<string>();
        for(int tick=1;tick<=450 && !world.Dead;tick++)
        {
            world.Advance(tick*.1,.1);
            var s=world.Observe(tick);
            var t=System.Diagnostics.Stopwatch.GetTimestamp();
            var cmd=player.Step(s);
            times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            ticks++;
            if(s.Moving) walking++;
            if(s.Bag is {Drinking:true} or {Eating:true}) rest++;
            if(cmd.Op==Op.Wait && !s.Casting && !s.Moving && !s.Combat) wait++;
            if(cmd.Op==Op.Halt) halts++;
            var effect=world.Apply(s,cmd);
            if(effect is "cast" or "interact" or "loot" || trace.Count==0)
                trace.Add($"{s.Time:F1} {cmd.Op} q={cmd.Quest} id={cmd.Id} {effect} {cmd.Reason}");
            if(cmd is {Op:Op.Cast,Forecast:not null} && effect=="cast")
            {
                Check(FieldSafety.Allowed(s,cmd),"Unsafe opener");
                if(!firstA && cmd.Id==near.Id && cmd.Quest==b) hit=true;
                if(cmd.Id==far.Id && cmd.Quest==a)
                {
                    if(!hit) firstA=true;
                    if(hit && looted && !resumed) {resumed=true;spent=s.Time;diversionDistance=world.Distance;}
                    if(close) break;
                }
            }
            if(effect=="loot")
            {
                if(cmd.Id==near.Id) looted=true;
                if(++loots==2) break;
            }
            if(player.Agenda.Primary!=a) {trace.Add("lost A "+player.Agenda.Describe(s,cmd));break;}
        }
        times.Sort();
        double P(double p)=>times[(int)Math.Ceiling(p*times.Count)-1];
        Console.WriteLine($"ticks={ticks} dt=0.1 moving={walking} rest={rest} idle={wait} halt={halts} p95={P(.95):F3} p99={P(.99):F3}ms diversion={spent:F1}s/{diversionDistance:F1}yd loots={loots} firstA={firstA}");
        Console.WriteLine($"seed={Seed} primary={a} reverse={reverse} close={close} dual={dual} miss={miss} hits={world.Kills} progress={world.Progress} loot={looted} A={resumed} hpMin={world.MinHp} yards={world.Distance:F1} {string.Join(" / ",trace.Take(10))}");
        return !world.Dead && world.BadCommands==0 && (close?firstA:resumed) && player.Agenda.Primary==a &&
            (close?!hit:hit && looted && loots==2 && world.Kills==2 && world.Progress==(dual?3:2));
    }

    private static bool Preparation()
    {
        var basis=Scene(748,761,false).Observe(0);
        var u=basis.Units.Single(x=>x.Entry==2969);
        var s=basis with {Seq=1,Time=1,Units=[u]};
        var blocker=new Actor(333,2958,s.Pos with {Y=s.Pos.Y+33},9,Hostile:true,Aggro:18,Health:90);
        var blocked=s with {Units=[u,blocker],ForecastPositions=new Dictionary<ulong,Point>{[blocker.Id]=s.Pos with {Y=s.Pos.Y+27}}};
        var player=Start(blocked,748);
        var retry=player.Step(blocked);
        var clear=s with {Seq=2,Time=1.5};
        var shot=player.Step(clear);
        var walking=Start(s,748);
        var halt=walking.Step(s with {Moving=true});
        var wait=walking.Step(clear with {Moving=true,Time=1.15});
        var fire=walking.Step(s with {Seq=3,Time=1.35});
        var ack=Start(s,748);
        var first=ack.Step(s);
        var second=ack.Step(clear with {Last=new Receipt(1,first,"target",s.Time)});
        var third=ack.Step(s with {Seq=3,Time=1.6,Last=new Receipt(2,second,"stale",clear.Time)});
        Check(first.Op==Op.Cast && second.Op==Op.Cast && third.Op==Op.Cast &&
            !ReferenceEquals(first,second) && !ReferenceEquals(second,third) &&
            !FieldSafety.Allowed(s with {Units=[u,blocker with {Pos=u.Pos}]},third),"Preparation or late add");
        Console.WriteLine($"exit={retry.Op} {retry.Reason} -> {shot.Op} {shot.Reason}, stop={halt.Op}/{wait.Op}/{fire.Op}");
        Check(fire.Op==Op.Cast && FieldSafety.Allowed(s,fire) &&
            !FieldSafety.Allowed(s with {Hp=60},fire) &&
            !FieldSafety.Allowed(s with {Units=[u with {Sight=false}]},fire) &&
            !FieldSafety.Allowed(blocked,fire),"Fresh opening checks");
        FreshDispatch(s,u,first);
        OpeningContinuity(s,u);
        return retry.Op!=Op.Cast && shot.Op==Op.Cast && shot.Id==u.Id &&
            halt.Op==Op.Halt && wait.Op==Op.Wait && fire.Id==u.Id;
    }

    private static void FreshDispatch(Snapshot s,Actor u,ActionPlan opener)
    {
        var answer=new Answer(s.Seq,opener,1);
        var fresh=s with {Time=s.Time+.1,Seq=s.Seq+1};
        using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
        bool Sent(Snapshot f,Answer? reply=null,bool stop=false)
        {
            int calls=0;
            var r=lane.Run(s,f,reply??answer,100,false,_=>{calls++;return "cast";},()=>f.Time,cancelled:()=>stop);
            Check(calls<=1 && r.Issued==(calls==1),"Send/receipt mismatch");
            return calls==1;
        }
        var attack=fresh with {Units=[u with {Attacker=true}]};
        var add=u with {Id=9321,Hostile=true};
        var changes=new[]{attack,fresh with {Units=[u,add]},fresh with {Units=[]},
            fresh with {Units=[u with {Sight=false}]},fresh with {Units=[u with {Entry=u.Entry+1}]},
            fresh with {Units=[u with {Pos=u.Pos with {X=u.Pos.X+25}}]},
            fresh with {Hp=99},fresh with {Vitals=fresh.Vitals! with {Gcd=true}},fresh with {LinkRecovering=true}};
        int rejected=changes.Count(f=>!Sent(f));
        Console.WriteLine($"fresh veto={rejected}/{changes.Length} attackerAllowed={FieldSafety.Allowed(attack,opener)}");
        Check(Sent(fresh) && !Sent(fresh,stop:true) && !Sent(fresh,answer with {Seq=answer.Seq-1}) &&
            rejected==changes.Length && !FieldSafety.Allowed(attack,opener),"Stale voluntary opening bypassed dispatch");
        var controller=Start(s,748);
        var pending=controller.Step(s);
        controller.Replaced(s.Seq-1,pending);
        Check(controller.Step(fresh).Op==Op.Wait,"Older replacement cancelled pending opener");
        var response=controller.Step(attack with {Time=s.Time+.25,Seq=s.Seq+2,Combat=true});
        Check(response is {Forecast:null,Op:Op.Cast or Op.Melee or Op.Focus} && response.Id==u.Id,
            "Attack must replace preparation with defense");
    }
    private static void OpeningContinuity(Snapshot s,Actor u)
    {
        var d=Start(s,748);
        var first=d.Step(s);
        var life=s.Vitals!;
        var windup=s with {Seq=2,Time=1.15,Target=u.Id,Casting=true,Last=new(1,first,"cast",1.11),
            Vitals=life with {Gcd=true,CastingId=first.Spell}};
        Check(d.Step(windup).Op==Op.Wait,"Cast during windup");
        var release=s with {Seq=3,Time=2.6,Target=u.Id,Vitals=life with {Mana=life.Mana-20}};
        Check(d.Step(release with {Vitals=release.Vitals! with {Gcd=true}}).Op!=Op.Cast,"Cast during GCD");
        Check(d.Step(release with {Seq=4,Time=2.7,Units=[u with {Sight=false}]}).Op!=Op.Cast,"Blind follow-up");
        var second=d.Step(release with {Seq=5,Time=2.8});
        Check(second is {Op:Op.Cast,Forecast:not null} && second.Id==u.Id && second.Spell==first.Spell,
            "Lost confirmed projectile");
        Check(d.Step(release with {Seq=6,Time=2.85,Last=new(5,second,"cast",2.81)}).Op!=Op.Cast,
            "Duplicated follow-up");

        var moving=Start(s,748);
        var pending=moving.Step(s);
        var lost=s with {Seq=2,Time=1.15,Units=[],Last=new(1,pending,"stale",1.11)};
        Check(moving.Step(lost).Op!=Op.Cast,"Missing target was attacked");
        var found=moving.Step(s with {Seq=3,Time=1.3});
        Check(found.Op==Op.Cast && found.Id==u.Id,"Reacquired target skipped");
        var busy=Start(s,748);
        var proposal=busy.Step(s);
        for(int seq=2;seq<36;seq++)
        {
            var frame=s with {Seq=seq,Time=1+seq*.2,Last=new(seq-1,proposal,"stale",.9+seq*.2)};
            proposal=busy.Step(frame);
            if(proposal.Op!=Op.Cast) return;
        }
        throw new InvalidDataException("Stale preparation never expired");
    }
    private static bool Stream()
    {
        var world=Scene(748,761,false,stream:true);
        var start=world.Observe(0);
        var player=Start(start,748);
        int b=0;
        for(int tick=1;tick<=450 && !world.Dead;tick++)
        {
            world.Advance(tick*.1,.1);
            var s=world.Observe(tick);
            var cmd=player.Step(s);
            var effect=world.Apply(s,cmd);
            if(cmd is not {Op:Op.Cast,Forecast:not null} || effect!="cast") continue;
            if(cmd.Quest==761) {b++;continue;}
            Console.WriteLine($"stream=7 B before A={b} progress={world.Progress} elapsed={s.Time:F1}s");
            return cmd.Quest==748 && b is >0 and <=2 && b==world.Progress && player.Agenda.Primary==748;
        }
        return false;
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        bool success=Play(748,761,false);
        success&=Play(761,748,true);
        success&=Play(748,761,true,dual:true);
        success&=Play(748,761,false,miss:true);
        success&=Play(748,761,true,close:true);
        success&=Preparation();
        success&=Stream();
        Check(success,"Unfinished detour");
    }
}


