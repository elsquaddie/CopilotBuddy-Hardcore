// Read-only planning. The caller owns the Pathfinder for the entire query,
// including the liquid samples (Choose mutates its mesh filter).
internal static class TripTerrain
{
    internal static Point[] Barriers(Snapshot s)=>s.Motion is {State:"blocked",Obstacles.Length:>0} hit &&
        s.Time-hit.Start is >=0 and <=12 ? hit.Obstacles : [];

    internal static Actor[] Patrols(Snapshot s)
    {
        List<Actor> threats=[];
        foreach(var unit in s.Units)
        {
            if(unit.Dead || !unit.Hostile) continue;
            threats.Add(unit);
            var next=s.Ahead(unit);
            if(next!=unit.Pos) threats.Add(unit with {Pos=next});
        }
        return threats.ToArray();
    }

    internal static TripPath? Measure(Pathfinder paths,Snapshot s,Point from,Point to)
    {
        if(!float.IsFinite(from.Distance(to))) return null;
        var walls=Barriers(s);
        var patrols=Patrols(s);
        // Require the actual endpoint. A radius used to interact with an NPC
        // must not permit starting the next leg on a different floor or bank.
        var goal=new Goal(Job.Search,0,to,0,"survey",0);
        var course=paths.Choose(from,[goal],walls,patrols,s.Map,Travel.MaySwim(s)).Best;
        // Missing meshes, an unsupported endpoint or incomplete Detour results
        // cannot prove either a usable path or a permanent closure.
        if(course==null) return null;
        var terrain=paths.Map(from,to,s.Map);
        var line=course.Route.Path;
        if(course.Water && terrain.InWater(line[^1])) return Reject("water-exit");
        double yards=0,rise=0,water=0,exposure=0;
        for(int i=1;i<line.Length;i++)
        {
            Point a=line[i-1],b=line[i];
            if(walls.Any(p=>Blocked(p,a,b))) return Reject("obstacle");
            if(patrols.Length>0 && Passage.Unsafe(s with {Pos=a},b)) return Reject("patrol");
            double leg=a.Distance(b);
            yards+=leg;
            rise+=Math.Max(0,b.Z-a.Z);
            if(course.Water) water+=WetLength(terrain,a,b);
            if(patrols.Any(u=>Passage.Clearance(u.Pos,a,b)<Passage.Buffer(u)+8))
                exposure+=leg/7;
        }
        return new(yards,rise,water,exposure,true);
    }

    private static TripPath Reject(string reason)=>new(0,0,0,0,false,reason);

    // A hit beneath a bridge is not an obstruction on its deck.
    private static bool Blocked(Point p,Point a,Point b)
    {
        float dx=b.X-a.X,dy=b.Y-a.Y;
        float t=Math.Clamp(((p.X-a.X)*dx+(p.Y-a.Y)*dy)/Math.Max(.01f,dx*dx+dy*dy),0,1);
        return Math.Abs(a.Z+(b.Z-a.Z)*t-p.Z)<2 && Passage.Clearance(p,a,b)<1.3f;
    }

    private static double WetLength(Terrain terrain,Point a,Point b)
    {
        float length=a.Distance(b);
        int steps=Math.Max(1,(int)Math.Ceiling(length/1.4));
        int wet=0;
        for(int i=0;i<steps;i++)
        {
            var at=a.Toward(b,length*(i+.5f)/steps);
            if(terrain.InWater(at) && Waterways.Level(terrain.MapId,at)!=null) wet++;
        }
        return (double)length*wet/steps;
    }
}
