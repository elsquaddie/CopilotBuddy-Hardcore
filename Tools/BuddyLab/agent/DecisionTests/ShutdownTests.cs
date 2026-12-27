using System.Diagnostics;
using System.Text.Json;

// No game assemblies. Exercise the same ownership and cancellation boundary as Bridge.
internal static class ShutdownTests
{
    static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidOperationException(why);
    }

    static void Interrupted(bool duringRelease)
    {
        var sw=Stopwatch.StartNew();
        var run=new RunShutdown(()=>sw.Elapsed.TotalSeconds);
        int clicks=0,post=0;
        Exception? workerFault=null;
        using var ready=new ManualResetEventSlim();
        using var proceed=new ManualResetEventSlim();
        using var cancelling=new ManualResetEventSlim();
        var worker=new Thread(()=>
        {
            try
            {
                if(!run.BeginInput(OwnedInput.Click)) throw new InvalidOperationException("positive click denied");
                ready.Set();
                if(!proceed.Wait(3000)) throw new TimeoutException();
                try
                {
                    run.Release(OwnedInput.Click,()=>{
                        clicks++;
                        cancelling.Set();
                        Thread.Sleep(5000); // interrupted from a separate thread, as in TreeRoot.Stop
                    });
                }
                catch(ThreadInterruptedException ex)
                {
                    run.TryEnd("stopped",false,ex);
                }
                if(run.CanSend()) post++;
                run.Release(OwnedInput.Click,()=>clicks++);
                if(run.TryEnd("unknown",false)) post++;
            }
            catch(Exception e) {workerFault=e;}
        }){IsBackground=true};
        worker.Start();
        Check(ready.Wait(3000),"worker did not own click");
        if(!duringRelease) run.Request("manual_ticket");
        proceed.Set();
        Check(cancelling.Wait(3000),"release did not start");
        if(duringRelease) run.Request("host_stop_requested");
        worker.Interrupt();
        Check(worker.Join(4000) && workerFault==null,"worker failed "+workerFault);
        var item=run.Record();
        Check(item.Source==(duringRelease?"host_stop_requested":"manual_ticket") &&
            item.ReleaseError==nameof(ThreadInterruptedException) && item.Status=="stopped" &&
            item.RequestAtMs<=item.ClosingAtMs && item.ReleaseAtMs<=item.ClosingAtMs &&
            item.MovementAfter=="unknown" && !item.Parked && !run.CanSend() &&
            !run.BeginInput(OwnedInput.Click) && post==0 && clicks==1,"stop or cancellation lost");
        Console.WriteLine($"M01-07 interrupted workerEndMs={sw.Elapsed.TotalMilliseconds:F3} clicks={clicks} post={post} "+JsonSerializer.Serialize(item));
    }

    static void AdapterFault()
    {
        var sw=Stopwatch.StartNew();
        var run=new RunShutdown(()=>sw.Elapsed.TotalSeconds);
        int attempts=0,releases=0;
        try
        {
            if(run.BeginInput(OwnedInput.Click))
            {
                attempts++;
                throw new InvalidOperationException("simulated movement API failure");
            }
        }
        catch(InvalidOperationException failure)
        {
            Check(run.TryEnd("unknown",false,failure),"no terminal status");
            run.Release(OwnedInput.Click,()=>releases++);
        }
        run.Request("host_stop_callback");
        run.Release(OwnedInput.Click,()=>releases++);
        var item=run.Record();
        Check(item.Source==null && item.Error==nameof(InvalidOperationException) && item.ReleaseError==null &&
            item.Status=="unknown" && attempts==1 && releases==1 && !run.CanSend() && !item.Parked,
            "movement exception classified as a manual stop");
        Console.WriteLine($"M01-07 movement-fault attempts={attempts} releases={releases} "+JsonSerializer.Serialize(item));
    }

    static void Ownership()
    {
        var run=new RunShutdown();
        int forwards=0,attacks=0;
        run.Release(OwnedInput.Attack,()=>attacks++);
        Check(run.BeginInput(OwnedInput.Forward) && run.BeginInput(OwnedInput.Attack),"ownership");
        run.Release(OwnedInput.Forward,()=>forwards++);
        run.Release(OwnedInput.Forward,()=>forwards++);
        Check(run.BeginInput(OwnedInput.Forward),"new movement");
        run.Release(OwnedInput.Forward,()=>forwards++);
        run.Release(OwnedInput.Attack,()=>attacks++);
        run.Release(OwnedInput.Attack,()=>attacks++);
        var stop=new Answer(7,new(Op.Stop,"old"),0,Run:"old");
        Check(!run.Current("new",7,stop) && !run.Current("old",8,stop) &&
              !run.Current("old",7,stop with {Run=null}) && run.Current("old",7,stop),"reply binding");
        Check(!run.CanSend(()=>{run.Request("manual_ticket");return false;}) &&
            !run.Current("old",7,stop) && !run.CanSend() && forwards==2 && attacks==1,"late Stop or ownership");
        Console.WriteLine("M01-06 ownership forward=2/2 attack=1/1 oldSession=0 wrongSeq=0 valid=1 postStop=0");
    }

    static void DelayedEffect()
    {
        int shots=0,clicks=0,late=0;
        foreach(bool defense in new[]{true,false})
        foreach(double seconds in new[]{.249,.250,.251})
        {
            double t=1;
            var run=new RunShutdown(()=>t);
            run.BeginCommand(t,defense);
            Check(run.CanSend(),"initial dispatch");
            t+=seconds; // collision and withdrawal probes are synchronous in the adapter
            bool allowed=seconds<.25 || !defense && seconds==.25;
            if(run.CanSend()) shots++;
            else {Check(!allowed && run.Denial=="stale","stale shot");late++;}
            if(run.BeginInput(OwnedInput.Click)) clicks++;
            else Check(!allowed && run.Denial=="stale","stale movement");
            Check(run.Owns(OwnedInput.Click)==allowed && !run.Stopped,"stale consumed ownership or stopped session");
            run.BeginCommand(t,defense);
            Check(run.CanSend(),"new tick did not recover");
            t+=.5;
            Check(!run.CanSend(()=>{run.Request("manual_ticket");return false;}) && run.Denial=="stopped",
                "stale outranked Stop");
        }
        Check(shots==3 && clicks==3 && late==3,"late execution after probe");
        Console.WriteLine("M01-06 adapter delay 249/250/251ms shots=3/6 clicks=3/6 unauthorized=0 recovered=6/6");
    }

    private static void NestedEffect()
    {
        int sent=0;
        foreach(var variant in new[]{"ready","stale","stopped"})
        {
            double now=2;
            var run=new RunShutdown(()=>now);
            run.BeginCommand(now,false);
            string Apply()
            {
                if(variant=="stale") now+=.251;
                if(variant=="stopped") run.Request("manual_ticket");
                EffectVeto.Require(run,null);
                sent++;
                return "ready";
            }
            string outcome;
            try {outcome=Apply();}
            catch(EffectVeto denied){outcome=denied.Message;}
            Check(outcome==variant,"veto after service read");
        }
        Check(sent==1,"nested service sends");
        Console.WriteLine("M01-06 service: accepted=1 stale=0 stopped=0");
    }

    public static void Run()
    {
        NestedEffect();
        DelayedEffect();
        Ownership();
        Interrupted(false);
        Interrupted(true);
        AdapterFault();
    }
}
