using DotRecast.Core.Numerics;
using DotRecast.Detour;

internal sealed partial class Terrain
{
    // Only follow the floor under the sample, with a small tolerance for navmesh edges.
    public Point Ground(Point p)
    {
        var found=query.FindNearestPoly(Vec(p),new RcVec3f(.4f,9,.4f),cost,
            out var polygon,out var near,out _);
        if(!found.Succeeded() || polygon==0 || p.Flat(World(near))>.45f)
            throw new InvalidDataException("Нет опоры под точкой пути");
        return World(near);
    }

    public Plan FollowSurface(Plan route)
    {
        List<Point> refined=[route.Path[0]];
        for(int i=1;i<route.Path.Length;i++)
        {
            Point start=route.Path[i-1],end=route.Path[i];
            int steps=(int)Math.Ceiling(start.Distance(end)/6);
            for(int j=1;j<steps;j++)
                refined.Add(Ground(start.Toward(end,start.Distance(end)*j/steps)));
            // Detour's straight-path edge vertices can carry the coarse mesh
            // height. Use the detail surface at the same XY on intermediate
            // crossings only. Keep both endpoints and real floor changes.
            if(i<route.Path.Length-1)
            {
                var foot=Ground(end);
                if(foot.Flat(end)<.05f && Math.Abs(foot.Z-end.Z)<2.75f) end=foot;
            }
            refined.Add(end);
        }
        return route with { Path=refined.ToArray() };
    }
    public void SetCaution(IEnumerable<Point> points,Actor[]? threats)
    {
        cost.FieldCost=threats==null?null:new Roads(threats,MapId).Cost;
        cost.Avoid.Clear();
        foreach(var p in points)
        {
            long polygon=Snap(p).id;
            if(polygon!=0) cost.Avoid.Add(polygon);
        }
    }

    // A direct segment must end on the expected floor. A 2D ray alone can run under a bridge.
    public bool Straight(Point from,Point to)
    {
        var start=Snap(from);
        var end=Snap(to);
        if(start.id==0 || end.id==0) return false;
        Span<long> hits=stackalloc long[64];
        var status=query.Raycast(start.id,start.pos,end.pos,cost,out float t,out _,hits,out int count,hits.Length);
        return status.Value==DtStatus.DT_SUCCESS.Value && t>=.995f && count>0 &&
            query.GetPolyHeight(hits[count-1],end.pos,out float height).Succeeded() && Math.Abs(height-end.pos.Y)<1.1f;
    }
}

internal enum Job { PickUp, HandIn, Hunt, Loot, Search, Vendor, Trainer, Inn, Gather, Study, Recipe, Water, Cook, Bag, Cache, Rest }
internal sealed record Goal(Job Job, int Quest, Point Target, ulong Id, string Key, float Radius, double Priority=0, int ObjectEntry=0);
internal sealed record Course(Goal Goal,Plan Route,double Score);
internal sealed record SearchResult(Course? Best,string[] Rejected);

internal sealed class Pathfinder
{
    private Terrain? terrain;
    private Point center,destination;
    public Terrain Map(Point here,Point there,int mapId=1)
    {
        if(terrain==null || terrain.MapId!=mapId || center.Flat(here)>410 || (center.Flat(there)>475 && destination.Flat(there)>32))
        {
            terrain=new Terrain(Paths.Maps,here,there,mapId);
            center=here;destination=there;
        }
        return terrain;
    }

    private static IEnumerable<Point> Approaches(Point here,Goal g)
    {
        yield return g.Target;
        if(g.Radius<1) yield break;
        float angle=MathF.Atan2(here.Y-g.Target.Y,here.X-g.Target.X);
        float radius=Math.Min(g.Radius-.45f,3.2f);
        // Providers may stand on a raised platform or behind the rim of a hut.
        // Try the player's floor too, but only inside the 3D interaction sphere.
        float height=Math.Abs(here.Z-g.Target.Z);
        if(g.Job is Job.HandIn or Job.PickUp or Job.Vendor or Job.Trainer or Job.Gather &&
            height is >.5f && height<g.Radius && here.Flat(g.Target)<18)
        {
            float reach=MathF.Sqrt(g.Radius*g.Radius-height*height)-.18f;
            if(reach>.2f)
                foreach(int offset in new[]{0,1,-1,2,-2})
                {
                    float bearing=angle+offset*MathF.PI/5;
                    yield return new(g.Target.X+reach*MathF.Cos(bearing),g.Target.Y+reach*MathF.Sin(bearing),here.Z);
                }
        }
        foreach(int i in new[]{0,1,-1,2,-2,3,-3,4})
        {
            float a=angle+i*MathF.PI/4;
            yield return new(g.Target.X+radius*MathF.Cos(a),g.Target.Y+radius*MathF.Sin(a),g.Target.Z);
        }
        // A provider standing at a wall or staircase may be above the walkable
        // approach. Sample the vertical extent of the interaction sphere only
        // after ordinary approaches fail. The route endpoint must still fit in 3D.
        if(g.Job is Job.PickUp or Job.HandIn or Job.Trainer or Job.Vendor or Job.Cache or Job.Gather)
        {
            yield return g.Target with {Z=g.Target.Z-g.Radius+.15f};
            yield return g.Target with {Z=g.Target.Z+g.Radius-.15f};
            foreach(float up in new[]{-2.4f,2.4f})
                for(int i=0;i<8;i++)
                {
                    float a=angle+i*MathF.PI/4;
                    float r=MathF.Sqrt(Math.Max(0,g.Radius*g.Radius-up*up))*.86f;
                    yield return new(g.Target.X+r*MathF.Cos(a),g.Target.Y+r*MathF.Sin(a),g.Target.Z+up);
                }
        }
    }

    private Course? Find(Point here,Goal goal,Point[] avoid,Actor[]? threats,int mapId)
    {
        Terrain map;
        try {map=Map(here,goal.Target,mapId);}
        catch(Exception error) when(error is InvalidDataException or IOException or ArgumentException)
        { return null; }
        map.SetCaution(avoid,threats?.Where(u=>u.Id!=goal.Id).ToArray());
        foreach(var point in Approaches(here,goal))
        {
            try
            {
                var route=map.Route(here,point,false,true);
                if(route.Path[^1].Distance(goal.Target)>Math.Max(1.6f,goal.Radius)) continue;
                var score=route.Yards+goal.Priority;
                var refined=map.FollowSurface(route);
                if(threats!=null && Environment.GetEnvironmentVariable("BUDDYLAB_ROUTE_LOG")=="1")
                    Console.Error.WriteLine($"{goal.Key} {route.Yards}yd road={refined.Path.Count(p=>Roads.OnRoad(p,mapId))}/{refined.Path.Length} threats={threats.Length}");
                return new(goal,refined,score);
            }
            catch(InvalidDataException error)
            {
                if(Environment.GetEnvironmentVariable("BUDDYLAB_ROUTE_LOG")=="1" && point==goal.Target)
                    Console.Error.WriteLine($"{goal.Key}: {error.Message}");
            }
        }
        return null;
    }

    public SearchResult Choose(Point here,Goal[] choices,Point[] avoid,Actor[]? threats=null,int mapId=1)
    {
        List<string> rejected=[];
        Course? best=null;
        foreach(var c in choices.OrderBy(g=>g.Target.Flat(here)+g.Priority))
        {
            if(best!=null && c.Target.Flat(here)+c.Priority>best.Score+5) break;
            var course=Find(here,c,avoid,threats,mapId);
            if(course==null) rejected.Add(c.Key);
            else if(best==null || course.Score<best.Score) best=course;
        }
        return new(best,rejected.ToArray());
    }
}

// Distance along the remaining polyline, never distance to the quest giver across a cliff.
internal sealed class Corridor(Course course,Terrain surface)
{
    public Goal Goal => course.Goal;
    private readonly Point[] path=course.Route.Path;
    private readonly float[] arc=Lengths(course.Route.Path);
    private int leg=1;
    private float progress;
    public float Remaining=>arc[^1]-progress;
    private Point? lastPosition;
    private double best=double.MaxValue;
    private double advancedAt;
    private readonly Queue<(double time,Point pos)> samples=new();
    public Point? LastStep { get; private set; }

    private static float[] Lengths(Point[] route)
    {
        var d=new float[route.Length];
        for(int i=1;i<d.Length;i++) d[i]=d[i-1]+route[i-1].Distance(route[i]);
        return d;
    }

    public bool RiskAhead(Snapshot s)
    {
        float end=Math.Min(arc[^1],progress+PassageRisk.Horizon);
        var aim=Along(end);
        return PassageRisk.Assess(s,aim,Goal.Id).Danger && FollowsFloor(s.Pos,aim,end);
    }

    private Point Along(float distance)
    {
        int i=leg;
        while(i+1<arc.Length && arc[i]<distance) i++;
        return path[i-1].Toward(path[i],distance-arc[i-1]);
    }

    // Only the body moves the cursor. Issuing or losing a command never consumes
    // a bend. Project onto the nearby part of the route, not onto a later switchback.
    private float Track(Point feet)
    {
        float moved=lastPosition?.Distance(feet)??3;
        lastPosition=feet;
        float limit=Math.Min(arc[^1],progress+Math.Min(12,moved+1.2f));
        float nearest=feet.Distance(Along(progress));
        for(int i=leg;i<path.Length && arc[i-1]<=limit;i++)
        {
            var a=path[i-1];
            var b=path[i];
            float x=b.X-a.X,y=b.Y-a.Y;
            float t=Math.Clamp(((feet.X-a.X)*x+(feet.Y-a.Y)*y)/Math.Max(.001f,x*x+y*y),0,1);
            float at=Math.Min(limit,arc[i-1]+t*(arc[i]-arc[i-1]));
            if(at<=progress) continue;
            float distance=feet.Distance(a.Toward(b,at-arc[i-1]));
            if(distance>=nearest) continue;
            progress=at;
            nearest=distance;
        }
        while(leg+1<arc.Length && arc[leg]<=progress+.015f) leg++;
        return nearest;
    }

    private bool FollowsFloor(Point feet,Point aim,float end)
    {
        // Stay close to every crossed bend in both plan and elevation. A clear
        // flat ray alone cannot justify cutting an uphill turn or walking under a bridge.
        float x=aim.X-feet.X,y=aim.Y-feet.Y;
        float length=Math.Max(.001f,x*x+y*y);
        for(int i=leg;i<arc.Length && arc[i]<end;i++)
        {
            var p=path[i];
            float t=Math.Clamp(((p.X-feet.X)*x+(p.Y-feet.Y)*y)/length,0,1);
            var projected=feet.Toward(aim,feet.Distance(aim)*t);
            // On a shared tile edge the two stored heights can differ, even at
            // the same XY. Never command a vertical-only step at that seam.
            if(p.Flat(feet)<.7f && Math.Abs(p.Z-feet.Z)<1.8f) continue;
            if(projected.Flat(p)>.65f || Math.Abs(projected.Z-p.Z)>.85f) return false;
        }
        return surface.Straight(feet,aim);
    }

    // Funnel paths often touch an obstacle at a single vertex. Aim slightly
    // OUTSIDE the bend so both the incoming and outgoing rays remain walkable.
    // The arc cursor and original polyline stay intact if a candidate is rejected.
    private Point? RoundBend(Point feet,float remaining)
    {
        if(remaining<3.8f || leg+1>=path.Length) return null;
        foreach(float lead in new[]{4.8f,3.5f,2.5f,1.8f})
        {
            if(lead+1>remaining) continue;
            var center=Along(progress+lead);
            float span=center.Flat(feet);
            if(span<lead*.8f || Math.Abs(center.Z-feet.Z)>1.25f) continue;
            float x=-(center.Y-feet.Y)/span,y=(center.X-feet.X)/span;
            var rejoin=Along(progress+Math.Min(remaining,lead+2.2f));
            foreach(float offset in new[]{.4f,-.4f,.85f,-.85f,1.25f,-1.25f})
            {
                var proposed=new Point(center.X+x*offset,center.Y+y*offset,center.Z);
                Point aim;
                try {aim=surface.Ground(proposed);}
                catch(InvalidDataException){continue;}
                if(aim.Flat(proposed)>.15f || Math.Abs(aim.Z-center.Z)>.5f ||
                   !FollowsFloor(feet,aim,progress+lead) || !surface.Straight(aim,rejoin)) continue;
                return aim;
            }
        }
        return null;
    }

    // A short waypoint can end on the near lip of a small obstacle. Offer a
    // second point on the same corridor solely for a verified jump and landing.
    public Point? Landing(Snapshot s,Point step)
    {
        if(LastStep!=step || step.Flat(s.Pos)>=6 || arc[^1]-progress<6 || s.Combat || s.Hp<80) return null;
        var exit=Along(Math.Min(arc[^1],progress+8.8f));
        float length=s.Pos.Flat(exit);
        if(length<6 || Math.Abs(exit.Z-s.Pos.Z)>.95f || Passage.Clearance(step,s.Pos,exit)>1.35f ||
            !Pilot.Inside(s.Map,exit) || Passage.Unsafe(s,exit)) return null;
        foreach(float d in new[]{2f,4f,6f})
        {
            var p=Along(progress+d);
            if(Passage.Clearance(p,s.Pos,exit)>1.4f || Math.Abs(p.Z-s.Pos.Z)>1.25f) return null;
        }
        return exit;
    }
    private bool logged;
    private Point Steer(Point feet,float range)
    {
        float remaining=arc[^1]-progress;
        Point? shortStep=null;
        // Look ahead by arc length, independently of polygon sizes. When a long
        // chord crosses a wall, shorten it on the same route, never widen the turn.
        for(float lead=Math.Min(remaining,range);lead>=1.2f;lead-=.85f)
        {
            var aim=Along(progress+lead);
            if(aim.Distance(feet)>range+.25f || Math.Abs(aim.Z-feet.Z)>3.5f) continue;
            if(!FollowsFloor(feet,aim,progress+lead)) continue;
            if(lead>=3.5f || remaining<=3.5f) return aim;
            shortStep=aim;
            break;
        }
        if(RoundBend(feet,remaining) is { } outside) return outside;
        if(shortStep is { } safe && safe.Flat(feet)>=1.1f) return safe;
        // Keep the original navmesh bend for tight turns. The bridge still sweeps
        // each command for real objects, overhead clearance and missing footholds.
        int next=leg;
        while(next+1<path.Length && path[next].Flat(feet)<.65f &&
              Math.Abs(path[next].Z-feet.Z)<1.8f) next++;
        if(!logged && Environment.GetEnvironmentVariable("BUDDYLAB_ROUTE_LOG")=="1")
        {
            logged=true;
            Console.Error.WriteLine($"Tight bend at {feet}, cursor {progress:f1}, next {next}, "+
                string.Join(" ",path.Skip(leg-1).Take(6)));
        }
        if(path[next].Flat(feet)<.65f && next+1<path.Length)
        {
            var beyond=feet.Toward(path[next+1],range);
            if(beyond.Flat(feet)>.65f && Math.Abs(beyond.Z-feet.Z)<2.5f && surface.Straight(feet,beyond))
                return beyond;
        }
        return feet.Toward(path[next],range);
    }

    public (Point? step,string? issue) Advance(Snapshot s)
    {
        if(path.Length<2) return (null,"конец пути без подтверждения");
        if(Track(s.Pos)>3.25f) return (null,"сход с маршрута");
        if(s.Pos.Distance(path[^1])<.6f && arc[^1]-progress<1)
            return (null,"конец пути без подтверждения");
        if(arc[^1]-progress<best-1.2){best=arc[^1]-progress;advancedAt=s.Time;}
        while(samples.TryPeek(out var head) && s.Time-head.time>12) samples.Dequeue();
        var returned=samples.Any(x=>s.Time-x.time>3 && s.Pos.Distance(x.pos)<2.2f) &&
            samples.Any(x=>s.Pos.Distance(x.pos)>4);
        bool loop=returned && s.Time-advancedAt>=3;
        double limit=s.RepeatingScene ? .75 : 1.15;
        if(loop || s.Time-advancedAt>=limit)
            return (null,loop ? "возврат в ту же область" : "нет продвижения по пути");
        samples.Enqueue((s.Time,s.Pos));
        float look=s.Units.Any(u=>u.Hostile && !u.Dead && u.Pos.Flat(s.Pos)<24)?7:12;
        LastStep=Steer(s.Pos,look);
        if(LastStep.Value.Flat(s.Pos)<.12f) return (null,"нет горизонтального прохода на стыке");
        return (LastStep,null);
    }
}

internal sealed class Travel(bool offline)
{
    private readonly Pathfinder planner=new();
    private readonly LocalSpace space=new(offline);
    private readonly Dictionary<string,double> blocked=new();
    private readonly List<(Point pos,double until)> detours=[];
    private Task<SearchResult>? search;
    private int generation;
    private int planned;
    private Point origin;
    private Corridor? active;
    private int failures;
    private int currentMap=-1;
    private double starvedAt=-1;
    // The destination survives a new path, a local detour and a defensive halt.
    // Only invalidation, completion or a deliberate higher priority task releases it.
    public Goal? Focus {get;private set;}
    public string? ActiveKey=>Focus?.Key;
    public float? Remaining=>active?.Remaining;
    public void Complete(){Focus=null;Interrupt();}
    public void Arrive(Goal task){Interrupt();Focus=task;}
    public T? Prefer<T>(IEnumerable<T> candidates,Func<T,string> key,Func<T,double> cost) where T:class
    {
        var options=candidates.ToArray();
        return options.FirstOrDefault(x=>key(x)==ActiveKey) ?? options.MinBy(cost);
    }
    public int Replans { get; private set; }
    public void Interrupt()
    {
        if(active!=null || search!=null) generation++;
        active=null;
        space.Cancel();
        starvedAt=-1;
    }
    public void Defer(string key,double until)
    {
        blocked[key]=until;
        if(ActiveKey==key) Complete();
    }
    public bool Allowed(string key,double now)=>blocked.GetValueOrDefault(key)<=now;
    private static ActionPlan Waiting(Snapshot s,string message)=>new(s.Moving ? Op.Halt : Op.Wait,message);

    public ActionPlan Go(Snapshot s,IEnumerable<Goal> candidates,bool rehearse=false)
    {
        if(currentMap!=s.Map)
        {
            Complete();
            blocked.Clear();
            detours.Clear();
            currentMap=s.Map;
        }
        var goals=candidates.Where(g=>Allowed(g.Key,s.Time)).ToArray();
        if(goals.FirstOrDefault(g=>g.Key==ActiveKey) is { } retained) goals=[retained];
        if (goals.Length==0)
        {
            active=null;
            if(starvedAt<0) starvedAt=s.Time;
            return s.Time-starvedAt>24 ? new(Op.Stop,"не осталось доступных подходов") :
                Waiting(s,"жду изменения обстановки или окончания отсрочки");
        }
        if(active!=null && !goals.Any(g=>Matches(g,active.Goal))) Interrupt();
        if(active==null)
        {
            if(search==null)
            {
                detours.RemoveAll(d=>d.until<=s.Time);
                var avoid=detours.Select(d=>d.pos).Concat(space.Walls(s.Time))
                    .Concat(s.Units.Where(u=>u.Hostile && !u.Dead).Select(u=>u.Pos)).ToArray();
                planned=generation;
                origin=s.Pos;
                var threats=offline && s.Work==null?null:s.Units.Where(u=>u.Hostile && !u.Dead).ToArray();
                SearchResult Plan()
                {
                    if(offline && rehearse && goals is [{Job:Job.Trainer or Job.Vendor} service])
                    {
                        var route=CampaignAreas.Approach(planner,s.Pos,service,threats,s.Map,avoid);
                        return new(route,route==null?[service.Key]:[]);
                    }
                    return planner.Choose(s.Pos,goals,avoid,threats,s.Map);
                }
                search=offline ? Task.FromResult(Plan()) : Task.Run(Plan);
            }
            if(!search.IsCompleted) return Waiting(s,"строю коридор");
            var batch=search.GetAwaiter().GetResult();
            search=null;
            if(planned!=generation || s.Pos.Distance(origin)>3)
                return Waiting(s,"старый путь отброшен");
            foreach(var key in batch.Rejected) blocked[key]=s.Time+20;
            if(batch.Best is not { } found || !goals.Any(g=>Matches(g,found.Goal)))
            {
                if(starvedAt<0) starvedAt=s.Time;
                return Waiting(s,"проверяю другой подход");
            }
            starvedAt=-1;
            var map=planner.Map(s.Pos,found.Goal.Target,s.Map);
            Focus=found.Goal;
            active=new Corridor(found,map);
            space.Start(map);
        }
        var current=active.Goal;
        var (step,issue)=space.Follow(s,active);
        if(step.HasValue && current.Job==Job.Hunt && s.Work!=null &&
            s.Units.FirstOrDefault(u=>u.Id==current.Id && u.Hostile && !u.Dead) is { } target)
        {
            var approach=Passage.CastingStep(s.Pos,step.Value,target);
            if(approach.Flat(s.Pos)<.65f)
            {
                // Inside the client's arrival tolerance a repeated walk cannot make progress.
                // Defer the target instead of consuming the safety margin for a shot.
                // The first rejection may be a passing patrol. If the same target
                // fails soon after its cooldown, leave time to try another group.
                bool repeated=blocked.TryGetValue(current.Key,out double lastUntil) && s.Time-lastUntil<120;
                Defer(current.Key,s.Time+(repeated?180:30));
                return Waiting(s,repeated?"повторно нет позиции, откладываю цель на 3 минуты":
                    "нет безопасной позиции для заклинания");
            }
            step=approach;
        }
        if(step.HasValue)
            return new(Op.Walk,current.Job switch
            {
                Job.Rest=>"к проверенному месту отдыха",
                Job.Inn=>"к хозяину таверны",
                Job.Cook=>"к месту для готовки",
                Job.Bag=>"к торговцу за обычной сумкой",
                Job.Water=>"к торговцу за водой",
                Job.Recipe=>"к торговцу за доступным рецептом",
                Job.Study=>"к учителю профессии",
                Job.Gather=>"к предмету задания",
                Job.Cache=>"к ящику с припасами или сундуку",
                Job.Search when current.ObjectEntry>0=>"по навигационной сетке к месту появления предмета",
                Job.Search=>"поиск в следующей группе",
                Job.Loot=>"подход к своей добыче",
                Job.Hunt=>"сближение до видимости",
                Job.HandIn=>"путь к сдаче",
                Job.Vendor=>"к торговцу за местом в сумках",
                Job.Trainer=>"к учителю класса",
                _=>"путь к квестодателю"
            },current.Quest,current.Id,step,JumpExit:current.Job==Job.Hunt?null:active.Landing(s,step.Value));
        if(issue=="новый коридор после обхода")
        {
            active=null;
            Replans++;
            return Waiting(s,issue);
        }
        if(active.LastStep is Point bad) detours.Add((bad,s.Time+45));
        failures++;
        Replans++;
        if(failures>=2 || active.LastStep==null)
        {
            blocked[current.Key]=s.Time+18;
            Focus=null;
            failures=0;
        }
        active=null;
        return Waiting(s,"перестроение · "+issue);
    }

    private static bool Matches(Goal now,Goal old)=>now.Key==old.Key && now.Target.Distance(old.Target)<4;
}
