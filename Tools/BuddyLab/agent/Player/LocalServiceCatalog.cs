using System.Text.Json;

// Catalog coordinates guide travel only. A visible matching NPC is mandatory for contact.
internal sealed record LocalSite(int Entry,int Map,int Zone,int Area,int City,float X,float Y,float Z,
    int Node,LocalCourse[] Lessons)
{
    internal const int CampRange=160;
    internal int Range=>City==0?CampRange:1200;
    internal Point Pos=>new(X,Y,Z);
    internal string Key=>FormattableString.Invariant($"{LocalServicePlan.RoutePrefix}{Map}/{Entry}/{X:R}/{Y:R}");

    internal bool Near(int map,int zone,Point here,int city)=>
        map==Map && city==City && (city>0 ? zone==City || zone==Area || zone==Zone : zone==Zone || zone==Area) &&
        Pos.Distance(here)<=Range;

    internal LocalNpc? Visible(LocalFrame frame)
    {
        var observed=frame.Npcs.Where(n=>n.Id>0 && n.Entry==Entry && n.Node==Node &&
            n.Pos.Distance(Pos)<=35).ToArray();
        return observed is [var npc] && frame.Npcs.Count(n=>n.Id==npc.Id)==1?npc:null;
    }
}

internal static class LocalServiceCatalog
{
    private sealed record Catalog(int Version,LocalSite[] Services,int[][] Cells);
    private sealed record Index(LocalSite[] Sites,Dictionary<(int,int),int> Zones);
    private static readonly Lazy<Index> index=new(Read);
    internal static LocalSite[] Sites=>index.Value.Sites;

    // GridTerrainData::getArea for the Kalimdor campaign. Its current
    // hunting area's label can lag the character during a long trip.
    private static int Grid(float value)=>(int)(16*(32-value/(1600.0/3)));
    internal static int CampaignZone(int map,Point point)=>map==1?
        index.Value.Zones.GetValueOrDefault((Grid(point.X),Grid(point.Y))):0;

    private static readonly Lazy<ILookup<(int Map,int Zone),LocalSite>> byArea=new(()=>
        Sites.SelectMany(s=>new[]{s.Area,s.Zone,s.City}.Where(z=>z>0).Distinct()
            .Select(z=>(s.Map,Zone:z,Site:s))).ToLookup(k=>(k.Map,k.Zone),k=>k.Site));

    internal static IEnumerable<LocalSite> At(int map,int zone)=>byArea.Value[(map,zone)];

    internal static bool Contains(int map,int zone,Point point,int city)=>
        At(map,zone).Any(site=>site.Near(map,zone,point,city));

    private static Index Read()
    {
        string path=Path.Combine(AreaIndex.Folder,"local-services.json");
        if(!File.Exists(path))
            throw new InvalidDataException("Build the local service index with server/f2_travel.py --write in BuddyLab WSL");
        using var data=File.OpenRead(path);
        if(JsonSerializer.Deserialize<Catalog>(data) is not {Version:1,Services:{Length:>0} rows,Cells:{Length:>0} cells} ||
            rows.Any(site=>site.Entry<=0 || site.Map<0 || site.Zone<=0 || site.City<0 ||
                !float.IsFinite(site.X+site.Y+site.Z) || site.Node<0 || site.Lessons==null ||
                site.Lessons.Any(l=>l.Spell<=0 || l.Skill<=0 || l.Cost<0 || l.Level<0) ||
                (site.Node>0 ? site.Lessons.Length!=0 : site.City==0 || site.Lessons.Length==0)) ||
            rows.DistinctBy(site=>site.Key).Count()!=rows.Length)
            throw new InvalidDataException("Invalid local service catalog");
        var zones=new Dictionary<(int,int),int>();
        foreach(var cell in cells)
        {
            if(cell is not [>=0 and <1024,>=0 and <1024,>=0 and <1024,>0] || cell[1]>cell[2])
                throw new InvalidDataException("Invalid service zone");
            for(int y=cell[1];y<=cell[2];y++) zones.Add((cell[0],y),cell[3]);
        }
        if(rows.Any(p=>p.Map==1 && zones.GetValueOrDefault((Grid(p.X),Grid(p.Y)))!=p.Zone))
            throw new InvalidDataException("Service outside indexed zone");
        return new(rows,zones);
    }
}
