// A catalog position is a search lead. Only an observed, available source can
// be opened, and only a fresh change of its objective can confirm progress.
internal sealed class QuestObjects
{
    private sealed record Attempt(long Seq,int Map,ulong Id,QuestStep Before,double Until,bool Issued=false);
    private Attempt? pending;
    public bool Pending=>pending!=null;
    public int Confirmed {get;private set;}
    public int Unconfirmed {get;private set;}

    public static bool Arrived(Snapshot s,Goal goal)=>goal.ObjectEntry>0
        ? s.Pos.Distance(goal.Target)<=goal.Radius+1
        : s.Pos.Flat(goal.Target)<7;

    public ActionPlan? Choose(Snapshot s,int[] unfinished,Travel travel,QuestDistrict? district,TrialIntent? intent)
    {
        if(s.Resources is not {Length:>0} nodes || s.Combat || s.Dead || s.Blocked ||
            s.Units.Any(u=>u.Attacker && !u.Dead)) return null;
        var options=nodes.Where(r=>QuestRanking.CanGather(s,r,travel,district) &&
            unfinished.Any(q=>s.Wants(q,r.Entry,true)));
        if(intent!=null) options=intent.Prefer(s,options);
        List<Goal> goals=[];
        foreach(var node in options)
        {
            int quest=unfinished.First(q=>s.Wants(q,node.Entry,true));
            var g=new Goal(Job.Gather,quest,node.Pos,node.Id,"resource"+node.Id,3,
                district?.Cost(s,node.Pos)??0,node.Entry);
            if(node.Reach && Arrived(s,g) && !Passage.Unsafe(s,node.Pos))
            {
                intent?.Bind(s,quest,node.Entry,true);
                travel.Arrive(g);
                return new(Op.Gather,"собрать предмет задания",quest,node.Id);
            }
            goals.Add(g);
        }
        if(goals.Count==0) return null;
        // Compare all visible approaches on the mesh. A close XY or 3D point
        // can require a much longer walk via another level or entrance.
        var result=travel.Go(s,goals);
        if(travel.Focus is {Job:Job.Gather} selected)
            intent?.Bind(s,selected.Quest,selected.ObjectEntry,true);
        return result;
    }

    public void Begin(Snapshot s,ActionPlan action)
    {
        if(action.Op==Op.Gather && s.Resources?.FirstOrDefault(r=>r.Id==action.Id) is { } node &&
            IntentJournal.ForSource(s,action.Quest,null,node.Entry,true) is { } step)
            pending=new(s.Seq,s.Map,node.Id,step,s.Time+3);
    }

    public void Observe(Snapshot s,Travel travel)
    {
        if(pending is not { } attempt || s.Seq<=attempt.Seq) return;
        if(s.Map!=attempt.Map){pending=null;return;}
        if(s.Last is { } r && r.Command.Id==attempt.Id)
        {
            if(r.Seq==attempt.Seq && r.Command.Op==Op.Gather)
            {
                if(!r.Issued){pending=null;return;}
                pending=attempt=attempt with {Issued=true,Until=r.At+3};
            }
            if(attempt.Issued && r.Command.Op==Op.TakeLoot && r.Issued)
                pending=attempt=attempt with {Until=r.At+3};
        }
        var before=attempt.Before;
        if(attempt.Issued && IntentJournal.Read(s,before.Quest,before.Key) is { } after &&
            (after.Key==before.Key && after.Need==before.Need && after.Current>before.Current ||
             after.Phase==Stage.Ready && before.Current+1==before.Need))
        {
            Confirmed++;
            pending=null;
        }
        else if(s.Time>=attempt.Until)
        {
            if(attempt.Issued)
            {
                Unconfirmed++;
                travel.Defer("resource"+attempt.Id,s.Time+20);
            }
            pending=null;
        }
    }
}
