// A planning generation never contains a command or an executor reference.
// The director asks again from the next observation and may decline any hint.
internal sealed record TripAdvice(TripLeg? Leg,string Reason,bool Waiting=false);

internal sealed class ExpeditionPlanner : IDisposable
{
    private sealed record Job(long Version,Point From,double Started,CancellationTokenSource Stop,Task<TripResult?> Work);
    private sealed record Closure(int Map,TripSite Site,double Until,string Reason,ulong Witness,bool Obstacle);
    private readonly List<Closure> closed=[];
    private readonly TripMethods methods;
    private readonly TripBudget limits;
    private readonly Func<Snapshot,TripMetric> geometry;
    private readonly Pathfinder paths=new();
    private Job? pending;
    private string? identity;
    private long generation;
    private double next,validUntil;
    private int[] deferred=[];
    private int deferredMap;
    internal bool Deferred(Snapshot s,int id)=>Enabled && s.Map==deferredMap && s.Time<next && deferred.Contains(id);
    private TripLeg? active;
    private sealed record Patch(string Facts,double At,TripRoute Original);
    private Patch? repair;
    private bool stopped;
    private RunShutdown? owner;
    private int interruptions;
    private TripService[] services=[];
    private int reserve;
    internal bool Enabled {get;private set;}=true;
    internal bool Stopped=>stopped || owner?.Stopped==true;
    internal void Bind(RunShutdown run)
    {
        if(owner!=null && !ReferenceEquals(owner,run)) throw new InvalidOperationException("Expedition already has an owner");
        owner=run;
    }
    internal Task? Calculation=>pending?.Work;
    internal TripResult? Last {get;private set;}
    internal TripLeg? Active=>active;
    internal int[] Mission {get;private set;}=[];
    internal int Discarded {get;private set;}
    internal int Interruptions=>interruptions;
    internal int Plans {get;private set;}
    internal int Applied {get;private set;}
    internal int Retained {get;private set;}
    internal long Version=>generation;
    internal string? Reconsider {get;private set;}
    internal int Rejects=>closed.Count;
    internal HomeInn? Home {get;init;}
    internal IReadOnlyList<TripService> Requests=>services;
    internal int Reserve=>reserve;
    internal ExpeditionPlanner(TripMethods methods,TripBudget? limits=null,Func<Snapshot,TripMetric>? geometry=null)
    {
        this.methods=methods;
        this.limits=limits??new();
        this.geometry=geometry??(s=>(a,b)=>a==b?new TripPath(0,0,0,0,true):TripTerrain.Measure(paths,s,a,b));
    }

    internal void SetEnabled(bool enabled)
    {
        if(Stopped || enabled==Enabled) return;
        Enabled=enabled;
        Invalidate(enabled?"enabled":"disabled");
    }

    internal void SetServices(IEnumerable<TripService> items,int reserveCopper)
    {
        if(reserveCopper<0) throw new ArgumentOutOfRangeException(nameof(reserveCopper));
        var requested=items.Take(16).ToArray();
        if(reserve==reserveCopper && services.SequenceEqual(requested)) return;
        services=requested;
        reserve=reserveCopper;
        Invalidate("services");
    }

    private void Invalidate(string why)
    {
        generation++;
        pending?.Stop.Cancel();
        repair=null;
        identity=null;
        active=null;
        next=0;
        deferred=[];
        Reconsider=why;
    }

    internal void WorldChanged(string why)
    {
        closed.Clear();
        Invalidate(why);
    }

    internal void Interrupt(string reason)
    {
        if(identity==null && active==null && pending?.Stop.IsCancellationRequested!=false) return;
        interruptions++;
        Invalidate(reason);
    }

    internal void Stop()
    {
        if(stopped) return;
        stopped=true;Enabled=false;
        Invalidate("manual stop");
    }

    public void Dispose()
    {
        Stop();
        if(pending is not {} old) return;
        pending=null;
        _=old.Work.ContinueWith(done=>{_=done.Exception;old.Stop.Dispose();},
            CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }

    private static ulong Witness(Snapshot s,TripSite site)
    {
        if(site.Entry<0 && s.Resources?.FirstOrDefault(r=>!r.Cache && r.Entry==-site.Entry &&
            r.Pos.Flat(site.At)<8) is {} node) return node.Id;
        if(s.Sources?.FirstOrDefault(n=>n.Entry==Math.Abs(site.Entry) && n.Pos.Flat(site.At)<12 &&
            (n.TurnIn || n.Available)) is {} provider) return provider.Id;
        return s.Units.FirstOrDefault(u=>!u.Dead && u.Free && u.Entry==site.Entry &&
            u.Pos.Flat(site.At)<32)?.Id??0;
    }

    internal void Reject(Snapshot s,TripSite site,string why,double seconds=40,bool obstacle=false)
    {
        closed.RemoveAll(b=>b.Map!=s.Map || b.Until<=s.Time || b.Site.Matches(site));
        if(closed.Count>=32) closed.RemoveAt(0);
        closed.Add(new(s.Map,site,s.Time+Math.Clamp(seconds,2,90),why,Witness(s,site),obstacle));
        var patch=identity!=null && active!=null && active.Site.Matches(site) && Last?.Best is {} route
            ?new Patch(identity,s.Time,route):null;
        Invalidate(why);
        repair=patch;
    }

    private string Stamp(Snapshot s,int[] goals,int primary,bool canLeave,int level)
    {
        var value=new System.Text.StringBuilder();
        value.Append(s.Map).Append('/').Append(s.Zone).Append('/').Append(s.Level).Append('/').Append(primary)
            .Append('/').Append(canLeave).Append('/').Append(level).Append('/').Append(s.Slots)
            .Append('/').Append(s.Camp?.Coins).Append('/').Append(s.Bag?.Water).Append('/').Append(s.Form)
            .Append('/').Append(s.Travel?.Active).Append('/').Append(s.Travel?.Taxi?.Open)
            .Append('/').Append(s.Bag?.CanHearth).Append('/').AppendJoin(',',goals)
            .Append('/').Append(s.Hp).Append('/').Append(s.Mana).Append('/').Append(s.Bag?.Bind)
            .Append('/').Append(s.Travel?.Swimming).Append('/').Append(s.Travel?.MountSpell)
            .Append('/').Append(s.Travel?.Taxi?.CurrentVerified);
        foreach(var r in services) value.Append('S').Append(r.Key).Append(r.ValidUntil>s.Time);
        foreach(var j in s.Journal??[]) value.Append('J').Append(j.Id).Append('/').Append((int)j.Phase).Append(j.Delivery);
        foreach(int id in goals) value.Append('Q').Append(id).Append('/').Append((int)s.Status(id));
        foreach(var w in s.Work??[])
            value.Append('W').Append(w.Quest).Append('/').Append(w.Item).Append('/').Append(w.Current)
                .Append('/').Append(w.Need).Append('/').AppendJoin(',',w.Objects).Append('/').AppendJoin(',',w.Creatures);
        foreach(var r in s.Resources??[]) if(!r.Cache)
            value.Append('R').Append(r.Id).Append('/').Append(r.Entry).Append('/').Append(r.Pos);
        foreach(var u in s.Sources??[]) if(u.Available || u.TurnIn)
            value.Append('N').Append(u.Id).Append('/').Append(u.Entry).Append(u.Available).Append(u.TurnIn).Append(u.Pos);
        foreach(var u in s.Units)
            if(!u.Dead && (u.Hostile || u.Attacker || s.Objective(u) || u.Experience))
                value.Append('U').Append(u.Id).Append('/').Append(u.Entry).Append('/').Append(u.Free)
                    .Append('/').Append(u.Level).Append('/').Append(u.Elite).Append(u.Hostile).Append(u.Sight)
                    .Append(u.Health).Append('/').Append(u.Aggro).Append(u.Pos).Append(s.Ahead(u));
        foreach(var p in TripTerrain.Barriers(s)) value.Append('B').Append(p);
        return value.ToString();
    }

    internal TripAdvice? Suggest(Snapshot s,int primary,Func<int,bool> consider,bool canLeave,int levelGoal,
        QuestEligibility? rules=null)
    {
        if(Stopped) {Stop();return null;}
        if(!Enabled) return null;
        if(!QuestAgenda.FreshJournal(s) || s.Combat || s.Parking || s.Guarding || s.Returning ||
            s.Units.Any(u=>u.Attacker && !u.Dead))
        {
            Interrupt("unsafe"); return null;
        }
        // Seeing a source from the other side does not reopen a blocked approach.
        if(closed.RemoveAll(b=>b.Map!=s.Map || b.Until<=s.Time ||
            !b.Obstacle && Witness(s,b.Site) is >0 and var witness && witness!=b.Witness)>0) Invalidate("new evidence");
        var goals=methods.Candidates(s,primary,consider);
        if(goals.Length==0 && services.Length==0 && levelGoal<=s.Level) {Interrupt("no candidates");return null;}
        Mission=Mission.Where(q=>s.Status(q) is Stage.Active or Stage.Ready || goals.Contains(q))
            .Concat(goals).Distinct().ToArray();
        string current=Stamp(s,goals,primary,canLeave,levelGoal);
        if(identity!=current || active!=null && s.Time>=validUntil)
        {
            var reconnect=repair is {} p && p.Facts==current && s.Time-p.At is >=0 and <=3?p:null;
            Invalidate(identity==null?Reconsider??"start":"changed facts");
            repair=reconnect;
            identity=current;
        }
        if(pending is {} job)
        {
            if(!job.Work.IsCompleted)
            {
                if(s.Time-job.Started>1.5 && job.Version==generation) Invalidate("late");
                return job.Stop.IsCancellationRequested?null:new(null,"расчёт маршрута",true);
            }
            pending=null;
            job.Stop.Dispose();
            var result=job.Work.GetAwaiter().GetResult();
            if(result==null || job.Version!=generation || job.From.Flat(s.Pos)>4 || s.Time-job.Started>1.5)
                Discarded++;
            else
            {
                Last=result;
                if(result.Best is {Stops.Length:>0} route)
                {
                    active=route.Stops[0];
                    Retained+=result.Retained;
                    validUntil=s.Time+Math.Clamp(2*active.Seconds+10,15,90);
                    Applied++;
                }
                else
                {
                    next=s.Time+3;
                    deferred=result.Deferred;
                    deferredMap=s.Map;
                }
            }
        }
        if(active!=null) return new(active,"план похода");
        if(s.Time<next) return closed.Count>0?new(null,"закрытые подходы · жду новый источник",true):null;
        var input=new TripInputs(s,goals,primary,services,closed.Select(c=>c.Site).ToArray(),reserve,Home,canLeave,levelGoal);
        var stop=new CancellationTokenSource();
        var token=stop.Token;
        var former=repair?.Original;
        repair=null;
        long version=generation;
        // There is only one request in flight. An invalidated result has no
        // publication callback and cannot race the current observation.
        var work=Task.Run<TripResult?>(()=>
        {
            try
            {
                long now=System.Diagnostics.Stopwatch.GetTimestamp();
                token.ThrowIfCancellationRequested();
                var leaves=methods.Decompose(input);
                token.ThrowIfCancellationRequested();
                var metric=geometry(s);
                return TripSearch.Run(new(s,leaves,metric,limits,primary,input.Reserve,input.Inn,canLeave)
                    {Repair=former,Started=now,Rules=rules},token);
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){return null;}
            catch(Exception e) when(e is InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException)
            {return new(null,null,0,0,0,0,"unavailable",[e.GetType().Name]);}
        });
        pending=new(version,s.Pos,s.Time,stop,work);
        Plans++;
        return new(null,"расчёт маршрута",true);
    }
}
