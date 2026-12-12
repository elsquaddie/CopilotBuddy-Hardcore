using System.Globalization;

// Hints only. The character must still see a live, friendly merchant and reach
// that merchant's current position before the bridge can submit any sale.
internal sealed class Vendors
{
    private static readonly Lazy<Task<Place[]>> catalog=new(()=>Task.Run(Read));
    private readonly HashSet<int> absent=[];

    private static Place[] Read()
    {
        string path=Path.Combine(Paths.Root,"repositories","game-cores","azerothcore--azerothcore-wotlk",
            "data","sql","base","db_world");
        IEnumerable<string[]> Rows(string table)
        {
            string file=Path.Combine(path,table+".sql");
            if(!File.Exists(file)) yield break;
            foreach(string row in File.ReadLines(file))
                if(row.StartsWith('(')) yield return row.TrimEnd(';',',',')')[1..].Split(',',14);
        }
        var stock=Path.Combine(AreaIndex.Folder,"starter-bag.json");
        int[] bags=File.Exists(stock)?System.Text.Json.JsonSerializer.Deserialize<BagModel>(File.ReadAllBytes(stock))?.Vendors??[]:[];
        var factions=Path.Combine(AreaIndex.Folder,"factions.json");
        var hostility=File.Exists(factions)?System.Text.Json.JsonSerializer.Deserialize<Dictionary<int,int>>(File.ReadAllBytes(factions)):null;
        var vendorIds=new HashSet<int>();
        var water=new HashSet<int>();
        foreach(var row in Rows("npc_vendor"))
            if(row.Length>5 && int.TryParse(row[0],out int id))
            {
                vendorIds.Add(id);
                if(row[5]=="0" && int.TryParse(row[2],out var item) && WaterPack.Standard(item)) water.Add(id);
            }
        var courses=Rows("trainer").Where(r=>r.Length>=3 && r[1]=="0" && r[2]=="11").Select(r=>r[0]).ToHashSet();
        var druid=Rows("creature_default_trainer").Where(r=>r.Length>=2 && courses.Contains(r[1]))
            .Select(r=>int.Parse(r[0])).ToHashSet();
        var trainers=Secondary.Teachers(Rows);
        List<Place> shops=[];
        foreach(var row in Rows("creature"))
        {
            if(row.Length<14 || !int.TryParse(row[4],out int map) || !int.TryParse(row[1],out int id) || !vendorIds.Contains(id) && !trainers.ContainsKey(id) && !druid.Contains(id) ||
                !float.TryParse(row[10],CultureInfo.InvariantCulture,out float x) ||
                !float.TryParse(row[11],CultureInfo.InvariantCulture,out float y) ||
                !float.TryParse(row[12],CultureInfo.InvariantCulture,out float z)) continue;
            Point p=new(x,y,z);
            if(!Pilot.Inside(map,p) || hostility==null || !hostility.TryGetValue(id,out int enemies)) continue;
            shops.Add(new(id,p,trainers.GetValueOrDefault(id),water.Contains(id),druid.Contains(id),bags.Contains(id),map,enemies));
        }
        return shops.ToArray();
    }

    public static void Preload()=>_=catalog.Value;

    private static bool Accessible(Snapshot s,Place place)=>
        place.Map==s.Map && s.GroupMask>0 && (place.EnemyGroups&s.GroupMask)==0;

    public static Place[]? Nearby(Snapshot s,Point origin,bool training,int radius=225)
        =>catalog.Value.IsCompletedSuccessfully?catalog.Value.Result.Where(v=>Accessible(s,v) && (training?v.Druid:v.Water) &&
            v.Pos.Flat(origin)<radius).OrderBy(v=>origin.Flat(v.Pos)).ToArray():null;

    public static Place[]? Bags(Snapshot s,Point here)=>catalog.Value.IsCompletedSuccessfully?
        catalog.Value.Result.Where(v=>Accessible(s,v) && v.Bags && here.Flat(v.Pos)<=225).OrderBy(v=>here.Distance(v.Pos)).ToArray():null;

    public static Place[]? Instructors(Snapshot s,Point origin)
    {
        if(!catalog.Value.IsCompletedSuccessfully) return null;
        return catalog.Value.Result.Where(p=>Accessible(s,p) && p.Trade>0 && p.Pos.Distance(origin)<200).ToArray();
    }

    public static IEnumerable<Goal> Shelter(Snapshot s,Point here)
    {
        if(!catalog.Value.IsCompletedSuccessfully) return [];
        return catalog.Value.Result.Where(v=>Accessible(s,v) && v.Trade==0 && here.Flat(v.Pos)<1200).OrderBy(v=>here.Distance(v.Pos))
            .Take(6).Select(v=>new Goal(Job.Vendor,0,v.Pos,0,"shelter"+v.Entry,4));
    }

    public ActionPlan? Towards(Snapshot s,Travel travel,Point? destination)
    {
        if(!catalog.Value.IsCompleted)
            return new(s.Moving?Op.Halt:Op.Wait,"загружаю справочник торговцев");
        if(!catalog.Value.IsCompletedSuccessfully)
            return new(Op.Stop,"не удалось загрузить справочник торговцев");
        var options=new List<Goal>();
        foreach(var vendor in catalog.Value.Result)
        {
            if(!Accessible(s,vendor) || vendor.Trade!=0 || vendor.Druid) continue;
            float d=s.Pos.Distance(vendor.Pos);
            if(d>1200) continue;
            if(d<35 && !s.Camp!.Shops.Any(sh=>sh.Entry==vendor.Entry && sh.Vendor)) absent.Add(vendor.Entry);
            string key="vendor-map"+vendor.Entry;
            if(d<35 || absent.Contains(vendor.Entry) || !travel.Allowed(key,s.Time)) continue;
            float detour=destination is { } end ? d+end.Distance(vendor.Pos)-s.Pos.Distance(end) : d;
            if(s.Slots>1 && detour>110 || s.Slots==1 && destination!=null && detour>220) continue;
            options.Add(new(Job.Vendor,0,vendor.Pos,0,key,4,detour*.7));
        }
        return options.Count==0?null:travel.Go(s,options);
    }
}
