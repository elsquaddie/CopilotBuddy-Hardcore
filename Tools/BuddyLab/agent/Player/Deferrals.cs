// A delay owns both the route veto and (only if there is no alternative)
// the pause in the agenda. Either expiry or fresh evidence removes both.
internal enum DeferralScope { Work, Approach, Source, Delivery, Area }
internal enum ReopenOn { Retry, SourceAvailable, ReceiverAvailable, SafeGather, JournalChange }

internal sealed record Deferral(int Quest,string Reason,double Until,bool Ready,bool RouteOnly=false,
    string Key="",DeferralScope Scope=DeferralScope.Work,ReopenOn Release=ReopenOn.Retry,
    bool Suspend=true,bool Recoverable=false,int Map=-1,int Level=0,bool WasOpen=false)
{
    internal static string TaskKey(int quest,bool delivery)=>(delivery?"delivery/":"work/")+quest;
    internal bool Specific=>Map>=0;
    internal bool Applies(int quest,bool delivery,double time)=>
        Quest==quest && Ready==delivery && Suspend && Until>time;

    private bool Receiver(Snapshot s)
    {
        if(s.Sources==null || !s.CanTurnIn(Quest)) return false;
        foreach(var npc in s.Sources)
        {
            if(npc is not {Id:>0,TurnIn:true,Unavailable:false}) continue;
            if(Specific ? "hand"+Contact.From(npc).Key==Key :
                QuestCatalog.For(s.Map).Any(x=>x.Quest==Quest && x.End?.Matches(npc)==true)) return true;
        }
        return false;
    }

    private bool ResourceAvailable(Snapshot s)=>s.Slots>0 && s.Resources?.Any(n=>
        n.Id!=0 && !n.Cache && n.Pos.Distance(s.Pos)<=40 && s.Wants(Quest,n.Entry,true) &&
        !s.Units.Any(u=>u.Hostile && !u.Dead &&
            Math.Min(u.Pos.Flat(n.Pos),s.Ahead(u).Flat(n.Pos))<Passage.Buffer(u)))==true;

    internal bool Open(Snapshot s)=>Release switch
    {
        ReopenOn.ReceiverAvailable=>Receiver(s),
        ReopenOn.SafeGather=>s.Level>Level || ResourceAvailable(s),
        ReopenOn.SourceAvailable=>ResourceAvailable(s) || s.Slots>0 &&
            s.Units.Any(u=>s.Wants(Quest,u.Entry) && u.Free && !u.Dead && s.CanEngage(u)),
        ReopenOn.JournalChange=>s.Level>Level,
        _=>false
    };
}

internal sealed class Deferrals
{
    internal const int Limit=64;
    private readonly Dictionary<string,Deferral> byKey=new(StringComparer.Ordinal);
    internal bool Dirty {get;set;}
    internal IEnumerable<Deferral> Scheduled=>byKey.Values.Where(d=>d.Quest>0);
    internal void AdoptRoutes(Deferrals local)
    {
        foreach(var d in local.byKey.Values)
            if(d.Quest==0 && !byKey.ContainsKey(d.Key)) Set(d);
    }
    internal Deferral? Find(string key)=>byKey.GetValueOrDefault(key);
    internal Deferral? Held(int id,double time,bool delivery)=>
        Scheduled.FirstOrDefault(d=>d.Applies(id,delivery,time));
    internal bool Allowed(string key,double time)=>!byKey.TryGetValue(key,out var d) || d.Until<=time;

    internal void Forget(string key)
    {
        if(byKey.Remove(key,out var old) && old.Quest>0) Dirty=true;
    }

    internal void Set(Deferral d)
    {
        if(byKey.TryGetValue(d.Key,out var prior))
        {
            // A local replan must not replace a stronger, reasoned delay.
            if(prior.Quest>0 && d.Quest==0 && prior.Until>=d.Until) return;
            if(prior.Quest>0) Dirty=true;
        }
        else if(d.Quest>0 && Scheduled.Count()>=Limit)
            Forget(Scheduled.MinBy(x=>x.Until)!.Key);
        else if(byKey.Count>=Limit*3)
            Forget(byKey.Values.Where(x=>x.Quest==0).MinBy(x=>x.Until)!.Key);
        byKey[d.Key]=d;
        if(d.Quest>0) Dirty=true;
    }

    internal void EnterMap(int map)
    {
        foreach(var d in byKey.Values)
            if(d.Quest==0 || d.Specific && d.Map!=map) Forget(d.Key);
    }

    internal void Observe(Snapshot s)
    {
        foreach(var d in byKey.Values)
        {
            // Keep a bounded failure history for repeat casting-position failures.
            if(d.Quest==0)
            {
                if(s.Time-d.Until>=120) Forget(d.Key);
                continue;
            }
            if(d.Until<=s.Time || d.Specific && d.Map!=s.Map ||
                s.Status(d.Quest) is Stage.Rewarded or Stage.Failed ||
                !d.Ready && s.Status(d.Quest)==Stage.Ready)
            {
                Forget(d.Key);
                continue;
            }
            if(!s.Calm || s.LinkRecovering || s.Casting || FieldProgress.Dropped(s)) continue;
            bool open=d.Open(s);
            if(open && !d.WasOpen) Forget(d.Key);
            else if(!open && d.WasOpen && (d.Ready?s.Sources!=null:s.Work!=null && s.Resources!=null))
            {
                byKey[d.Key]=d with {WasOpen=false};
                Dirty=true;
            }
        }
    }
}
