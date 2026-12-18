// Distance is not a quest result. Preserve this window across target swaps and replans,
// but never charge a fight, a meal, a dialogue or a long one-way trip to the search.
internal sealed class FieldProgress
{
    private double started,last,walked;
    private Point anchor,previous;
    private int? state;
    private string? key;
    private int changes;
    private float? remaining;
    private long lastScans;
    private double lastFailure=double.NegativeInfinity;
    public bool SeekReward {get;private set;}
    public int Primary {get;set;}

    private static int State(Snapshot s,int quest)
    {
        var hash=new HashCode();
        hash.Add(s.Map);hash.Add(quest);
        if(quest!=0) hash.Add(s.Status(quest));
        else foreach(var j in (s.Journal??[]).OrderBy(j=>j.Id)){hash.Add(j.Id);hash.Add(j.Phase);}
        foreach(var p in (s.Work??[]).Where(p=>quest==0 || p.Quest==quest)
            .OrderBy(p=>p.Quest).ThenBy(p=>p.Item).ThenBy(p=>p.Creatures.FirstOrDefault()).ThenBy(p=>p.Objects.FirstOrDefault()))
        {
            hash.Add(p.Quest);hash.Add(p.Item);hash.Add(p.Current);hash.Add(p.Need);
            hash.Add(p.Creatures.FirstOrDefault());hash.Add(p.Objects.FirstOrDefault());
        }
        return hash.ToHashCode();
    }
    private void Start(Snapshot s)
    {
        started=last=s.Time;
        anchor=previous=s.Pos;
        walked=changes=0;
        key=null;
        remaining=null;
    }

    public ActionPlan? Watch(Snapshot s,Travel travel,IntentPlanner strategy)
    {
        if(SeekReward && s.Journal?.Any(j=>s.CanTurnIn(j.Id))!=true) SeekReward=false;
        if(travel.Focus is not {Job:Job.Search or Job.Hunt or Job.Gather} goal) return null;
        int now=State(s,Primary);
        if(state!=now)
        {
            state=now;
            SeekReward=false;
            lastFailure=double.NegativeInfinity;
            Start(s);
        }
        // Checking previously unknown sites is progress. Re-visiting a known
        // empty spot cannot reset the movement watchdog.
        if(goal.Job==Job.Search && lastScans!=strategy.Scans)
        {
            lastScans=strategy.Scans;
            Start(s);
        }
        if(s.Time-last>6 || previous.Flat(s.Pos)>45) Start(s);
        walked+=previous.Flat(s.Pos);
        previous=s.Pos;
        last=s.Time;
        // The route to an underground source can turn back under its start.
        // Count only a reduction in remaining path for the same destination.
        if(key!=null && key!=goal.Key){changes++;remaining=null;}
        if(goal.ObjectEntry>0 && travel.Remaining is { } distance)
        {
            if(remaining-distance>70) Start(s);
            remaining??=distance;
        }
        key=goal.Key;
        double elapsed=s.Time-started,net=s.Pos.Flat(anchor);
        if(elapsed<35) return null;
        if(net>120 && net>walked*.7){Start(s);return null;}
        bool circling=walked>=120 && (net<walked*.42 || changes>=5 && net<walked*.7);
        bool stalled=elapsed>=65 && net<35;
        if(!circling && !stalled) return null;

        var message=$"нет прогресса {elapsed:F0} с, пройдено {walked:F0}, смещение {net:F0}";
        travel.Defer(goal.Key,s.Time+180);
        strategy.SkipArea(s,180);
        SeekReward=s.Journal?.Any(q=>s.CanTurnIn(q.Id))==true;
        bool repeated=s.Time-lastFailure<240;
        lastFailure=s.Time;
        Start(s);
        if(repeated && !SeekReward) return new(Op.Stop,message+" · повторный тупик, ухожу под охрану");
        return new(s.Moving?Op.Halt:Op.Wait,message+(SeekReward?" · возвращаюсь за наградой":" · меняю район"));
    }
}
