// Copper is collected immediately. UnitPrice is only a quote until the
// player actually sells Count items at a vendor.
internal readonly record struct CampaignDrop(int Copper,int Item,int Count,int UnitPrice,int StackSize)
{
    public static CampaignDrop None=>default;
}

// Conservative solo model. Keep at most the first saleable stack per corpse.
// Model ordinary direct loot and a single reference hop (starter beast tables).
internal sealed class CampaignLoot
{
    internal sealed record Source(int Min,int Max,int Loot);
    internal sealed record Line(int Group,float Chance,int Min,int Max,CampaignDrop Item,Pool[]? Reference)
    {
        public bool Useful=>Item.Item>0 || Reference!=null;

        public CampaignDrop Draw(Random random)
        {
            if(Reference!=null)
            {
                for(int i=0;i<Max;i++)
                {
                    var drop=First(Reference,random);
                    if(drop.Item>0) return drop;
                }
                return CampaignDrop.None;
            }
            return Item.Item>0?Item with {Count=random.Next(Min,Max+1)}:CampaignDrop.None;
        }
    }

    // AzerothCore LootGroup::Roll. A non-saleable choice still occupies its
    // original interval. Only zero-chance grouped rows share the remainder.
    internal sealed class Pool(Line[] rows)
    {
        private readonly Line[] equal=rows.Where(l=>l.Chance==0 && l.Group!=0).ToArray();
        public CampaignDrop Roll(Random random)
        {
            double roll=random.NextDouble()*100;
            foreach(var line in rows)
                if((roll-=line.Chance)<0) return line.Draw(random);
            return equal.Length==0?CampaignDrop.None:equal[random.Next(equal.Length)].Draw(random);
        }
    }

    private static CampaignDrop First(Pool[] pools,Random random)
    {
        foreach(var pool in pools)
        {
            var drop=pool.Roll(random);
            if(drop.Item>0) return drop;
        }
        return CampaignDrop.None;
    }

    private readonly Dictionary<int,Source> sources;
    private readonly Dictionary<int,Pool[]> tables;
    internal CampaignLoot(Dictionary<int,Source> sources,Dictionary<int,Pool[]> tables)
        =>(this.sources,this.tables)=(sources,tables);

    public static CampaignLoot Load(IEnumerable<int> entries)=>WorldCompiler.CampaignDrops(entries.ToHashSet());

    public CampaignDrop Roll(int entry,Random random)
    {
        if(!sources.TryGetValue(entry,out var source)) return CampaignDrop.None;
        // Loot::generateMoneyLoot at rate 1, including its large-range quantization.
        int shift=source.Max-source.Min>=32700?8:0;
        int copper=source.Max<=source.Min?source.Max:random.Next(source.Min>>shift,(source.Max>>shift)+1)<<shift;
        var drop=tables.TryGetValue(source.Loot,out var pools)?First(pools,random):CampaignDrop.None;
        return drop with {Copper=copper};
    }
}

internal static partial class WorldCompiler
{
    private static Dictionary<int,CampaignDrop> VendorTrash()
    {
        var items=Rows("item_template").Where(r=>r.Int("Quality")==0 && r.Int("class")==15 &&
            r.Int("InventoryType")==0 && r.Int("bonding")==0 && r.Int("startquest")==0 &&
            r.Get("Flags")=="0" && r.Get("FlagsExtra")=="0" && r.Int("SellPrice")>0 && r.Int("stackable")>0)
            .ToDictionary(r=>r.Int("entry"),r=>new CampaignDrop(0,r.Int("entry"),0,r.Int("SellPrice"),r.Int("stackable")));
        // Some gray drops are needed for quests despite QuestRequired=0.
        foreach(var row in Rows("quest_template"))
            for(int i=1;i<=6;i++) items.Remove(row.Int("RequiredItemId"+i));
        return items;
    }

    internal static CampaignLoot CampaignDrops(HashSet<int> entries)
    {
        var mobs=Rows("creature_template").Where(r=>entries.Contains(r.Int("entry")))
            .ToDictionary(r=>r.Int("entry"),r=>new CampaignLoot.Source(r.Int("mingold"),r.Int("maxgold"),r.Int("lootid")));
        var ids=mobs.Values.Select(m=>m.Loot).Where(id=>id>0).ToHashSet();
        if(ids.Count==0) return new(mobs,[]);
        var items=VendorTrash();
        var refs=Pools(Rows("reference_loot_template"),items,[]);
        return new(mobs,Pools(Rows("creature_loot_template").Where(r=>ids.Contains(r.Int("Entry"))),items,refs));
    }

    private static Dictionary<int,CampaignLoot.Pool[]> Pools(IEnumerable<Row> rows,Dictionary<int,CampaignDrop> items,
        Dictionary<int,CampaignLoot.Pool[]> references)
    {
        Dictionary<int,CampaignLoot.Pool[]> tables=[];
        foreach(var table in rows.Where(r=>(r.Int("LootMode")&1)!=0).GroupBy(r=>r.Int("Entry")))
        {
            List<CampaignLoot.Pool> pools=[];
            List<CampaignLoot.Line> grouped=[];
            foreach(var r in table)
            {
                int reference=r.Int("Reference");
                bool ordinary=r.Int("QuestRequired")==0;
                var line=new CampaignLoot.Line(r.Int("GroupId"),r.Float("Chance"),r.Int("MinCount"),r.Int("MaxCount"),
                    ordinary && reference==0?items.GetValueOrDefault(r.Int("Item")):default,
                    ordinary && reference!=0?references.GetValueOrDefault(Math.Abs(reference)):null);
                if(line.Group!=0) grouped.Add(line);
                else if(line.Useful && line.Chance>0) pools.Add(new([line]));
            }
            foreach(var group in grouped.GroupBy(l=>l.Group).OrderBy(g=>g.Key))
                if(group.Any(l=>l.Useful)) pools.Add(new(group.ToArray()));
            if(pools.Count>0) tables.Add(table.Key,pools.ToArray());
        }
        return tables;
    }
}
