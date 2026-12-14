using System.Text.Json;

internal sealed record CampaignSite(string Area,int Zone,Spawn Target,Course Course)
{
    public Point Approach=>Course.Route.Path[^1];
}

// TrialWorld only. A district identifies candidate species, never a sequence
// of waypoints. Every position and respawn interval comes from the local index.
internal sealed class CampaignAreas
{
    private sealed record District(int Map,int Zone,string Name,int From,int To,float X,float Y,float Radius,int[] Entries)
    {
        public bool Covers(int level)=>level>=From && level<=To;
        public float Distance(Spawn s)=>s.Pos.Flat(new(X,Y,0));
    }
    private sealed record Site(District District,Spawn Spawn,int Key);
    private readonly EscapeRoute retreat=new();
    private readonly IntentPlanner safety=new(false,false);
    private readonly Site[] sites;
    private readonly Actor[] expected;
    private readonly int map;
    public Spawn[] Spawns {get;}

    public static CampaignAreas Load(int map,AreaIndex index)
    {
        using var stream=File.OpenRead(Path.Combine(Paths.Root,"scenarios","campaign-areas.json"));
        var districts=JsonSerializer.Deserialize<District[]>(stream)??throw new InvalidDataException("Missing campaign districts");
        return new(map,index,districts.Where(d=>d.Map==map).ToArray());
    }

    private CampaignAreas(int map,AreaIndex index,District[] districts)
    {
        this.map=map;
        sites=districts.SelectMany(d=>d.Entries.SelectMany(index.Sources)
            .Where(s=>s.Entry>0 && s.Respawn>0 && !s.Optional && !s.Elite && s.Low>0 && s.High>=s.Low &&
                d.Distance(s)<=d.Radius && Pilot.Inside(map,s.Pos))
            .Select(s=>new Site(d,s,0)))
            .OrderBy(s=>s.Spawn.Entry).ThenBy(s=>s.Spawn.Pos.X).ThenBy(s=>s.Spawn.Pos.Y)
            .Select((s,i)=>s with {Key=i}).ToArray();
        Spawns=sites.Select(s=>s.Spawn).ToArray();
        // Internal identifiers distinguish unobserved hazards for path cost only.
        // No predicted identifier is ever returned in a targeting command.
        expected=sites.Where(s=>s.Spawn.Hostile(5)).Select(s=>new Actor(ulong.MaxValue-(ulong)s.Key,
            s.Spawn.Entry,s.Spawn.Pos,s.Spawn.High,Hostile:true)).ToArray();
        if(sites.Length==0 || Spawns.Distinct().Count()!=sites.Length ||
            districts.Any(d=>!Pilot.Supported(map,d.Zone) || sites.Count(s=>s.District==d)<3))
            throw new InvalidDataException("Campaign districts need distinct, populated, supported areas");
    }

    // Control starts only. A continuous attempt always uses its last observed position.
    private readonly Dictionary<int,(Point point,int zone)> starts=[];
    private (Point point,int zone) Initial(int level)
    {
        if(starts.TryGetValue(level,out var known)) return known;
        var physics=new Pathfinder();
        foreach(var site in sites.Where(s=>s.District.Covers(level) && s.Spawn.High<=level+1)
            .OrderBy(s=>Math.Abs(level-s.Spawn.High)).ThenBy(s=>s.District.Distance(s.Spawn)))
        {
            var p=site.Spawn.Pos;
            var mapData=physics.Map(p,p,map);
            for(int i=0;i<8;i++)
            {
                float angle=i*MathF.PI/4;
                var test=new Point(p.X+42*MathF.Cos(angle),p.Y+42*MathF.Sin(angle),p.Z);
                if(!Pilot.Inside(map,test,10) || Spawns.Any(m=>m.Hostile(5) && m.Pos.Flat(test)<34)) continue;
                try
                {
                    var ground=mapData.Ground(test);
                    if(mapData.Straight(ground,p)) return starts[level]=(ground,site.District.Zone);
                }
                catch(InvalidDataException) { }
            }
        }
        throw new InvalidDataException($"No peaceful campaign start for level {level}");
    }
    public bool Confirms(CampaignEvent kill)=>sites.Any(s=>s.District.Zone==kill.Zone && s.District.Name==kill.Area &&
        s.Spawn.Entry==kill.Entry && kill.MobLevel>=s.Spawn.Low && kill.MobLevel<=s.Spawn.High &&
        kill.Pos.Distance(s.Spawn.Pos)<65);

    public Point Start(int level)=>level==1?Pilot.Origin:Initial(level).point;
    public int Zone(int level)=>Initial(level).zone;

    public CampaignSite? Choose(Point origin,int level,Pathfinder physics,Func<Spawn,bool>? allowed=null,
        Actor[]? threats=null,Func<Spawn,Actor?>? lookup=null)
    {
        var visible=threats??[];
        var observed=visible.Where(a=>!a.Dead && a.Hostile);
        if(lookup==null)
            observed=observed.Concat(expected.Where(e=>origin.Distance(e.Pos)>=90 &&
                !visible.Any(v=>v.Entry==e.Entry && v.Pos==e.Pos)));
        var hostiles=observed.ToArray();
        if(threats?.Any(a=>!a.Dead && a.Attacker)==true) return null;
        var candidates=sites.Where(s=>s.District.Covers(level) && s.Spawn.Low<=level+1 &&
            CampaignExperience.KillXp(level,s.Spawn.High)>0 && (allowed==null || allowed(s.Spawn)))
            .OrderBy(s=>origin.Distance(s.Spawn.Pos)+Math.Abs(level-s.Spawn.High)*25);
        foreach(var site in candidates)
        {
            var spawn=site.Spawn;
            var target=lookup!=null?lookup(spawn):threats?.FirstOrDefault(a=>a.Entry==spawn.Entry && a.Pos==spawn.Pos);
            if(lookup!=null && target==null) continue;
            if(target is {Dead:true} or {Elite:true} or {Free:false} ||
                target!=null && (target.Entry!=spawn.Entry || target.Level>level+1 || CampaignExperience.KillXp(level,target.Level)==0)) continue;
            var point=target?.Pos??spawn.Pos;
            ulong id=target?.Id??(ulong.MaxValue-(ulong)site.Key);
            if(hostiles.Any(a=>a.Id!=id && a.Pos.Flat(point)<23)) continue;
            var goal=new Goal(Job.Hunt,0,point,target?.Id??0,$"campaign/{map}/{site.Key}",3);
            var nearby=hostiles.Where(a=>a.Id!=id && Passage.Clearance(a.Pos,origin,point)<100).ToArray();
            bool distant=origin.Flat(point)>500;
            var course=Approach(physics,origin,goal,distant?nearby:null);
            if(course==null) continue;
            if(!Safe(course.Route.Path,hostiles,id))
            {
                if(distant) continue;
                course=Approach(physics,origin,goal,nearby);
                if(course==null || !Safe(course.Route.Path,hostiles,id)) continue;
            }
            var approach=course.Route.Path[^1];
            var guards=hostiles.Where(a=>a.Pos.Flat(approach)<75).ToArray();
            var frame=new Snapshot(0,0,approach,Stage.Unknown,Stage.Unknown,guards,new(),Level:level,Map:map,Zone:site.District.Zone);
            var mob=target??new Actor(id,spawn.Entry,point,spawn.High,Hostile:spawn.Hostile(5));
            if(retreat.Prepare(frame,mob,safety)==null) continue;
            return new(site.District.Name,site.District.Zone,spawn,course);
        }
        return null;
    }

    private bool Safe(Point[] path,Actor[] hostiles,ulong id)
    {
        if(!Pilot.Inside(map,path[0])) return false;
        var start=path[0];
        foreach(var end in path.AsSpan(1))
        {
            if(!Pilot.Inside(map,end)) return false;
            if(end==start) continue;
            foreach(var actor in hostiles)
            {
                if(actor.Id==id) continue;
                float min=Passage.Clearance(actor.Pos,start,end);
                if(min<Passage.Buffer(actor) && (min<start.Flat(actor.Pos)-.05f ||
                    end.Flat(actor.Pos)<=start.Flat(actor.Pos))) return false;
            }
            start=end;
        }
        return true;
    }

    private Course? Approach(Pathfinder physics,Point origin,Goal goal,Actor[]? threats)
    {
        var avoid=new List<Point>();
        for(int attempt=0;attempt<4;attempt++)
        {
            var found=physics.Choose(origin,[goal],avoid.ToArray(),threats,map).Best;
            if(found==null) return null;
            var course=Truncate(found);
            if(course.Route.Yards<.65) return course;
            var surface=physics.Map(origin,goal.Target,map);
            var blocked=Obstruction(course,surface,origin);
            if(blocked==null) return course;
            avoid.Add(blocked.Value);
            avoid.AddRange(course.Route.Path.Where(p=>p.Flat(blocked.Value)<7));
        }
        return null;
    }

    // Narrow corners and tile edges sometimes have a valid polygon path but
    // no physical stride. Rehearse the strides without changing the character.
    private static Point? Obstruction(Course course,Terrain surface,Point here)
    {
        var corridor=new Corridor(course,surface);
        var frame=new Snapshot(0,0,here,Stage.Unknown,Stage.Unknown,[],new());
        for(int i=0;i<course.Route.Yards*3+60;i++)
        {
            if(here.Distance(course.Route.Path[^1])<.65f) return null;
            var (step,_)=corridor.Advance(frame with {Pos=here,Time=i*.1});
            if(step==null) return here;
            here=surface.WalkSurface(here,here.Toward(step.Value,.7f));
        }
        return here;
    }

    private static Course Truncate(Course course)
    {
        var path=course.Route.Path;
        int stop=Array.FindIndex(path,p=>p.Distance(course.Goal.Target)<=27);
        double distance=0;
        for(int i=1;i<=stop;i++) distance+=path[i-1].Distance(path[i]);
        var route=course.Route with {Path=path[..(stop+1)],Yards=distance};
        return course with {Route=route,Score=distance};
    }
}
