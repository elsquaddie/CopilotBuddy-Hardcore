// This graph belongs to exactly one Director session. Only strategic
// counters are portable. Edges, actor rights and routes die with the session.
internal sealed partial class FieldEpisodes
{
    private long anchor;
    private readonly Dictionary<long,long> roots=[];
    private readonly List<TaskChange> taskEvents=[];
    private readonly List<ulong> released=[];
    private (long node,long parent,int quest)? interruption;
    private long returning;
    internal bool Replan {get;private set;}
    internal IReadOnlyList<ulong> Released=>released;
    internal bool Pending(Body b)=>pending?.Receipt.Command.Id==b.Unit.Id;
    private void Record(long node,long parent,int quest,long rev,int area,int zone,string kind,
        string effect,string gate,int priority,double until,string state,string why,string wake,
        int? life=null,double? retry=null)
    {
        var budget=Budget.Find(quest);
        taskEvents.Add(new(node,parent,quest,rev,area,zone,kind,effect,gate,priority,until,
            budget?.StartsLeft??0,budget?.TimeLeft??0,state,why,wake,life,retry));
    }
    private void SelectRoot(Snapshot s,int primary,long next)
    {
        if(anchor!=0)
        {
            var old=Budget.Find(owner);
            bool confirmed=old?.ConfirmedAt==s.Time || s.Status(owner)==Stage.Rewarded;
            Record(anchor,0,owner,revision,s.Map,s.Zone,"objective","work-or-journal","live-journal",1,
                s.Time,confirmed?"advanced":"suspended",old?.Reason??"review","journal-or-retry");
            if(confirmed && returning==anchor) returning=0;
        }
        if(primary==0){anchor=0;return;}
        if(!roots.TryGetValue(next,out anchor))
        {
            if(roots.Count>=64) roots.Remove(roots.Keys.Min());
            roots[next]=anchor=++serial;
        }
        Record(anchor,0,primary,next,s.Map,s.Zone,"objective","work-or-journal","live-journal",1,
            s.Time+Math.Max(0,ObjectiveBudget.ReviewAge-age),"active","journal","result-or-review");
    }

    private void FightNote(Job task,string state,string reason)
    {
        if(task.Parent>0 && (task.Parent!=task.Quest || task.Why=="clear")) returning=anchor;
        Record(task.Id,task.Source,task.Parent,task.Revision,task.Map,task.Zone,
            task.Why=="clear"?"clear":"encounter","contact-death-right","fresh-admission",3,
            task.Since+ObjectiveBudget.MaxDiversion,state,reason,"death-or-replan");
    }
    private void BodyNote(Body b,string reason)
    {
        var wake=b.Closed?"review-all":reason switch
        {
            "bags"=>"space-or-stack", "corridor"=>"patrol-or-route", "recover"=>"health-and-mana",
            "sent" or "loot_partial" or "loot_open"=>"inventory-or-closure", _=>"fresh-right"
        };
        Record(b.Node,b.Source,b.Parent,b.Revision,b.Map,b.Zone,"loot","inventory-or-confirmed-empty",
            "own-safe-room",2,b.Deadline,b.State,reason,wake,b.Life,b.Retry>0?b.Retry:null);
    }
    private ActionPlan DescribeTasks(Snapshot s,ActionPlan a)
    {
        bool threatened=s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead);
        if(threatened && interruption==null)
        {
            var parent=current?.Id??(pending is {} p?Find(p.Receipt.Command.Id)?.Node:null)??anchor;
            interruption=(++serial,parent,owner);
            Record(serial,parent,owner,revision,s.Map,s.Zone,"defense","safe","attacker-or-combat",4,
                s.Time,"active","threat","safe-snapshot");
        }
        if(!threatened && !s.LinkRecovering && !s.Dead && !s.Blocked && interruption is {} defense)
        {
            Record(defense.node,defense.parent,defense.quest,revision,s.Map,s.Zone,"defense","safe","attacker-or-combat",
                4,s.Time,"released","combat-clear","reread-journal");
            interruption=null;
        }
        if(returning!=0 && anchor==returning && !threatened && !s.LinkRecovering && a.Quest==owner &&
            a.Op is Op.Walk or Op.Cast or Op.Interact or Op.Gather or Op.Claim)
        {
            Record(anchor,0,owner,revision,s.Map,s.Zone,"objective","work-or-journal","live-journal",1,
                s.Time+Math.Max(0,ObjectiveBudget.ReviewAge-age),"resume-planned","reviewed","effect");
            returning=0;
        }
        return taskEvents.Count==0?a:a with {TaskEvents=taskEvents.ToArray()};
    }

    private void Retire(Snapshot s)
    {
        string reason=s.Dead?"death":s.Blocked?"blocked":"map-change";
        if(current!=null) FightNote(current,"released",reason);
        foreach(var b in bodies.Values)
        {
            Note(b,reason,done:true);
            released.Add(b.Unit.Id);
        }
        returning=0;interruption=null;
    }

    private void Remove(Body body,string reason)
    {
        Note(body,reason,done:true);
        released.Add(body.Unit.Id);
        bodies.Remove(body.Unit.Id);
        if(Pending(body)) pending=null;
    }
    private void ObserveBodies(Snapshot s)
    {
        foreach(var b in bodies.Values)
            if(!b.Closed && !b.Active(s.Time)) Note(b,"expired",done:true);
        foreach(var u in s.Units)
        {
            if(u.Id==0 || !bodies.TryGetValue(u.Id,out var old)) continue;
            if(!u.Dead || lives.GetValueOrDefault(u.Id)?.Number!=old.Life)
                Remove(old,u.Dead?"new-observation":"respawn");
            else if(!u.OwnLoot && !Pending(old)) Note(old,"right-lost",done:true);
        }
        foreach(var u in s.Units.Where(x=>x.Id!=0 && x.Dead && x.OwnLoot)
            .OrderByDescending(s.Objective).ThenByDescending(s.CanLoot).ThenBy(x=>x.Id))
        {
            if(!bodies.TryGetValue(u.Id,out var b))
            {
                var life=Identify(u,s.Time);
                if(!Reserve(s,u,life,out b)) continue;
                bodies.Add(u.Id,b);
                Changed($"own {b.Key} expected=loot");
                BodyNote(b,"observed");
            }
            b.Unit=u;b.Seen=s.Time;b.Objective=s.Objective(u);
        }
    }

    private bool Reserve(Snapshot s,Actor u,Life life,out Body body)
    {
        if(life.Node==0) life.Node=++serial;
        body=new(u,life.Number,s,life.Parent,life.Episode,life.Node,life.Attached?life.Episode:life.Root,
            life.Revision,life.FromClear,life.Deadline??s.Time+105);
        if(!body.Active(s.Time) || life.Settled) return false;
        if(bodies.Count<32) return true;
        // Do not evict a pending transaction. Equal candidates cannot displace
        // an older obligation on every frame just by changing enumeration order.
        var victim=bodies.Values.Where(b=>!Pending(b) && (b.Closed || bodyIsBetter(b)))
            .MinBy(b=>(!b.Closed,b.Objective,-b.Deadline));
        bool bodyIsBetter(Body old)=>!old.Objective && s.Objective(u) && old.Attempts==0;
        if(victim!=null)
        {
            if(lives.TryGetValue(victim.Unit.Id,out var evicted)) evicted.Overflow=true;
            Remove(victim,"capacity");
            return true;
        }
        if(!life.Overflow) Note(body,"capacity",done:true);
        life.Overflow=true;
        return false;
    }
}
