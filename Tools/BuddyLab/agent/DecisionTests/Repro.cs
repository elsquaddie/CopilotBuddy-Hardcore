// Isolated AL review. Requires the original local AK JSONL, world index, DB and maps.
// Synthetic next frames and a spy only. The game, Bridge and network are not started.
// Place in agent/DecisionTests; add before the first top-level branch in Program.cs
// if(args is ["--review"]) { BuddyLabReview.Run(); return; }
// Build DecisionTests in Release and run its DLL with --review, BUDDYLAB_ROOT, BUDDYLAB_MAPS.
// Exit 1 reports reproduced conflicts. InvalidDataException means a fixture precondition failed.
internal static class BuddyLabReview
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException(reason);
    }

    private static Director Player(Snapshot s)
    {
        var d=new Director(false,rite:true,autonomous:true,experience:CombatExperience.Empty()){FieldQuests=true};
        Check(SpinWait.SpinUntil(()=>{d.Warm(s);return d.Ground(s)!=null;},TimeSpan.FromSeconds(8)),
            "Missing terrain");
        return d;
    }

    // Mirror Bridge/Agent.cs: field profile enabled, ordinary session, no pause,
    // valid identity, no blocked UI or mode change, fresh synthetic camera frame.
    // No real controls. An invocation is NOT evidence of a successful server cast.
    private static int Sends(Snapshot s,Snapshot f,ActionPlan action,bool cancelled=false)
    {
        Check(s.Window==FieldWindow.Normal && f.Window==FieldWindow.Normal &&
            FieldSafety.Eligible(s) && FieldSafety.Eligible(f),"expected valid foreground observations");
        var profile=new FieldSafety();
        var answer=new Answer(s.Seq,action,1,new Vision(10,40,5,0,0,0,0,0,0,false));
        double ms=(f.Time-s.Time)*1000;
        Check(profile.Reject(s,answer,20,ms)==null,"field profile rejected planned action");
        bool stale=profile.Drop || !ExecutionLane.SameWindow(s,f,action) || !FieldSafety.Allowed(f,action) ||
            s.Parking!=f.Parking && !FieldSafety.Defending(f);
        using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
        int calls=0;
        var result=lane.Run(s,f,answer,ms,stale,a=>{calls++;return "cast";},()=>f.Time,false,()=>cancelled);
        Console.WriteLine($"{action.Op} {action.Spell}, {s.Hp}% -> {f.Hp}%, {ms:F0} ms, " +
            $"allowed={FieldSafety.Allowed(f,action)}, sends={calls}, spy={result.Effect}");
        return calls;
    }

    private static bool Combat(Snapshot close)
    {
        // Stress case only. The abrupt HP drop and potion stock were not observed.
        var s=close with {Last=null,Medicine=new MedicalStock(Potion:118,Potions:2,PotionReady:true),
            Units=close.Units.Where(u=>!u.Attacker || u.Entry==2959).ToArray()};
        var d=Player(s);
        var cast=d.Step(s);
        Check(cast is {Op:Op.Cast,Spell:5177,Forecast:null} && FieldSafety.Allowed(s,cast),"expected Wrath");
        var f=s with {Time=s.Time+.1,Seq=s.Seq+1,Hp=31,HealthPoints=(int)Math.Ceiling(s.Vitals!.MaxHealth*.31),
            Units=close.Units.Select(u=>u with {Rooted=false}).ToArray()};
        Check(Sends(s,f with {Time=s.Time+.3},cast)==0,"age guard failed");
        Check(Sends(s,f,cast,true)==0,"manual stop failed");
        Check(Sends(s,f with {Vitals=f.Vitals! with {Stunned=true}},cast)==0,"stun guard failed");
        Check(Sends(s,s with {Time=f.Time,Seq=f.Seq},cast)==1,"unchanged control failed");
        var two=s with {Units=f.Units};
        var split=Player(two).Step(two);
        Check(split is {Op:Op.Cast,Spell:339} && Sends(two,f,split)==0,"fresh root veto failed");
        int staleCalls=Sends(s,f,cast);
        // Compare against a fresh decision before any real effect or receipt.
        var rescue=d.Step(f);
        Console.WriteLine($"fresh decision = {rescue.Op} item {rescue.Item}");
        Check(rescue is {Op:Op.Potion,Item:118} && FieldSafety.Allowed(f,rescue),"expected fresh rescue");
        return staleCalls>0;
    }

    private static (ActionPlan,Snapshot) Route(Director d,Snapshot s)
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

    private static bool Visit(Dictionary<long,Snapshot> frames)
    {
        var raw=frames[15690];
        var site=raw.Sources!.Single(x=>x.Entry==2908 && x.TurnIn);
        var d=Player(frames[15600]);
        d.Agenda.BeginReturn(frames[15600],749);
        var tasks=d.Atlas!.Tasks;
        // Warm the same Director from real prior observations without recycling AK receipts.
        // Index queries are asynchronous. Synthetic wall waits do not advance game time.
        foreach(var q in new long[]{15600,15620,15640,15660,15680})
        {
            d.Step(frames[q] with { Last=null });
            Console.WriteLine($"approach frame {q}, XP options={tasks.Options.Count(o=>o.Stop.Kind=="Experience")}");
            if(tasks.Options.Any(o=>o.Stop.Kind=="Experience")) break;
            Thread.Sleep(400);
        }
        var (a,at)=Route(d,raw);
        if(a.Op==Op.Halt) (a,at)=Route(d,at with {Seq=at.Seq+1,Time=at.Time+.14,Motion=null,Last=null,Moving=false});
        Check(a.Op==Op.Walk && a.GuardedSource==site.Id && a.Quest==749 && FieldSafety.Allowed(at,a),
            "missing guard approach: "+a.Op+" "+a.Reason);
        var guard=at.Units.Single(u=>u.Id==a.Id);
        // As in GuardedSites: simulate arrival and clear spell sight. This is not a recorded fight.
        var platform=d.Ground(at)!.Ground(GuardPosition.Vantage(at,guard)!.Value);
        var position=at with {Seq=at.Seq+30,Time=at.Time+3,Pos=platform,Moving=false,Last=null,Motion=null,
            Units=at.Units.Select(u=>u.Id==guard.Id?u with {Sight=true}:u).ToArray()};
        var xp=tasks.Options.Where(o=>o.Stop.Kind=="Experience").ToArray();
        Console.WriteLine($"available XP options = {xp.Length}");
        Check(xp.Length>0,"missing offered XP options");
        tasks.Receive(position,"review",new TaskRequest("review",position.Map,at.Seq,DateTimeOffset.UtcNow,
            "review-ticket",xp[0].Stop.Key));
        Check(tasks.Pending(position)?.Kind=="Experience","request not accepted");
        for(int i=0;i<8;i++)
        {
            var old=d.Step(position);
            Console.WriteLine($"primary={d.Agenda.Primary} pending={tasks.Pending(position)?.Kind} " +
                $"selected={tasks.Selected?.Kind} action={old.Op} quest={old.Quest} guard={old.Id==guard.Id}");
            if(tasks.Pending(position)==null) return false;
            if(old.Op==Op.Cast && old.Id==guard.Id && old.Quest==749)
                return Sends(position,position with {Seq=position.Seq+1,Time=position.Time+.04},old)>0;
            if(old.Op==Op.Wait && old.Reason.Contains("видимости"))
                position=position with {Seq=position.Seq+4,Time=position.Time+.3};
            else if(old.Op==Op.Walk && old.Id==guard.Id && FieldSafety.Allowed(position,old))
                position=position with {Pos=old.Point!.Value,Seq=position.Seq+12,Time=position.Time+1};
            else return false;
        }
        throw new InvalidDataException("guard approach inconclusive");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        long[] ids=[15600,15620,15640,15660,15680,15690,22383];
        var path=Path.Combine(Paths.Root,"datasets","agent","field-20261221-124132.jsonl");
        var tags=ids.Select(id=>$"\"frame\":{{\"Seq\":{id},").ToArray();
        var rows=FieldReview.Lines(path).Where(line=>tags.Any(line.Contains)).Select(FieldRow.Read)
            .Where(r=>r.Mode=="f31" && ids.Contains(r.Frame.Seq)).Take(ids.Length).ToArray();
        Check(rows.Length==ids.Length && rows.Select(r=>r.Session).Distinct().Count()==1,"missing or mixed records");
        var frames=rows.ToDictionary(r=>r.Frame.Seq,r=>r.Frame);
        bool lateAttack=Combat(frames[22383]);
        bool queuedPriority=Visit(frames);
        Console.WriteLine($"Wrath during rescue = {lateAttack}, guard cast with pending XP = {queuedPriority}");
        if(lateAttack || queuedPriority) Environment.ExitCode=1;
    }
}
