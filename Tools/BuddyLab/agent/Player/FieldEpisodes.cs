// One instance per Director/session. Never persists a command or a route.
internal sealed class FieldEpisodes
{
    internal sealed class Body(Actor unit,int life,Snapshot s,int parent,long episode)
    {
        internal readonly int Life=life, Parent=parent;
        internal readonly long Episode=episode;
        internal readonly double Deadline=s.Time+105;
        internal Actor Unit=unit;
        internal double Seen=s.Time,Retry,BlockedSince=double.NaN;
        internal int Attempts;
        internal bool Objective=s.Objective(unit),Closed;
        internal string State="observed";
        internal Point? Approach;
        internal string Key=>$"{Parent}/{Episode}/{Unit.Id}/{Life}";
        internal bool Active(double now)=>!Closed && now<Deadline;
    }
    internal sealed record Job(long Id,int Parent,ulong Target,int Quest,string Why,Point Origin,double Since)
    {
        internal string State="preparing";
        internal double Progress=Since;
        internal int Attempts;
    }
    private readonly Dictionary<ulong,Body> bodies=[];
    private int generation;
    private int map=-1,owner,diversions,clears;
    private double started,last,cost;
    private long serial;
    private Job? current;
    private Snapshot? previous;
    private (Snapshot Before,Receipt Receipt)? pending;
    private readonly List<string> transitions=[];
    private void Changed(string value)
    {
        if(transitions.Count<8) transitions.Add(value);
    }
    private double ambiguousUntil;
    internal bool Deferred(Actor u,double now)=>Find(u.Id) is {} b &&
        (!b.Active(now) || (b.State is "corridor" or "deferred" or "bags") && b.Retry<=now);
    private int? progress;
    internal IEnumerable<Body> Bodies=>bodies.Values;
    internal Body? Find(ulong id)=>bodies.GetValueOrDefault(id);
    internal bool MayDivert(Snapshot s,int primary)=>primary==0 || owner!=primary ||
        diversions<2 && cost<35 && s.Time-started<75;
    internal int Pinned(Snapshot s,int primary)=>primary!=0 && primary==owner && s.Time-started<75 &&
        s.Status(primary)==Stage.Active && !s.CanTurnIn(primary) &&
        (current!=null || bodies.Values.Any(b=>b.Active(s.Time) && s.Time-b.Seen<3)) ? primary:0;
    internal bool Diverted=>current is {} job && (job.Quest!=owner || job.Why=="clear");
    internal bool MayClear=>clears<2 && cost<50;
    internal bool Waiting(Snapshot s)=>pending is {} p && s.Time-p.Receipt.At<.65 &&
        !s.Units.Any(u=>u.OwnLoot && u.Id==p.Receipt.Command.Id);
    internal void Begin(Snapshot s,int primary,Actor target,int quest,string reason)
    {
        if(current?.Target==target.Id) return;
        current=new(++serial,primary,target.Id,quest,reason,s.Pos,s.Time);
        Changed($"begin {current.Id} {target.Id} quest={quest} {reason}");
    }
    internal void Note(Body b,string state,double retry=0,bool done=false)
    {
        if(state==b.State && !done) return;
        if(state!=b.State) Changed($"loot {b.Key} {state} retry={retry:F1} until={b.Deadline:F1} attempts={b.Attempts}");
        b.State=state;b.Retry=retry;b.Closed=done;
    }
    internal ActionPlan Describe(Snapshot s,ActionPlan a)
    {
        if(transitions.Count==0) return a;
        var note=$"{s.Map}/{owner}/{current?.Id??serial} {string.Join(" | ",transitions)} cost={cost:F1}s age={s.Time-started:F1}s";
        transitions.Clear();
        return a with {Episode=note};
    }
    internal void Observe(Snapshot s,int primary)
    {
        if(map!=s.Map || s.Dead || s.Blocked)
        {
            clears=0;cost=0;ambiguousUntil=0;diversions=0;bodies.Clear(); previous=null; pending=null; current=null;progress=null;map=s.Map;
            if(s.Dead || s.Blocked) return;
        }
        if(s.LinkRecovering) {pending=null;previous=null;return;}
        int state=primary==0?0:FieldProgress.State(s,primary);
        if(primary!=owner || progress!=state)
        {
            owner=primary; progress=state;started=s.Time;cost=0;diversions=0;
            if(primary!=current?.Parent) current=null;
            if(primary>0) Changed($"anchor {primary}");
        }
        if(current!=null || bodies.Values.Any(b=>b.Active(s.Time) && b.Seen==last && b.State!="corridor"))
            cost+=Math.Clamp(s.Time-Math.Max(last,started),0,2);
        last=s.Time;
        Receipt? sent=previous!=null && s.Last is {Issued:true} r && r.Seq==previous.Seq?r:null;
        TrackFight(s,sent);
        ReadLoot(s,sent);
        foreach(var u in s.Units)
        {
            if(u.Id==0) continue;
            if(!u.Dead)
            {
                if(bodies.Remove(u.Id,out var old)) Note(old,"respawn",done:true);
                continue;
            }
            if(!u.OwnLoot)
            {
                if(Find(u.Id) is {Closed:false} lost && pending?.Receipt.Command.Id!=u.Id) Note(lost,"right-lost",done:true);
                continue;
            }
            if(!bodies.TryGetValue(u.Id,out var b))
            {
                if(bodies.Count==32)
                {
                    var evict=bodies.Values.MinBy(x=>(!x.Closed,x.Objective,x.Seen))!;
                    Note(evict,"capacity",done:true); bodies.Remove(evict.Unit.Id);
                }
                bodies.Add(u.Id,b=new(u,++generation,s,primary,serial));
                Changed($"own {b.Key} expected=loot");
            }
            b.Unit=u;b.Seen=s.Time;b.Objective=s.Objective(u);
        }
        foreach(var b in bodies.Values)
            if(!b.Closed && !b.Active(s.Time)) Note(b,"expired",done:true);
        if(!bodies.Values.Any(b=>!b.Closed)) clears=0;
        previous=s;
    }
    private void TrackFight(Snapshot s,Receipt? sent)
    {
        if(current is not {} task) return;
        if(sent is {Command.Op:Op.Cast} && sent.Command.Id==task.Target && task.State=="preparing")
        {
            task.State="sent";task.Attempts++;task.Progress=s.Time;
            Changed($"sent {sent.Seq} target={task.Target}");
            if(task.Why=="clear") clears++;
            else if(task.Parent!=task.Quest) diversions++;
        }
        var mob=s.Units.FirstOrDefault(u=>u.Id==task.Target);
        if(mob is {Attacker:true,Dead:false} && task.State!="contact")
        {
            task.Progress=s.Time;task.State="contact";Changed($"contact {task.Target}");
        }
        if(mob?.Dead==true || !s.Combat && s.Time-task.Progress>6)
        {
            Changed(mob?.Dead==true?$"dead {task.Target}":$"unconfirmed {task.Target}");
            current=null;
        }
    }
    private void ReadLoot(Snapshot s,Receipt? sent)
    {
        if(sent is {Command.Op:Op.TakeLoot or Op.Interact} && Find(sent.Command.Id) is {} body &&
            previous is {} before && LootEvidence.Owned(before,sent.Command))
        {
            if(pending is {} older && Find(older.Receipt.Command.Id) is {} other)
            {
                Note(other,"unknown-overlap");ambiguousUntil=older.Receipt.At+3;
            }
            if(s.Time<ambiguousUntil) { Note(body,"unknown-overlap");pending=null;return; }
            pending=(before,sent);body.Attempts++;Note(body,"sent");
        }
        if(pending is not {} p || Find(p.Receipt.Command.Id) is not {} b) return;
        if(sent!=null && sent!=p.Receipt && LootEvidence.Competing(sent.Command.Op))
        {Note(b,"unknown-overlap");pending=null;return;}
        double age=s.Time-p.Receipt.At;
        string? outcome=age>3 ? age<=3.75 && LootEvidence.Empty(s,p.Receipt.Command)?"loot_empty":"unknown" :
            LootEvidence.Read(p.Before,s,p.Receipt.Command);
        if(outcome==null) return;
        if(outcome=="loot_partial" && s.Ui.Pane!=Pane.Loot)
        {Note(b,outcome);return;}
        Note(b,outcome,done:outcome is "loot_received" or "loot_empty");
        pending=null;
    }
}
