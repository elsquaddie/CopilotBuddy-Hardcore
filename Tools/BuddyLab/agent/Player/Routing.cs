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

internal enum Job { PickUp, HandIn, Hunt, Loot, Search, Vendor, Trainer, Inn, Gather, Study, Recipe, Water, Cook, Bag, Cache, Rest, Recovery }
internal sealed record Goal(Job Job, int Quest, Point Target, ulong Id, string Key, float Radius, double Priority=0, int ObjectEntry=0)
{
    internal int High {get;init;}
    internal int Strong {get;init;}
    internal int ServiceEntry {get;init;}
}
internal sealed record Course(Goal Goal,Plan Route,double Score,bool Water=false);
internal sealed record SearchResult(Course? Best,string[] Rejected,Course[]? Routes=null);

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

    private Course? Find(Point here,Goal goal,Point[] avoid,Actor[]? threats,int mapId,bool water)
    {
        Terrain map;
        try {map=Map(here,goal.Target,mapId);}
        catch(Exception error) when(error is InvalidDataException or IOException or ArgumentException)
        { return null; }
        map.AllowWater(water);
        map.SetCaution(avoid,threats?.Where(u=>u.Id!=goal.Id).ToArray());
        foreach(var point in Approaches(here,goal))
        {
            try
            {
                var route=map.Route(here,point,false,true);
                if(route.Path[^1].Distance(goal.Target)>Math.Max(1.6f,goal.Radius)) continue;
                var refined=map.FollowSurface(route);
                double score=route.Yards+goal.Priority;
                if(water)
                {
                    for(int i=1;i<refined.Path.Length;i++)
                    {
                        var a=refined.Path[i-1];
                        var b=refined.Path[i];
                        if(map.Crossing(a,b)!=null) score+=a.Flat(b)*(7/4.72-1);
                    }
                }
                if(threats!=null && Environment.GetEnvironmentVariable("BUDDYLAB_ROUTE_LOG")=="1")
                    Console.Error.WriteLine($"{goal.Key} {route.Yards}yd road={refined.Path.Count(p=>Roads.OnRoad(p,mapId))}/{refined.Path.Length} threats={threats.Length}");
                return new(goal,refined,score,water);
            }
            catch(InvalidDataException error)
            {
                if(Environment.GetEnvironmentVariable("BUDDYLAB_ROUTE_LOG")=="1" && point==goal.Target)
                    Console.Error.WriteLine($"{goal.Key}: {error.Message}");
            }
        }
        return null;
    }

    // Repeated local sidesteps exhausted the direct corridor. Require a
    // complete walkable route via a different side, not a blind lateral CTM.
    internal SearchResult Around(Snapshot s,Goal goal,Point[] avoid,Actor[]? threats)
    {
        var here=s.Pos;
        float bearing=MathF.Atan2(goal.Target.Y-here.Y,goal.Target.X-here.X);
        Course? best=null;
        bool log=Environment.GetEnvironmentVariable("BUDDYLAB_ROUTE_LOG")=="1";
        foreach(int offset in new[]{55,-55,80,-80,110,-110})
        {
            try
            {
                var map=Map(here,goal.Target,s.Map);
                map.AllowWater(false);
                map.SetCaution(avoid,threats);
                float a=bearing+offset*MathF.PI/180;
                var via=map.Ground(new(here.X+18*MathF.Cos(a),here.Y+18*MathF.Sin(a),here.Z));
                if(Passage.Unsafe(s,via)) continue;
                var start=map.FollowSurface(map.Route(here,via,false,true));
                // A valid bypass can itself bend around a wall. Check every
                // segment on the way out, rather than requiring a single ray.
                if(start.Yards>28 || start.Path.Zip(start.Path.Skip(1)).Any(edge=>
                    avoid.Any(p=>Passage.Clearance(p,edge.First,edge.Second)<1.3f && p.Flat(here)>1.3f) ||
                    Passage.Unsafe(s,edge.Second))) continue;
                var end=Find(via,goal,avoid,threats,s.Map,false);
                if(log) Console.Error.WriteLine($"detour {offset} {start.Yards} onward={end?.Route.Yards} nearest={end?.Route.Path.Min(p=>p.Flat(here))}");
                if(end==null || end.Route.Path.Any(p=>p.Flat(here)<9) ||
                    start.Yards+end.Route.Yards>here.Flat(goal.Target)*1.6+25) continue;
                var tail=end.Route;
                var plan=new Plan([..start.Path,..tail.Path.Skip(1)],start.Yards+tail.Yards,
                    start.Polygons+tail.Polygons,start.Known+tail.Known,start.Roads+tail.Roads,
                    start.Milliseconds+tail.Milliseconds);
                var course=new Course(goal,plan,end.Score+start.Yards);
                if(best==null || course.Score<best.Score) best=course;
            }
            catch(Exception e) when(e is InvalidDataException or IOException or ArgumentException)
            { if(log) Console.Error.WriteLine($"detour {offset}: {e.Message}"); }
        }
        return new(best,best==null?[goal.Key]:[]);
    }

    public SearchResult Choose(Point here,Goal[] choices,Point[] avoid,Actor[]? threats=null,int mapId=1,bool water=false)
    {
        List<string> rejected=[];
        Course? best=null;
        List<Course>? routes=choices.Length>1 && choices.All(g=>g.Job is Job.Hunt or Job.Search)?new():null;
        foreach(var c in choices.OrderBy(g=>g.Target.Flat(here)+g.Priority))
        {
            if(best!=null && c.Target.Flat(here)+c.Priority>best.Score+5) break;
            var course=Find(here,c,avoid,threats,mapId,water);
            if(water && (course==null || course.Score>course.Route.Yards+c.Priority+.1))
            {
                var dry=Find(here,c,avoid,threats,mapId,false);
                if(dry!=null && (course==null || dry.Score<=course.Score+7)) course=dry;
                else terrain?.AllowWater(true);
            }
            if(course==null) rejected.Add(c.Key);
            else {routes?.Add(course);if(best==null || course.Score<best.Score) best=course;}
        }
        return new(best,rejected.ToArray(),routes?.ToArray());
    }
}

// Distance along the remaining polyline, never distance to the quest giver across a cliff.
internal sealed class Corridor(Course course,Terrain surface)
{
    internal bool ShortRequests {get;set;}
    public Goal Goal => course.Goal;
    internal Terrain Surface=>surface;
    private readonly Point[] path=course.Route.Path;
    private readonly float[] arc=Lengths(course.Route.Path);
    private int leg=1;
    private float progress;
    public float Remaining=>arc[^1]-progress;
    internal Point[] Ahead=>path.Skip(leg).ToArray();
    internal ReadOnlySpan<Point> Upcoming=>path.AsSpan(leg);
    internal bool LootCorridor(Snapshot s)
    {
        Point at=s.Pos;
        foreach(var end in path.AsSpan(leg))
        {
            if(!LootRoute.BothWays(s with {Pos=at},end)) return false;
            at=end;
        }
        return true;
    }
    private Point? lastPosition;
    private double best=double.MaxValue;
    private double advancedAt,observedAt;
    private readonly Queue<(double time,Point pos)> samples=new();
    public Point? LastStep { get; private set; }
    public float? Crossing(Point from,Point to)=>surface.Crossing(from,to);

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
        if(LastStep!=step || arc[^1]-progress<6 || !s.Calm || s.Casting || s.Hp<80 ||
            s.Travel is not {Grounded:true,Active:false,Swimming:false}) return null;
        var exit=step.Flat(s.Pos)>=6?step:Along(Math.Min(arc[^1],progress+8.8f));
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
        if(FieldProgress.Paused(s)) advancedAt+=Math.Max(0,s.Time-observedAt);
        observedAt=s.Time;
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
        // A release cannot recall a click already issued. On an ordinary
        // expedition this bounds residual travel at walking speed to .7s.
        // Course.Water permits crossing, even on a completely dry path.
        if(ShortRequests && s.Travel?.Swimming!=true &&
            (!course.Water || Crossing(s.Pos,Along(Math.Min(arc[^1],progress+look)))==null))
            look=Math.Min(look,4.9f);
        LastStep=Steer(s.Pos,look);
        if(LastStep.Value.Flat(s.Pos)<.12f) return (null,"нет горизонтального прохода на стыке");
        return (LastStep,null);
    }
}

// Local avoidance rebuilds a corridor after each sidestep. Keep this history
// at the destination level so a new route cannot erase repeated reversals.
internal sealed class DetourProgress
{
    private Goal? goal;
    private readonly Queue<(Point pos,double time)> ends=new();

    // A moving patrol shifts the corners on each pass. Test two separated
    // points inside the shared leg, including elevation, instead of requiring
    // identical endpoints. One reversal alone is legitimate.
    private static bool DeliveryLoop(Point a,Point b,Point c,Point d,Point receiver)
    {
        if(b.Flat(c)<28 || d.Flat(receiver)+4<b.Flat(receiver)) return false;
        static bool Near(Point point,Point from,Point to)
        {
            float x=to.X-from.X,y=to.Y-from.Y;
            float t=Math.Clamp(((point.X-from.X)*x+(point.Y-from.Y)*y)/Math.Max(.01f,x*x+y*y),0,1);
            return Passage.Clearance(point,from,to)<=7 && Math.Abs(from.Z+(to.Z-from.Z)*t-point.Z)<=4;
        }
        bool Both(Point point)=>Near(point,a,b) && Near(point,c,d);
        return Both(b.Toward(c,b.Distance(c)*.25f)) && Both(b.Toward(c,b.Distance(c)*.75f));
    }

    internal bool Repeated(Goal current,Point at,double now)
    {
        if(goal==null || current.Key!=goal.Key || current.Id!=goal.Id || current.Job!=goal.Job || current.Quest!=goal.Quest ||
            current.Target.Flat(goal.Target)>4 || ends.Count>0 && now<ends.Last().time) ends.Clear();
        goal=current;
        while(ends.TryPeek(out var old) && (now-old.time>90 || ends.Count>=48)) ends.Dequeue();
        ends.Enqueue((at,now));
        if(ends.Count<4) return false;
        var p=ends.Select(e=>e.pos).ToArray();
        if(current.Job==Job.HandIn && DeliveryLoop(p[^4],p[^3],p[^2],at,current.Target)) return true;
        // Repeating an ordered pair of turns is stronger evidence than
        // revisiting a single junction on the way around an obstacle.
        for(int i=1;i<p.Length-2;i++)
            if(p[i].Distance(at)<2.5f && p[i-1].Distance(p[^2])<2.5f &&
                at.Flat(current.Target)>p[i].Flat(current.Target)-1 &&
                (p[i].Distance(at)<1.3f && p[i-1].Distance(p[^2])<1.3f ||
                 p[i].Distance(p[i-1])>5)) return true;
        return p.TakeLast(4).All(x=>x.Distance(at)<3.5f) && at.Flat(current.Target)>p[^4].Flat(current.Target)-1;
    }
}

internal sealed class Travel(bool offline)
{
    internal bool ExpeditionSteps {get;set;}
    // Shared with the expedition survey. A water polygon by itself is not a
    // reason to send a hurt, airborne or indoors character into the river.
    internal static bool MaySwim(Snapshot s,bool compatible=true)=>
        s.Work!=null && !s.Combat && !s.Dead && s.Travel is {Outdoors:true} t &&
        (t.Swimming || t.Grounded && s.Hp>=85 && compatible);

    private readonly Pathfinder planner=new();
    private readonly LocalSpace space=new(offline);
    private DetourProgress sidesteps=new();
    private readonly JumpApproach jumpApproach=new();
    private (string key,double expires)? wider;
    private bool pendingDetour;
    private Deferrals blocked=new();
    private bool shared;
    private readonly List<(Point pos,double until)> detours=[];
    private Task<SearchResult>? search;
    private Course[]? pendingRoutes;
    private int generation;
    private int planned;
    private Point origin;
    private Corridor? active;
    private (Goal goal,Point at)? failure;
    private int currentMap=-1;
    private double starvedAt=-1;
    // The destination survives a new path, a local detour and a defensive halt.
    // Only invalidation, completion or a deliberate higher priority task releases it.
    public Goal? Focus {get;private set;}
    public string? ActiveKey=>Focus?.Key;
    public float? Remaining=>active?.Remaining;
    internal ReadOnlySpan<Point> Upcoming=>active==null?[]:active.Upcoming;
    internal Point[] Path=>active?.Ahead??[];
    public void Complete(){Focus=null;failure=null;Interrupt();}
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
        pendingRoutes=null;
        active=null;
        space.Cancel();
        jumpApproach.Cancel();
        starvedAt=-1;
    }
    internal void Share(QuestAgenda agenda)
    {
        if(ReferenceEquals(blocked,agenda.Delays)) return;
        if(!shared) agenda.Delays.AdoptRoutes(blocked);
        blocked=agenda.Delays;
        shared=true;
    }
    public void Defer(string key,double until,string reason="временная недоступность подхода")
    {
        blocked.Set(new(0,reason,until,false,Key:key,Scope:DeferralScope.Approach,Suspend:false));
        if(ActiveKey==key) Complete();
    }
    internal void Defer(Snapshot s,Goal goal,string reason,int seconds,QuestAgenda agenda,bool suspend=true)
    {
        Share(agenda);
        bool delivery=goal.Job==Job.HandIn;
        if(delivery) seconds=Math.Min(seconds,FieldProgress.DeliveryRetry);
        var scope=goal.Job switch
        {
            Job.HandIn=>DeferralScope.Delivery,
            Job.Hunt or Job.Gather or Job.PickUp=>DeferralScope.Source,
            Job.Search=>DeferralScope.Area,
            _=>DeferralScope.Approach
        };
        agenda.Schedule(s,new(goal.Quest,reason,s.Time+seconds,delivery,true,goal.Key,scope,
            delivery?ReopenOn.ReceiverAvailable:ReopenOn.SourceAvailable,suspend,Map:s.Map,Level:s.Level));
        if(ActiveKey==goal.Key) Complete();
    }
    public bool Allowed(string key,double now)=>blocked.Allowed(key,now);
    internal void Forget(string key)=>blocked.Forget(key);
    private static ActionPlan Waiting(Snapshot s,string message)=>new(s.Moving ? Op.Halt : Op.Wait,message);

    internal void EnterMap(int map)
    {
        if(currentMap==map) return;
        Complete();
        if(currentMap>=0) blocked.EnterMap(map);
        detours.Clear();
        wider=null;
        pendingDetour=false;
        sidesteps=new();
        currentMap=map;
    }

    // A distant patrol can move four yards before the next bend. Retain only
    // the active corridor, never a pending search result. Keep the original
    // anchor so successive small moves cannot accumulate without a replan.
    internal static bool KeepHuntApproach(Snapshot s,Goal anchor,Goal now)
    {
        if(anchor.Job!=Job.Hunt || now.Job!=Job.Hunt || now.Id==0 || now.Id!=anchor.Id ||
            now.Key!=anchor.Key || now.Quest!=anchor.Quest || now.Target.Distance(anchor.Target)>12 ||
            s.Pos.Distance(now.Target)<=s.OpeningRange+12 || s.Pos.Distance(anchor.Target)<=s.OpeningRange+12 ||
            !s.Moving || s.Motion is not {State:"advancing" or "issued",Issued:Point step} ||
            s.Combat || s.Dead || s.Blocked || s.Casting || s.LinkRecovering || s.Guarding || s.Returning || s.Parking ||
            s.Ui.Pane!=Pane.None || s.Units.Any(u=>u.Attacker && !u.Dead) || Passage.Unsafe(s,step)) return false;
        var mob=s.Units.FirstOrDefault(u=>u.Id==now.Id);
        return mob!=null && mob.Pos==now.Target && s.Wants(now.Quest,mob.Entry) &&
            !s.CanTurnIn(now.Quest) && s.CanPosition(mob);
    }

    internal static bool CanResumeDelivery(Snapshot s,Goal goal,Point next)
    {
        if(goal.Job!=Job.HandIn || !CanDetour(s,goal) || FieldProgress.Paused(s) ||
            s.Motion is not {State:"advancing" or "arrived",Issued:Point issued,Obstacles.Length:0} ||
            issued.Flat(s.Pos)>=1.1f || next.Flat(s.Pos) is <1.2f or >13.5f || Passage.Unsafe(s,next)) return false;
        // A side step can be heading away from an old bend. Never preserve
        // the old course solely because a fresh search might turn around.
        return (next.X-s.Pos.X)*MathF.Cos(s.Facing)+(next.Y-s.Pos.Y)*MathF.Sin(s.Facing)>0;
    }

    public ActionPlan Go(Snapshot s,IEnumerable<Goal> candidates,bool rehearse=false,NeuralPolicy? neural=null,OpenAiStrategy? advisor=null,CombatExperience? memory=null)
    {
        EnterMap(s.Map);
        var goals=candidates.Where(g=>Allowed(g.Key,s.Time)).ToArray();
        bool Current(Course c)=>goals.Any(g=>Matches(g,c.Goal) && g.Quest==c.Goal.Quest &&
            g.High==c.Goal.High && g.Strong==c.Goal.Strong);
        if(pendingRoutes is {} options)
        {
            if(advisor?.Pending("route")!=true || active==null || ActiveKey!=options[0].Goal.Key ||
                s.Pos.Distance(origin)>3 || options.Any(c=>!Current(c) || Passage.Unsafe(s,c.Goal.Target)))
            {
                advisor?.Discard("route");
                pendingRoutes=null;
            }
            else if(advisor.Pick(s,"route",options.Select(c=>DescribeRoute(s,c)).ToArray(),options[0].Goal.Quest) is int choice)
            {
                pendingRoutes=null;
                // Rebuild from the new position instead of walking an old corridor.
                if(choice>0) Arrive(goals.First(g=>Matches(g,options[choice].Goal)));
            }
        }
        else advisor?.Discard("route");
        if(goals.FirstOrDefault(g=>g.Key==ActiveKey) is { } retained) goals=[retained];
        if (goals.Length==0)
        {
            active=null;
            if(starvedAt<0) starvedAt=s.Time;
            return s.Time-starvedAt>24 ? new(Op.Stop,"не осталось доступных подходов") :
                Waiting(s,"жду изменения обстановки или окончания отсрочки");
        }
        if(active!=null && !goals.Any(g=>Matches(g,active.Goal) || KeepHuntApproach(s,active.Goal,g))) Interrupt();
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
                bool around=pendingDetour && goals.Length==1 && wider is {} via &&
                    goals[0].Key==via.key && s.Time<via.expires && CanDetour(s,goals[0]);
                pendingDetour=false;
                SearchResult Plan()
                {
                    if(around)
                    {
                        var alternate=planner.Around(s,goals[0],avoid,threats);
                        if(alternate.Best!=null || goals[0].Job!=Job.HandIn) return alternate;
                    }
                    if(offline && rehearse && goals is [{Job:Job.Trainer or Job.Vendor} service])
                    {
                        var route=CampaignAreas.Approach(planner,s.Pos,service,threats,s.Map,avoid);
                        return new(route,route==null?[service.Key]:[]);
                    }
                    bool water=MaySwim(s,goals.All(g=>g.Job is Job.HandIn or Job.Vendor or Job.Inn or
                        Job.Study or Job.Trainer or Job.Water or Job.Bag or Job.Recipe or Job.PickUp or Job.Gather or Job.Search));
                    return planner.Choose(s.Pos,goals,avoid,threats,s.Map,water);
                }
                bool survey=ExpeditionSteps && goals is [{Job:Job.Recovery}];
                search=offline && !survey ? Task.FromResult(Plan()) : Task.Run(Plan);
            }
            if(!search.IsCompleted) return Waiting(s,"строю коридор") with {PlanningRoute=true};
            var batch=search.GetAwaiter().GetResult();
            search=null;
            if(planned!=generation || s.Pos.Distance(origin)>3)
                return Waiting(s,"старый путь отброшен");
            foreach(var key in batch.Rejected) Defer(key,s.Time+20,"не найден безопасный коридор");
            if(batch.Best is not { } found || !goals.Any(g=>Matches(g,found.Goal)))
            {
                if(starvedAt<0) starvedAt=s.Time;
                return Waiting(s,"проверяю другой подход");
            }
            starvedAt=-1;
            var map=planner.Map(s.Pos,found.Goal.Target,s.Map);
            if(neural!=null && batch.Routes is {Length:>1} routes && found.Goal.Job==Job.Hunt)
            {
                var available=routes.Where(r=>goals.Any(g=>Matches(g,r.Goal))).ToArray();
                found=neural.Route(s,found,available,map);
                if(memory!=null) found=neural.Approach(s,found,available,map,memory);
            }
            if(advisor?.Available(s,"route")==true && Focus==null && batch.Routes is {Length:>1} compared)
            {
                var local=DescribeRoute(s,found);
                var finalists=compared.Where(c=>c!=found && c.Goal.Job==found.Goal.Job &&
                    c.Goal.Quest==found.Goal.Quest && c.Score<=found.Score+10 && Current(found) &&
                    Current(c) && !Passage.Unsafe(s,c.Goal.Target) &&
                    OpenAiStrategy.Comparable(local,DescribeRoute(s,c)))
                    .OrderBy(c=>c.Score).Take(3).Prepend(found).ToArray();
                if(finalists.Length>1)
                {
                    var pick=advisor.Pick(s,"route",finalists.Select(c=>DescribeRoute(s,c)).ToArray(),found.Goal.Quest);
                    if(pick==null) pendingRoutes=finalists;
                    else found=finalists[pick.Value];
                }
            }
            Focus=found.Goal;
            map.AllowWater(found.Water);
            active=new Corridor(found,map);
            space.Start(map);
        }
        var current=active.Goal;
        if(current.Job==Job.Loot && !active.LootCorridor(s))
        {
            // A patrol crossing the actual mesh route can miss the direct chord.
            Defer(current.Key,s.Time+1);
            return Waiting(s,"патруль на пути к добыче · перепроверка через секунду");
        }
        active.ShortRequests=offline && ExpeditionSteps && current.Job is Job.Search or Job.Gather or Job.PickUp or Job.HandIn;
        if(jumpApproach.Step(s,current,active.Surface) is {} jump) return jump;
        var (step,issue)=space.Follow(s,active);
        if(issue==LocalSpace.Reroute && active.LastStep is {} previous && CanResumeDelivery(s,current,previous))
        {
            // The side step ended. Reproject actual feet and run the full
            // floor, local wall and patrol checks before continuing this leg.
            // A failed rejoin falls back to the normal bounded replanner.
            var resumed=space.Follow(s,active);
            if(resumed.step.HasValue) (step,issue)=resumed;
        }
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
                bool repeated=blocked.Find(current.Key) is {} last && s.Time-last.Until<120;
                Defer(current.Key,s.Time+(repeated?180:30));
                return Waiting(s,repeated?"повторно нет позиции, откладываю цель на 3 минуты":
                    "нет безопасной позиции для заклинания");
            }
            step=approach;
        }
        if(step.HasValue)
        {
            var water=active.Crossing(s.Pos,step.Value);
            if(water is {} level)
            {
                var aim=step.Value;
                if(aim.Z<level) aim=aim with {Z=level};
                return new ActionPlan(Op.Walk,"переправа к проверенному берегу",current.Quest,current.Id,aim)
                    {WaterLevel=level};
            }
            return new(Op.Walk,current.Job switch
            {
                Job.Recovery=>"возврат к проверенному участку маршрута",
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
            },current.Quest,current.Id,step,JumpExit:current.Job==Job.Hunt?null:active.Landing(s,step.Value))
                {HuntApproach=current.Job==Job.Hunt};
        }
        if(issue==LocalSpace.Reroute) return Reroute(s,current);
        if(active.LastStep is Point bad) detours.Add((bad,s.Time+45));
        Replans++;
        if(active.LastStep==null || failure is {} priorFailure &&
            Matches(current,priorFailure.goal) && priorFailure.at.Distance(s.Pos)<4)
        {
            Defer(current.Key,s.Time+18,"перестроение · "+issue);
            Focus=null;
            failure=null;
        }
        else failure=(current,s.Pos);
        active=null;
        return Waiting(s,"перестроение · "+issue);
    }

    private static bool CanDetour(Snapshot s,Goal goal)=>goal.Quest>0 &&
        !s.Returning && !s.Guarding && !s.Parking && !s.Casting && s.Hp>=85 && s.Mana>=45 &&
        s.Travel is not {Swimming:true} && s.Pos.Flat(goal.Target)>=35 && (goal.Job switch
        {
            Job.HandIn=>s.CanTurnIn(goal.Quest) && !s.Blocked && !s.Dead && !s.Combat &&
                !s.Units.Any(u=>u.Attacker && !u.Dead) && s.Ui.Pane==Pane.None,
            Job.Search=>s.Calm && s.Pos.Flat(goal.Target)<=205 && s.Slots>=2 &&
                s.Work?.Any(w=>w.Quest==goal.Quest && w.Current<w.Need)==true,
            _=>false
        });

    internal bool TryDetour(Snapshot s,Goal current)
    {
        if(!CanDetour(s,current) || wider is { } last && last.key==current.Key && s.Time<last.expires)
            return false;
        Interrupt();
        wider=(current.Key,s.Time+90);
        pendingDetour=true;
        sidesteps=new();
        return true;
    }

    internal ActionPlan Reroute(Snapshot s,Goal current)
    {
        active=null;
        Replans++;
        if(!sidesteps.Repeated(current,s.Pos,s.Time)) return Waiting(s,LocalSpace.Reroute);
        if(TryDetour(s,current))
            return Waiting(s,"проверяю обход к местной цели с другой стороны");
        Defer(current.Key,s.Time+(current.Job==Job.HandIn?FieldProgress.DeliveryRetry:45),
            "обходы возвращают в ту же точку");
        return Waiting(s,"обходы возвращают в ту же точку · меняю цель");
    }

    private static StrategyOption DescribeRoute(Snapshot s,Course c)
    {
        var g=c.Goal;
        var mob=g.Job==Job.Hunt?s.Units.FirstOrDefault(u=>u.Id==g.Id):null;
        int nearby=s.Work?.Where(w=>w.Current<w.Need && (mob!=null && w.Creatures.Contains(mob.Entry) ||
            w.Sites.Any(p=>p.Distance(g.Target)<55))).Select(w=>w.Quest).Distinct().Count()??0;
        int risk=s.Units.Count(u=>u.Hostile && !u.Dead && u.Id!=g.Id && u.Pos.Distance(g.Target)<35);
        var context=new DecisionContext(s,g.Quest,null);
        DecisionOption? sample=g.Job switch {
            Job.Hunt when mob!=null=>context.Describe(TaskChoice.Hunt,g.Quest,mob),
            Job.Gather=>context.Describe(TaskChoice.Gather,g.Quest,site:g.Target),
            Job.Search=>context.Describe(TaskChoice.Search,g.Quest),
            Job.HandIn=>context.Describe(TaskChoice.Deliver,g.Quest),
            _=>null
        };
        return new(g.Key,g.Job.ToString(),g.Quest,(int)Math.Round(c.Route.Yards),mob?.Level??g.High,nearby,risk,
            (int)c.Score,g.Strong,g.Target,g.Job is Job.Hunt or Job.Gather?g.Id:0,sample);
    }
    private static bool Matches(Goal now,Goal old)=>now.Key==old.Key && now.Job==old.Job && now.Id==old.Id && now.Target.Distance(old.Target)<4;
}
