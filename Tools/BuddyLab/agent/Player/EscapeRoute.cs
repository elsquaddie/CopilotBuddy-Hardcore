// A disengagement keeps its heading across pulses. Re-check the floor and the
// moving threat envelope again in the bridge before issuing a bounded step.
internal sealed class EscapeRoute
{
    private readonly Pathfinder paths=new();
    private readonly Queue<Point> trail=[];
    private Point? last,step;
    private float? heading;
    private double avoidUntil;
    private Point? blocked;

    public void Observe(Snapshot s)
    {
        if(s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead)) return;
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
            step=null;
        }
        if(step is { } current && s.Pos.Flat(current)>5 && s.SafeEscape(current)) return current;
        var pursuers=s.Units.Where(u=>u.Attacker && !u.Dead).ToArray();
        if(pursuers.Length==0) return null;
        var nearest=pursuers.MinBy(u=>u.Pos.Flat(s.Pos))!;
        float away=MathF.Atan2(s.Pos.Y-nearest.Pos.Y,s.Pos.X-nearest.Pos.X);
        var tracks=trail.Where(p=>p.Flat(s.Pos) is >=7 and <=45).ToArray();
        var map=paths.Map(s.Pos,s.Pos);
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
                if(Roads.OnRoad(point)) score+=2;
                if(Passage.Unsafe(s,At(24),escaping:true)) score-=20;
                if(direct==bestDirect && score<=best) continue;
                try
                {
                    Point floor=map.Ground(point),mid=map.Ground(At(distance*.5f));
                    if(!s.SafeEscape(floor,!direct) || Math.Abs(floor.Z-s.Pos.Z)>distance*.45f ||
                        Math.Abs(mid.Z-(floor.Z+s.Pos.Z)/2)>1 || !map.Straight(s.Pos,floor)) continue;
                    step=floor;
                    bestDirect=direct;
                    best=score;
                }
                catch(InvalidDataException) { } // A gap, cliff or navmesh edge.
            }
            if(bestDirect && best>0) break;
        }
        if(step is { } goal) heading=MathF.Atan2(goal.Y-s.Pos.Y,goal.X-s.Pos.X);
        return step;
    }
}
