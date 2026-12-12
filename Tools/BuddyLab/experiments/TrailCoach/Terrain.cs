using DotRecast.Core.Numerics;
using DotRecast.Detour;
using System.Diagnostics;

internal sealed class WalkingCost : IDtQueryFilter
{
    public readonly HashSet<long> Familiar = [];
    public readonly HashSet<long> Avoid = [];
    public bool PreferExamples { get; set; }
    public Func<RcVec3f,RcVec3f,bool,float>? FieldCost { get; set; }

    public bool PassFilter(long id, DtMeshTile tile, DtPoly poly) =>
        poly.GetPolyType() == 0 && poly.flags != 0 && (poly.flags & 0x50) == 0 && poly.GetArea() is 1 or 4;

    public float GetCost(RcVec3f a, RcVec3f b, long prev, DtMeshTile pt, DtPoly pp, long id,
        DtMeshTile tile, DtPoly poly, long next, DtMeshTile nt, DtPoly np)
    {
        float distance = RcVec3f.Distance(a,b);
        float terrain = poly.GetArea() == 4 ? 1 : 1.18f;
        if (PreferExamples && Familiar.Contains(id)) terrain = 1;
        if (FieldCost!=null) terrain=FieldCost(a,b,poly.GetArea()==4);
        return distance * (Avoid.Contains(id) ? Math.Max(24,terrain) : terrain) + Math.Max(0,b.Y-a.Y) * .65f;
    }
}

internal sealed partial class Terrain
{
    private readonly DtNavMesh mesh;
    private readonly DtNavMeshQuery query;
    private readonly WalkingCost cost = new();
    public int Tiles { get; }
    public int Examples => cost.Familiar.Count;

    public int MapId {get;}
    public Terrain(string directory, Point origin, Point goal,int mapId=1)
    {
        static int Tile(float axis) => (int)Math.Floor(32 - axis / (1600.0/3));
        var x = Tile(origin.X);
        var y = Tile(origin.Y);
        int gx=Tile(goal.X),gy=Tile(goal.Y);
        // A 1,800-yard regional search can cross four tile boundaries.
        // Bound the loaded rectangle and check both ends before opening tiles.
        if (x is < 1 or > 62 || y is < 1 or > 62 || gx is < 1 or > 62 || gy is < 1 or > 62 ||
            Math.Abs(gx-x)>4 || Math.Abs(gy-y)>4)
            throw new ArgumentException("Выберите точки в соседних секторах карты.");
        MapId=mapId;
        mesh = MmapV6.Open(directory,mapId);
        for (int i=Math.Min(x-1,gx);i<=Math.Max(x+1,gx);i++)
        for (int j=Math.Min(y-1,gy);j<=Math.Max(y+1,gy);j++)
        {
            string file = Path.Combine(directory,$"{mapId:000}{i:00}{j:00}.mmtile");
            if (File.Exists(file)) Tiles += MmapV6.AddTiles(mesh,file);
        }
        if (Tiles == 0) throw new InvalidDataException("Нет данных о местности.");
        query = new(mesh);
    }

    private static RcVec3f Vec(Point p) => new(p.Y,p.Z,p.X);
    private static Point World(RcVec3f p) => new(p.Z,p.X,p.Y);

    private (long id,RcVec3f pos) Snap(Point pos)
    {
        var status = query.FindNearestPoly(Vec(pos), new RcVec3f(1.5f,2,1.5f), cost,
            out var id, out var near, out _);
        if (!status.Succeeded() || id == 0 || Math.Abs(pos.Z-near.Y)>2 || pos.Flat(World(near))>1.5)
            return (0,default);
        return (id,near);
    }

    public void Learn(IEnumerable<Point> observed)
    {
        foreach (var p in observed)
        {
            var sample=Snap(p);
            if (sample.id != 0 && p.Flat(World(sample.pos)) < .5f && Math.Abs(p.Z-sample.pos.Y)<1)
                cost.Familiar.Add(sample.id);
        }
    }

    private static void Full(DtStatus status, string operation)
    {
        if (status.Value != DtStatus.DT_SUCCESS.Value)
            throw new InvalidDataException($"{operation} — неполный результат 0x{status.Value:X8}");
    }

    public Plan Route(Point origin, Point goal, bool prefer,bool includeEdges=false)
    {
        cost.PreferExamples = prefer;
        var timer=Stopwatch.StartNew();
        var a=Snap(origin);
        var b=Snap(goal);
        if (a.id==0 || b.id==0)
            throw new InvalidDataException($"Вне пешей сетки. Начало {a.id}, конец {b.id}.");
        var refs=new long[1024];
        Full(query.FindPath(a.id,b.id,a.pos,b.pos,cost,refs,out int n,refs.Length),"Маршрут");
        if (n==0 || refs[n-1]!=b.id) throw new InvalidDataException("Обрыв маршрута.");
        var corners=new DtStraightPath[1024];
        Full(query.FindStraightPath(a.pos,b.pos,refs,n,corners,out var count,corners.Length,includeEdges?2:0),"Повороты");
        var path=corners.Take(count).Select(c=>World(c.pos)).ToArray();
        if (count==0 || RcVec3f.Distance(corners[count-1].pos,b.pos)>.1f)
            throw new InvalidDataException("Конец маршрута не совпал с целью.");
        double length=0;
        for (int i=1;i<count;i++) length+=RcVec3f.Distance(corners[i-1].pos,corners[i].pos);
        timer.Stop();
        var polygons=refs.Take(n).ToArray();
        return new(path,Math.Round(length,1),polygons.Length,polygons.Count(cost.Familiar.Contains),
            polygons.Count(id=>{mesh.GetTileAndPolyByRef(id,out _,out var p);return p.GetArea()==4;}),
            timer.Elapsed.TotalMilliseconds);
    }

    public IEnumerable<Sector> Survey(Point origin)
    {
        var a = Snap(origin);
        if(a.id==0) yield break;
        var corridor=new long[128];
        for(int angle=0;angle<360;angle+=15)
        {
            float rad=angle*MathF.PI/180;
            var end=a.pos+new RcVec3f(-MathF.Sin(rad)*16,0,MathF.Cos(rad)*16);
            var status=query.Raycast(a.id,a.pos,end,cost,out float t,out _,corridor,out int count,corridor.Length);
            if(status.Value!=DtStatus.DT_SUCCESS.Value || count==0 || !float.IsFinite(t)) continue;
            float reach=Math.Clamp(t,0,1);
            var target=a.pos+(end-a.pos)*reach;
            float? dz=query.GetPolyHeight(corridor[count-1],target,out float height).Succeeded()
                ? MathF.Round(height-a.pos.Y,2) : null;
            yield return new(angle,MathF.Round(reach*16,2),dz);
        }
    }

    public IEnumerable<(Point[] vertices,int area,bool familiar)> Polygons(Point center,float size)
    {
        for(int i=0;i<mesh.GetMaxTiles();i++)
        {
            var tile=mesh.GetTile(i);
            if(tile?.data?.header==null) continue;
            var data=tile.data;
            long key=mesh.GetPolyRefBase(tile);
            for(int j=0;j<data.header.polyCount;j++)
            {
                var poly=data.polys[j];
                long id=key | (uint)j;
                if(!cost.PassFilter(id,tile,poly)) continue;
                Point Vertex(int index)
                {
                    int k=3*poly.verts[index];
                    return new(data.verts[k+2],data.verts[k],data.verts[k+1]);
                }
                if(Vertex(0).Flat(center)>size+80) continue;
                yield return (Enumerable.Range(0,poly.vertCount).Select(Vertex).ToArray(),poly.GetArea(),cost.Familiar.Contains(id));
            }
        }
    }
}

internal record Plan(Point[] Path,double Yards,int Polygons,int Known,int Roads,double Milliseconds);
internal record Sector(int DegreesClockwiseFromNorth,float ClearYards,float? HeightChange);
