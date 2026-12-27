internal sealed class IntentPlanner(bool rite,bool pair,CombatExperience? experience=null)
{
    public QuestDistrict? District {get;set;}
    internal FieldAtlas? Atlas {get;set;}
    public CombatExperience Memory {get;}=experience??CombatExperience.Load();
    private readonly Dictionary<ulong,double> risk=[];
    private Snapshot? assessed;
    private double next;
    private readonly HuntingGrounds grounds=new();
    public void Avoid(Snapshot s,double until)=>grounds.Avoid(s.Pos,until);
    private bool initialized,underAttack;
    private double? chiefUnavailable;
    public void Prime(int map,AreaIndex index)=>grounds.Prime(map,index);
    public bool Loading=>grounds.Loading;
    public long Scans=>grounds.Scans;
    public long Count {get;private set;}
    public int[] Quests {get;private set;}=rite?[757]:pair?[747,752]:[747];
    public static int For(Actor actor,Snapshot s,int[]? allowed=null)=>s.Work!=null ?
        WorkEvidence.Pending(s,allowed).FirstOrDefault(t=>t.Creatures.Contains(actor.Entry))?.Quest??0 :
        actor.Entry switch {2955=>747,2952 or 2953=>757,8554=>3376,_=>0};

    public void Observe(Snapshot s)
    {
        if(!initialized)
        {
            if(rite && s.Chief is Stage.Active or Stage.Ready or Stage.Rewarded) Quests=[757,3376];
            initialized=true;
        }
        // Throttle the spatial index independently of current combat risk.
        bool fighting=s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead);
        if(s.Time<next && fighting==underAttack) return;
        underAttack=fighting;
        next=s.Time+.25;
        grounds.Observe(s);
        Count++;
        if(s.Work!=null) return;
        if(s.Chief==Stage.Active && s.Pos.Flat(World.Sharptusk.Sites[0])<55 &&
            !s.Units.Any(u=>u.Entry==8554 && !u.Dead && u.Free && Risk(s,u)<1))
            chiefUnavailable??=s.Time;
        else if(s.Units.Any(u=>u.Entry==8554 && !u.Dead && u.Free)) chiefUnavailable=null;
    }
    public bool ClearPatrol(Snapshot s,Actor mob,Point[] exit,bool resource=false)
    {
        foreach(var u in s.Units)
        {
            if(!u.Hostile || u.Dead || u.Id==mob.Id || s.ForecastPositions?.TryGetValue(u.Id,out var future)!=true) continue;
            if(!resource && (future.Flat(s.Pos)<Passage.Buffer(u)+5 || Assistance.Risk(s,mob,u,15)) && !s.CanPullGroup(mob)) return false;
            var prev=s.Pos;
            foreach(var end in exit)
            {
                if(!s.ExitClearance(mob,u,future,prev,end)) return false;
                prev=end;
            }
        }
        return true;
    }
    internal bool HasAlternative(Snapshot s,Travel travel,int quest)=>
        QuestRanking.Options(s,[quest],travel,this).Any();

    internal void SkipArea(Snapshot s,Travel travel,Goal goal,string reason,int seconds,QuestAgenda? agenda)
    {
        if(agenda==null || goal.Quest<=0)
        {
            travel.Defer(goal.Key,s.Time+seconds,reason);
            return;
        }
        travel.Defer(s,goal,reason,seconds,agenda,suspend:false);
        if(agenda.Primary==goal.Quest && !HasAlternative(s,travel,goal.Quest) &&
            agenda.Delays.Find(goal.Key) is {} d) agenda.Schedule(s,d with {Suspend=true});
    }
    private double Risk(Snapshot s,Actor a)
    {
        // Only shortlisted actors need a scan. A new actor, a moving patrol
        // or different projected vitals must be evaluated on this snapshot.
        if(!ReferenceEquals(assessed,s))
        {
            assessed=s;
            risk.Clear();
        }
        if(!risk.TryGetValue(a.Id,out double cost)) risk[a.Id]=cost=Proximity(s,a);
        return cost;
    }
    private static double Proximity(Snapshot s,Actor a)
    {
        double cost=0;
        foreach(var other in s.Units)
        {
            if(other.Dead || other.Id==a.Id) continue;
            var pos=s.Ahead(other);
            float dist=Math.Min(pos.Flat(a.Pos),other.Pos.Flat(a.Pos));
            float social=Math.Clamp(10+(other.Level-s.Level)*1.25f,8,16);
            if(Assistance.Risk(s,a,other,s.Work==null?social:Math.Max(14,social)) && !s.CanPullGroup(a) ||
                other.Hostile && other.Pos.Flat(s.Pos)<(s.Work==null?Math.Clamp(other.Aggro,8,24):Passage.Buffer(other))) return 1;
            // Distant observers affect order. They cannot add up to a veto.
            if(other.Hostile && dist<social+6) cost=Math.Min(.9,cost+.22);
        }
        return cost;
    }
    public bool Combine(Snapshot s,int[] unfinished)=>s.Work!=null ? unfinished.Length>0 : rite && unfinished.Length>0 &&
        !(chiefUnavailable.HasValue && s.Time-chiefUnavailable>16 && s.Rite==Stage.Ready);

    public double Cost(Snapshot s,Actor u)=>u.Pos.Distance(s.Pos)+Risk(s,u)*40+
        (District?.Cost(s,u.Pos,u.Id)??0)+
        (s.Work==null?0:AreaIndex.LevelCost(u.Level,s.Level)+Memory.Caution(s,u.Pos,u.Entry))-
        (s.Work==null && u.Entry==8554?10:0);
    internal bool SafeContact(Snapshot s,Actor u,Travel travel,bool contact=true)=>
        !grounds.Unsafe(u.Pos,s.Time,contact) && travel.Allowed("hunt"+u.Id,s.Time) &&
        (District?.Safe(s,u.Pos,u.Id)??true) && Risk(s,u)<1;
    public Actor[] Targets(Snapshot s,int[] unfinished,Travel travel,bool contact=false)
    {
        var entries=s.Work==null?null:WorkEvidence.Pending(s,unfinished).SelectMany(t=>t.Creatures).ToHashSet();
        return s.Units.Where(u=>(entries?.Contains(u.Entry)??unfinished.Contains(For(u,s,unfinished))) &&
            (contact?s.CanPosition(u):s.CanEngage(u)) &&
            u.Pos.Distance(s.Pos)<(contact?s.OpeningRange+8:s.Work==null?65:90) &&
            SafeContact(s,u,travel,contact) &&
            (s.Work==null || u.Level<=s.Level || s.Vitals==null ||
                Memory.SoloDeficit(Encounter.Start(s,u))<=s.Hp-Forecast.SafetyReserve) &&
            (s.CanPullGroup(u) || !s.Units.Any(t=>Assistance.Risk(s,u,t,8))))
            .OrderByDescending(u=>travel.ActiveKey=="hunt"+u.Id)
            .ThenBy(u=>Cost(s,u)).ToArray();
    }
    public IEnumerable<Goal> Areas(Snapshot s,int[] unfinished)
    {
        if(s.Work!=null)
        {
            foreach(var goal in grounds.Areas(s,unfinished,Memory))
                if(District==null) yield return goal;
                else if(District.Site(s,goal) is { } site) yield return site;
            yield break;
        }
        foreach(int q in unfinished)
        {
            var sites=World.Quest(q).Sites;
            for(int i=0;i<sites.Length;i++)
            {
                var point=sites[i];
                int nearby=s.Units.Count(u=>!u.Dead && u.Hostile && u.Pos.Flat(point)<13);
                double penalty=nearby*15+(q==3376 && s.Rite==Stage.Active?25:0);
                yield return new(Job.Search,q,point,0,$"site{q}.{i}",4,penalty);
            }
        }
    }
}
