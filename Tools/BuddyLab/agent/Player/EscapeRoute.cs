// A disengagement keeps its heading across pulses. Re-check the floor and the
// moving threat envelope again in the bridge before issuing a bounded step.
internal sealed class EscapeRoute
{
    private Terrain? surface;
    private Point center;
    private Task<Terrain?>? pending;
    private Point loadingAt;
    public bool Loading=>pending!=null && surface==null;
    private readonly Queue<Point> trail=[];
    private Point? last,step;
    private float? heading;
    private double avoidUntil;
    private Point? blocked;
    private Point[]? reserve;
    private int waypoint;
    private ulong preparedFor;
    private double validUntil;
    private int mapId=-1;

    private double retryMap;
    private static Terrain? Load(Point here,int map)
    {
        try { return new Terrain(Paths.Maps,here,here,map); }
        catch(Exception e) when(e is InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException)
        { return null; }
    }

    // Build on a separate mesh. Detour queries never cross threads while in use.
    // Retain the current mesh until its replacement covers the new position.
    public void Warm(Snapshot s)
    {
        if(pending is { IsCompleted:true })
        {
            var loaded=pending.GetAwaiter().GetResult();
            pending=null;
            if(loaded==null) retryMap=s.Time+2;
            else if(loaded.MapId==s.Map && loadingAt.Flat(s.Pos)<410)
            {
                center=loadingAt;
                surface=loaded;
            }
        }
        if(surface!=null && (surface.MapId!=s.Map || center.Flat(s.Pos)>410)) surface=null;
        if(pending!=null || s.Time<retryMap || surface!=null && center.Flat(s.Pos)<320 ||
            s.Dead || s.Blocked || !Pilot.Supported(s.Map,s.Zone) || !Pilot.Inside(s.Map,s.Pos)) return;
        if(surface!=null && (s.Combat || s.Units.Any(u=>u.Attacker))) return;
        var here=loadingAt=s.Pos;
        int map=s.Map;
        pending=Task.Run(()=>
        {
            var loaded=Load(here,map);
            if(loaded!=null) _=Roads.OnRoad(here,map);
            return loaded;
        });
    }

    private Terrain? Surface(Snapshot s)
    {
        if(surface?.MapId==s.Map && center.Flat(s.Pos)<=410) return surface;
        if(pending!=null || s.Time<retryMap) return null;
        center=s.Pos;
        surface=Load(center,s.Map);
        if(surface==null) retryMap=s.Time+2;
        return surface;
    }
    private static Point Ray(Point from,float angle,float distance)=>
        new(from.X+MathF.Cos(angle)*distance,from.Y+MathF.Sin(angle)*distance,from.Z);

    private static Point? Walkable(Terrain terrain,Point from,Point aim)
    {
        try
        {
            var floor=terrain.Ground(aim);
            var mid=terrain.Ground(from.Toward(floor,from.Distance(floor)/2));
            return Math.Abs(floor.Z-from.Z)<=from.Flat(floor)*.45f &&
                Math.Abs(mid.Z-(floor.Z+from.Z)/2)<=1 && terrain.Straight(from,floor)?floor:null;
        }
        catch(InvalidDataException){return null;}
    }

    public Point[]? Prepare(Snapshot s,Actor enemy,IntentPlanner strategy)
    {
        if(preparedFor==enemy.Id && s.Time<validUntil && reserve!=null &&
            s.ClearExit(enemy,reserve) && strategy.ClearPatrol(s,enemy,reserve)) return reserve;
        reserve=null;
        if(Surface(s) is not { } terrain) return null;
        float away=MathF.Atan2(s.Pos.Y-enemy.Pos.Y,s.Pos.X-enemy.Pos.X);
        double best=double.NegativeInfinity;
        // Three tested strides allow a bend around terrain, not just a ray into open air.
        for(int i=-5;i<=5;i++)
        {
            float angle=away+i*MathF.PI/12;
            var first=Walkable(terrain,s.Pos,Ray(s.Pos,angle,9));
            if(first==null) continue;
            foreach(int bend in new[]{0,-1,1,-2,2})
            {
                float turn=angle+bend*MathF.PI/12;
                var second=Walkable(terrain,first.Value,Ray(first.Value,turn,9));
                if(second==null || Walkable(terrain,second.Value,Ray(second.Value,turn,9)) is not { } lastPoint) continue;
                Point[] route=[first.Value,second.Value,lastPoint];
                if(!s.ClearExit(enemy,route) || !strategy.ClearPatrol(s,enemy,route)) continue;
                double score=lastPoint.Flat(enemy.Pos)-Math.Abs(bend);
                if(trail.Count!=0) score+=Math.Max(0,16-trail.Min(p=>lastPoint.Flat(p)));
                if(Roads.OnRoad(lastPoint,s.Map)) score+=3;
                if(score<=best) continue;
                best=score;
                reserve=route;
            }
        }
        waypoint=0;
        preparedFor=enemy.Id;
        validUntil=s.Time+6;
        return reserve;
    }

    private Point? Planned(Snapshot s,Terrain terrain)
    {
        if(reserve==null) return null;
        while(waypoint<reserve.Length && reserve[waypoint].Flat(s.Pos)<3) waypoint++;
        if(waypoint==reserve.Length) return null;
        var point=reserve[waypoint];
        if(s.Pos.Distance(point)<=13.5f && s.SafeEscape(point,false) &&
            Walkable(terrain,s.Pos,point) is { } floor && s.SafeEscape(floor,false)) return floor;
        reserve=null;
        return null;
    }

    public void Observe(Snapshot s)
    {
        if(s.Map!=mapId || last is { } pos && s.Pos.Flat(pos)>120)
        {
            trail.Clear();
            last=step=null;
            reserve=null;
            heading=null;
            mapId=s.Map;
        }
        if(s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead)) return;
        if(s.Time>=validUntil) reserve=null;
        if(last is { } prev && s.Pos.Flat(prev)>65) trail.Clear();
        if(s.Calm && (last==null || s.Pos.Flat(last.Value)>3))
        {
            trail.Enqueue(s.Pos);
            if(trail.Count>35) trail.Dequeue();
            last=s.Pos;
        }
        step=null;
        heading=null;
    }

    public Point? Next(Snapshot s)
    {
        if(s.Vitals?.Rooted==true || s.Ui.Pane!=Pane.None) return null;
        if(s.Motion is { State:"blocked" or "stalled" } motion)
        {
            blocked=motion.Obstacles.FirstOrDefault(motion.Requested);
            avoidUntil=s.Time+2;
            reserve=null;
            step=null;
        }
        if(Surface(s) is not { } map) return null;
        if(Planned(s,map) is { } prepared) return prepared;
        if(step is { } current && s.Pos.Flat(current)>5 && s.SafeEscape(current) &&
            Walkable(map,s.Pos,current) is { } fresh && s.SafeEscape(fresh)) return fresh;
        var pursuers=s.Units.Where(u=>u.Attacker && !u.Dead).ToArray();
        if(pursuers.Length==0) return null;
        var nearest=pursuers.MinBy(u=>u.Pos.Flat(s.Pos))!;
        float away=MathF.Atan2(s.Pos.Y-nearest.Pos.Y,s.Pos.X-nearest.Pos.X);
        var tracks=trail.Where(p=>p.Flat(s.Pos) is >=7 and <=45).ToArray();
        float best=float.NegativeInfinity;
        bool bestDirect=false;
        step=null;
        // Even a short direct exit outranks a longer lateral one.
        foreach(float distance in new[]{11f,7f,4f})
        {
            for(int i=0;i<24;i++)
            {
                float angle=away+i*MathF.PI/12;
                float x=MathF.Cos(angle),y=MathF.Sin(angle);
                Point At(float d)=>new(s.Pos.X+x*d,s.Pos.Y+y*d,s.Pos.Z);
                var point=At(distance);
                bool direct=s.SafeEscape(point,false);
                if(!direct && (bestDirect || !s.SafeEscape(point))) continue;
                if(s.Time<avoidUntil && blocked.HasValue && Passage.Clearance(blocked.Value,s.Pos,point)<1.7f) continue;
                float separation=pursuers.Min(u=>u.Pos.Flat(point)-u.Pos.Flat(s.Pos));
                float score=separation+distance+(heading.HasValue?9*MathF.Cos(heading.Value-angle):0);
                if(tracks.Length>0) score+=Math.Max(0,11-tracks.Min(p=>p.Flat(point)));
                if(Roads.OnRoad(point,s.Map)) score+=2;
                if(Passage.Unsafe(s,At(24),escaping:true)) score-=20;
                if(direct==bestDirect && score<=best) continue;
                if(Walkable(map,s.Pos,point) is not { } floor || !s.SafeEscape(floor,!direct)) continue;
                step=floor;
                bestDirect=direct;
                best=score;
            }
            if(bestDirect && best>0) break;
        }
        if(step is { } goal) heading=MathF.Atan2(goal.Y-s.Pos.Y,goal.X-s.Pos.X);
        return step;
    }
}
