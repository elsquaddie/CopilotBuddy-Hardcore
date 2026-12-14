using System.Text.Json;

// Created only by the local expedition runner. QuestAgenda retains ownership
// of the primary. The session resolves its current step and temporary goals.
internal sealed class TrialIntent(string folder,int seed,int map)
{
    private IntentSession session=new();
    private readonly Dictionary<string,int> decisions=[];
    private readonly Dictionary<string,int> exits=[];
    private readonly Dictionary<string,int> releases=[];
    private readonly string scope=Path.Combine(folder,seed.ToString());
    private int restarts,resumptions,progress;
    private int committed;
    public IntentDecision? Current=>session.Current;

    public void Observe(Snapshot s,QuestAgenda agenda,bool preferLoot=false)
    {
        int id=agenda.Primary;
        // An explicit deferral by the quest owner supersedes an old target.
        if(committed!=0 && id!=committed) session.Release(committed);
        committed=id;
        QuestOffer[] offers=id>0?[new(id,map,0)]:[];
        var previous=Current;
        var result=session.Decide(s,s.Time,offers,preferLoot:preferLoot);
        if(previous?.Choice.Kind!=result.Choice.Kind)
            Count(decisions,result.Choice.Kind.ToString());
        if(session.LastExit!=null) Count(exits,session.LastExit);
        if(session.LastRelease!=null) Count(releases,session.LastRelease);
        if(result.Reason=="resumed" && previous?.Quest==id && id>0) resumptions++;
        if(result.Step is { } step && previous?.Step is { } old &&
           step.Quest==old.Quest && step.Key==old.Key && step.Current>old.Current) progress++;
    }

    // Travel keeps its active target, then minimizes distance. This ordering
    // breaks equal costs only, without hiding another usable quest source.
    public IEnumerable<Resource> Prefer(Snapshot s,IEnumerable<Resource> options)
    {
        var step=Current?.Step;
        return options.OrderByDescending(r=>step!=null &&
            IntentJournal.ForSource(s,step.Quest,step.Key,r.Entry,true)?.Key==step.Key).ThenBy(r=>r.Id);
    }

    public void Bind(Snapshot s,int quest,int entry,bool resource)=>session.Bind(s,quest,entry,resource);

    public void Restart(double time)
    {
        var path=scope+".intent.json";
        File.WriteAllBytes(path,session.Save(scope,time));
        session=IntentSession.Restore(File.ReadAllBytes(path),scope,time);
        restarts++;
    }

    public void Finish()
    {
        var log=new {decisions,exits,releases,restarts,resumptions,progress};
        File.WriteAllBytes(scope+".intent-summary.json",JsonSerializer.SerializeToUtf8Bytes(log));
    }

    private static void Count(Dictionary<string,int> counts,string key)=>counts[key]=counts.GetValueOrDefault(key)+1;

    public bool Allows(IntentKind kind,ulong id)=>Current?.Choice==new IntentChoice(kind,id);
}
