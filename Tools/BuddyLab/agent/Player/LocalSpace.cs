internal sealed class LocalSpace(bool offline=false)
{
    private readonly List<(Point p,double end)> walls=[];
    private Point? side;
    private double sideUntil,lastIssue=-1;
    private Terrain map=null!;
    private int changes;
    public void Start(Terrain terrain){map=terrain;Cancel();}
    public void Cancel(){ side=null;changes=0; }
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
        if(side.HasValue && (s.Pos.Flat(side.Value)<1.1f || s.Time>=sideUntil))
        {side=null;return (null,"новый коридор после обхода");}
        Point? next=side;
        if(next==null)
        {
            var motion=path.Advance(s);
            if(!motion.step.HasValue) return motion;
            next=motion.step;
        }
        Point target=next.Value;
        var r=s.Motion;
        bool rejected=r!=null && r.Start!=lastIssue && r.State is "blocked" or "stalled" &&
            r.Requested.Flat(target)<1.5f;
        var enemies=s.Units.Where(u=>!u.Dead && u.Hostile && u.Id!=path.Goal.Id).Select(u=>s.Ahead(u));
        bool avoidGroup=offline && side==null && !s.Combat && path.RiskAhead(s);
        bool danger=avoidGroup || Passage.Unsafe(s,target,path.Goal.Id);
        var obstacles=Walls(s.Time).ToList();
        if(!rejected && !danger && !obstacles.Any(o=>Passage.Clearance(o,s.Pos,target)<Math.Min(.85f,o.Flat(s.Pos)*.94f) && Math.Abs(o.Z-target.Z)<2)) return (target,null);
        if(rejected)
        {
            lastIssue=r!.Start;
            foreach(var p in r.Obstacles.Append(target))
                if(!walls.Any(w=>w.p.Flat(p)<.45f)) {walls.Add((p,s.Time+17));obstacles.Add(p);}
        }
        if(++changes>3) return (null,"нет свободного сектора");
        side=Alternative(s,target,obstacles.Concat(enemies).ToArray(),path.Goal.Id,avoidGroup);
        sideUntil=s.Time+1.65;
        return side==null?(null,"проход занят"):(side,null);
    }
}
