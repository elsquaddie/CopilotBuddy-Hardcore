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

    internal int Region(int entry)=>sites.Where(s=>s.Spawn.Entry==entry)
        .Select(s=>s.District.Zone).Distinct().Single();

    public Point Start(int level)=>level==1?Pilot.Origin:Initial(level).point;
    public int Zone(int level)=>Initial(level).zone;

    public CampaignSite? Choose(Point origin,int level,Pathfinder physics,Func<Spawn,bool>? allowed=null,
        Actor[]? threats=null,Func<Spawn,Actor?>? lookup=null,CampaignStrategy? strategy=null)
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
        Site? preferred=null;
        if(strategy!=null)
        {
            var ranked=candidates.ToArray();
            preferred=ranked.FirstOrDefault();
            candidates=ranked.OrderBy(s=>strategy.Cost(s.District.Zone,s.District.Name,
                s.Spawn,level,origin.Distance(s.Spawn.Pos)));
        }
        var reordered=strategy!=null && candidates.FirstOrDefault()!=preferred;
        var blockedRoutes=new Dictionary<int,Course>();
        foreach(bool flank in new[]{false,true})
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
            Course? course=null;
            if(flank && blockedRoutes.TryGetValue(site.Key,out var blocked))
                course=Bypass(physics,blocked,hostiles,id)??Detour(physics,blocked,hostiles,id);
            course??=flank?Flank(physics,origin,goal,hostiles,id):
                Approach(physics,origin,goal,distant?nearby:null,map,[]);
            if(course==null) continue;
            if(!Safe(course.Route.Path,hostiles,id))
            {
                blockedRoutes[site.Key]=course;
                if(distant) continue;
                course=Approach(physics,origin,goal,nearby,map,[]);
                if(course==null || !Safe(course.Route.Path,hostiles,id)) continue;
            }
            var approach=course.Route.Path[^1];
            var guards=hostiles.Where(a=>a.Pos.Flat(approach)<75).ToArray();
            var frame=new Snapshot(0,0,approach,Stage.Unknown,Stage.Unknown,guards,new(),Level:level,Map:map,Zone:site.District.Zone);
            var mob=target??new Actor(id,spawn.Entry,point,spawn.High,Hostile:spawn.Hostile(5));
            if(retreat.Prepare(frame,mob,safety)==null) continue;
            var choice=new CampaignSite(site.District.Name,site.District.Zone,spawn,course);
            strategy?.Chosen(choice,level,reordered);
            return choice;
        }
        return null;
    }

    // If the corridor to the spawn crosses a pack, route to a firing position
    // instead. Never use an indexed point as authorization to start combat.
    private Course? Flank(Pathfinder paths,Point origin,Goal goal,Actor[] hostiles,ulong id)
    {
        var terrain=paths.Map(origin,goal.Target,map);
        float facing=MathF.Atan2(origin.Y-goal.Target.Y,origin.X-goal.Target.X);
        var hazards=hostiles.Where(a=>a.Id!=id && Passage.Clearance(a.Pos,origin,goal.Target)<150).ToArray();
        foreach(int offset in new[]{0,1,-1,2,-2,3,-3,4})
        {
            float angle=facing+offset*MathF.PI/4;
            var aim=goal.Target with {X=goal.Target.X+25*MathF.Cos(angle),Y=goal.Target.Y+25*MathF.Sin(angle)};
            Point spot;
            try {spot=terrain.Ground(aim);}
            catch(InvalidDataException) {continue;}
            if(spot.Distance(goal.Target)>27 || !terrain.Straight(spot,goal.Target) ||
               hazards.Any(a=>a.Pos.Flat(spot)<Passage.Buffer(a))) continue;
            var staging=goal with {Job=Job.Search,Target=spot,Radius=0};
            var path=Approach(paths,origin,staging,hazards,map,[]);
            if(path!=null && Safe(path.Route.Path,hostiles,id) && path.Route.Path[^1].Distance(goal.Target)<28)
                return path with {Goal=goal};
        }
        return null;
    }

    // A road around a ridge can leave the straight-line threat corridor.
    // Include threats along each actual detour before refining tight bends.
    private Course? Detour(Pathfinder paths,Course route,Actor[] hostiles,ulong id)
    {
        var bends=route.Route.Path;
        var origin=bends[0];
        var hazards=new HashSet<Actor>();
        for(int attempt=0;attempt<4;attempt++)
        {
            int previous=hazards.Count;
            foreach(var actor in hostiles)
                if(actor.Id!=id && bends.Any(p=>p.Flat(actor.Pos)<65)) hazards.Add(actor);
            if(hazards.Count==previous) break;
            var revised=Approach(paths,origin,route.Goal,hazards.ToArray(),map,[]);
            if(revised==null) break;
            bends=revised.Route.Path;
            if(Safe(bends,hostiles,id)) return revised;
            if(Bypass(paths,revised,hostiles,id) is { } clear) return clear;
        }
        return null;
    }

    // Detour can smooth a safe polygon route across an aggro boundary.
    // Project interior vertices away from the closest point of each offending
    // segment. Preserve both endpoints and recheck every segment and stride.
    private Course? Bypass(Pathfinder paths,Course blocked,Actor[] hostiles,ulong id)
    {
        var path=blocked.Route.Path.ToArray();
        var surface=paths.Map(path[0],blocked.Goal.Target,map);
        for(int pass=0;pass<12;pass++)
        {
            if(Conflict(path,hostiles,id) is not { } hit)
            {
                if(!Safe(path,hostiles,id)) return null;
                double distance=0;
                for(int i=1;i<path.Length;i++) distance+=path[i-1].Distance(path[i]);
                var joined=blocked with {Route=blocked.Route with {Path=path,Yards=distance},Score=distance};
                return Obstruction(joined,surface,path[0])==null?joined:null;
            }
            var obstacle=hit.actor.Pos;
            int index=hit.index;
            var a=path[index-1];
            var b=path[index];
            float dx=b.X-a.X,dy=b.Y-a.Y;
            float t=Math.Clamp(((obstacle.X-a.X)*dx+(obstacle.Y-a.Y)*dy)/Math.Max(.001f,dx*dx+dy*dy),0,1);
            float x=a.X+t*dx-obstacle.X,y=a.Y+t*dy-obstacle.Y;
            float margin=MathF.Sqrt(x*x+y*y);
            if(margin<.1f) return null;
            float shift=(Passage.Buffer(hit.actor)+1.5f-margin)/margin;
            for(int j=Math.Max(1,index-1);j<=Math.Min(path.Length-2,index);j++)
            {
                var aim=path[j] with {X=path[j].X+x*shift,Y=path[j].Y+y*shift};
                if(aim.Flat(blocked.Route.Path[j])>12) return null;
                try {path[j]=surface.Ground(aim);}
                catch(InvalidDataException) {return null;}
            }
        }
        return null;
    }

    private bool Safe(Point[] path,Actor[] hostiles,ulong id)=>
        path.All(p=>Pilot.Inside(map,p)) && Conflict(path,hostiles,id)==null;

    private static (Actor actor,int index)? Conflict(Point[] path,Actor[] hostiles,ulong id)
    {
        var start=path[0];
        for(int i=1;i<path.Length;i++)
        {
            var end=path[i];
            if(end==start) continue;
            foreach(var actor in hostiles)
            {
                if(actor.Id==id) continue;
                float min=Passage.Clearance(actor.Pos,start,end);
                if(min<Passage.Buffer(actor) && (min<start.Flat(actor.Pos)-.05f ||
                    end.Flat(actor.Pos)<=start.Flat(actor.Pos))) return (actor,i);
            }
            start=end;
        }
        return null;
    }

    // The same verified movement primitives serve hunting and service trips.
    internal static Course? Approach(Pathfinder physics,Point origin,Goal goal,Actor[]? threats,
        int map,Point[] initialAvoid)
    {
        var avoid=new List<Point>(initialAvoid);
        // A cross-zone service trip can encounter several independent cliffs.
        // Replanning the same failed bend cannot reveal a new route.
        int budget=goal.Job is Job.Vendor or Job.Trainer?12:4;
        var failures=new List<Point>();
        for(int attempt=0;attempt<budget;attempt++)
        {
            var found=physics.Choose(origin,[goal],avoid.ToArray(),threats,map).Best;
            if(found==null) return null;
            var course=goal.Job==Job.Hunt?Truncate(found):found;
            if(course.Route.Yards<.65) return course;
            var surface=physics.Map(origin,goal.Target,map);
            var blocked=Obstruction(course,surface,origin);
            if(blocked==null) return course;
            if(failures.Any(p=>p.Distance(blocked.Value)<.5f)) return null;
            failures.Add(blocked.Value);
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
            if(here.Distance(course.Route.Path[^1])<.65f ||
               course.Goal.Job is Job.Trainer or Job.Vendor && here.Distance(course.Goal.Target)<=4.2f) return null;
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
