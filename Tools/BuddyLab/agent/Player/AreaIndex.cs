using System.Text.Json;

// Positive entries identify creatures and negative entries identify game objects.
// IDs, map and live quest requirements are independent of the leveling profile.
internal readonly record struct Spawn(int Entry,Point Pos,int Low,int High,int EnemyGroups,bool Elite,bool Optional,int Respawn=0)
{
    public bool Hostile(int groups)=>(EnemyGroups&groups)!=0;
}
internal sealed record Region(string Key,Point Point,int Entry,int Low,int High,int Targets,
    int Hostiles,int Strong,double RouteRisk,double Bias,double Distance)
{
    public double Score=>Distance+Bias;
}

internal sealed class AreaIndex
{
    public static string Folder=>Path.Combine(Paths.Root,"datasets","world-index");
    public static string PathFor(int map)=>Path.Combine(Folder,$"map-{map}.json");
    public static string Objectives=>Path.Combine(Folder,"objectives.json");
    private readonly ILookup<int,Spawn> entries;
    private readonly ILookup<(int,int),Spawn> cells;
    private static (int x,int y) Cell(Point p)=>((int)MathF.Floor(p.X/60),(int)MathF.Floor(p.Y/60));
    public static AreaIndex Load(int map)
    {
        if(!File.Exists(PathFor(map))) return new([]);
        using var file=File.OpenRead(PathFor(map));
        return new(JsonSerializer.Deserialize<Spawn[]>(file)??throw new InvalidDataException("Missing world map"));
    }
    internal AreaIndex(Spawn[] locations)
    {
        entries=locations.ToLookup(p=>p.Entry);
        cells=locations.Where(p=>p.Entry>0 && p.EnemyGroups!=0).ToLookup(p=>Cell(p.Pos));
    }
    public IEnumerable<Spawn> Sources(int entry)=>entries[entry];
    public bool HasSources(QuestPart work)=>work.Creatures.Any(entries.Contains) || work.Objects.Any(id=>entries.Contains(-id));
    internal IEnumerable<Spawn> Around(Point point,float radius)
    {
        var (x,y)=Cell(point);
        int n=(int)Math.Ceiling(radius/60);
        for(int a=x-n;a<=x+n;a++)
            for(int b=y-n;b<=y+n;b++)
                foreach(var spawn in cells[(a,b)])
                    if(spawn.Pos.Distance(point)<radius) yield return spawn;
    }
    // This is a cost hint for the first comparison. The navigator still constructs
    // a traversable path, and real threats and the floor are checked at every step.
    private double Exposure(Point from,Point to,int level,int groups)
    {
        float d=from.Distance(to);
        double risk=0;
        for(float i=25;i<d-28;i+=45)
            foreach(var u in Around(from.Toward(to,i),30))
                if(u.Hostile(groups)) risk+=(u.Elite || u.High>level+1?24:u.High>=level?6:2)*(u.Optional?.35:1);
        return risk;
    }
    public static int LevelCost(int level,int mine)=>level>mine?95*(level-mine):Math.Max(-24,(level-mine)*16);

    public IEnumerable<Region> Rank(QuestPart work,Point origin,int level,int groups,float radius,
        IReadOnlyCollection<Actor> seen,Func<Point,bool> allowed)
    {
        var ids=work.Creatures.Concat(work.Objects.Select(id=>-id)).ToHashSet();
        // A search lead never authorizes combat. Keep the same level horizon
        // as the final live checks and still charge for stronger neighbours.
        int ceiling=level+Snapshot.QuestLevelGap;
        var spots=ids.SelectMany(id=>entries[id]).Where(u=>!u.Elite && u.Low<=ceiling &&
            u.Pos.Flat(origin)<radius && allowed(u.Pos));
        // A pack may share a search area. Each stationary object is its own
        // observation, even if a second one is just across a wall or below it.
        var clusters=spots.GroupBy(u=>(Cell(u.Pos),floor:(int)MathF.Floor(u.Pos.Z/25),
            source:u.Entry<0?(u.Entry,u.Pos):default));
        foreach(var group in clusters)
        {
            var members=group.ToArray();
            var nearest=members.MinBy(u=>u.Pos.Distance(origin)+Math.Max(0,u.High-level)*50+(u.Optional?8:0));
            var point=nearest.Pos;
            var actors=seen.Where(a=>!a.Dead && a.Pos.Distance(point)<53).ToArray();
            var live=actors.Where(a=>ids.Contains(a.Entry) && !a.Elite).ToArray();
            if(live.Length>0 && live.All(a=>a.Level>ceiling)) continue;
            int low=live.Length>0?live.Min(a=>a.Level):members.Min(m=>m.Low);
            int high=live.Length>0?live.Max(a=>a.Level):members.Max(m=>m.High);
            double delta=live.Length>0?live.Average(a=>LevelCost(a.Level,level)):
                members.Average(m=>m.Entry<0?0:(LevelCost(m.Low,level)+LevelCost(m.High,level))*.5);
            var neighbors=Around(point,53).Where(u=>u.Hostile(groups) &&
                !actors.Any(a=>u.Entry==a.Entry && a.Pos.Flat(u.Pos)<15)).ToArray();
            int hostiles=neighbors.Length+actors.Count(a=>a.Hostile);
            int strong=neighbors.Count(u=>u.Elite || u.High>level+1)+actors.Count(a=>a.Hostile && (a.Elite || a.Level>level+1));
            double route=Exposure(origin,point,level,groups);
            double bias=delta+hostiles*7+strong*55+route+ (nearest.Optional?12:0) - Math.Min(5,members.Length)*4;
            var ((x,y),floor,_)=group.Key;
            string key=nearest.Entry<0
                ? FormattableString.Invariant($"object/{nearest.Entry}/{point.X:R}/{point.Y:R}/{point.Z:R}")
                : $"{x}/{y}/{floor}";
            yield return new(key,point,nearest.Entry,low,high,members.Length,hostiles,strong,route,bias,origin.Distance(point));
        }
    }

    public static int Show(string[] args)
    {
        int map=int.Parse(args[1]),level=int.Parse(args[2]),quest=int.Parse(args[3]);
        Point origin=new(float.Parse(args[4]),float.Parse(args[5]),float.Parse(args[6]));
        int groups=args.Length==8?int.Parse(args[7]):5;
        if(level<1 || map<0 || groups<=0 || !float.IsFinite(origin.X+origin.Y+origin.Z)) throw new ArgumentException("Invalid area query");
        var index=Load(map);
        using var file=File.OpenRead(Objectives);
        var goals=JsonSerializer.Deserialize<QuestPart[]>(file)!.Where(w=>w.Quest==quest).ToArray();
        var result=goals.Select(w=>new {w.Item,w.Need,w.Creatures,w.Objects,
            options=index.Rank(w,origin,level,groups,2400,[],_=>true).OrderBy(r=>r.Score).Take(5).ToArray()}).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new {map,level,quest,groups,origin,result}));
        return result.Any(r=>r.options.Length>0)?0:1;
    }
}
