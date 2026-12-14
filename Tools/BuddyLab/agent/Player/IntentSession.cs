// A session belongs to one local attempt. Only fresh snapshots may advance it.
// The quest is the durable parent. Temporary targets are leases, never queued commands.
internal sealed partial class IntentSession
{
    private const double Recheck=5;
    private readonly Dictionary<IntentChoice,double> avoided=[];
    private QuestStep? step;
    private int map=-1;
    private long lastSeq=-1;
    private double lastTime=-1;
    private double? missingSince,absentSince;
    private double? bestDistance;
    private bool restored;
    private int lastSlots,lastWater;
    public string? LastExit {get;private set;}
    public string? LastRelease {get;private set;}
    public IntentDecision? Current {get;private set;}

    public IntentDecision Decide(Snapshot s,double now,IReadOnlyList<QuestOffer> offers,bool stop=false,bool preferLoot=false)
    {
        if(Current?.Choice.Kind==IntentKind.Stop) return Current;
        if(stop || s.Dead || s.Hp<=0)
            return Finish(IntentKind.Stop,stop?"manual_stop":"death",Math.Max(0,lastTime));
        if(!Fresh(s,now))
            return new(step?.Quest??0,step,new(IntentKind.Wait),"stale_frame",Math.Max(0,lastTime)+.25);
        LastExit=LastRelease=null;
        InspectExit(s);
        lastSlots=s.Slots;
        lastWater=s.Bag?.Water??-1;
        lastTime=s.Time;
        lastSeq=s.Seq;
        if(s.Blocked) return Finish(IntentKind.Stop,"blocked",s.Time);
        bool moved=map>=0 && s.Map!=map;
        if(moved)
        {
            avoided.Clear();
            missingSince=absentSince=null;
        }
        map=s.Map;
        var previous=Current?.Choice;
        var focus=moved || restored ? null : previous;
        restored=false;
        Expire(s,focus);
        var choice=IntentChoices.Select(s,focus,c=>!avoided.ContainsKey(c),preferLoot);
        if(choice?.Kind==IntentKind.Defend || s.Combat)
        {
            if(focus?.Kind==IntentKind.Cache) avoided[focus]=s.Time+30;
            return Interrupt(s,choice??new(IntentKind.Wait),"threat",.25);
        }

        string? hold=Refresh(s,offers);
        if(choice is {Kind:IntentKind.Recover or IntentKind.Wait})
            return Interrupt(s,choice,choice.Kind==IntentKind.Recover?"recover":"busy",.5);
        if(moved) return Finish(IntentKind.Review,"map_changed",s.Time+.25);
        if(choice!=null && (choice.Kind!=IntentKind.Cache || step?.Key!="turn-in"))
            return Interrupt(s,choice,choice.Kind==IntentKind.Loot?"own_loot":"safe_cache",Recheck);
        if(hold!=null) return Finish(IntentKind.Review,hold,NextCheck(s.Time));
        if(step==null) return Finish(IntentKind.Wait,"no_verified_task",s.Time+1);
        bool resume=previous!=null && previous.Kind!=IntentKind.Quest;
        return Finish(IntentKind.Quest,resume?"resumed":"committed",s.Time+Recheck);
    }

    internal void Bind(Snapshot s,int quest,int entry,bool resource)
    {
        if(step==null || step.Quest!=quest || Current?.Choice.Kind!=IntentKind.Quest ||
           s.Seq!=lastSeq || s.Time!=lastTime || s.Map!=map) return;
        var chosen=IntentJournal.ForSource(s,quest,step.Key,entry,resource);
        if(chosen==null || chosen.Key==step.Key) return;
        step=chosen;
        Current=Current with {Step=step,Reason="source_selected"};
    }

    internal void Release(int quest)
    {
        if(step?.Quest!=quest || Current?.Choice.Kind==IntentKind.Stop) return;
        step=null;
        missingSince=absentSince=null;
    }

    private bool Fresh(Snapshot s,double now)=>s.Seq>lastSeq && s.Time>=0 && s.Time>=lastTime &&
        double.IsFinite(now) && now-s.Time is >=0 and <=.25;

    private void InspectExit(Snapshot s)
    {
        if(Current?.Choice is not {Kind:IntentKind.Cache or IntentKind.Loot} task) return;
        if(restored || map!=s.Map) {LastExit="revalidate";return;}
        if(s.Combat || s.Units.Any(a=>a.Attacker && !a.Dead)) {LastExit="threat";return;}
        bool present=task.Kind==IntentKind.Cache
            ? s.Resources?.Any(r=>r.Id==task.Target && r.Cache)==true
            : s.Units.Any(a=>a.Id==task.Target && a.Dead && a.OwnLoot);
        if(present || s.Ui.Pane==Pane.Loot && s.Ui.LootId==task.Target) return;
        LastExit=VerifiedLoot(s,task)?"observed_change":"unconfirmed";
    }

    private bool VerifiedLoot(Snapshot s,IntentChoice task)
    {
        if(s.Last is not {Issued:true,Command.Op:Op.TakeLoot} receipt ||
           receipt.Seq!=lastSeq || receipt.Command.Id!=task.Target || receipt.At<lastTime || receipt.At>s.Time)
            return false;
        if(s.Slots<lastSlots || lastWater>=0 && s.Bag?.Water>lastWater) return true;
        if(step==null) return false;
        var after=IntentJournal.Read(s,step.Quest,step.Key);
        return after?.Key==step.Key && after.Need==step.Need && after.Current>step.Current;
    }

    private void Expire(Snapshot s,IntentChoice? focus)
    {
        foreach(var item in avoided.Where(x=>x.Value<=s.Time).ToArray()) avoided.Remove(item.Key);
        if(focus is not {Kind:IntentKind.Cache or IntentKind.Loot}) return;
        // Allow a fresh observation of an opened container, never a second open on timeout.
        if(Current!.ReviewAt<=s.Time && !(s.Ui.Pane==Pane.Loot && s.Ui.LootId==focus.Target))
        {
            if(DistanceTo(s,focus) is double distance && distance+1<=bestDistance)
            {
                bestDistance=distance;
                return;
            }
            avoided[focus]=s.Time+Recheck;
            LastExit??="recheck_timeout";
        }
    }

    private static double? DistanceTo(Snapshot s,IntentChoice choice)
    {
        Point? pos=choice.Kind switch
        {
            IntentKind.Cache=>s.Resources?.FirstOrDefault(r=>r.Id==choice.Target && r.Cache)?.Pos,
            IntentKind.Loot=>s.Units.FirstOrDefault(u=>u.Id==choice.Target && u.Dead && u.OwnLoot)?.Pos,
            _=>null
        };
        return pos is Point p ? s.Pos.Distance(p) : null;
    }

    private IntentDecision Interrupt(Snapshot s,IntentChoice choice,string why,double duration)
    {
        if(Current?.Choice!=choice) bestDistance=DistanceTo(s,choice);
        double until=Current!=null && Current.Choice==choice && Current.ReviewAt>s.Time
            ? Current.ReviewAt : s.Time+duration;
        return Current=new(step?.Quest??0,step,choice,why,until);
    }

    private IntentDecision Finish(IntentKind kind,string reason,double until)
        =>Current=new(step?.Quest??0,step,new(kind),reason,until);

    private double NextCheck(double time)=>missingSince is double since && since+Recheck>time
        ? since+Recheck : time+.5;

    private static IEnumerable<QuestOffer> Admitted(Snapshot s,IReadOnlyList<QuestOffer> offers)
        =>offers.Where(o=>o.Quest>0 && o.Map==s.Map)
            .GroupBy(o=>o.Quest).Where(g=>g.All(o=>o.Reachable && double.IsFinite(o.Cost)))
            .Select(g=>g.MinBy(o=>o.Cost)!).OrderBy(o=>o.Cost).ThenBy(o=>o.Quest);

    private string? Refresh(Snapshot s,IReadOnlyList<QuestOffer> offers)
    {
        if(step!=null)
        {
            int id=step.Quest;
            var next=IntentJournal.Read(s,id,step.Key);
            if(next?.Phase==Stage.Absent) absentSince??=s.Time;
            else absentSince=null;
            bool absent=s.Time-absentSince>=12;
            if(absent || next?.Phase is Stage.Rewarded or Stage.Failed ||
               offers.Any(o=>o.Quest==id && o.Map==map && !o.Reachable))
            {
                LastRelease=absent?"absent":next?.Phase switch {
                    Stage.Rewarded=>"rewarded", Stage.Failed=>"failed",_=>"unreachable"};
                step=null;
                missingSince=absentSince=null;
            }
            else return CheckPrimary(s,offers,next);
        }
        foreach(var offer in Admitted(s,offers))
        {
            var candidate=IntentJournal.Read(s,offer.Quest);
            if(candidate?.Phase is not (Stage.Active or Stage.Ready)) continue;
            step=candidate;
            break;
        }
        return null;
    }

    private string? CheckPrimary(Snapshot s,IReadOnlyList<QuestOffer> offers,QuestStep? next)
    {
        var prior=step!;
        if(next==null || next.Phase==Stage.Absent || Regressed(prior,next))
        {
            missingSince??=s.Time;
            if(s.Time-missingSince<Recheck) return "verify_journal";
            // The producer omits finished counters. Rebind only within this quest,
            // never count a missing row, a lower counter or a receipt as credit.
            next=IntentJournal.Read(s,prior.Quest);
            if(next?.Phase!=Stage.Active || next.Key==prior.Key || prior.Key=="turn-in")
                return "unverified_step";
        }
        step=next;
        missingSince=absentSince=null;
        if(!offers.Any(o=>o.Quest==prior.Quest && o.Map==map && o.Reachable && double.IsFinite(o.Cost)))
            return "verify_destination";
        return null;
    }

    private static bool Regressed(QuestStep prior,QuestStep next)=>
        prior.Key==next.Key && (prior.Need!=next.Need || next.Current<prior.Current);
}
