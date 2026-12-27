using System.Text.Json;

// A quest outlives its path, its current mob and temporary trips to a vendor.
internal sealed class QuestAgenda
{
    private sealed record Delay(int Quest,string Reason,long Until,bool Ready,bool RouteOnly=false);
    private sealed record Saved(int Version,int Quest,Delay[] Delays,Stage Phase,int Remaining);
    private Stage confirmed;
    private int remaining=-1;
    private readonly HashSet<int> withdrawn=[];
    internal int[] Withdrawn=>withdrawn.Order().ToArray();
    private HashSet<int>? observed;

    // Only complete journal snapshots are authoritative. A missing quest may
    // be a manual abandonment or a delayed reward; neither permits reacquiring
    // it. A later journal entry or reward corrects the provisional exclusion.
    internal void Reconcile(Snapshot s,int[] prior)
    {
        if(s.Journal==null || s.Completed==null) return;
        observed??=prior.Where(q=>q>0).ToHashSet();
        foreach(int q in observed)
            if(s.Status(q)==Stage.Absent) withdrawn.Add(q);
        withdrawn.RemoveWhere(q=>s.Status(q)!=Stage.Absent);
        observed.Clear();
        foreach(var entry in s.Journal) observed.Add(entry.Id);
        if(Primary>0 && withdrawn.Contains(Primary)) Change(0,"задание исчезло из журнала без подтверждения награды");
    }
    internal bool Removed(int id)=>withdrawn.Contains(id);
    private readonly Dictionary<int,(double until,string reason,bool ready,bool routeOnly)> deferred=[];
    private readonly Dictionary<int,int> guardedSearch=[];
    internal const int GuardRetry=300;
    internal void DelayGather(Snapshot s,string why)
    {
        if(Primary==0 || Deliver) return;
        guardedSearch[Primary]=s.Level;
        Defer(s,why,GuardRetry,routeOnly:true);
    }

    private bool SearchOpened(Snapshot s,int quest)
    {
        if(!guardedSearch.TryGetValue(quest,out int level)) return false;
        return s.Level>level || s.Resources?.Any(n=>n.Id!=0 && !n.Cache && s.Wants(quest,n.Entry,true) &&
            s.Pos.Distance(n.Pos)<=40 && !s.Units.Any(u=>u.Hostile && !u.Dead &&
                Math.Min(u.Pos.Flat(n.Pos),s.Ahead(u).Flat(n.Pos))<Passage.Buffer(u)))==true;
    }
    private readonly string? file;
    private Delay[]? restore;
    private double? missing,unsupported;
    private double retryWrite;
    private bool dirty;
    private string reason="выбор задания";
    public int Primary {get;private set;}
    public bool Deliver {get;private set;}
    internal bool ReturningForReward {get;private set;}
    public bool Checking=>missing.HasValue || unsupported.HasValue;
    private readonly Dictionary<int,int> levelWork=[];
    internal bool Leveling=>levelWork.Count!=0;
    internal int NextLevel=>levelWork.Values.DefaultIfEmpty().Min();
    internal bool WaitingForLevel(int id)=>levelWork.ContainsKey(id);
    private int nominated;
    internal void Nominate(int id)
    {
        nominated=id;
        if(id!=0) levelWork.Remove(id);
    }
    // Rebuild from the remaining objectives. A reward or an alternative source
    // can release a quest immediately, even without a change of level.
    private void PlanLevels(Snapshot s,QuestEligibility? rules)
    {
        levelWork.Clear();
        if(!s.CarefulHunt || rules==null) return;
        foreach(var row in s.Journal!)
        {
            int id=row.Id;
            if(row.Phase!=Stage.Active || s.CanTurnIn(id) || id==nominated ||
                rules.Find(id) is not {Level:>0,Classes:0,TimeAllowed:0} rule ||
                s.Level>=rule.Level+3 || rules.RejectWork(s,id)!=null) continue;
            // The green-level preference is an opening policy. Keep earned
            // progress through level-ups, unloading and restart. Danger and
            // route cooldowns still apply.
            if(s.Work!.Any(p=>p.Quest==id && p.Current>0 && p.Need>0)) continue;
            bool combat=false;
            foreach(var part in s.Work!)
            {
                if(part.Quest!=id || part.Current>=part.Need) continue;
                if(part.Creatures.Length==0 || part.Objects.Length>0) {combat=false;break;}
                combat=true;
            }
            if(combat) levelWork[id]=rule.Level+3;
        }
        if(levelWork.TryGetValue(Primary,out int level)) Change(0,$"охота до уровня {level}");
    }
    internal void DelayGuarded(Snapshot s,int quest)
    {
        if(!s.CanTurnIn(quest)) return;
        const string why="нет доступного охранника · повторная проверка сдачи через 45 с";
        deferred[quest]=(s.Time+45,why,true,false);
        dirty=true;
        if(Primary==quest) Change(0,why);
    }
    public bool Cooling(int quest,double time)=>WaitingForLevel(quest) ||
        deferred.TryGetValue(quest,out var pause) && pause.until>time;
    internal bool CanFightHere(int quest,double time)=>
        (!deferred.TryGetValue(quest,out var delay) || delay.until<=time || delay.routeOnly);

    private int Earliest(Snapshot s)=>deferred.Where(p=>p.Value.until>s.Time &&
        s.Status(p.Key) is Stage.Active or Stage.Ready).OrderBy(p=>p.Value.until).FirstOrDefault().Key;

    internal double? NextRetry(Snapshot s)=>Earliest(s) is >0 and var id?deferred[id].until:null;
    internal bool PendingDelivery(Snapshot s)=>deferred.Any(p=>p.Value.routeOnly && p.Value.ready &&
        p.Value.until>s.Time && s.CanTurnIn(p.Key));

    public ActionPlan? WaitForRetry(Snapshot s)
    {
        if(!s.Calm || Primary!=0 || deferred.Count==0) return null;
        int id=Earliest(s);
        if(id==0) return null;
        var left=Math.Ceiling(deferred[id].until-s.Time);
        return new(s.Moving?Op.Halt:Op.Wait,$"повторная оценка через {left} с · {deferred[id].reason}",id);
    }

    public QuestAgenda(string? owner=null):this(owner is {Length:64} && owner.All(Uri.IsHexDigit)
        ? new FileInfo(Path.Combine(Paths.Root,"datasets","agent","goals",owner+".json")) : null) { }
    private bool simulated;
    internal static QuestAgenda Isolated(FileInfo file)=>new(file){simulated=true};
    private long Clock(double time)=>simulated?(long)time:DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private QuestAgenda(FileInfo? stateFile)
    {
        file=stateFile?.FullName;
        if(file==null) return;
        try
        {
            if(!File.Exists(file) || new FileInfo(file).Length is <=0 or >32768) return;
            var state=JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(file));
            if(state is not {Version:1,Quest:>=0,Delays.Length:<=25}) return;
            Primary=state.Quest;
            confirmed=state.Phase;
            remaining=state.Remaining;
            restore=state.Delays;
            reason="восстановлено, сверяю журнал";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException)
        {Console.Error.WriteLine("Quest state unavailable: "+e.GetType().Name);}
    }

    // Persist only transitions. A save never contains an instruction to start Auto.
    public void Save(double time)
    {
        if(!dirty || file==null || time<retryWrite) return;
        string temp=file+"."+Environment.ProcessId+".tmp";
        try
        {
            long now=Clock(time);
            var delays=deferred.Where(p=>p.Value.until>time)
                .Select(p=>new Delay(p.Key,p.Value.reason,now+(long)Math.Ceiling(p.Value.until-time),p.Value.ready,p.Value.routeOnly)).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(new Saved(1,Primary,delays,confirmed,remaining)));
            File.Move(temp,file,true);
            dirty=false;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            retryWrite=time+10;
            Console.Error.WriteLine("Quest state not saved: "+e.GetType().Name);
        }
    }

    private void Change(int next,string why)
    {
        if(next==Primary) return;
        Primary=next;
        confirmed=Stage.Unknown;
        remaining=-1;
        missing=unsupported=null;
        Deliver=false;
        ReturningForReward=false;
        reason=why;
        dirty=true;
    }

    internal RecoveryDecision? Recovery {get;set;}
    private readonly HashSet<int> retryable=[];
    internal bool Retryable(int id,double time)=>retryable.Contains(id) && !WaitingForLevel(id) && Cooling(id,time);
    internal bool Revisit(Snapshot s,int id,string why)
    {
        if(Primary!=0 || !Retryable(id,s.Time) || s.Status(id) is not (Stage.Active or Stage.Ready)) return false;
        retryable.Remove(id);
        deferred.Remove(id);
        dirty=true;
        Commit(s,id,why);
        return Primary==id;
    }
    public void Defer(Snapshot s,string why,int seconds,bool recoverable=false,bool routeOnly=false)
    {
        if(Primary==0) return;
        if(recoverable) retryable.Add(Primary); else retryable.Remove(Primary);
        deferred[Primary]=(s.Time+seconds,why,s.CanTurnIn(Primary),routeOnly);
        Change(0,why);
    }

    public void Observe(Snapshot s,QuestEligibility? rules=null)
    {
        PlanLevels(s,rules);
        if(restore!=null)
        {
            long now=Clock(s.Time);
            foreach(var d in restore)
                if(d is {Quest:>0,Reason.Length:>0 and <=240} && d.Until>now)
                    deferred[d.Quest]=(s.Time+Math.Min(180,d.Until-now),d.Reason,d.Ready,d.RouteOnly);
            restore=null;
        }
        if(deferred.Count>0)
            foreach(var id in deferred.Keys.Where(q=>deferred[q].until<=s.Time ||
                s.Status(q) is Stage.Rewarded or Stage.Failed || !deferred[q].ready && s.CanTurnIn(q) ||
                SearchOpened(s,q)).ToArray())
            {deferred.Remove(id);guardedSearch.Remove(id);retryable.Remove(id);dirty=true;}
        if(Primary==0) return;
        var phase=s.Status(Primary);
        if(phase==Stage.Rewarded){Change(0,"награда подтверждена");return;}
        if(phase==Stage.Failed){Change(0,"задание провалено");return;}
        if(phase is Stage.Absent or Stage.Unknown)
        {
            missing??=s.Time;
            if(s.Time-missing>=12) Change(0,"задание исчезло без подтверждённой награды");
            return;
        }
        missing=null;
        if(Refresh(s))
            unsupported=null;
        else
        {
            unsupported??=s.Time;
            if(s.Time-unsupported>=5) Defer(s,"в журнале нет доступного этапа",60);
        }
    }

    private bool Refresh(Snapshot s)
    {
        Deliver=s.CanTurnIn(Primary);
        int left=0;
        if(!Deliver)
        {
            foreach(var part in s.Work!)
                if(part.Quest==Primary) left+=Math.Max(0,part.Need-part.Current);
            if(left==0) return false; // No visible counter is not confirmation of completion.
        }
        var phase=s.Status(Primary);
        if(phase!=confirmed || left!=remaining) dirty=true;
        remaining=left;
        confirmed=phase;
        return true;
    }

    internal void BeginReturn(Snapshot s,int id)
    {
        Commit(s,id,"к ожидающей награде");
        if(Deliver && Primary==id) ReturningForReward=true;
    }
    internal void SwitchFromMap(Snapshot s,int id)
    {
        Change(0,"пересчёт по карте");
        if(id==0) return;
        if(s.CanTurnIn(id)) BeginReturn(s,id);
        else Commit(s,id,"выбрано на карте");
    }
    internal string? Priority {get;set;}
    internal bool PreferReward(Snapshot s,int id)
    {
        if(Deliver || Checking || Cooling(id,s.Time) || !s.CanTurnIn(id)) return false;
        Change(id,"сдача перед продолжением поиска");
        Refresh(s);
        ReturningForReward=true;
        return true;
    }
    internal void ContinueWork()
    {
        if(Deliver && !ReturningForReward) Change(0,"награда останется в журнале до завершения остальных целей");
    }
    internal void DeferSearch(Snapshot s,int[] quests)
    {
        const string why="нет доступного подхода · проверю сдачи и повторю поиск";
        foreach(int id in quests)
            if(s.Status(id)==Stage.Active && !Cooling(id,s.Time))
            {
                deferred[id]=(s.Time+30,why,false,true);
                dirty=true;
                reason=why;
            }
    }
    internal void FinishBeforeReturn(Snapshot s,int id,string why)
    {
        if(Primary==id || Primary!=0 && !Deliver || Checking || Cooling(id,s.Time) ||
            !QuestRanking.NearbyFinish(s,id)) return;
        // The earned reward stays ready in the journal, without a retry delay.
        Change(id,Deliver?$"сдача №{Primary} после местной цели · {why}":"местная цель · "+why);
        Refresh(s);
    }

    internal bool ReviseApproach(Snapshot s,int expected,int id,string why)
    {
        if(Primary!=expected || Primary<=0 || Deliver || Checking || id==Primary || id<=0 ||
            Cooling(id,s.Time) || !s.Calm || s.Casting || s.Status(Primary)!=Stage.Active ||
            s.Status(id)!=Stage.Active || !s.Work!.Any(w=>w.Quest==id && w.Current<w.Need)) return false;
        Change(id,why);
        Refresh(s);
        return true;
    }

    public void Commit(Snapshot s,int id,string why)
    {
        if(Primary!=0 || id<=0 || Cooling(id,s.Time)) return;
        if(!s.CanTurnIn(id) && !s.Work!.Any(t=>t.Quest==id && t.Current<t.Need && s.Status(id)==Stage.Active)) return;
        Change(id,why);
        Refresh(s);
    }

    public QuestDecision Describe(Snapshot s,ActionPlan action)
    {
        var why=Primary==0 && Leveling ? $"охота до уровня {NextLevel} · {action.Reason}" :
            Primary==0 ? reason :
            s.Combat || s.Units.Any(x=>x.Attacker && !x.Dead) ? "защита, задание сохранено" :
            Checking ? "сверяю этап с журналом" :
            Deliver ? "до подтверждения награды" :
            action.Quest!=Primary ? "задание сохранено · "+action.Reason : reason;
        if(Priority!=null) why+=" · "+Priority;
        return new(Primary,Primary>0?s.Status(Primary):Stage.Unknown,Primary==0?0:remaining,why,
            deferred.Select(p=>new QuestDelay(p.Key,p.Value.reason,Math.Max(0,Math.Ceiling(p.Value.until-s.Time))))
                .Concat(levelWork.Select(p=>new QuestDelay(p.Key,$"охота до уровня {p.Value}",0)
                    {UntilLevel=p.Value})).ToArray(),Recovery);
    }
}
