using System.Globalization;
using System.Text.Json;

// Compile the installed AzerothCore world snapshot once, outside of the game loop.
// Never assume zoneId is populated. Spatial identity is map + coordinates.
internal static partial class WorldCompiler
{
    private static readonly string Db=Path.Combine(Paths.Root,"repositories","game-cores","azerothcore--azerothcore-wotlk","data","sql","base","db_world");
    private static readonly string[] Tables=["creature_classlevelstats","creature_template","creature","gameobject","gameobject_template",
        "creature_questitem","gameobject_questitem","quest_template","quest_template_addon","creature_loot_template","gameobject_loot_template",
        "item_template","npc_vendor","factiontemplate_dbc","game_event_creature","game_event_gameobject","pool_creature","pool_gameobject",
        "creature_formations","smart_scripts","creature_template_spell","creature_template_addon","creature_addon","conditions"];
    private static string Source(string name)=>Path.Combine(Db,name+".sql");

    private sealed record Row(Dictionary<string,int> Columns,string[] Fields)
    {
        public string Get(string key)=>Fields[Columns[key]];
        public int Int(string key)=>int.Parse(Get(key),CultureInfo.InvariantCulture);
        public float Float(string key)=>float.Parse(Get(key),CultureInfo.InvariantCulture);
        public bool Standard=>Int("spawntimesecs")>=0 && (uint.Parse(Get("phaseMask"))&1)!=0 && (Int("spawnMask")&1)!=0;
        public Point Position()=>new(Float("position_x"),Float("position_y"),Float("position_z"));
    }
    private static IEnumerable<Row> Rows(string name)
    {
        var columns=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(string line in File.ReadLines(Source(name)))
        {
            if(line.StartsWith("  \x60",StringComparison.Ordinal))
            {
                columns.Add(line.Split('\x60')[1],columns.Count);
                continue;
            }
            if(!line.StartsWith('(')) continue;
            var fields=Parse(line);
            if(fields.Length!=columns.Count) throw new InvalidDataException($"Unexpected column count in {name} at {fields[0]}");
            yield return new(columns,fields);
        }
    }

    // SQL tuples can contain escaped quotes and commas in localized titles.
    private static string[] Parse(string line)
    {
        List<string> fields=[];
        bool quoted=false;
        int start=1;
        for(int i=1;i<line.Length;i++)
        {
            char c=line[i];
            if(quoted && c=='\\') {i++;continue;}
            if(c=='\'') quoted=!quoted;
            if(quoted || c is not (',' or ')')) continue;
            fields.Add(line[start..i]);
            if(c==')') break;
            start=i+1;
        }
        return fields.ToArray();
    }

    private static void Write<T>(string file,T data)
    {
        string tmp=file+"."+Environment.ProcessId+".tmp";
        using(var stream=File.Create(tmp)) JsonSerializer.Serialize(stream,data);
        File.Move(tmp,file,true);
    }

    private static void Add(Dictionary<int,HashSet<int>> links,int key,int value)
    {
        if(key<=0 || value==0) return;
        if(!links.TryGetValue(key,out var entries)) links[key]=entries=[];
        entries.Add(value);
    }

    // Keep relation keys signed just like AreaIndex. Bind spawns only on the
    // requested map. These links never make a source available in a snapshot.
    internal static IEnumerable<(int Quest,int Entry,bool Return)> QuestLinks()
    {
        foreach(var (kind,sign) in new[]{("creature",1),("gameobject",-1)})
        foreach(bool handIn in new[]{false,true})
        foreach(var r in Rows(kind+(handIn?"_questender":"_queststarter")))
            yield return (r.Int("quest"),r.Int("id")*sign,handIn);
    }
    private static QuestPart[] Objectives(Dictionary<int,HashSet<int>> drops,Dictionary<int,HashSet<int>> credit)
    {
        var result=new List<QuestPart>();
        // QuestDef.h marks event and spell-credit objectives as 0x02 and 0x20.
        var special=Rows("quest_template_addon").Where(r=>r.Int("SourceSpellID")!=0 ||
            (r.Int("SpecialFlags")&0x22)!=0).Select(r=>r.Int("ID")).ToHashSet();
        foreach(var row in Rows("quest_template"))
        {
            int quest=row.Int("ID");
            void Link(int item,int count,IEnumerable<int> sources,bool basicKill=false)
            {
                if(count<=0) return;
                int[] ids=sources.Distinct().Order().ToArray();
                if(ids.Length==0) return;
                result.Add(new(quest,item,0,count,ids.Where(x=>x>0).ToArray(),ids.Where(x=>x<0).Select(x=>-x).ToArray(),[],basicKill));
            }
            for(int i=1;i<=6;i++)
            {
                int item=row.Int("RequiredItemId"+i);
                if(item>0 && drops.TryGetValue(item,out var ids)) Link(item,row.Int("RequiredItemCount"+i),ids);
                if(i>4) continue;
                int target=row.Int("RequiredNpcOrGo"+i);
                if(target!=0) Link(0,row.Int("RequiredNpcOrGoCount"+i),
                    (credit.GetValueOrDefault(target)??[]).Append(target),
                    target>0 && !special.Contains(quest) && row.Int("StartItem")==0 &&
                    row.Get("ObjectiveText"+i) is "''" or "NULL");
            }
        }
        return result.ToArray();
    }

    private static Dictionary<int,Species> SpeciesIndex(Dictionary<int,HashSet<int>> loot,Dictionary<int,HashSet<int>> credit)
    {
        var groups=Rows("factiontemplate_dbc").ToDictionary(r=>r.Int("ID"),r=>r.Int("EnemyGroup"));
        var species=new Dictionary<int,Species>();
        foreach(var row in Rows("creature_template"))
        {
            int id=row.Int("entry");
            Add(loot,row.Int("lootid"),id);
            Add(credit,row.Int("KillCredit1"),id);
            Add(credit,row.Int("KillCredit2"),id);
            int faction=row.Int("faction");
            species[id]=new(row.Int("minlevel"),row.Int("maxlevel"),groups.GetValueOrDefault(faction),
                row.Int("rank") is 1 or 2 or 3);
        }
        return species;
    }
    private static void LinkItems(string type,Dictionary<int,HashSet<int>> drops,Dictionary<int,HashSet<int>> loot,int sign)
    {
        foreach(var r in Rows(type+"_questitem")) Add(drops,r.Int("ItemId"),r.Int(type+"Entry")*sign);
        foreach(var r in Rows(type+"_loot_template"))
        {
            if(r.Int("Reference")!=0 || r.Int("QuestRequired")!=1 || !loot.TryGetValue(r.Int("Entry"),out var ids)) continue;
            foreach(int source in ids) Add(drops,r.Int("Item"),source);
        }
    }
    private static void Locations(string type,int sign,Dictionary<int,List<Spawn>> maps,Dictionary<int,Species> species)
    {
        var events=Rows("game_event_"+type).Where(r=>r.Int("eventEntry")>0).Select(r=>r.Int("guid")).ToHashSet();
        var pool=Rows("pool_"+type).Select(r=>r.Int("guid")).ToHashSet();
        foreach(var row in Rows(type))
        {
            int guid=row.Int("guid");
            if(!row.Standard || events.Contains(guid)) continue;
            int map=row.Int("map");
            Point p=row.Position();
            if(!float.IsFinite(p.X+p.Y+p.Z)) continue;
            bool variant=sign>0 && (row.Int("id2")>0 || row.Int("id3")>0);
            if(!maps.TryGetValue(map,out var list)) maps[map]=list=[];
            for(int k=1;k<=(variant?3:1);k++)
            {
                int entry=sign*(sign>0?row.Int("id"+k):row.Int("id"));
                if(entry==0 || !species.TryGetValue(entry,out var kind)) continue;
                list.Add(new(entry,p,kind.Low,kind.High,kind.Enemies,kind.Elite,variant || pool.Contains(guid),row.Int("spawntimesecs")));
            }
        }
    }
    private sealed record Species(int Low,int High,int Enemies,bool Elite);

    private static (Dictionary<int,int> Food,List<BagModel> Bags) Supplies()
    {
        var sold=Rows("npc_vendor").Where(v=>v.Int("ExtendedCost")==0 && v.Int("maxcount")==0)
            .ToLookup(v=>v.Int("item"),v=>v.Int("entry"));
        var food=new Dictionary<int,int>();
        var bags=new List<BagModel>();
        foreach(var row in Rows("item_template"))
        {
            int id=row.Int("entry");
            if(row.Int("class")==0 && row.Int("subclass")==5 && row.Int("spellid_1")>0)
                food[id]=row.Int("spellid_1");
            if(row.Int("class")==1 && row.Int("subclass")==0 && row.Int("ContainerSlots")>=6 &&
               row.Int("InventoryType")==18 && row.Int("BagFamily")==0 && row.Int("RequiredLevel")<=1 &&
               row.Int("bonding")==0 && row.Int("BuyPrice")>0 && row.Int("BuyCount")==1 && sold.Contains(id))
                bags.Add(new(id,row.Int("ContainerSlots"),row.Int("BuyPrice"),sold[id].Distinct().Order().ToArray()));
        }
        if(bags.Count==0) throw new InvalidDataException("No general bags with a gold price in the world database");
        return (food,bags);
    }

    // Resolve once per offline batch, without replacing the live starter profile.
    private static readonly Lazy<List<BagModel>> TrialBags=new(()=>Supplies().Bags);
    public static BagModel MarketOffer(int vendor)=>TrialBags.Value
        .Where(b=>b.Capacity>=8 && b.Vendors.Contains(vendor))
        .OrderBy(b=>b.Price).ThenByDescending(b=>b.Capacity).ThenBy(b=>b.Item).FirstOrDefault()
        ??throw new InvalidDataException($"No eligible general bag for merchant {vendor}");

    // This catalogue is independent of the single starter purchase profile.
    // Ordinary dropped bags may have no vendor or gold price.
    public static void BagIndex()
    {
        var packs=Rows("item_template").Where(r=>r.Int("class")==1 && r.Int("subclass")==0 &&
            r.Int("InventoryType")==18 && r.Int("BagFamily")==0 && r.Int("ContainerSlots") is >=4 and <=36 &&
            r.Int("RequiredLevel")<=1 && r.Int("RequiredSkill")==0 && r.Int("bonding") is 0 or 1 &&
            r.Int("startquest")==0 && r.Int("AllowableClass")==-1 && r.Int("AllowableRace")==-1)
            .ToDictionary(r=>r.Int("entry"),r=>r.Int("ContainerSlots"));
        if(packs.Count==0) throw new InvalidDataException("No standard bags");
        Write(Path.Combine(AreaIndex.Folder,"normal-bags.json"),packs);
    }

    public static void Build()
    {
        Directory.CreateDirectory(AreaIndex.Folder);
        var sources=Tables.Select(t=>new FileInfo(Source(t))).Append(new FileInfo(typeof(WorldCompiler).Assembly.Location));
        var threats=new FileInfo(Path.Combine(AreaIndex.Folder,"local-threats.json"));
        if(threats.Exists) sources=sources.Append(threats);
        string signature=string.Join("\n",sources.Select(f=>$"{f.Name} {f.Length} {f.LastWriteTimeUtc.Ticks}"));
        string stamp=Path.Combine(AreaIndex.Folder,"sources.txt");
        if(File.Exists(stamp) && File.ReadAllText(stamp)==signature && File.Exists(AreaIndex.Objectives) && File.Exists(TrialFile)
            && File.Exists(Path.Combine(AreaIndex.Folder,Assistance.FileName))
            && File.Exists(Path.Combine(AreaIndex.Folder,Assistance.MeleeFile))
            && File.Exists(Path.Combine(AreaIndex.Folder,Assistance.CombatFile))
            && File.Exists(Path.Combine(AreaIndex.Folder,"normal-bags.json")))
        {Console.WriteLine("World index is current.");return;}
        BuildAssistance();
        BuildCombatIndex();
        Dictionary<int,HashSet<int>> drops=[],credit=[],loot=[],chests=[];
        var species=SpeciesIndex(loot,credit);
        Write(Path.Combine(AreaIndex.Folder,"factions.json"),species.ToDictionary(pair=>pair.Key,pair=>pair.Value.Enemies));
        var fires=new List<int>();
        var caches=new List<int>();
        // Generic world loot only. A chest type alone also matches quest props, ore and locked caches.
        string[] names=["Food Crate","Water Barrel","Barrel of Milk","Barrel of Melon Juice","Barrel of Sweet Nectar",
            "Battered Chest","Tattered Chest","Solid Chest","Large Solid Chest","Large Battered Chest","Large Darkwood Chest",
            "Solid Fel Iron Chest","Solid Adamantite Chest","Adamantite Bound Chest","Felsteel Chest","Heavy Fel Iron Chest","Fel Iron Chest"];
        foreach(var r in Rows("gameobject_template"))
        {
            int id=-r.Int("entry");
            if(r.Int("type")==8 && r.Int("Data0")==4) fires.Add(-id);
            if(r.Int("type")==3)
            {
                Add(chests,r.Int("Data1"),id);
                if(r.Int("Data0") is 0 or 57 && r.Int("Data1")>0 && r.Int("Data6")==0 && r.Int("Data7")==0 &&
                    names.Contains(r.Get("name").Trim('\''))) caches.Add(-id);
            }
            species[id]=new(0,0,0,false);
        }
        var (food,bags)=Supplies();
        BagIndex();
        Write(Path.Combine(AreaIndex.Folder,"starter-bag.json"),bags.OrderBy(b=>b.Price).ThenByDescending(b=>b.Capacity).First());
        Write(Path.Combine(AreaIndex.Folder,"fires.json"),fires);
        Write(Path.Combine(AreaIndex.Folder,"caches.json"),caches);
        Write(Path.Combine(AreaIndex.Folder,"food.json"),food);
        LinkItems("creature",drops,loot,1);
        LinkItems("gameobject",drops,chests,-1);
        var goals=Objectives(drops,credit);
        Dictionary<int,List<Spawn>> maps=[];
        Locations("creature",1,maps,species);
        Locations("gameobject",-1,maps,species);
        foreach(var pair in maps) Write(AreaIndex.PathFor(pair.Key),pair.Value);
        Write(AreaIndex.Objectives,goals);
        Write(Path.Combine(AreaIndex.Folder,"maps.json"),maps.ToDictionary(m=>m.Key,m=>m.Value.Count));
        BuildTrialTables(caches);
        File.WriteAllText(stamp,signature);
        Console.WriteLine($"maps={maps.Count} spawns={maps.Values.Sum(m=>m.Count)} quests={goals.Select(g=>g.Quest).Distinct().Count()} objectives={goals.Length}");
    }
}
