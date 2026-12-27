// One instance per Director/session. Never persists a command or a route.
internal sealed partial class FieldEpisodes
{
    internal sealed class Body(Actor unit,int life,Snapshot s,int parent,long episode,
        long node,long source,long revision,bool clear,double until)
    {
        internal readonly int Life=life, Parent=parent;
        internal readonly int Map=s.Map,Zone=s.Zone;
        internal readonly long Episode=episode,Node=node,Source=source,Revision=revision;
        internal readonly bool FromClear=clear;
        internal readonly double Deadline=until;
        internal Actor Unit=unit;
        internal double Seen=s.Time,Retry,BlockedSince=double.NaN;
        internal int Attempts;
        internal bool Objective=s.Objective(unit);
        internal bool Yielded;
        internal double ReturnSeconds,QuoteUntil;
        internal Point? QuotedFrom,QuotedTo,QuotedResume;
        internal bool Closed=>Terminal!=null;
        internal string Access="observed";
        internal string? Transfer,Terminal;
        internal string State=>Terminal??Transfer??Access;
        internal Point? Approach;
        internal string Key=>$"{Map}/{Parent}/{Episode}/{Unit.Id}/{Life}";
        internal bool Active(double now)=>!Closed && now<Deadline;
    }
    internal sealed record Job(long Id,int Parent,ulong Target,int Quest,string Why,Point Origin,double Since,
        long Source,long Revision,int Map,int Zone)
    {
        internal string State="preparing";
        internal double Progress=Since;
        internal int Attempts;
    }
    private readonly Dictionary<ulong,Body> bodies=[];
    private int generation;
    private int map=-1,owner,clears;
    internal StrategicProgress Budget {get;}=new();
    private double cost=>Budget.Parent?.Spent??0;
    private double age=>Budget.Parent?.SinceResult??0;
    private ObjectiveProgress? report;
    private ServiceSignal? service;
    private long serial,revision;
    private Job? current;
    private Snapshot? previous;
    private (Snapshot Before,Receipt Receipt,bool Partial)? pending;
    private readonly List<string> transitions=[];
    private long observed=-1;
    private string? frameNote;
    private void Changed(string value,bool important=false)
    {
        if(transitions.Count<8) transitions.Add(value);
        else if(important) transitions[^1]=value;
    }
    private double ambiguousUntil;
    internal bool Deferred(Actor u,double now)=>Find(u.Id) is {} b &&
        (!b.Active(now) || (b.Access is "corridor" or "deferred" or "bags" or "route") && b.Retry<=now);
    internal IEnumerable<Body> Bodies=>bodies.Values;
    internal Body? Find(ulong id)=>bodies.GetValueOrDefault(id);
    internal bool MayDivert(Snapshot s,int primary)=>Budget.MayDivert(s,primary);
    internal int Pinned(Snapshot s,int primary)=>primary!=0 && primary==owner && age<ObjectiveBudget.ReviewAge &&
        s.Status(primary)==Stage.Active && !s.CanTurnIn(primary) &&
        (current!=null || bodies.Values.Any(b=>b.Active(s.Time) && s.Time-b.Seen<3)) ? primary:0;
    internal bool Diverted=>Budget.Voluntary || current is {} job && (job.Quest!=owner || job.Why=="clear");
    internal bool MayClear=>clears<2 && cost<50;
    internal bool Waiting(Snapshot s)=>pending is {} p && s.Time-p.Receipt.At<.65 &&
        !s.Units.Any(u=>u.OwnLoot && u.Id==p.Receipt.Command.Id);
    internal void Begin(Snapshot s,int primary,Actor target,int quest,string reason,Body? forBody=null)
    {
        if(current?.Target==target.Id) return;
        if(current!=null) FightNote(current,"released","new-target");
        current=new(++serial,primary,target.Id,quest,reason,s.Pos,s.Time,forBody?.Node??anchor,revision,s.Map,s.Zone);
        AttachLife(target,current);
        FightNote(current,"preparing",reason);
        Changed($"begin {current.Id} {target.Id} quest={quest} {reason}");
    }
    internal void Note(Body b,string state,double retry=0,bool done=false)
    {
        if(b.Closed) return;
        if(done)
        {
            b.Terminal=state;
            if(state!="capacity" && lives.TryGetValue(b.Unit.Id,out var life) && life.Number==b.Life)
                life.Settled=true;
        }
        else if(state is "reachable" or "deferred" or "bags" or "corridor" or "recover" or "verify-right" or "route")
        {
            if(b.Access==state)
            {
                if(state is "verify-right" or "route") b.Retry=retry;
                return;
            }
            b.Access=state;b.Retry=retry;
        }
        else
        {
            if(b.Transfer==state) return;
            b.Transfer=state;
        }
        Changed($"loot {b.Key} {state} retry={retry:F1} until={b.Deadline:F1} attempts={b.Attempts}",done);
        BodyNote(b,state);
    }
    internal ActionPlan Describe(Snapshot s,ActionPlan a)
    {
        if(Budget.Parent is {Changed:true} account)
        {
            report=account.View();
            account.Published();
        }
        if(service is {} pause)
        {
            Changed($"service {pause.Reason} attempts={pause.Attempts} walked={pause.Walked:F1} until={pause.Until:F1}");
            service=null;
        }
        a=WithIdentity(s,a);
        a=DescribeTasks(s,a);
        if(report!=null) a=a with {Progress=report};
        if(transitions.Count==0) return frameNote==null?a:a with {Episode=frameNote};
        var note=$"{s.Map}/{owner}/{current?.Id??serial} {string.Join(" | ",transitions)} cost={cost:F1}s age={age:F1}s";
        transitions.Clear();
        frameNote=note;
        return a with {Episode=note};
    }
    internal void Select(Snapshot s,int primary)
    {
        if(primary==0 && Budget.Current is {Changed:true} active)
        {
            report=active.View();
            active.Published();
        }
        Budget.Select(s,primary);
        long next=Budget.Current?.Revision??0;
        if(owner==primary && revision==next) return;
        SelectRoot(s,primary,next);
        owner=primary;revision=next;
        if(current!=null && primary!=current.Parent){FightNote(current,"released","new-parent");current=null;}
        if(primary>0) Changed($"anchor {primary}");
    }
    internal void Service(ServiceSignal? signal)
    {
        if(signal==null) return;
        service=signal;
        Budget.Parent?.Note(signal.Reason,"service-readback-or-retry",signal.Until);
    }
    internal void Observe(Snapshot s,int primary,Goal? goal=null,float? left=null)
    {
        if(s.Seq<=observed) return;
        observed=s.Seq;
        taskEvents.Clear();released.Clear();Replan=false;
        lifeEvents.Clear();
        frameNote=null;
        report=null;
        Budget.Observe(s,primary,goal,left);
        Select(s,primary);
        if(map!=s.Map || s.Dead || s.Blocked)
        {
            Retire(s);
            lives.Clear();lifeEvents.Clear();
            clears=0;ambiguousUntil=0;bodies.Clear();previous=null;pending=null;current=null;map=s.Map;
            if(s.Dead || s.Blocked) return;
        }
        if(s.LinkRecovering)
        {
            if(pending!=null && Find(pending.Value.Receipt.Command.Id) is {} unresolved)
                Note(unresolved,"unknown-link");
            pending=null;previous=null;return;
        }
        Receipt? sent=previous!=null && s.Last is {Issued:true} r && r.Seq==previous.Seq?r:null;
        TrackLives(s,sent);
        TrackFight(s,sent);
        ReadLoot(s,sent);
        ObserveBodies(s);
        if(!bodies.Values.Any(b=>!b.Closed)) clears=0;
        previous=s;
    }
    private void TrackFight(Snapshot s,Receipt? sent)
    {
        if(current is not {} task) return;
        if(sent is {Command.Op:Op.Cast} && sent.Command.Id==task.Target && task.State=="preparing")
        {
            task.State="sent";task.Attempts++;task.Progress=s.Time;
            FightNote(task,"sent","issued");
            Changed($"sent {sent.Seq} target={task.Target}");
            if(task.Why=="clear") clears++;
        }
        var mob=s.Units.FirstOrDefault(u=>u.Id==task.Target);
        if(mob is {Attacker:true,Dead:false} && task.State!="contact")
        {
            task.Progress=s.Time;task.State="contact";Changed($"contact {task.Target}");
            FightNote(task,"contact","attacker");
        }
        if(mob?.Dead==true || !s.Combat && (s.Time-task.Progress>6 || s.Time-task.Since>35))
        {
            FightNote(task,mob?.Dead==true?"dead":"unconfirmed","review-corpse");
            Replan=true;
            Changed(mob?.Dead==true?$"dead {task.Target}":$"unconfirmed {task.Target}");
            current=null;
        }
    }
    private void ReadLoot(Snapshot s,Receipt? sent)
    {
        if(sent is {Command.Op:Op.TakeLoot or Op.Interact} && Find(sent.Command.Id) is {Closed:false} body &&
            previous is {} before && LootEvidence.Owned(before,sent.Command))
        {
            if(sent.Command.Identity?.Life is int expected && expected!=body.Life)
            {Note(body,"unknown-life");pending=null;return;}
            if(pending is {} previousAttempt && sent.At-previousAttempt.Receipt.At>LootEvidence.Window+LootEvidence.LateWindow)
            {
                if(Find(previousAttempt.Receipt.Command.Id) is {} stale) Note(stale,"loot_timeout");
                pending=null;
            }
            bool continuation=pending is {} active && active.Receipt.Command.Id==body.Unit.Id &&
                (active.Receipt.Command.Identity?.Life is not int previousLife || previousLife==body.Life);
            if(!continuation && pending is {} older && Find(older.Receipt.Command.Id) is {} other)
            {
                Note(other,"unknown-overlap");
                ambiguousUntil=Math.Max(older.Receipt.At,sent.At)+LootEvidence.Window+LootEvidence.LateWindow;
            }
            if(s.Time<ambiguousUntil) { Note(body,"unknown-overlap");pending=null;return; }
            // A retry has its own response window. Only a proven partial
            // transfer on this very life needs the original inventory baseline.
            pending=continuation && pending is {Partial:true} partial
                ? (partial.Before,sent,true) : (before,sent,false);
            body.Attempts++;Note(body,"sent");
        }
        if(pending is not {} p) return;
        if(Find(p.Receipt.Command.Id) is not {Closed:false} b){pending=null;return;}
        if(sent!=null && sent!=p.Receipt && LootEvidence.Competing(sent.Command.Op))
        {Note(b,"unknown-overlap");pending=null;return;}
        string? outcome=LootEvidence.Outcome(p.Before,s,p.Receipt.Command,p.Receipt.At,p.Partial);
        if(outcome==null) return;
        if(outcome is "loot_partial" or "expired" or "loot_no_capacity")
        {
            pending=(p.Before,p.Receipt,p.Partial || outcome=="loot_partial");
            Note(b,outcome);
            return;
        }
        if(outcome is "loot_received" or "loot_empty" && lives.GetValueOrDefault(b.Unit.Id) is {Contact:true,Dead:true,Right:true} life &&
            life.Number==b.Life) Budget.Find(b.Parent)?.Loot(b.Life,b.Unit.Entry,p.Before,s);
        Note(b,outcome,done:outcome is "loot_received" or "loot_empty");
        pending=null;
    }
}
