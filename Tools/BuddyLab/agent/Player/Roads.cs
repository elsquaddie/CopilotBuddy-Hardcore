using DotRecast.Core.Numerics;
using System.Text.Json;

// Map coordinates run south and east. One ADT tile spans 1600/3 yards and 256 mask cells.
// A texture affects cost only. Detour, the surface rays and live sweeps still decide reachability.
internal sealed class Roads(Actor[] threats,int mapId)
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int,Lazy<HashSet<(int,int)>>> layers=new();

    private static HashSet<(int,int)> Read(int id)
    {
        var file=Path.Combine(Paths.Root,"datasets","local-terrain",$"roads-{id:000}.json");
        HashSet<(int,int)> result=[];
        if(!File.Exists(file)) return result;
        int[][] runs;
        try {runs=JsonSerializer.Deserialize<int[][]>(File.ReadAllBytes(file))??[];}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException)
        {return result;}
        foreach(var run in runs)
            if(run is [var x,var first,var last] && first>=-16384 && last<=16384)
                for(int y=first;y<=last;y++) result.Add((x,y));
        return result;
    }

    public static bool OnRoad(Point p,int map)=>layers.GetOrAdd(map,static id=>new(()=>Read(id))).Value.Contains(((int)MathF.Floor(-p.X*.48f),(int)MathF.Floor(-p.Y*.48f)));

    public float Cost(RcVec3f a,RcVec3f b,bool marked)
    {
        Point start=new(a.Z,a.X,a.Y), end=new(b.Z,b.X,b.Y);
        int n=Math.Max(1,(int)MathF.Ceiling(start.Flat(end)/3));
        float ground=0;
        for(int i=0;i<n;i++)
        {
            float f=(i+.5f)/n;
            Point sample=new(start.X+(end.X-start.X)*f,start.Y+(end.Y-start.Y)*f,0);
            ground+=marked || OnRoad(sample,mapId)?1:2.6f;
        }
        float weight=ground/n;
        foreach(var enemy in threats)
        {
            float margin=Passage.Clearance(enemy.Pos,start,end)-Passage.Buffer(enemy);
            if(margin<8) weight+=margin<0 ? 24-margin : (8-margin)*.9f;
        }
        return weight;
    }
}
