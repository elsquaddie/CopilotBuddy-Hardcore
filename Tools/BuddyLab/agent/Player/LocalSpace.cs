internal sealed class LocalSpace(bool offline=false)
{
    private readonly List<(Point p,double end)> walls=[];
    internal const string Reroute="новый коридор после обхода";
    private Point? side;
    private bool shorter;
    private double sideUntil,lastIssue=-1,observedAt;
    private Terrain map=null!;
    private int changes;
    private int? observedMap;
    private void Remember(Snapshot s,MotionReport report)
    {
        lastIssue=report.Start;
        // A new corridor can choose the same point as a side step. Bind the
        // rejection to the physical stride, independent of that new heading.
        foreach(var p in report.Obstacles.Append(report.Requested))
        {
            if(p.Flat(s.Pos)<.45f) continue;
            int i=walls.FindIndex(w=>w.p.Distance(p)<.45f);
            if(i<0) walls.Add((p,s.Time+17));
            else walls[i]=(p,s.Time+17);
        }
    }
    public void Start(Terrain terrain){map=terrain;Cancel();}
    public void Cancel(){ side=null;shorter=false;changes=0; }
    public IEnumerable<Point> Walls(double now)
    {
        walls.RemoveAll(w=>w.end<now);
        return walls.Select(w=>w.p);
    }
    private Point? Alternative(Snapshot s,Point target,Point[] obstacles,ulong allowed,bool avoidGroup)
    {
        Point origin=s.Pos;
        float bearing=MathF.Atan2(target.Y-origin.Y,target.X-origin.X);
        var view=s.View is {AgeMs:<160}?s.View:null;
        double best=double.MaxValue;
        Point? chosen=null;
        foreach(int offset in new[]{24,-24,43,-43,65,-65,85,-85,110,-110,145,-145})
        {
            float angle=bearing+offset*MathF.PI/180;
            foreach(float d in new[]{5.5f,3.3f,2.2f})
            {
                Point p;
                try {p=map.Ground(new(origin.X+MathF.Cos(angle)*d,origin.Y+MathF.Sin(angle)*d,origin.Z));}
                catch(InvalidDataException) {continue;}
                if(Math.Abs(p.Z-origin.Z)>d*.73 || !map.Straight(origin,p)) continue;
                if(obstacles.Any(o=>o.Flat(p)<1.3 || Passage.Clearance(o,origin,p)<Math.Min(.98,o.Flat(origin)*.95))) continue;
                if(Passage.Unsafe(s,p,allowed)) continue;
                // Only use the projected heading to reject a bad detour. Actual
                // steering still issues a short, floor-checked step and replans.
                if(avoidGroup)
                {
                    var ahead=new Point(origin.X+MathF.Cos(angle)*PassageRisk.Horizon,
                        origin.Y+MathF.Sin(angle)*PassageRisk.Horizon,p.Z);
                    if(PassageRisk.Assess(s,ahead,allowed).Danger) continue;
                }
                float relative=MathF.Sin(angle-s.Facing);
                double visual=view==null ? 0 : relative>.25?view.Left:relative<-.25?view.Right:view.Center;
                double cost=p.Flat(target)+Math.Abs(offset)*.012+Math.Abs(p.Z-origin.Z)*.5-visual*.65-d*.52;
                if(cost<best) {best=cost;chosen=p;}
            }
        }
        return chosen;
    }
    public (Point? step,string? issue) Follow(Snapshot s,Corridor path)
    {
        if(observedMap!=s.Map){walls.Clear();lastIssue=-1;observedMap=s.Map;}
        bool paused=FieldProgress.Paused(s);
        var r=s.Motion;
        bool fresh=!paused && r!=null && r.Start!=lastIssue && r.State is "blocked" or "stalled" &&
            r.Requested.Flat(s.Pos)<=14 && Math.Abs(r.Requested.Z-s.Pos.Z)<8;
        if(fresh) Remember(s,r!);
        if(side!=null && paused) sideUntil+=Math.Max(0,s.Time-observedAt);
        observedAt=s.Time;
        if(side is { } interim && (s.Pos.Flat(interim)<1.1f || s.Time>=sideUntil))
        {
            side=null;
            // A point on the original segment has not changed the corridor.
            bool resume=shorter && s.Pos.Flat(interim)<1.1f;
            shorter=false;
            if(!resume) return (null,Reroute);
        }
        Point? next=side;
        if(next==null)
        {
            var motion=path.Advance(s);
            if(!motion.step.HasValue) return motion;
            next=motion.step;
        }
        Point target=next.Value;
        bool rejected=fresh && r!.Requested.Flat(target)<1.5f;
        var enemies=s.Units.Where(u=>!u.Dead && u.Hostile && u.Id!=path.Goal.Id).Select(u=>s.Ahead(u));
        bool avoidGroup=offline && side==null && !s.Combat && path.RiskAhead(s);
        bool danger=avoidGroup || Passage.Unsafe(s,target,path.Goal.Id);
        var obstacles=Walls(s.Time).ToList();
        if(!rejected && !danger && (shorter || !obstacles.Any(o=>Math.Abs(o.Z-target.Z)<2 &&
            (o.Flat(target)<.6f || Passage.Clearance(o,s.Pos,target)<Math.Min(.85f,o.Flat(s.Pos)*.94f))))) return (target,null);
        if(rejected)
        {

            // A long chord can clip the crest of a ramp. Try one shorter
            // segment before marking the far end as a wall. The adapter
            // still probes both shoulders and all footholds on this step.
            if(side==null && !danger && r!.State=="blocked" && r.Obstacles.Length>0 &&
                r.Obstacles.Min(p=>p.Flat(s.Pos)) is >2f and var hit && target.Flat(s.Pos)>4)
            {
                var near=s.Pos.Toward(target,Math.Min(3,hit-.75f));
                try
                {
                    var foot=map.Ground(near);
                    if(foot.Flat(s.Pos)>1.1f && foot.Flat(near)<.2f && Math.Abs(foot.Z-near.Z)<1 && map.Straight(s.Pos,foot) &&
                        !Passage.Unsafe(s,foot,path.Goal.Id))
                    {
                        side=foot;
                        shorter=true;
                        sideUntil=s.Time+1.65;
                        return (foot,null);
                    }
                }
                catch(InvalidDataException) { /* unsupported approach, use normal avoidance */ }
            }
        }
        if(++changes>3) return (null,"нет свободного сектора");
        shorter=false;
        side=Alternative(s,target,obstacles.Concat(enemies).ToArray(),path.Goal.Id,avoidGroup);
        sideUntil=s.Time+1.65;
        return side==null?(null,"проход занят"):(side,null);
    }
}
