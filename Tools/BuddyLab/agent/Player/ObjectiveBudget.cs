// One per journal objective and character (the Director owns the collection).
// The lifetime totals are retained across replans. Only verified progress starts
// a fresh allowance. Durations have disjoint owners, including missing telemetry.
internal enum Effort { Search, Travel, Diversion, Defense, Service, Recovery, Gap, Away, Work }
internal sealed partial class ObjectiveBudget
{
    internal const int MaxStarts=2;
    internal const double MaxDiversion=35,ReviewAge=75;
    private readonly double[] time=new double[9];
    private readonly double created;
    private double epoch,diversionBase;
    private int starts;
    private readonly Dictionary<string,Location> locations=[];
    private int kills,drops;
    private readonly HashSet<int> observedLives=[];
    internal readonly SearchTrail Route=new();
    private sealed class Location
    {
        internal int Visits,Empty;
        internal double Until,Seconds;
        internal readonly HashSet<int> Approaches=[];
    }
    internal readonly int Primary;
    internal long Revision {get;private set;}
    internal QuestStep? Objective {get;private set;}
    internal int Credits {get;private set;}
    internal int Starts=>starts;
    internal long Xp {get;private set;}
    private int water,skills,cooking,advances;
    internal int Sites=>locations.Count;
    internal double Last {get;private set;}
    internal string Quality {get;private set;}="unknown";
    internal string Reason {get;private set;}="selected";
    internal string Wake {get;private set;}="progress-or-replan";
    internal double? RetryAt {get;private set;}
    internal double? ConfirmedAt {get;private set;}
    internal bool Changed {get;private set;}
    internal bool Reviewed {get;private set;}
    internal double SinceResult=>Last-epoch;
    internal double Spent=>time[(int)Effort.Diversion]-diversionBase;
    internal bool Exhausted=>starts>=MaxStarts || Spent>=MaxDiversion || SinceResult>=ReviewAge;
    internal int StartsLeft=>Math.Max(0,MaxStarts-starts);
    internal double TimeLeft=>Math.Max(0,Math.Min(MaxDiversion-Spent,ReviewAge-SinceResult));
    internal ObjectiveBudget(int primary,QuestStep? step,double at,long revision)
    {
        Primary=primary;
        Objective=step;
        created=epoch=Last=at;
        Revision=revision;
        Quality=step==null?"unknown":"observed";
        Changed=true;
    }
    internal void Tick(double at,Effort kind)
    {
        if(at<=Last) return;
        time[(int)kind]+=at-Last;
        Last=at;
    }
    internal void Note(string reason,string wake="progress-or-replan",double? retry=null)
    {
        if(Reason==reason && Wake==wake && RetryAt==retry) return;
        Reason=reason;Wake=wake;RetryAt=retry;Changed=true;
    }
    internal void Published()=>Changed=false;
    internal void Review(string why,string wake,double? retry)
    {
        Reviewed=true;
        Note(why,wake,retry);
    }
    internal void Begin()
    {
        starts++;
        Note(starts>=MaxStarts?"last-diversion":"diversion-started","return-to-objective");
    }
    internal void Character(long xp)=>Xp+=Math.Max(0,xp);
    internal void Stock(Snapshot from,Snapshot s)
    {
        // These are observations, not attribution of a purchase or lesson.
        if(from.Bag is {Water:>=0} old && s.Bag is {Water:>=0} now)
            water+=Math.Max(0,now.Water-old.Water);
        if(from.Camp?.Skills is {} a && s.Camp?.Skills is {} b)
            skills+=b.Except(a).Count(x=>x>0);
        if(from.Camp?.Kitchen is {Owned:true} before && s.Camp?.Kitchen is {Owned:true} after)
            cooking+=Math.Max(0,after.Skill-before.Skill);
    }
    internal void Read(Snapshot s,ProgressDelta[] changes,ref long serial)
    {
        var before=Objective;
        var step=IntentJournal.Read(s,Primary,before?.Key);
        if(step==null || s.LinkRecovering || s.Blocked || s.Dead ||
            before?.Phase is Stage.Active or Stage.Ready && step.Phase is Stage.Absent or Stage.Failed ||
            before!=null && step.Key==before.Key && step.Phase==before.Phase &&
            (step.Current<before.Current || step.Need!=before.Need))
        {
            if(Quality!="unknown") Note("incomplete-journal","fresh-journal");
            Quality="unknown";
            return;
        }
        if(Quality=="unknown") Note("journal-restored");
        Quality="observed";
        Objective=step;
        if(before==null) return;
        var credits=changes.Where(d=>d.Quest==Primary && d.Kind=="work" && d.Units>0).Sum(d=>d.Units);
        if(before.Key==step.Key) credits=Math.Max(credits,step.Current-before.Current);
        bool stage=before.Phase!=step.Phase && step.Phase is Stage.Active or Stage.Ready or Stage.Rewarded;
        bool completed=before.Key!=step.Key && before.Phase==Stage.Active && step.Phase==Stage.Active;
        if(!stage && !completed && credits<=0) return;
        Credits+=(int)credits;
        ConfirmedAt=s.Time;
        Revision=++serial;
        epoch=s.Time;diversionBase=time[(int)Effort.Diversion];
        starts=0;Reviewed=false;
        Route.Reset();
        Note(step.Phase==Stage.Rewarded?"reward-confirmed":stage?"journal-confirmed":"work-confirmed");
    }
    internal void Search(Snapshot a,Snapshot b,Goal goal,float? left)
    {
        // A move toward a new cell is route progress. Inspect a site only when
        // close enough to see it, never from a speculative destination.
        int entry=goal.ObjectEntry>0?goal.ObjectEntry:goal.ServiceEntry;
        int x=(int)Math.Floor(goal.Target.X/24),y=(int)Math.Floor(goal.Target.Y/24);
        string site=$"{b.Map}/{b.Zone}/{x}/{y}/{(int)Math.Floor(goal.Target.Z/10)}/{entry}";
        if(!locations.TryGetValue(site,out var data))
        {
            if(locations.Count>=64) locations.Remove(locations.MinBy(p=>p.Value.Until).Key);
            locations[site]=data=new();
        }
        data.Seconds+=b.Time-a.Time;
        data.Approaches.Add((int)Math.Floor(Math.Atan2(b.Pos.Y-goal.Target.Y,b.Pos.X-goal.Target.X)*4/Math.PI));
        if(b.Pos.Distance(goal.Target)<20 && b.Time>=data.Until &&
            b.Work?.Any(w=>w.Quest==Primary && (w.Creatures.Length>0 || w.Objects.Length>0))==true &&
            (data.Visits==0 || Route.Distance>=data.Visits*20))
        {
            bool seen=b.Units.Any(u=>!u.Dead && u.Sight && b.Wants(Primary,u.Entry)) ||
                b.Resources?.Any(r=>b.Wants(Primary,r.Entry,true))==true;
            if(!seen) data.Empty++;
            data.Visits++;data.Until=b.Time+10;
            Note(seen?"source-seen":data.Visits==1?"first-inspection":"empty-revisit");
        }
        if(Route.Move(a,b,goal,left)){advances++;Note("route-advanced");}
    }
    internal void Loot(int life,int entry,Snapshot before,Snapshot after)
    {
        if(observedLives.Contains(life) || observedLives.Count>=128 ||
            before.Work?.FirstOrDefault(p=>p.Quest==Primary && p.Item>0 && p.Current<p.Need &&
                p.Creatures.Contains(entry) && Objective?.Key=="item:"+p.Item) is not {} part) return;
        var now=after.Work?.FirstOrDefault(p=>p.Quest==part.Quest && p.Item==part.Item && p.Need==part.Need);
        if(now==null || now.Current<part.Current || before.Map!=after.Map || after.LinkRecovering) return;
        observedLives.Add(life);
        kills++;
        if(now.Current>part.Current) drops++;
        Note(now.Current>part.Current?"drop-confirmed":"source-without-drop");
    }
    internal ObjectiveProgress View()
    {
        int visits=0,empty=0;
        foreach(var p in locations.Values){visits+=p.Visits;empty+=p.Empty;}
        return new(Primary,Objective?.Key??"unresolved",Revision,Quality,Reason,
            Last-created,time[0],time[1],time[2],time[3],time[4],time[5],time[6],time[7],time[8],
            starts,StartsLeft,TimeLeft,
            Credits,Xp,locations.Values.Count(p=>p.Visits!=0),empty,kills,drops,
            visits==0?null:(empty+1d)/(visits+2),kills==0?null:(drops+1d)/(kills+2),
            ConfirmedAt,Wake,RetryAt,water,skills,cooking,advances);
    }
}

// Search exposure is continuous across pauses. Geometry is not: motion during
// combat, a teleport and a reconnect cannot be used to prove a physical loop.
internal sealed class SearchTrail
{
    private readonly Dictionary<(int,int,int),(double distance,int visits)> first=[];
    private Point? origin;
    private string? approach;
    private float? remaining;
    private int crossings;
    internal double Active {get;private set;}
    internal double Distance {get;private set;}
    internal bool Loop=>origin!=null && ((Active>=35 && Distance>=120 && crossings>=3) ||
        (Active>=65 && Distance<35));
    internal void Reset()
    {
        origin=null;approach=null;remaining=null;crossings=0;
        Active=Distance=0;first.Clear();
    }
    internal bool Move(Snapshot a,Snapshot b,Goal goal,float? left)
    {
        bool advanced=approach==goal.Key && remaining-left>=70;
        if(advanced) Reset();
        if(approach!=goal.Key || !remaining.HasValue){approach=goal.Key;remaining=left;}
        origin??=a.Pos;
        Active+=b.Time-a.Time;
        Distance+=a.Pos.Flat(b.Pos);
        var cell=((int)MathF.Floor(b.Pos.X/10),(int)MathF.Floor(b.Pos.Y/10),(int)MathF.Floor(b.Pos.Z/4));
        if(!first.TryGetValue(cell,out var old))
        {
            if(first.Count>=96) first.Remove(first.MinBy(p=>p.Value.distance).Key);
            first.Add(cell,(Distance,1));
        }
        else if(Distance-old.distance>=50)
        {
            // Several adjacent cells on the return leg are still one pass.
            first[cell]=(Distance,old.visits+1);
            if(b.Pos.Flat(origin.Value)<Distance*.42) crossings=Math.Max(crossings,old.visits+1);
        }
        return advanced;
    }
}
