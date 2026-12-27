internal static class FieldSafetyTests
{
    private static void Check(bool success,string detail)
    {
        if(!success) throw new InvalidDataException("F3.1 "+detail);
    }

    private static void ClientRecovery()
    {
        var unstable=new FieldLink();
        var inventory=new FieldLink();
        inventory.Sample(10,0);
        inventory.SlowRead(.05,.315,true);
        inventory.Sample(315,.365);
        inventory.Sample(515,.565);
        inventory.SlowRead(.79,1.17,false);
        inventory.Sample(1200,1.25);
        inventory.Sample(1400,1.45);
        for(int i=1;i<=8;i++) inventory.Sample(1400+i*160,1.45+i*.16);
        Check(inventory.CanStartFight(2.74),"short reads monopolized combat after confirmed healthy advances");
        inventory.Missing(2.9);
        inventory.Sample(3000,3);
        inventory.Sample(3200,3.2);
        for(int i=1;i<=8;i++) inventory.Sample(3200+i*160,3.2+i*.16);
        Check(!inventory.CanStartFight(4.5),"real loss received the short poll exception");
        Check(FieldLink.Late(.251,false) && !FieldLink.Late(.625,true) && FieldLink.Late(.91,true) &&
            FieldLink.Late(double.NaN,true),"only a clock probe gets extra time");
        var repeated=new FieldLink();
        Check(repeated.Sample(50,0) && repeated.SlowRead(.1,.48,false) &&
            !repeated.Sample(841,.86) && repeated.Sample(1208,1.23) && repeated.Handoff &&
            !repeated.CanStartFight(1.23),"reacquire after a slow light poll, without attacking");
        unstable.Sample(10,0);
        unstable.SlowRead(.1,.725,false);
        Check(!unstable.Sample(735,.85) && unstable.Sample(890,1.05) &&
            !unstable.CanStartFight(1.524),"attack was permitted 474 ms after recovery");
        for(int i=1;i<=4;i++) unstable.Sample(890+i*150,1.05+i*.15);
        unstable.SlowRead(1.7,2.4,true);
        unstable.Sample(3000,962);
        unstable.Sample(3200,962.2);
        Check(unstable.Ready && !unstable.CanStartFight(962.201),"long pause counts as stability");
        for(int i=1;i<=40;i++) unstable.Sample(3200+150*i,962.2+i*.15);
        Check(unstable.CanStartFight(968.2) && !unstable.CanStartFight(970.5),"clock recovery or freshness");
        unstable.Stop();
        Check(!unstable.CanStartFight(968.2),"stop clears combat permission");
        Check(WearRules.Matches(11,6,8,8,1024,32) && WearRules.Matches(11,6,8,1,-1,-1) &&
            !WearRules.Matches(11,6,8,9,-1,-1) && !WearRules.Matches(11,6,8,8,1,-1) &&
            !WearRules.Matches(11,6,8,8,1024,1) && !WearRules.Matches(11,6,8,8,0,32) &&
            WearRules.WeaponSkill(10)==136 && WearRules.WeaponSkill(99)==0,"inventory masks and proficiency");
        foreach(double seconds in new[]{.643,.955,1.060})
        {
            var reconnect=new FieldLink();
            reconnect.Sample(100,0);
            Check(reconnect.SlowRead(.1,.1+seconds,true) && !reconnect.Ready,"late poll was reused for control");
            double at=.1+seconds+.05;
            Check(reconnect.QuickCheck(at) && !reconnect.Sample(200,at+.14) &&
                reconnect.QuickCheck(at+.18) && reconnect.Sample(370,at+.32) &&
                reconnect.QuickCheck(at+.35),"night inventory loop "+seconds);
            Check(reconnect.Window(false,at+.35,true)==FieldWindow.TelemetryPending &&
                reconnect.Sample(510,at+.47) && reconnect.Window(false,at+.47,true)==FieldWindow.TelemetryReady &&
                reconnect.Window(false,at+1,true)==FieldWindow.TelemetryPending,"live clock after delayed inventory");
        }
        var link=new FieldLink();
        Check(link.Sample(100,0),"initial heartbeat");
        Check(link.Missing(.1) && !link.Ready,"missing game heartbeat");
        Check(!link.Sample(120,1) && !link.Sample(120,1.5),"same heartbeat cannot resume");
        Check(link.Missing(2) && !link.Sample(130,3),"unavailable process clears partial confirmation");
        Check(link.Sample(140,3.2) && link.Ready,"two advances after mixed outage");
        Check(link.Missing(4) && !link.Sample(150,11.9) && !link.Sample(160,17) && link.Sample(170,17.2),
            "a lone heartbeat from before a second stall cannot confirm recovery");
        foreach(double stall in new[]{30.065,95.0})
        {
            var frozen=new FieldLink();
            Check(frozen.Sample(100,0) && frozen.SlowRead(.1,stall,false) && frozen.Missing(stall+15) &&
                !frozen.Ready && !frozen.Sample(100,stall+16) && !frozen.Sample(105,stall+16.1) &&
                frozen.Sample(110,stall+16.3) && frozen.Handoff,"long freeze needs two new heartbeats");
            frozen.Missing(stall+20);
            frozen.Stop();
            Check(!frozen.Sample(120,stall+90) && !frozen.Sample(130,stall+90.1),"manual stop while reconnecting");
        }
        var stalled=new FieldLink();
        Check(stalled.Sample(0,1) && !stalled.Sample(0,2.1) && !stalled.Ready &&
            !stalled.Sample(30,3) && stalled.Sample(40,3.2),"frozen game clock and recovery");
        // A completed but late scan is never actionable. Requiring two more
        // full inventory scans can exhaust the whole grace interval at a vendor.
        var vendor=new FieldLink();
        Check(vendor.Sample(10,0) && vendor.SlowRead(.1,.48,true) && !vendor.Ready,
            "late shop scan suspends control");
        Check(vendor.QuickCheck(.63) && !vendor.Sample(20,.67) &&
            vendor.QuickCheck(.82) && vendor.Sample(30,.86),"two quick checks recover slow shop");
        Check(!vendor.QuickCheck(1.5),"short recovery cache expires");
        Check(vendor.SlowRead(2,2.4,true) && vendor.Missing(2.5) && !vendor.QuickCheck(2.55),
            "missing client invalidates slow scan");
        Check(vendor.SlowRead(3,3.3,false) && !vendor.QuickCheck(3.5),"incomplete scan cannot be reused");
        Check(vendor.SlowRead(4,6,true) && !vendor.QuickCheck(6.1),"ancient scan cannot be reused");
        // The field trace ended on a 480 ms full scan. Two 150 ms sleeps
        // plus a single 230 ms read exhausted the one-second cache.
        foreach(double full in new[]{.480,.351})
        {
            var slow=new FieldLink();
            Check(slow.Sample(1,0) && slow.SlowRead(0,full,true),"suspend on late complete read");
            double first=slow.NextCheck(full)+.025;
            Check(slow.QuickCheck(first) && !slow.Sample(2,first+.230),"first fresh sample");
            double second=slow.NextCheck(first+.230)+.025;
            Check(slow.QuickCheck(second) && slow.Sample(3,second+.060),"no retry starvation");
            Check(slow.Handoff && slow.QuickCheck(second+.17),"fresh read after identity verification");
            Check(slow.Sample(4,second+.2) && !slow.Handoff && !slow.QuickCheck(second+.21),"one handoff only");
            slow.Missing(2);
            Check(slow.NextCheck(2)>2 && !slow.QuickCheck(2),"missing client keeps backoff");
        }
        var manual=new FieldLink();
        Check(ControlTicket.Parse("abc 42 1001 stop 1","abc",42,1046,true)?.Name=="stop" &&
            ControlTicket.Parse("abc 42 1001 stop 1","new",42,1046,true)==null &&
            ControlTicket.Parse("abc 42 1001 field-external 0","abc",42,1046,true)==null,
            "a delayed manual stop, never a delayed start, survives a blocked read for its session");
        manual.SlowRead(0,.3,true);
        manual.Stop();
        Check(!manual.QuickCheck(.4) && !manual.Sample(10,1) && !manual.Sample(20,2) && !manual.Ready,"manual stop during client loss");
        Check(FieldLink.Identity(42,77,42,78)==LinkState.Changed &&
            FieldLink.Identity(42,77,43,77)==LinkState.Changed &&
            FieldLink.Identity(42,77,null,0)==LinkState.Missing &&
            FieldLink.Identity(42,77,42,77)==LinkState.Ready,"client or character replacement");
    }

    internal static void Run()
    {
        ClientRecovery();
        Pilot.UseLocalIndex();
        Check(!FieldSafety.AcceptTicket(true,"auto") && FieldSafety.AcceptTicket(true,"stop") &&
            FieldSafety.AcceptTicket(true,"f31"),"local executor isolation");
        Check(FieldSafety.AcceptTicket(false,"field-external") && !FieldSafety.AcceptTicket(true,"field-external") &&
            !FieldSafety.AcceptTicket(false,"f31") && FieldSafety.AcceptTicket(false,"stop"),"external executor isolation");
        Check(ControlTicket.Parse("abc 123 110 field-external 0","abc",123,104)!=null &&
            ControlTicket.Parse("abc 123 110 field-external 0","next",123,104)==null &&
            ControlTicket.Parse("abc 123 110 field-external 0","abc",124,104)==null,"external ticket binding");
        string lab=Path.GetFullPath(Path.Combine("client","work","lab"));
        var outside=Path.GetFullPath("../../Wow.exe",lab);
        var inside=Path.GetFullPath("clients/wow335a/Wow.exe",lab);
        Check(FieldSafety.Endpoint(lab,outside,"Test")=="external" &&
            FieldSafety.Endpoint(lab,inside,"BuddyLab Local")=="lab" &&
            FieldSafety.Endpoint(lab,inside,"Test")=="" && FieldSafety.Endpoint(lab,outside,"BuddyLab Local")=="" &&
            FieldSafety.Endpoint(lab,outside,"")=="" && FieldSafety.Endpoint(lab,inside+"x","Test")=="","client binding");
        var hero=new Point(-2363.11f,-1913.78f,95.78f);
        var friend=new Source(12,200,hero,Reach:true,Available:true);
        var state=new Snapshot(1,0,hero,Stage.Absent,Stage.Absent,[],new(),
            Level:24,Zone:17,Sources:[friend],Journal:[],Vitals:new(70,100,[new(1126,1126,10,0,30),new(5176,5176,15,1500,30)],
                false,false,false,0,false));
        var vendor=new Shop(99,100,hero,true,true,false);
        var camp=state with {Camp=new([vendor,vendor with {Id=101}],[],320,[],Loaded:true)};
        Check(FieldSafety.AcceptTicket(true,"shelter") && FieldSafety.Parked(camp) &&
            !FieldSafety.Parked(state) && !FieldSafety.Parked(camp with {Moving=true}) &&
            !FieldSafety.Parked(camp with {Combat=true}) && !FieldSafety.Parked(camp with {Mana=40}) &&
            !FieldSafety.Parked(camp with {Ui=new(Pane.Merchant)}),"shelter for maintenance");
        var junk=new Junk(18,41,0,3,1,5);
        var market=state with {Camp=new([vendor],[junk],320,[],Loaded:true),Ui=new(Pane.Merchant)};
        var sale=new ActionPlan(Op.Sell,"sell",Id:99,Item:junk.Item,Sale:junk);
        // In the merchant trace dispatches landed between two current.json writes.
        var run=new FieldSafety();
        var reply=new Answer(59,sale,4,new(44,30,10,0,0,0,0,0,0,false),Advice:new(1,2,3,"",0,[]));
        run.ConfirmStart(reply,new(59,sale,"stale",1));
        Check(run.StartedSeq==0,"stale alone cannot launch");
        run.ConfirmStart(reply with {Seq=60},new(60,sale,"Sell",1.07));
        run.ConfirmStart(reply with {Seq=64},new(64,sale,"stale",2.1));
        Check(run.StartedSeq==60 && new FieldSafety().StartedSeq==0,"retain startup proof in this run only");
        Check(FieldSafety.Allowed(market,sale) && !FieldSafety.Allowed(market with {Combat=true},sale) &&
            !FieldSafety.Allowed(market,sale with {Sale=junk with {Count=2}}) &&
            !FieldSafety.Allowed(market,sale with {Id=42}),"verified merchant services");
        var teacher=vendor with {Vendor=false,Trade=185};
        var version=new TrainerMenu(teacher.Id,teacher.Entry,1);
        var lesson=new Lesson(1,123,"Cooking",70,185){Menu=version};
        var training=market with {Camp=market.Camp! with {Shops=[teacher],Lessons=[lesson],Skills=[],
            Professions=new([new(185,false)]),Menu=version},Ui=new(Pane.Trainer)};
        Check(FieldSafety.Allowed(training,new(Op.Learn,"secondary",Id:99,Training:lesson)) &&
            !FieldSafety.Allowed(training,new(Op.Learn,"changed",Id:99,Training:lesson with {Price=80})),
            "secondary profession and live price");
        var upgrade=state with {Bag=new(false,"",0,false,new(55,4,22),0)};
        Check(FieldSafety.Allowed(upgrade,new(Op.Equip,"upgrade",Item:55)) &&
            !FieldSafety.Allowed(upgrade,new(Op.Equip,"changed",Item:56)),"equipped item identity");
        var camera=new Vision(3,30,40,0,0,0,0,0,0,false);
        string owner=new('0',64);
        var permit=new FieldPermit(33,"Labrost",1100,owner,24,1,17);
        Check(permit.Valid(33,"Labrost",owner,1000) && !permit.Valid(33,"Labrost",new('1',64),1000) && !permit.Valid(34,"Labrost",owner,1000) &&
            !permit.Valid(33,"Other",owner,1000) && !permit.Valid(33,"Labrost",owner,1100) &&
            !permit.Valid(33,"Labrost",owner,199),"permit bound to process, hero and time");
        Check(permit.Matches(state) && !(permit with {Zone=215}).Matches(state) && FieldSafety.Eligible(state) &&
            FieldSafety.Eligible(state with {Level=25,Zone=331}) && !FieldSafety.Eligible(state with {Level=0}) &&
            !FieldSafety.Eligible(state with {Vitals=null}) &&
            !FieldSafety.Eligible(state with {Pos=hero with {X=float.NaN}}) &&
            !FieldSafety.Eligible(state with {Map=-1}) && !FieldSafety.Eligible(state with {Dead=true}),
            "profile boundaries");
        Check(FieldSafety.Fresh(camera) && !FieldSafety.Fresh(camera with {AgeMs=250}) &&
            !FieldSafety.Fresh(camera with {AgeMs=double.NaN}) && !FieldSafety.Fresh(camera with {Frames=1}),
            "camera boundaries");
        long tick=System.Diagnostics.Stopwatch.Frequency;
        Check(FieldSafety.ImageAge(camera with {CapturedAt=tick},225,tick+tick/8)<250 &&
            FieldSafety.ImageAge(camera with {CapturedAt=tick},1,tick+tick/3)>250 &&
            FieldSafety.ImageAge(camera with {CapturedAt=tick},1,tick-1)>250,"monotonic capture clock");
        var capture=new CaptureContinuity();
        foreach(var first in new Vision?[]{null,camera with {Frames=1}})
        {
            var coldStream=new CaptureContinuity();
            coldStream.Read(first,0,out _);
            coldStream.Read(first,2,out bool reopen);
            Check(reopen && coldStream.Attempts==1,"retry unopened or single-frame capture");
            Check(!FieldSafety.Fresh(coldStream.Read(camera with {Frames=1},2.1,out reopen)) && !reopen,
                "single frames from different streams cannot add up");
            Check(FieldSafety.Fresh(coldStream.Read(camera,2.2,out reopen)) && !reopen,"healthy replacement");
        }
        Check(capture.Read(null,0,out bool replace)==null && !replace &&
            capture.Read(camera,1,out replace)==camera && !replace,"capture startup stays bounded");
        var frozen=camera with {AgeMs=8200};
        Check(capture.Read(frozen,9.2,out replace)==null && replace,"expired stream requests reacquisition");
        Check(capture.Read(null,11,out replace)==null && !replace &&
            capture.Read(null,40,out replace)==null && replace,"capture retry rate limited");
        Check(capture.Read(camera with {Frames=1},41,out replace)==null && !replace &&
            capture.Read(camera with {Frames=2},41.1,out replace)?.Frames==camera.Frames+2 && !replace,
            "capture replacement resumes with monotonic sequence after warmup");
        var monitor=new FieldSafety();
        var walk=new ActionPlan(Op.Walk,"walk",Point:hero with {X=hero.X+5});
        var health=new FieldLink();
        Check(health.Sample(5,0) && health.Window(true,0)==FieldWindow.MinimizedPending &&
            health.Sample(5,.1) && health.Window(true,.1)==FieldWindow.MinimizedPending,
            "one game tick cannot establish background readiness");
        Check(health.Sample(205,.2) && health.Window(true,.2)==FieldWindow.MinimizedReady &&
            health.Window(true,.3)==FieldWindow.MinimizedReady,"verified live minimized client");
        Check(health.Window(true,.71)==FieldWindow.MinimizedPending &&
            health.Sample(705,.72) && health.Window(true,.72)==FieldWindow.MinimizedPending &&
            health.Sample(805,.82) && health.Window(true,.82)==FieldWindow.MinimizedReady,"frozen clock revalidation");
        Check(health.Window(false,.83)==FieldWindow.Normal && health.Window(true,.84)==FieldWindow.MinimizedPending,
            "restored window cannot reuse confirmation");
        health.Stop();
        Check(health.Window(true,.88)==FieldWindow.MinimizedPending,"stopped clock");
        var background=new FieldSafety();
        var minimized=state with {Window=FieldWindow.MinimizedReady,HealthPoints=100,Completed=[],Work=[]};
        var backgroundReply=new Answer(1,walk,0,Advice:new(0,0,0,"rules",0,[]),Capture:new(0,"minimized",null));
        Check(background.Reject(minimized,backgroundReply,0,15)==null && !background.Drop,
            "verified background walk with no WGC");
        background.ConfirmStart(backgroundReply,new(1,walk,"walk",.02));
        Check(background.StartedSeq==1 && !background.AwaitingImage,"background start receipt");
        Check(background.Reject(minimized,backgroundReply,1,250)==null && background.Drop,"expired background order");
        Check(background.Reject(state,backgroundReply,2,15)==null && background.Drop,"worker cannot assert minimize");
        Check(background.Reject(minimized,backgroundReply with {Capture=null},3,15)==null && background.Drop,
            "unconfirmed background mode");
        Check(background.Reject(minimized with {Window=FieldWindow.MinimizedPending},
            backgroundReply with {View=camera},4,15)==null && background.Drop,"pending clock cannot use old pixels");
        Check(monitor.WarmupDrop(1,500) && !monitor.WarmupDrop(8,500),"bounded warmup");
        // A slow client read while loading the worker is not a missing camera
        // sample. The queued warm-up reply is never eligible for dispatch.
        foreach(var delay in new[]{4.104,6.1})
        {
            var cold=new FieldSafety();
            cold.Suspend(.52);
            cold.Suspend(2.75);
            Check(cold.Reject(state,new(1,new(Op.Wait,"loading"),0,camera),delay,delay*1000)==null &&
                cold.Drop && cold.StartedSeq==0,"discard delayed first response after client handoff");
            Check(cold.Reject(state,new(1,walk,0,camera with {Frames=9}),delay+.1,10)==null &&
                !cold.Drop,"fresh view after cold handoff");
            cold.Suspend(delay+.2);
            Check(cold.Reject(state,new(1,walk,0,camera with {Frames=9}),delay+.3,10)==null &&
                cold.Drop,"active handoff still requires an advancing frame");
        }
        var missingCamera=new FieldSafety();
        Check(FieldSafety.InterruptedStop(state,new(1,new(Op.Stop,"capture unavailable"),0))=="capture unavailable" &&
            FieldSafety.InterruptedStop(state,new(2,new(Op.Stop,"unrelated"),0)) is { } mismatch && mismatch!="unrelated" &&
            FieldSafety.InterruptedStop(state,new(1,walk,0,camera))==null,
            "interrupted reply reports a matched stop reason only");
        missingCamera.Suspend(.1);
        Check(missingCamera.Reject(state,new(1,new(Op.Wait,"no view"),0),1,10)==null && missingCamera.Drop &&
            missingCamera.Reject(state,new(1,new(Op.Wait,"no view"),0),30,10)==null && missingCamera.CameraHold &&
            missingCamera.Reject(state,new(1,walk,0,camera),31,10)==null && missingCamera.Drop &&
            missingCamera.Reject(state,new(1,walk,0,camera),31.1,10)==null && missingCamera.Drop &&
            missingCamera.Reject(state,new(1,walk,0,camera with {Frames=4}),31.2,10)==null && !missingCamera.Drop,
            "cold camera waits for two fresh frames without stopping");
        Check(monitor.Reject(state,new(1,new(Op.Wait,"wait"),0),0,0)==null &&
            monitor.Reject(state,new(1,walk,0,camera),0,0)==null,"warmup then fresh");
        Check(monitor.Reject(state,new(2,walk,0,camera),0,0)!=null &&
            monitor.Reject(state,new(1,walk,0,camera),0,225)==null && monitor.Drop &&
            monitor.Reject(state,new(1,walk,0,camera with {Frames=4}),.2,12)==null && !monitor.Drop &&
            monitor.Reject(state,new(1,new(Op.Wait,"missing"),0),.3,0)==null && monitor.Drop,
            "wrong reply, image expired in transit and brief loss");
        Check(monitor.Reject(state,new(1,walk,0,camera with {Frames=4}),.4,12)==null && monitor.Drop,
            "old capture cannot unlock dispatch");
        camera=camera with {Frames=5};
        Check(monitor.Reject(state,new(1,walk,0,camera),.5,12)==null && !monitor.Drop,
            "new capture releases hold");
        Check(monitor.Reject(state,new(1,walk,0,camera),1,225)==null && monitor.Drop &&
            monitor.Reject(state,new(1,walk,0,camera),4,225)==null && monitor.Drop &&
            monitor.Reject(state,new(1,walk,0,camera),9,225)==null && monitor.Drop,
            "sustained late frames keep movement blocked without ending run");
        Check(monitor.Reject(state,new(1,walk,0,camera with {Frames=6}),10,15)==null && monitor.Drop &&
            monitor.Reject(state,new(1,walk,0,camera with {Frames=7}),10.1,225)==null && monitor.Drop &&
            monitor.Reject(state,new(1,walk,0,camera with {Frames=8}),10.2,15)==null && monitor.Drop &&
            monitor.Reject(state,new(1,walk,0,camera with {Frames=9}),10.3,15)==null && !monitor.Drop,
            "lost confirmation requires two new timely images");
        Check(!FieldSafety.Allowed(state,walk with {JumpExit=hero}) &&
            !FieldSafety.Allowed(state,walk with {Point=hero with {X=float.NaN}}) &&
            FieldSafety.Allowed(state,new(Op.Interact,"meet",10,12)) &&
            !FieldSafety.Allowed(state,new(Op.Interact,"unknown",10,13)) &&
            FieldSafety.Allowed(state with {Ui=new(Pane.Offer,10)},new(Op.Accept,"quest",10)) &&
            !FieldSafety.Allowed(state,new(Op.Accept,"quest",10)) &&
            !FieldSafety.Allowed(state,new(Op.Claim,"reward",10)) &&
            FieldSafety.Allowed(state,new(Op.Heal,"buff",Spell:1126)),"action boundaries");
        var strike=new ActionPlan(Op.Cast,"defend",Id:9,Spell:5176);
        var foe=new Actor(9,10,hero,1,Hostile:true,Attacker:true);
        var ambush=state with {Units=[foe],Combat=true};
        Check(FieldSafety.Allowed(ambush,strike) && !FieldSafety.Allowed(ambush,walk) &&
            !FieldSafety.Allowed(ambush with {Units=[foe with {Attacker=false}]},strike) &&
            !FieldSafety.Allowed(state,strike),"no unverified pulls");
        var questFoe=foe with {Attacker=false,Health=80,Pos=hero with {X=hero.X+20}};
        var hunt=state with {Units=[questFoe],Vitals=state.Vitals! with {Mark=true,MaxHealth=300},
            Journal=[new(11,Stage.Active)],Work=[new(11,1,0,1,[10],[],[])]};
        var open=strike with {Quest=11,Forecast=new(4,20,30,15,0,0,1,100,
            [hero with {X=hero.X-8},hero with {X=hero.X-16},hero with {X=hero.X-24}])};
        Check(FieldSafety.Allowed(hunt,open) && !FieldSafety.Allowed(hunt,open with {Forecast=null}) &&
            !FieldSafety.Allowed(hunt with {Hp=42},open) &&
            !FieldSafety.Allowed(hunt with {Units=[questFoe,questFoe with {Id=25}]},open) &&
            !FieldSafety.Allowed(hunt,open with {Quest=12}) &&
            !FieldSafety.Allowed(hunt,new(Op.Sell,"sell")),"single verified quest enemy only");
        Check(FieldSafety.Allowed(hunt with {Ui=new(Pane.Reward,11),Journal=[new(11,Stage.Ready)]},
                new(Op.Claim,"claim",11)) &&
            !FieldSafety.Allowed(hunt with {Ui=new(Pane.Reward,11)},new(Op.Claim,"claim",11)),
            "only claim a quest that is ready");
        string key=Guid.NewGuid().ToString("N");
        var lane=new ExecutionLane(key);
        bool excluded=false;
        try {using var second=new ExecutionLane(key);}
        catch(InvalidOperationException){excluded=true;}
        Check(excluded,"two owners");
        int sent=0;
        var next=state with {Seq=2,Time=.025};
        Receipt Dispatch(bool stopped)=>lane.Run(state,next,new(1,walk,1,camera),25,false,
            _=>{sent++;return "walk";},cancelled:()=>stopped);
        var recovering=new FieldSafety();
        Check(recovering.Reject(state,new(1,walk,0,camera),0,15)==null &&
            recovering.Reject(state,new(1,new(Op.Halt,"missing"),0),.4,15)==null && recovering.Drop,
            "hold before manual stop");
        Check(Dispatch(true).Effect=="stopped" && sent==0,"stop before dispatch");
        lane.Dispose();
        camera=camera with {Frames=6};
        Check(recovering.Reject(state,new(1,walk,0,camera),15,15)==null && recovering.Drop &&
            recovering.Reject(state,new(1,walk,0,camera with {Frames=7}),15.1,15)==null && !recovering.Drop &&
            Dispatch(false).Effect=="stopped" && sent==0,"long camera recovery cannot undo manual stop");
        using var successor=new ExecutionLane(key);
        Console.WriteLine("F3.1 field safety passed");
    }
}
