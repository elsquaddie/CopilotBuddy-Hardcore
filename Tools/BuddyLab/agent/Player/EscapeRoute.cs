// A disengagement keeps its heading across pulses. Re-check the floor and the
// moving threat envelope again in the bridge before issuing a bounded step.
internal sealed class EscapeRoute
{
    private Terrain? surface;
    private Point center;
    private Task<Terrain?>? pending;
    private Point loadingAt;
    public bool Loading=>pending!=null && surface==null;
    private readonly Queue<(Point pos,double time)> trail=[];
    private Point? last,step;
    private float? heading;
    private readonly List<(Point obstacle,double until)> blocked=[];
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

    internal Terrain? Current(Snapshot s)=>surface?.MapId==s.Map && center.Flat(s.Pos)<=410?surface:null;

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

    internal static Point? Walkable(Terrain terrain,Point from,Point aim)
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

    // Check the actual floor and the whole stride. The destination is only a
    // candidate: sight, isolation and the escape route are checked again on arrival.
    internal static bool Suitable(Snapshot s,Actor target,Point at,Point? road=null)
    {
        if(at.Distance(s.Pos)>13.5f || !Pilot.Inside(s.Map,at) ||
            at.Distance(target.Pos)>s.OpeningRange || Passage.Unsafe(s,at)) return false;
        var there=s with {Pos=at};
        if(!there.CanPullGroup(target) || !there.CanEngage(target,road:road)) return false;
        if(s.ForecastPositions is not {Count:>0}) return true;
        var future=there with {Units=s.Units.Select(u=>u with {Pos=s.Ahead(u)}).ToArray()};
        return future.CanPullGroup(target with {Pos=s.Ahead(target)});
    }

    internal Point? OpeningStep(Snapshot s,Actor target,Point? road=null)
    {
        if(s.Vitals?.Rooted==true || Surface(s) is not { } terrain) return null;
        float heading=MathF.Atan2(target.Pos.Y-s.Pos.Y,target.Pos.X-s.Pos.X);
        if(!target.Hostile && !s.CanEngage(target)) heading+=MathF.PI;
        // The viable band between aggro clearance and spell reach can be
        // narrower than a full stride. Test an actual casting point first.
        float approach=target.Pos.Distance(s.Pos)-s.OpeningRange;
        if(approach>0 && approach<6)
        {
            float stride=Math.Max(1.2f,approach+.55f);
            if(Walkable(terrain,s.Pos,Ray(s.Pos,heading,stride)) is { } near && Suitable(s,target,near,road))
                return near;
        }
        foreach(int distance in new[]{6,9,12})
            for(int i=0;i<16;i++)
            {
                float angle=heading+(i%2==0?-1:1)*((i+1)/2)*MathF.PI/8;
                var aim=Ray(s.Pos,angle,distance);
                if(aim.Flat(target.Pos)>s.OpeningRange+.45f || Passage.Unsafe(s,aim)) continue;
                if(Walkable(terrain,s.Pos,aim) is { } at && Suitable(s,target,at,road)) return at;
            }
        return null;
    }

    public Point[]? Prepare(Snapshot s,Actor enemy,IntentPlanner strategy,bool resource=false,bool preview=false)
    {
        if(preparedFor==enemy.Id && s.Time<validUntil && reserve!=null &&
            Avoids(s,s.Pos,reserve[0]) && s.ClearExit(enemy,reserve) &&
            strategy.ClearPatrol(s,enemy,reserve,resource)) return reserve;
        if(!preview) reserve=null;
        if((preview?Current(s):Surface(s)) is not { } terrain) return null;
        float away=MathF.Atan2(s.Pos.Y-enemy.Pos.Y,s.Pos.X-enemy.Pos.X);
        double best=double.NegativeInfinity;
        // Three tested strides allow a bend around terrain, not just a ray into open air.
        for(int i=-5;i<=5;i++)
        {
            float angle=away+i*MathF.PI/12;
            var first=Walkable(terrain,s.Pos,Ray(s.Pos,angle,9));
            if(first==null || !Avoids(s,s.Pos,first.Value)) continue;
            foreach(int bend in new[]{0,-1,1,-2,2})
            {
                float turn=angle+bend*MathF.PI/12;
                var second=Walkable(terrain,first.Value,Ray(first.Value,turn,9));
                if(second==null || Walkable(terrain,second.Value,Ray(second.Value,turn,9)) is not { } lastPoint) continue;
                Point[] route=[first.Value,second.Value,lastPoint];
                if(!Avoids(s,first.Value,second.Value) || !Avoids(s,second.Value,lastPoint) ||
                    !s.ClearExit(enemy,route) || !strategy.ClearPatrol(s,enemy,route,resource)) continue;
                if(preview) return route;
                double score=lastPoint.Flat(enemy.Pos)-Math.Abs(bend);
                if(trail.Count!=0) score+=Math.Max(0,16-trail.Min(p=>lastPoint.Flat(p.pos)));
                if(Roads.OnRoad(lastPoint,s.Map)) score+=3;
                if(score<=best) continue;
                best=score;
                reserve=route;
            }
        }
        if(preview) return null;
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
        if(s.Pos.Distance(point)<=13.5f && Avoids(s,s.Pos,point) && s.SafeEscape(point,false) &&
            Walkable(terrain,s.Pos,point) is { } floor && s.SafeEscape(floor,false)) return floor;
        reserve=null;
        return null;
    }

    public void Observe(Snapshot s)
    {
        if(s.Map!=mapId || last is { } pos && s.Pos.Flat(pos)>120)
        {
            trail.Clear();
            blocked.Clear();
            last=step=null;
            reserve=null;
            heading=null;
            mapId=s.Map;
        }
        if(s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead)) return;
        if(s.Time>=validUntil) reserve=null;
        if(last is { } prev && s.Pos.Flat(prev)>65) trail.Clear();
        if(s.Calm && (last==null || s.Pos.Flat(last.Value)>3 || trail.Count==0 || s.Time-trail.Last().time>=1))
        {
            trail.Enqueue((s.Pos,s.Time));
            if(trail.Count>35) trail.Dequeue();
            last=s.Pos;
        }
        step=null;
        heading=null;
    }

    internal ActionPlan? ReturnToTrail(Snapshot s)
    {
        if(!s.RecentEnemyHit || s.Ui.Pane==Pane.Other || s.Bag?.BindPrompt==true ||
            s.Vitals is not {Rooted:false,Stunned:false} || s.Casting ||
            s.Motion is {State:"blocked" or "stalled"} || trail.Count==0 || Surface(s) is not { } map) return null;
        foreach(var (origin,time) in trail.Reverse())
        {
            if(s.Time-time is <0 or >8 || s.Pos.Flat(origin) is <3 or >45) continue;
            var aim=s.Pos.Toward(origin,Math.Min(10,s.Pos.Distance(origin)));
            if(!Avoids(s,s.Pos,aim) || Walkable(map,s.Pos,aim) is not { } floor || !s.SafeTrailEscape(floor,origin)) continue;
            return new ActionPlan(Op.Escape,"источник пропал · вернуться по проверенному следу",Point:floor)
                { TrailOrigin=origin };
        }
        return null;
    }

    // A valid first stride can point straight at the next patrol. Prefer the
    // larger free sector when another stride also clears the pursuers.
    internal static float Exposure(Snapshot s,Point point)
    {
        float distance=s.Pos.Flat(point);
        if(distance<1) return 0;
        var far=new Point(s.Pos.X+(point.X-s.Pos.X)*36/distance,s.Pos.Y+(point.Y-s.Pos.Y)*36/distance,point.Z);
        float risk=0;
        foreach(var u in s.Units)
        {
            if(!u.Hostile || u.Dead || u.Attacker) continue;
            float gap=Math.Min(Passage.Clearance(u.Pos,s.Pos,far),Passage.Clearance(s.Ahead(u),s.Pos,far));
            risk+=Math.Clamp(Math.Min(u.Pos.Flat(s.Pos),Passage.Buffer(u)+8)-gap,0,20)*2;
        }
        return risk;
    }
    private void Remember(Snapshot s,MotionReport motion)
    {
        foreach(var hit in motion.Obstacles.DefaultIfEmpty(motion.Requested).Take(4))
        {
            var wall=hit.Flat(s.Pos)<1?s.Pos.Toward(motion.Requested,Math.Min(3,motion.Requested.Distance(s.Pos))):hit;
            if(wall.Flat(s.Pos)<.25f) continue;
            blocked.RemoveAll(x=>x.until<=s.Time || x.obstacle.Flat(wall)<.7f);
            if(blocked.Count>=4) blocked.RemoveAt(0);
            blocked.Add((wall,s.Time+12));
        }
        reserve=null;
        step=null;
        heading=null;
    }
    private bool Avoids(Snapshot s,Point from,Point to)
    {
        // At a collision the origin can already lie inside a nominal buffer.
        // A tangent or a step away is legal. Cutting closer to the wall is not.
        foreach(var (wall,until) in blocked)
            if(until>s.Time && Passage.Clearance(wall,from,to)<Math.Min(3.5f,from.Flat(wall))-.01f)
                return false;
        return true;
    }
    public Point? Next(Snapshot s)
    {
        if(s.Vitals?.Rooted==true || !FieldSafety.CombatPane(s,new(Op.Escape,"проверка пути"))) return null;
        if(s.Motion is { State:"blocked" or "stalled" } motion) Remember(s,motion);
        if(Surface(s) is not { } map) return null;
        var fallback=Planned(s,map);
        if(fallback is { } prepared && Exposure(s,prepared)==0) return prepared;
        if(step is { } current && s.Pos.Flat(current)>5 && Avoids(s,s.Pos,current) && s.SafeEscape(current) && Exposure(s,current)==0 &&
            Walkable(map,s.Pos,current) is { } fresh && s.SafeEscape(fresh)) return fresh;
        var pursuers=s.Units.Where(u=>u.Attacker && !u.Dead).ToArray();
        if(pursuers.Length==0) return null;
        var nearest=pursuers.MinBy(u=>u.Pos.Flat(s.Pos))!;
        float away=MathF.Atan2(s.Pos.Y-nearest.Pos.Y,s.Pos.X-nearest.Pos.X);
        var tracks=trail.Select(p=>p.pos).Where(p=>p.Flat(s.Pos) is >=7 and <=45).ToArray();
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
                if(!Avoids(s,s.Pos,point)) continue;
                float separation=pursuers.Min(u=>u.Pos.Flat(point)-u.Pos.Flat(s.Pos));
                float score=separation+distance+(heading.HasValue?9*MathF.Cos(heading.Value-angle):0)-Exposure(s,point);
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
        step??=fallback;
        if(step is { } goal) heading=MathF.Atan2(goal.Y-s.Pos.Y,goal.X-s.Pos.X);
        return step;
    }
}
