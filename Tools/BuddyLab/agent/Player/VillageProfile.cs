using System.Text.Json;

internal sealed record GrowthCase(int Level,int Coins,int Water,int Talents,bool Hearth,int Last=0);

internal sealed record VillageProfile(int Map,int Zone,int Inn,string Name,int[] Residents,
    Dictionary<int,int> Teachers,int[] Primary,WaterPack[] Packs,Recipe Pattern,int TaughtDish,Dish[] Dishes,GrowthCase[] Cases)
{
    public static TrialSpec[] Load()
    {
        var path=Path.Combine(Paths.Root,"scenarios","village-trials.json");
        var village=JsonSerializer.Deserialize<VillageProfile>(File.ReadAllBytes(path))!;
        return village.Cases.Select(village.Create).ToArray();
    }

    private TrialSpec Create(GrowthCase start)
    {
        int[] route=start.Last>0?[..Residents,start.Last,Inn]:[..Residents,Inn];
        return new($"village-{start.Level}",Map,Zone,start.Level,100,100,[],[],[],1,1,
            Water:start.Water,Tour:new(route),Village:this);
    }
}

// Validate the fixture once before navigation. A catalog entry alone never
// authorizes learning or spending gold at a later observation.
internal static partial class WorldCompiler
{
    public static void ValidateVillage(VillageProfile village)
    {
        var teachers=Rows("creature_default_trainer").Where(r=>village.Teachers.ContainsKey(r.Int("CreatureId")))
            .ToDictionary(r=>r.Int("CreatureId"),r=>r.Int("TrainerId"));
        var courses=Rows("trainer_spell").ToLookup(r=>r.Int("TrainerId"),r=>r.Int("SpellId"));
        var lessons=StudyCatalog.Offers(30,[5176,5185],[]);
        foreach(var (entry,skill) in village.Teachers)
        {
            int teacher=teachers[entry];
            if(!lessons.Any(l=>l.Trade==skill && courses[teacher].Contains(l.Token)))
                throw new InvalidDataException($"Trainer mismatch {entry}/{skill}");
        }
        var pattern=village.Pattern;
        var goods=village.Packs.Select(p=>(vendor:village.Inn,item:p.Item,price:p.Price,count:p.Quantity))
            .Append((pattern.Vendor,pattern.Item,pattern.Price,1)).ToArray();
        var stock=Rows("npc_vendor").Where(r=>r.Int("ExtendedCost")==0 && r.Int("maxcount")==0)
            .Select(r=>(r.Int("entry"),r.Int("item"))).ToHashSet();
        var items=Rows("item_template").Where(r=>goods.Any(x=>x.Item2==r.Int("entry"))).ToDictionary(r=>r.Int("entry"));
        foreach(var (vendor,item,price,count) in goods)
            if(!stock.Contains((vendor,item)) || items[item].Int("BuyPrice")!=price || items[item].Int("BuyCount")!=count)
                throw new InvalidDataException($"Merchant mismatch {vendor}/{item}");
        var book=items[pattern.Item];
        if(book.Int("spellid_2")!=pattern.Spell || book.Int("RequiredSkill")!=pattern.Skill ||
            book.Int("RequiredSkillRank")!=pattern.Required)
            throw new InvalidDataException("Recipe requirements changed");
        var fires=JsonSerializer.Deserialize<int[]>(File.ReadAllBytes(Path.Combine(AreaIndex.Folder,"fires.json")))!;
        if(!village.Residents.Any(i=>fires.Contains(-i))) throw new InvalidDataException("No indexed cooking fire");
    }
}
