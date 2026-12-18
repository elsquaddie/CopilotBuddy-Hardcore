internal static class PassageRiskTests
{
    private static void Check(bool condition,string message)
    {
        if(!condition) throw new InvalidDataException(message);
    }

    private static Snapshot Walk(Point from,int level,params Actor[] units)=>
        new(1,0,from,Stage.Unknown,Stage.Unknown,units,new(),Level:level,Work:[]);

    public static void Run()
    {
        // Actual pair from the local spawn table. The recording did not capture
        // server coordinates of the bear, so its place on this line is synthetic.
        var spider=new Actor(1,3819,new(3186.83f,-537.41f,146.708f),21,Hostile:true);
        var archer=new Actor(2,3926,new(3165.96f,-530.7f,145.477f),24,Hostile:true);
        var bear=new Actor(3,3809,new(3178,-535,146),22,Hostile:true);
        var ash=Walk(new(3140,-535,146),25,spider,archer,bear);
        var first=PassageRisk.Assess(ash,new(3215,-535,146));
        Check(first is {Danger:true,Contacts:3,HoldSeconds:5,Shooters:1,ExposedSeconds:>6 and <11},
            $"Overlapping web, melee and ranged windows: {first}");

        var barrens=Walk(new(-30,-1713,94),15,
            new(1,3394,new(23.4936f,-1714.62f,101.474f),16,Hostile:true),
            new(2,3272,new(10.724f,-1711.42f,95.349f),13,Hostile:true));
        var second=PassageRisk.Assess(barrens,new(60,-1713,103));
        Check(second is {Danger:true,Contacts:2,HoldSeconds:5,Shooters:2},
            $"Two archers with delayed nets: {second}");
        var shortRun=PassageRisk.Assess(barrens,new(0,-1713,96));
        Check(shortRun is {HoldSeconds:0,Shooters:1} && shortRun.ExposedSeconds<1,
            "Net timer exceeded a short exposure");

        var road=new Point(70,0,0);
        var web=spider with {Pos=new(37,0,0)};
        var bow=archer with {Pos=new(37,22,0)};
        var pass=Walk(default,25,web,bow,bear with {Pos=new(37,0,30)},archer with {Id=4,Pos=web.Pos,Dead=true});
        Check(PassageRisk.Assess(pass,road,web.Id)==default,"Spell range alone, other floor, allowed target or corpse");
        Check(PassageRisk.Assess(Walk(new(40,0,0),25,web),road)==default,"Must allow leaving danger");
        Check(PassageRisk.Assess(pass with {ForecastPositions=new Dictionary<ulong,Point>{{2,new(37,16,0)},{1,new(36,1,0)}}},
            road) is {Contacts:2,Shooters:1},"Patrol ignored or counted twice");
        var melee=web with {Entry=99};
        Check(PassageRisk.Assess(Walk(default,21,melee),road) is {Danger:true,HoldSeconds:4},"Melee stun missed");
        Check(PassageRisk.Assess(Walk(default,21,melee with {Pos=new(37,6,0)}),road).HoldSeconds==0,
            "Stun outside melee range");
        Check(PassageRisk.Assess(Walk(default,25,web),new(24,0,0)).HoldSeconds==0,
            "Web still in flight at the end of this segment");
        CheckSteering(spider,archer);
        Console.WriteLine($"Passage risk OK. Ashenvale {first}. Barrens {second}.");
    }

    private static void CheckSteering(Actor spider,Actor archer)
    {
        var map=new Pathfinder().Map(spider.Pos,archer.Pos);
        var a=map.Ground(spider.Pos);
        // A straight walk on a real floor with a simulated group ahead.
        foreach(int i in Enumerable.Range(0,16))
        {
            float angle=i*MathF.PI/8;
            Point b;
            try {b=map.Ground(new(a.X+40*MathF.Cos(angle),a.Y+40*MathF.Sin(angle),a.Z));}
            catch(InvalidDataException){continue;}
            if(!map.Straight(a,b) || Math.Abs(b.Z-a.Z)>4) continue;
            var course=new Course(new(Job.Search,0,b,0,"test",3),new([a,b],a.Distance(b),1,0,0,0),0);
            var s=Walk(a,25,spider with {Pos=b},archer with {Pos=a.Toward(b,38)});
            Point? Step(bool offline,Snapshot frame)
            {
                var space=new LocalSpace(offline);
                space.Start(map);
                return space.Follow(frame,new(course,map)).step;
            }
            var normal=Step(false,s);
            var careful=Step(true,s);
            Check(normal!=null && Step(true,s with {Units=[]})==normal,"Changed unobstructed travel");
            Check(careful!=normal && (careful==null || !Passage.Unsafe(s,careful.Value)),
                "Offline steering did not avoid the group before entering the ordinary buffer");
            return;
        }
        throw new InvalidDataException("No straight sample on the Ashenvale mesh");
    }
}
