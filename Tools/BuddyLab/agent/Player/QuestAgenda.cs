// A quest outlives its path, its current mob and temporary trips to a vendor.
internal sealed partial class QuestAgenda
{
    private Stage confirmed;
    private int remaining=-1;
    private readonly HashSet<int> withdrawn=[];
    internal int[] Withdrawn=>withdrawn.Order().ToArray();
    private HashSet<int>? observed;
    internal const int MissingSeconds=12;
    internal static bool FreshJournal(Snapshot s)=>s.Journal!=null && s.Completed!=null &&
        !s.LinkRecovering && !s.Blocked && !s.Dead && !FieldProgress.Dropped(s);

    // Only complete journal snapshots are authoritative. A missing quest may
    // be a manual abandonment or a delayed reward; neither permits reacquiring
    // it. A later journal entry or reward corrects the provisional exclusion.
    internal void Reconcile(Snapshot s,int[] prior)
    {
        if(!FreshJournal(s)) return;
        observed??=prior.Where(q=>q>0).ToHashSet();
        foreach(int q in observed)
            if(s.Status(q)==Stage.Absent)
            {
                withdrawn.Add(q);
                progress?.Withdraw(q);
            }
        withdrawn.RemoveWhere(q=>s.Status(q)!=Stage.Absent);
        observed.Clear();
        foreach(var entry in s.Journal!) observed.Add(entry.Id);
        if(Primary>0 && withdrawn.Contains(Primary)) Change(0,"задание исчезло из журнала без подтверждения награды");
    }
    internal bool Removed(int id)=>withdrawn.Contains(id);
    internal Deferrals Delays {get;}=new();
    internal const int GuardRetry=300;
    internal void DelayGather(Snapshot s,string why)
    {
        if(Primary==0 || Deliver) return;
        Pause(s,Primary,why,GuardRetry,false,true,ReopenOn.SafeGather);
    }
    private double? missing,unsupported;
    private bool dirty;
    private string reason="выбор задания";
    public int Primary {get;private set;}
    public bool Deliver {get;private set;}
    internal bool ReturningForReward {get;private set;}
    public bool Checking=>restore!=null || missing.HasValue || unsupported.HasValue;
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
        if(rules==null) return;
        foreach(var row in s.Journal!)
        {
            int id=row.Id;
            if(row.Phase!=Stage.Active || s.CanTurnIn(id) ||
                rules.Find(id) is not {Level:>0,TimeAllowed:0} rule) continue;
            var rejected=rules.RejectWork(s,id);
            if(rejected=="red") levelWork[id]=rule.Level-4;
            else if(rejected!=null) continue;
            if(!s.CarefulHunt || id==nominated || rule.Classes!=0 || s.Level>=rule.Level+3) continue;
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
        Pause(s,quest,"нет доступного охранника · перепроверю сдачу",FieldProgress.DeliveryRetry,
            true,false,ReopenOn.ReceiverAvailable);
    }
    public bool Cooling(int quest,double time)=>WaitingForLevel(quest) ||
        Delays.Held(quest,time,true)!=null || Delays.Held(quest,time,false)!=null;
    internal bool WorkOpen(Snapshot s,int quest)=>!WaitingForLevel(quest) && s.Status(quest)==Stage.Active &&
        Delays.Held(quest,s.Time,false)==null &&
        (!s.CanTurnIn(quest) || Delays.Held(quest,s.Time,true)!=null);
    internal bool DeliveryBlocked(Snapshot s,Goal goal)=>Delays.Scheduled.Any(d=>
        d.Ready && d.Quest==goal.Quest && d.Until>s.Time && (!d.Specific || d.Key==goal.Key));
    internal bool CanFightHere(int quest,double time)=>Delays.Held(quest,time,false)?.RouteOnly!=false;
    internal Deferral? NextReview(Snapshot s)=>Delays.Scheduled.Where(d=>d.Suspend && d.Until>s.Time &&
        s.Status(d.Quest) is Stage.Active or Stage.Ready).MinBy(d=>d.Until);
    internal double? NextRetry(Snapshot s)=>NextReview(s)?.Until;
    internal bool PendingDelivery(Snapshot s)=>Delays.Scheduled.Any(d=>d.Ready &&
        d.RouteOnly && d.Until>s.Time && s.CanTurnIn(d.Quest));

    public ActionPlan? WaitForRetry(Snapshot s)
    {
        if(!s.Calm || Primary!=0 || NextReview(s) is not {} d) return null;
        var left=Math.Ceiling(d.Until-s.Time);
        return new(s.Moving?Op.Halt:Op.Wait,$"повторная оценка через {left} с · {d.Reason}",d.Quest);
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
    internal bool Retryable(int id,double time)=>!WaitingForLevel(id) &&
        Delays.Held(id,time,false)?.Recoverable==true;
    internal bool Revisit(Snapshot s,int id,string why)
    {
        if(Primary!=0 || !Retryable(id,s.Time) || s.Status(id) is not (Stage.Active or Stage.Ready)) return false;
        Delays.Forget(Delays.Held(id,s.Time,false)!.Key);
        Commit(s,id,why);
        return Primary==id;
    }
    public void Defer(Snapshot s,string why,int seconds,bool recoverable=false,bool routeOnly=false)
    {
        if(Primary==0) return;
        bool delivery=Deliver && s.CanTurnIn(Primary);
        Pause(s,Primary,why,seconds,delivery,routeOnly,delivery ? ReopenOn.ReceiverAvailable :
            routeOnly || recoverable ? ReopenOn.SourceAvailable : ReopenOn.JournalChange,recoverable);
    }

    private void Pause(Snapshot s,int id,string why,int seconds,bool delivery,bool routeOnly,
        ReopenOn release,bool recoverable=false)
    {
        if(delivery) seconds=Math.Min(seconds,FieldProgress.DeliveryRetry);
        var d=new Deferral(id,why,s.Time+seconds,delivery,routeOnly,Deferral.TaskKey(id,delivery),
            delivery?DeferralScope.Delivery:DeferralScope.Work,release,Recoverable:recoverable,Level:s.Level);
        Schedule(s,d);
    }

    internal void Schedule(Snapshot s,Deferral d)
    {
        map=s.Map;
        Delays.Set(d with {WasOpen=d.Open(s)});
        if(d.Suspend && Primary==d.Quest) Change(0,d.Reason);
    }

    public void Observe(Snapshot s,QuestEligibility? rules=null)
    {
        RestoreIfReady(s);
        if(restore!=null || !FreshJournal(s) || s.Work==null) return;
        PlanLevels(s,rules);
        Delays.Observe(s);
        if(Primary==0) return;
        var phase=s.Status(Primary);
        if(phase==Stage.Rewarded){Change(0,"награда подтверждена");return;}
        if(phase==Stage.Failed){Change(0,"задание провалено");return;}
        if(phase is Stage.Absent or Stage.Unknown)
        {
            missing??=s.Time;
            if(s.Time-missing>=MissingSeconds) Change(0,"задание исчезло без подтверждённой награды");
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
        map=s.Map;
        Deliver=s.CanTurnIn(Primary) && Delays.Held(Primary,s.Time,true)==null;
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
    internal void BeginReturn(Snapshot s,Goal receiver)
    {
        int id=receiver.Quest;
        if(!s.CanTurnIn(id) || DeliveryBlocked(s,receiver)) return;
        // An independently verified contact may serve the same quest. Keep
        // the original route closed, but no longer suspend the delivery.
        foreach(var d in Delays.Scheduled)
            if(d.Applies(id,true,s.Time)) Delays.Set(d with {Suspend=false});
        BeginReturn(s,id);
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
                Pause(s,id,why,30,false,true,ReopenOn.SourceAvailable);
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
        if(restore!=null || Primary!=0 || id<=0 || WaitingForLevel(id)) return;
        bool delivery=s.CanTurnIn(id) && Delays.Held(id,s.Time,true)==null;
        if(!delivery && (!WorkOpen(s,id) || s.Work?.Any(t=>t.Quest==id && t.Current<t.Need)!=true)) return;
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
            Delays.Scheduled.Select(d=>new QuestDelay(d.Quest,d.Reason,Math.Max(0,Math.Ceiling(d.Until-s.Time))))
                .Concat(levelWork.Select(p=>new QuestDelay(p.Key,$"охота до уровня {p.Value}",0)
                    {UntilLevel=p.Value})).ToArray(),Recovery);
    }
}
