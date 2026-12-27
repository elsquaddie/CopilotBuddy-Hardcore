// Regional data is loaded off the control thread. Live positions and temporary
// hazards belong to a map and are discarded on zone transfers between maps.
internal sealed class HuntingGrounds
{
    private readonly Dictionary<ulong,(Actor view,double time)> seen=[];
    private readonly List<(Point pos,double until,bool routeOnly)> hazards=[];
    private readonly Dictionary<(int entry,Point point),double> searched=[];
    private readonly Dictionary<(int entry,Point point),double> guarded=[];
    // Negative observations are evidence of exploration, even if a long search
    // has not yet produced another quest item.
    public long Scans {get;private set;}
    private readonly List<(int entry,Point point,int level,double until)> tooStrong=[];
    private Task<AreaIndex>? index;
    private int map=-1;
    private double next;
    private (Goal goal,int entry)[] cached=[];
    private Task<(Goal goal,int entry)[]>? pending;
    private int revision,scheduled;
    private (int level,int groups,int work)? journal;
    private Point center;
    private double requested;
    private bool inline;
    public void Prime(int id,AreaIndex data)
    {
        map=id;
        index=Task.FromResult(data);
        inline=true;
    }
    // A completed area load is not yet a completed search. Between observation
    // ticks the planner must not leave the district on an empty initial cache.
    private bool awaitingIndex;
    public bool Loading=>pending!=null || index is {IsCompleted:false} ||
        awaitingIndex && index is {IsCompletedSuccessfully:true};

    public void Observe(Snapshot s)
    {
        if(s.Work==null || s.Guarding || s.Returning) return;
        if(map!=s.Map)
        {
            map=s.Map;
            inline=false;
            seen.Clear();
            hazards.Clear();
            searched.Clear();
            guarded.Clear();
            tooStrong.Clear();
            cached=[];
            pending=null;
            journal=null;
            revision++;
            next=0;
            int current=map;
            index=Task.Run(()=>AreaIndex.Load(current));
        }
        hazards.RemoveAll(h=>h.until<s.Time);
        foreach(var key in guarded.Where(p=>p.Value<=s.Time).Select(p=>p.Key).ToArray()) guarded.Remove(key);
        // Remember the observed resource, not the player's location when
        // turning away. Losing sight of the guards is not evidence of safety.
        foreach(var node in s.Resources??[])
        {
            if(node.Cache || !s.Work.Any(w=>w.Current<w.Need && w.Objects.Contains(node.Entry))) continue;
            var key=(node.Entry,node.Pos);
            if(s.Units.Any(u=>u.Hostile && !u.Dead &&
                Math.Min(u.Pos.Flat(node.Pos),s.Ahead(u).Flat(node.Pos))<Passage.Buffer(u)))
                guarded[key]=s.Time+180;
            else if(node.Pos.Distance(s.Pos)<=40) guarded.Remove(key);
        }
        if(searched.Count>0)
            foreach(var key in searched.Where(e=>e.Value<=s.Time).Select(e=>e.Key).ToArray())
                searched.Remove(key);
        tooStrong.RemoveAll(h=>h.until<=s.Time || s.Level!=h.level);
        foreach(var id in seen.Where(kv=>s.Time-kv.Value.time>90).Select(kv=>kv.Key).ToArray()) seen.Remove(id);
        foreach(var u in s.Units)
        {
            if(u.Dead) seen.Remove(u.Id);
            else if(u.Level>0 && (u.Hostile || u.Free || u.Attacker))
            {
                seen[u.Id]=(u,s.Time);
                if(!s.Work.Any(w=>w.Creatures.Contains(u.Entry))) continue;
                if(u.Free && !s.TooStrong(u) && u.Health>0)
                    tooStrong.RemoveAll(p=>p.entry==u.Entry && p.point.Flat(u.Pos)<20);
                else if(s.TooStrong(u))
                {
                    // This observation remains useful after leaving sight. A safe
                    // replacement, a level-up, or expiry makes the site eligible.
                    if(!tooStrong.Any(p=>p.entry==u.Entry && p.point.Flat(u.Pos)<15))
                    {
                        tooStrong.Add((u.Entry,u.Pos,s.Level,s.Time+240));
                        Scans++;
                    }
                }
            }
        }
        if(!s.Combat && !s.Units.Any(u=>u.Attacker && !u.Dead)) Schedule(s);
    }
    public void Avoid(Point point,double until,bool routeOnly=false)
    {
        hazards.Add((point,until,routeOnly));
        revision++;
        cached=[];
        next=0;
    }
    public bool Unsafe(Point point,double time,bool contact=false)=>hazards.Any(h=>
        (!contact || !h.routeOnly) && time<h.until && h.pos.Flat(point)<68);
    // One in-flight spatial query. The worker only sees immutable observations
    // and never accesses the live controls, mutable memory or the navigation mesh.
    private void Schedule(Snapshot s)
    {
        var hash=new HashCode();
        foreach(var p in s.Work!)
        {
            hash.Add(p.Quest);hash.Add(p.Item);hash.Add(p.Need);hash.Add(p.Current);
            foreach(int entry in p.Creatures) hash.Add(entry);
            foreach(int entry in p.Objects) hash.Add(entry);
        }
        var state=(s.Level,s.GroupMask,hash.ToHashCode());
        bool moved=center.Distance(s.Pos)>85;
        if(state!=journal || moved)
        {
            // Visibility can add/remove unrelated work. During the asynchronous
            // refresh keep only leads whose source is still needed on this map.
            cached=!moved && journal is { } old && old.level==s.Level && old.groups==s.GroupMask
                ? cached.Where(x=>x.entry!=0 && s.Wants(x.goal.Quest,Math.Abs(x.entry),x.entry<0)).ToArray()
                : [];
            center=s.Pos;
            journal=state;
            revision++;
            next=0;
        }
        Consume(s);
        awaitingIndex=s.Work.Length>0 && index is {IsCompleted:false};
        if(s.Time<next || pending!=null || s.Work.Length==0 || index is not {IsCompletedSuccessfully:true}) return;
        var data=index.Result;
        var memory=seen.Values.Select(x=>x.view).ToArray();
        var avoid=hazards.Select(h=>h.pos).ToArray();
        var excluded=tooStrong.ToArray();
        scheduled=revision;
        center=s.Pos;
        requested=s.Time;
        next=s.Time+1.5;
        if(inline) cached=Rank(data,s,memory,avoid,excluded);
        else pending=Task.Run(()=>Rank(data,s,memory,avoid,excluded));
    }

    private void Consume(Snapshot s)
    {
        if(pending is not {IsCompleted:true} result) return;
        pending=null;
        if(result.IsFaulted)
        {
            Console.Error.WriteLine("Area selection unavailable: "+result.Exception?.GetBaseException().Message);
            return;
        }
        if(scheduled==revision && s.Map==map && s.Pos.Distance(center)<=85 && s.Time-requested is >=0 and <=4)
            cached=result.Result;
        else next=0;
    }

    private static (Goal,int)[] Rank(AreaIndex index,Snapshot s,Actor[] seen,Point[] avoid,(int entry,Point point,int level,double until)[] excluded)
    {
        List<(Goal,int)> options=[];
        foreach(var part in s.Work!)
        {
            int id=part.Item!=0?part.Item:part.Creatures.Length>0?-part.Creatures[0]:-part.Objects.FirstOrDefault();
            string key=$"area{s.Map}/{part.Quest}/{id}/";
            var selected=index.Rank(part,s.Pos,s.Level,s.GroupMask,1800,seen,
                p=>!avoid.Any(q=>q.Flat(p)<68) && !excluded.Any(x=>part.Creatures.Contains(x.entry) && x.point.Flat(p)<22)).OrderBy(x=>x.Score).Take(20).ToArray();
            foreach(var a in selected)
                options.Add((new(Job.Search,part.Quest,a.Point,0,key+a.Key,a.Entry<0?3:5,a.Bias,Math.Max(0,-a.Entry))
                    {High=a.High,Strong=a.Strong},a.Entry));
            if(selected.Length==0 && !index.HasSources(part))
                for(int i=0;i<part.Sites.Length;i++)
                    options.Add((new(Job.Search,part.Quest,part.Sites[i],0,key+"profile"+i,5,35),0));
        }
        return options.ToArray();
    }

    public IEnumerable<Goal> Areas(Snapshot s,int[] unfinished,CombatExperience memoryModel)
    {
        Consume(s);
        if(map!=s.Map || s.Pos.Distance(center)>85 || s.Time-requested>5) yield break;
        foreach(var (g,entry) in cached)
        {
            if(!unfinished.Contains(g.Quest) || Unsafe(g.Target,s.Time) ||
                entry<0 && guarded.Keys.Any(k=>k.entry==-entry && k.point.Distance(g.Target)<3) ||
                s.Units.Any(u=>u.Hostile && !u.Dead && Math.Min(u.Pos.Flat(g.Target),s.Ahead(u).Flat(g.Target))<Passage.Buffer(u))) continue;
            // A database spawn is only a lead. Once within observation range, an
            // empty site stays out of the rotation. An actual respawn wins immediately.
            if(entry!=0)
            {
                if(tooStrong.Any(p=>p.entry==entry && p.point.Flat(g.Target)<22)) continue;
                var key=(entry,g.Target);
                bool present=entry>0
                    ? s.Units.Any(u=>u.Entry==entry && !u.Dead && u.Free && u.Pos.Distance(g.Target)<32)
                    : s.Resources?.Any(r=>!r.Cache && r.Entry==-entry && r.Pos.Distance(g.Target)<3)==true;
                if(present) searched.Remove(key);
                else
                {
                    // The outer edge of the cast/sensor range is not evidence
                    // that the spawn is empty, especially after a diversion.
                    bool inspected=entry>0 ? s.Pos.Distance(g.Target)<20 && Math.Abs(g.Target.Z-s.Pos.Z)<5 :
                        s.Resources!=null && QuestObjects.Arrived(s,g);
                    if(inspected && !s.LinkRecovering && !s.Blocked && !s.Combat &&
                        !s.Casting && !FieldProgress.Paused(s))
                        if(searched.TryAdd(key,s.Time+180)) Scans++;
                    if(searched.ContainsKey(key)) continue;
                }
            }
            yield return g with {Priority=g.Priority+memoryModel.Caution(s,g.Target,entry)};
        }
    }
}
