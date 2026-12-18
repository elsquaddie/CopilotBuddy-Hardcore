internal sealed class IntentPlanner(bool rite,bool pair,CombatExperience? experience=null)
{
    public QuestDistrict? District {get;set;}
    public CombatExperience Memory {get;}=experience??CombatExperience.Load();
    private readonly Dictionary<ulong,double> risk=[];
    private double next;
    private readonly HuntingGrounds grounds=new();
    private readonly Dictionary<(int entry,int level),double> hardFights=[];
    public void Avoid(Snapshot s,double until)
    {
        grounds.Avoid(s.Pos,until);
        foreach(var u in s.Units.Where(u=>u.Attacker && !u.Dead && u.Level>s.Level))
            hardFights[(u.Entry,u.Level)]=s.Time+900;
    }
    private bool initialized;
    private double? chiefUnavailable;
    public void Prime(int map,AreaIndex index)=>grounds.Prime(map,index);
    public bool Loading=>grounds.Loading;
    public long Scans=>grounds.Scans;
    public long Count {get;private set;}
    public int[] Quests {get;private set;}=rite?[757]:pair?[747,752]:[747];
    public static int For(Actor actor,Snapshot s,int[]? allowed=null)=>s.Work!=null ?
        s.Work.FirstOrDefault(t=>(allowed==null || allowed.Contains(t.Quest)) && s.Wants(t.Quest,actor.Entry))?.Quest??0 : actor.Entry switch {2955=>747,2952 or 2953=>757,8554=>3376,_=>0};

    public void Observe(Snapshot s)
    {
        if(!initialized)
        {
            if(rite && s.Chief is Stage.Active or Stage.Ready or Stage.Rewarded) Quests=[757,3376];
            initialized=true;
        }
        if(s.Time<next) return;
        next=s.Time+.25;
        grounds.Observe(s);
        Count++;
        risk.Clear();
        foreach(var a in s.Units.Where(a=>For(a,s)!=0 && !a.Dead))
            risk[a.Id]=Risk(s,a);
        if(s.Work!=null) return;
        if(s.Chief==Stage.Active && s.Pos.Flat(World.Sharptusk.Sites[0])<55 &&
            !s.Units.Any(u=>u.Entry==8554 && !u.Dead && u.Free && risk.GetValueOrDefault(u.Id)<1))
            chiefUnavailable??=s.Time;
        else if(s.Units.Any(u=>u.Entry==8554 && !u.Dead && u.Free)) chiefUnavailable=null;
    }
    public bool ClearPatrol(Snapshot s,Actor mob,Point[] exit)
    {
        foreach(var u in s.Units)
        {
            if(!u.Hostile || u.Dead || u.Id==mob.Id || s.ForecastPositions?.TryGetValue(u.Id,out var future)!=true) continue;
            if(future.Flat(s.Pos)<Passage.Buffer(u)+5 || future.Flat(mob.Pos)<15) return false;
            var prev=s.Pos;
            foreach(var end in exit)
            {
                if(Passage.Clearance(future,prev,end)<Passage.Buffer(u)+2) return false;
                prev=end;
            }
        }
        return true;
    }
    public void SkipArea(Snapshot s,double seconds)=>grounds.Avoid(s.Pos,s.Time+seconds);
    private double Risk(Snapshot s,Actor a)
    {
        double cost=0;
        foreach(var other in s.Units)
        {
            if(!other.Hostile || other.Dead || other.Id==a.Id) continue;
            var pos=s.Ahead(other);
            float dist=Math.Min(pos.Flat(a.Pos),other.Pos.Flat(a.Pos));
            float social=Math.Clamp(10+(other.Level-s.Level)*1.25f,8,16);
            if(dist<(s.Work==null?social:Math.Max(14,social)) || other.Pos.Flat(s.Pos)<(s.Work==null?Math.Clamp(other.Aggro,8,24):Passage.Buffer(other))) cost+=1;
            else if(dist<social+6) cost+=.22;
        }
        return cost;
    }
    public bool Combine(Snapshot s,int[] unfinished)=>s.Work!=null ? unfinished.Length>0 : rite && unfinished.Length>0 &&
        !(chiefUnavailable.HasValue && s.Time-chiefUnavailable>16 && s.Rite==Stage.Ready);

    public double Cost(Snapshot s,Actor u)=>u.Pos.Distance(s.Pos)+risk.GetValueOrDefault(u.Id,1)*40+
        (District?.Cost(s,u.Pos,u.Id)??0)+
        (s.Work==null?0:AreaIndex.LevelCost(u.Level,s.Level)+Memory.Caution(s,u.Pos,u.Entry))-
        (s.Work==null && u.Entry==8554?10:0);
    public Actor[] Targets(Snapshot s,int[] unfinished,Travel travel)
    {
        return s.Units.Where(u=>unfinished.Contains(For(u,s,unfinished)) && s.CanEngage(u) &&
            !grounds.Unsafe(u.Pos,s.Time) && u.Pos.Distance(s.Pos)<(s.Work==null?65:90) &&
            (u.Level<=s.Level || hardFights.GetValueOrDefault((u.Entry,u.Level))<=s.Time) &&
            travel.Allowed("hunt"+u.Id,s.Time) && (District?.Safe(s,u.Pos,u.Id)??true) &&
            risk.GetValueOrDefault(u.Id,1)<1 && !s.Units.Any(t=>t.Id!=u.Id && t.Hostile && !t.Dead &&
            t.Pos.Flat(u.Pos)<8 && Math.Abs(t.Pos.Z-u.Pos.Z)<6))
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
