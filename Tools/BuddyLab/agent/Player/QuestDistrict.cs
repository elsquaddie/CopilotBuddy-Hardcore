using System.Text.Json;

// Per expedition, shared across the simulated Director restarts. Catalog and
// minimap nominate a place. Only a live dialog can name an offer to accept.
internal sealed class QuestDistrict(QuestEligibility rules)
{
    public QuestProof Journal {get;}=new();
    private readonly Dictionary<int,string> deferred=[];
    private readonly HashSet<string> risks=[];
    private readonly HashSet<(int Quest,string Reason)> history=[];
    private readonly Dictionary<(Point,ulong),ApproachRisk> costs=[];
    private Snapshot? frame;
    private int rescans,unresolved,linked;
    public IReadOnlyDictionary<int,string> Deferred=>deferred;
    public int Rescans=>rescans;
    public int Unresolved=>unresolved;

    public void Rescan()
    {
        rescans++;
        deferred.Clear();
        frame=null;
    }

    public void Defer(int quest,string reason)
    {
        if(quest>0)
        {
            deferred[quest]=reason;
            history.Add((quest,reason));
        }
        risks.Add(reason);
    }

    public string? BlockedWork(Snapshot s,int quest)
    {
        var reason=rules.RejectWork(s,quest);
        if(reason!=null) Defer(quest,reason);
        return reason;
    }

    public bool CanTake(Snapshot s,int quest)
    {
        if(s.Journal==null || s.Completed==null || s.Status(quest)!=Stage.Absent) return false;
        if(rules.Reject(s,quest) is { } reason)
        {
            Defer(quest,reason);
            return false;
        }
        deferred.Remove(quest);
        return true;
    }

    public int Offer(Snapshot s,int preferred)
    {
        if(s.Ui.Pane!=Pane.Gossip) return 0;
        return (s.Ui.Offers??[]).Where(q=>CanTake(s,q))
            .OrderByDescending(q=>q==preferred).ThenBy(q=>q).FirstOrDefault();
    }

    private ApproachRisk Risk(Snapshot s,Point target,ulong id)
    {
        if(!ReferenceEquals(s,frame))
        {
            costs.Clear();
            frame=s;
        }
        if(!costs.TryGetValue((target,id),out var risk))
            costs[(target,id)]=risk=QuestApproach.Assess(s,target,id);
        return risk;
    }

    public double Cost(Snapshot s,Point target,ulong id=0)=>Risk(s,target,id).Penalty;

    public bool Safe(Snapshot s,Point target,ulong id=0,int quest=0)
    {
        if(Risk(s,target,id).Reason is not { } reason) return true;
        Defer(quest,reason);
        return false;
    }

    public Goal? Site(Snapshot s,Goal goal)=>Safe(s,goal.Target,quest:goal.Quest)
        ? goal with {Priority=goal.Priority+Cost(s,goal.Target)} : null;

    public IEnumerable<Opportunity> Accessible(Snapshot s,IEnumerable<Opportunity> options,Point[] marks)
    {
        var places=options.ToArray();
        foreach(var mark in marks)
        {
            // Unbound pins must be checked against the next observation. Never
            // manufacture a quest or a movement command from a color alone.
            if(places.Any(o=>o.Goal.Target.Flat(mark)<13)) linked++;
            else unresolved++;
        }
        foreach(var option in places)
        {
            if(option.Live is {Id:0} || option.Live is {Unavailable:true,Available:false} && !option.Return) continue;
            Point target=option.Goal.Target;
            if(Safe(s,target,quest:option.Quest))
            {
                // A catalog location is a hypothesis. It must never suppress a
                // new observation or another spawn of the same provider type.
                var instance=option.Live is { } live ? $"/{s.Map}/live/{live.Id}" :
                    FormattableString.Invariant($"/{s.Map}/catalog/{target.X:R}/{target.Y:R}/{target.Z:R}");
                yield return option with {Instance=instance,Score=option.Score+Cost(s,target)};
            }
        }
    }

    public void Finish(string path)
    {
        var postponements=history.Select(h=>new {h.Quest,h.Reason});
        var report=new {rescans,linked,unresolved,postponements,risks,Journal.Accepted,Journal.Ready,Journal.Paid};
        File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(report));
    }
}

// The trial outcome is checked independently of TrialWorld's internal paid set.
// Receipts open an observation window, never grant quest progress.
internal sealed class QuestProof
{
    public HashSet<int> Accepted {get;}=[];
    public HashSet<int> Ready {get;}=[];
    public HashSet<int> Paid {get;}=[];
    private readonly Dictionary<int,(Op op,double until)> pending=[];
    private long seq=-1;
    private double time=-1;
    private Dialog? previous;

    public void Observe(Snapshot s)
    {
        if(s.Seq<=seq || !double.IsFinite(s.Time) || s.Time<time) return;
        if(s.Last is {Issued:true,Command:{Op:Op.Accept or Op.Claim,Quest:>0} cmd} receipt &&
           receipt.Seq==seq && receipt.At>=time && receipt.At<=s.Time && previous?.Quest==cmd.Quest &&
           previous.Pane==(cmd.Op==Op.Accept?Pane.Offer:Pane.Reward))
            pending[cmd.Quest]=(cmd.Op,receipt.At+12);
        previous=s.Ui;
        seq=s.Seq;
        time=s.Time;
        if(s.Journal==null || s.Completed==null) return;
        foreach(var (id,window) in pending.ToArray())
        {
            if(window.until<s.Time) {pending.Remove(id);continue;}
            if(window.op==Op.Accept && s.Status(id) is Stage.Active or Stage.Ready && !s.Completed.Contains(id))
                Accepted.Add(id);
            else if(window.op==Op.Claim && Ready.Contains(id) && s.Completed.Contains(id) && s.Status(id)==Stage.Rewarded)
                Paid.Add(id);
            else continue;
            pending.Remove(id);
        }
        foreach(var j in s.Journal)
            if(Accepted.Contains(j.Id) && s.CanTurnIn(j.Id)) Ready.Add(j.Id);
    }

    public bool Complete(int[] expected)=>Accepted.SetEquals(expected) && Ready.SetEquals(expected) && Paid.SetEquals(expected);
}
