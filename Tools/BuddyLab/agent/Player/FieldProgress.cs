// Distance is not a quest result. Preserve this window across target swaps and replans,
// but never charge a fight, a meal, a dialogue or a long one-way trip to the search.
internal sealed class FieldProgress
{
    private double started,last,walked;
    private Point anchor,previous;
    private int? state;
    private int measuredQuest;
    private string? key;
    private int changes;
    private float? remaining;
    private long lastScans;
    private double lastFailure=double.NegativeInfinity;
    public bool SeekReward {get;private set;}
    public int Primary {get;set;}
    public bool RequireObjective {get;set;}
    internal bool ComparePasses {get;init;}=true;
    private readonly FieldReview passes=new();
    private readonly FieldReview sidePasses=new();
    private (int Map,int Quest)? sideTask;
    internal static bool Dropped(Snapshot s)=>s.Last is
        {Issued:false,Effect:"stale" or "held" or "stopped" or "cooldown" or "disconnected" or "pending-readback"};

    // Technical pauses are distinct from a confirmed blockage or a stalled stride.
    internal static bool Paused(Snapshot s)=>s.LinkRecovering || Dropped(s) || s.Vitals?.Rooted==true ||
        s.Travel?.Summoning==true || s.Last is {Command.Op:Op.Mount or Op.TravelForm or Op.Dismount} or
            {Command.Op:Op.Walk,Effect:"immobile" or "changed" or "threat-changed"};

    internal static bool DisconnectedLeg(double last,Point previous,Snapshot s)=>
        s.Time<last || s.Time-last>6 || previous.Flat(s.Pos)>45;

    internal static int State(Snapshot s,int quest)
    {
        var hash=new HashCode();
        hash.Add(s.Map);hash.Add(quest);
        if(quest!=0) hash.Add(s.Status(quest));
        else foreach(var j in (s.Journal??[]).OrderBy(j=>j.Id))
        {
            hash.Add(j.Id);
            hash.Add(j.Delivery && j.Phase==Stage.Active?Stage.Ready:j.Phase);
        }
        // An unstarted objective can enter and leave the sensor radius without
        // any change in the journal. It must not erase the evidence of a loop.
        foreach(var p in (s.Work??[]).Where(p=>quest==0 ? p.Current>0 : p.Quest==quest)
            .OrderBy(p=>p.Quest).ThenBy(p=>p.Item).ThenBy(p=>p.Creatures.FirstOrDefault()).ThenBy(p=>p.Objects.FirstOrDefault()))
        {
            hash.Add(p.Quest);hash.Add(p.Item);hash.Add(p.Current);hash.Add(p.Need);
            hash.Add(p.Creatures.FirstOrDefault());hash.Add(p.Objects.FirstOrDefault());
        }
        return hash.ToHashCode();
    }
    internal void PauseSearch(Snapshot s)
    {
        if(state!=null) started+=Math.Max(0,s.Time-last);
        last=s.Time;previous=s.Pos;
    }
    private void Start(Snapshot s)
    {
        started=last=s.Time;
        anchor=previous=s.Pos;
        walked=changes=0;
        key=null;
        remaining=null;
    }

    public ActionPlan? Watch(Snapshot s,Travel travel,IntentPlanner strategy,QuestAgenda? agenda=null,
        ObjectiveBudget? budget=null)
    {
        bool RewardAvailable()=>s.Journal?.Any(j=>s.CanTurnIn(j.Id) && agenda?.Cooling(j.Id,s.Time)!=true)==true;
        if(SeekReward && !RewardAvailable()) SeekReward=false;
        if(travel.Focus is not { } goal) return null;
        if(RequireObjective && goal.Job==Job.HandIn && goal.Quest>0 && goal.Quest!=Primary &&
            s.CanTurnIn(goal.Quest))
        {
            // The agenda keeps the hunt while a ready side quest owns the route.
            // Do not charge its detours to the hunt or infer a loop from one U-turn.
            PauseSearch(s);
            passes.Clear();
            var task=(s.Map,goal.Quest);
            if(sideTask!=task || s.LinkRecovering) sidePasses.Clear();
            sideTask=task;
            if(!ComparePasses || Paused(s) || sidePasses.Observe(s,goal,travel.Remaining) is not {} cycle)
                return null;
            sidePasses.Clear();
            return DeliveryLoop(s,travel,goal,cycle.Reason,agenda);
        }
        sideTask=null;
        bool delivery=RequireObjective && goal.Job==Job.HandIn && goal.Quest==Primary && s.CanTurnIn(Primary);
        if(!delivery && goal.Job is not (Job.Search or Job.Hunt or Job.Gather)) return null;
        var signal=Measure(s,goal,travel.Remaining,strategy.Scans);
        if(!delivery && budget!=null && goal.Quest==Primary && budget.Primary==Primary)
        {
            if(Paused(s) || s.Combat || s.Dead || s.Blocked || s.Casting || s.Ui.Pane!=Pane.None ||
                s.Units.Any(u=>u.Attacker && !u.Dead) || s.Bag is {Eating:true} or {Drinking:true} ||
                budget.Quality!="observed" || s.Status(Primary)!=Stage.Active) return null;
            var trail=budget.Route;
            // Local pass evidence can fire earlier. With a full search trail,
            // small net displacement alone cannot turn a single U-turn into a loop.
            if(signal is {Passes:0} && !trail.Loop && trail.Active>0) signal=null;
            if(trail.Loop) signal??=new(s.Seq,s.Time,Primary,
                $"повторный бесплодный поиск · {trail.Active:F0} с, пройдено {trail.Distance:F0}",
                trail.Active,trail.Distance,0,0);
        }
        else budget=null;
        if(signal==null) return null;
        var message=signal.Reason;
        if(delivery) return DeliveryLoop(s,travel,goal,message,agenda);
        if(budget!=null && agenda?.Primary==Primary && travel.TryDetour(s,goal))
        {
            budget.Review("change-approach","shorter-path-or-source",s.Time+90);
            budget.Route.Reset();
            Start(s);passes.Clear();
            return new(s.Moving?Op.Halt:Op.Wait,message+" · проверяю другой подход");
        }
        if(agenda!=null)
        {
            var repeatedSites=passes.RepeatedSearches(signal.Time-signal.Elapsed)
                .Where(k=>k!=goal.Key && travel.Allowed(k,s.Time)).Distinct().ToArray();
            foreach(var site in repeatedSites) travel.Defer(site,s.Time+180,message);
            if(repeatedSites.Length>0) message+=$" · повторных мест поиска ещё {repeatedSites.Length}";
        }
        strategy.SkipArea(s,travel,goal,message,180,agenda);
        SeekReward=RewardAvailable();
        budget?.Review(SeekReward?"seek-reward":"search-deferred","source-or-retry",s.Time+180);
        budget?.Route.Reset();
        bool repeated=s.Time-lastFailure<240;
        lastFailure=s.Time;
        Start(s);
        passes.Clear();
        if(repeated && !SeekReward && agenda==null) return new(Op.Stop,message+" · повторный тупик, ухожу под охрану");
        return new(s.Moving?Op.Halt:Op.Wait,message+(SeekReward?" · возвращаюсь за наградой":" · меняю район"),goal.Quest);
    }

    internal const int DeliveryRetry=20;
    internal ActionPlan DeliveryLoop(Snapshot s,Travel travel,Goal goal,string message,QuestAgenda? agenda)
    {
        // A route to a receiver says nothing about the hunting grounds.
        SeekReward=false;
        Start(s);
        passes.Clear();
        if(agenda!=null && travel.TryDetour(s,goal))
            return new(s.Moving?Op.Halt:Op.Wait,message+" · обхожу препятствие на пути к сдаче");
        if(agenda!=null) travel.Defer(s,goal,message,DeliveryRetry,agenda);
        else travel.Defer(goal.Key,s.Time+180,message);
        return new(s.Moving?Op.Halt:Op.Wait,message+" · откладываю подход к получателю",goal.Quest);
    }
    // Both the live guard and the paired replay use this same measurement.
    // Only the live caller may defer a goal, clear a route or stop the run.
    internal FieldReview.Signal? Measure(Snapshot s,Goal goal,float? left,long scans)
    {
        // Dispatch refusal says nothing about the terrain. Do not use this
        // sample to diagnose either a circuit or a stationary character.
        if(s.Combat || s.Dead || s.Blocked || s.Casting || s.Ui.Pane!=Pane.None ||
            s.Bag is {Eating:true} or {Drinking:true} || s.Units.Any(u=>u.Attacker && !u.Dead))
        {
            if(s.Dead || s.Blocked) { state=null;Start(s); }
            else PauseSearch(s);
            passes.Clear();
            return null;
        }
        // A reconnect may be the first observation on the other side of a
        // hearth. Split the leg before replacing the last known position.
        if(state!=null && DisconnectedLeg(last,previous,s))
        {
            if(s.Time<last || previous.Flat(s.Pos)>45) Start(s); else PauseSearch(s);
            passes.Clear();
        }
        if(Paused(s))
        {
            // An earlier issued stride may still be advancing through a
            // dropped update. The next fresh position measures that distance.
            if(state!=null && (s.LinkRecovering || !s.Moving && previous.Flat(s.Pos)<.15f))
                started+=Math.Max(0,s.Time-last);
            if(s.LinkRecovering)
            {
                previous=s.Pos;
                passes.Clear();
            }
            last=s.Time;
            return null;
        }
        // Changing the primary while working the same journal is not
        // progress. A delivery keeps its own destination-specific window.
        bool shared=ComparePasses && RequireObjective && goal.Job!=Job.HandIn;
        if(!shared || measuredQuest==0 || s.Status(measuredQuest)!=Stage.Active)
            measuredQuest=Primary;
        int now=State(s,measuredQuest);
        if(state!=now)
        {
            state=now;
            passes.Clear();
            SeekReward=false;
            lastFailure=double.NegativeInfinity;
            Start(s);
        }
        // Checking previously unknown sites is progress. Re-visiting a known
        // empty spot cannot reset the movement watchdog.
        if(!RequireObjective && goal.Job==Job.Search && lastScans!=scans)
        {
            lastScans=scans;
            Start(s);
        }
        walked+=previous.Flat(s.Pos);
        previous=s.Pos;
        last=s.Time;
        // The route to an underground source can turn back under its start.
        // Count only a reduction in remaining path for the same destination.
        if(key!=null && key!=goal.Key){changes++;remaining=null;}
        if((goal.ObjectEntry>0 || goal.Job==Job.HandIn || shared && goal.Job==Job.Search) && left is { } distance)
        {
            if(remaining-distance>70) Start(s);
            remaining??=distance;
        }
        key=goal.Key;
        if(RequireObjective && ComparePasses && Primary>0 && goal.Quest==Primary &&
            passes.Observe(s,goal,left) is { } cycle) return cycle;
        double elapsed=s.Time-started,net=s.Pos.Flat(anchor);
        if(elapsed<35) return null;
        if(net>120 && net>walked*.7){Start(s);return null;}
        bool circling=walked>=120 && (net<walked*.42 || changes>=5 && net<walked*.7);
        bool stalled=elapsed>=65 && net<35;
        if(!circling && !stalled) return null;

        var message=$"нет прогресса {elapsed:F0} с, пройдено {walked:F0}, смещение {net:F0}";
        return new(s.Seq,s.Time,goal.Quest,message,elapsed,walked,net,0);
    }
}
