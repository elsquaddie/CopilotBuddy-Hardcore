using System.Diagnostics;

internal static partial class ExpeditionTests
{
    internal static void Cancel()
    {
        Pilot.UseLocalIndex();
        foreach(bool flag in new[]{false,true})
        {
            using var entered=new ManualResetEventSlim();
            using var release=new ManualResetEventSlim();
            var (world,d,planner)=OneOrder(flag?1:0,1305,s=>(a,b)=>{
                entered.Set();
                if(!release.Wait(TimeSpan.FromSeconds(8))) throw new InvalidDataException("Unreleased test route");
                return new TripPath(a.Distance(b),0,0,0,true);
            });
            using var planning=planner;
            using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
            var stop=new RunShutdown();
            planner.Bind(stop);
            int sent=0,late=0;
            world.Advance(.1,.1);
            var start=world.Observe(1);
            var waiting=d.Step(start);
            Require(waiting.Op==Op.Wait && entered.Wait(TimeSpan.FromSeconds(3)) && planner.Calculation!=null,
                "no search pending");
            var work=planner.Calculation!;
            try
            {
                world.Ambush();
                world.Advance(.2,.1);
                var incoming=world.Observe(2) with {Combat=flag};
                long startTime=Stopwatch.GetTimestamp();
                var defense=d.Step(incoming);
                double latency=Stopwatch.GetElapsedTime(startTime).TotalMilliseconds;
                Require(!work.IsCompleted && planner.Interruptions>0 && planner.Active==null &&
                    defense.Op is Op.Focus or Op.Cast or Op.Melee &&
                    incoming.Units.Any(u=>u.Attacker && u.Id==defense.Id),"defense waited for geometry");
                Receipt Send(Snapshot s,ActionPlan action)=>lane.Run(s,world.Observe(s.Seq+1) with {Combat=s.Combat},new(s.Seq,action,0),0,false,a=>{
                    sent++;if(stop.Stopped)late++;
                    return world.Apply(s,a);
                },()=>s.Time,cancelled:()=>stop.Stopped);
                var receipt=Send(incoming,defense);
                Console.WriteLine($"first flag={flag} op={defense.Op} allowed={FieldSafety.Allowed(incoming,defense)} effect={receipt.Effect} sent={sent}");
                Require(receipt.Issued && sent==1,"no first-tick defense");
                world.Advance(.3,.1);
                var next=world.Observe(4);
                var opening=d.Step(next);
                Require(opening.Op is Op.Cast or Op.Melee && FieldSafety.Allowed(next,opening),"focus without response");
                // A real defensive command is already on the boundary when
                // the owner cancels. Neither producer nor adapter may resume.
                stop.Request("manual");
                Require(!work.IsCompleted && Send(next,opening).Effect=="stopped","dispatch survived Stop");
                Require(d.Step(next with {Seq=6,Time=.4}).Op==Op.Stop && !planner.Enabled,"owner did not cancel planner");
                release.Set();
                Require(work.Wait(TimeSpan.FromSeconds(3)),"search did not retire");
                planner.SetEnabled(true);
                for(int i=6;i<=12;i+=2)
                {
                    world.Advance(.3+(i-4)*.05,.1);
                    var frame=world.Observe(i+2);
                    Require(d.Step(frame).Op==Op.Stop && Send(frame,opening).Effect=="stopped",
                        "resumed after Stop");
                }
                Require(planner.Applied==0 && !planner.Enabled && sent==1 && late==0,"late publication");
                Console.WriteLine($"cancel flag={flag} pending=True next={defense.Op} receipt={receipt.Effect} "+
                    $"wallMs={latency:F3} simulatedTicks=0 prepared={opening.Op} postStop={late}/5 active={planner.Enabled}");
            }
            finally {release.Set();}
        }
        RejectStale();
        DisableInFlight();
    }

    private static void DisableInFlight()
    {
        var (world,d,engine)=OneOrder(0,1301);
        using var planner=engine;
        int q=d.Agenda.Primary;
        bool walked=false,released=false;
        double time=0;
        for(int i=1;i<650 && !world.Won;i++)
        {
            time=i*.1;
            world.Advance(time,.1);
            var s=world.Observe(i);
            if(world.Won) break;
            var action=d.Step(s);
            planner.Calculation?.Wait(TimeSpan.FromSeconds(3));
            var effect=world.Apply(s,action);
            if(!walked && effect=="walk")
            {
                Require(planner.Active is {Leaf.Kind:TripKind.Gather},"no activated expedition");
                planner.SetEnabled(false);
                walked=true;
            }
            else if(walked && !released && effect=="walk")
            {
                released=planner.Active==null && d.Agenda.Primary==q && s.Status(q)==Stage.Active &&
                    d.Destination?.Quest==q && !d.Atlas!.Tasks.Journey.TerrainEnabled;
                Require(released,"changed objective after restoring default choice");
            }
        }
        Console.WriteLine($"switch activeWalk={walked} defaultWalk={released} q={q} paid={world.Paid.Length} "+
            $"work={world.Progress} t={time:F1} yards={world.Distance:F1} minHp={world.MinHp}");
        Require(walked && released && world.Won && world.Progress==1 && world.Paid.Single()==q &&
            world.Inventory?.Received==1 && world.BadCommands==0,"switch lost accepted work");
    }

    private static void RejectStale()
    {
        foreach(string change in new[]{"map","goal","position","progress","disabled","manual","revision"})
        {
            using var entered=new ManualResetEventSlim();
            using var release=new ManualResetEventSlim();
            var (world,d,engine)=OneOrder(0,1304,s=>(a,b)=>{
                entered.Set();
                if(!release.Wait(TimeSpan.FromSeconds(8))) throw new InvalidDataException("stale fixture");
                return new TripPath(a.Distance(b),0,0,0,true);
            });
            using var planner=engine;
            var s=world.Observe(1) with {Time=.1};
            d.Atlas!.Observe(s,false);
            int parent=d.Agenda.Primary;
            var initial=planner.Suggest(s,parent,_=>true,true,0);
            Require(initial?.Waiting==true && entered.Wait(TimeSpan.FromSeconds(3)),"test not running");
            var job=planner.Calculation!;
            release.Set();
            Require(job.Wait(TimeSpan.FromSeconds(3)),"test worker stalled");
            var revised=s with {Seq=2,Time=.2};
            int desired=parent;
            switch(change)
            {
                case "map":revised=revised with {Map=0};break;
                case "goal":desired=0;break;
                case "position":revised=revised with {Pos=s.Pos with {X=s.Pos.X+22}};break;
                case "progress":revised=revised with {Work=[],Journal=[new(parent,Stage.Ready)]};break;
                case "disabled":planner.SetEnabled(false);break;
                case "manual":d.Atlas!.Tasks.Apply(revised,new("Work",parent,s.Work![0].Sites[0],0,0));break;
                case "revision":planner.WorldChanged("bridge");break;
            }
            if(change=="manual") d.Step(revised);
            else Require(planner.Suggest(revised,desired,_=>true,true,0)?.Leg==null,"late result accepted");
            Require(planner.Active==null && planner.Applied==0 && d.Agenda.Primary==parent &&
                (change!="manual" || d.Atlas!.Tasks.Selected?.Quest==parent),"lost authoritative owner on "+change);
            if(change=="disabled")
            {
                var fallback=d.Step(revised);
                Require(fallback.Op==Op.Walk && FieldSafety.Allowed(revised,fallback) &&
                    fallback.Quest==parent && d.Agenda.Primary==parent,"disable discarded obligation");
            }
            Console.WriteLine($"discard reason={change} applied={planner.Applied} primary={d.Agenda.Primary} " +
                $"generation={planner.Version} selected={d.Atlas!.Tasks.Selected?.Quest}");
        }
    }
}
