using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

internal static partial class WorldCompiler
{
    private const string VillageInput="village-trials.json";
    private static readonly string[] TradeTables=[
        "trainer_spell","creature_default_trainer","spell_ranks","item_template","npc_vendor",
        "creature_template","gameobject_template","creature_loot_template","gameobject_loot_template",
        "skinning_loot_template","item_loot_template","spell_loot_template","fishing_loot_template",
        "milling_loot_template","prospecting_loot_template","reference_loot_template"
    ];

    // Only the explicit offline composition root invokes this loader. No SQL
    // parsing, hashing or global NPC searches are done in the control loop.
    internal static TradeGraph TradeIndex()
    {
        var villagePath=Path.Combine(Paths.Root,"scenarios",VillageInput);
        var foodPath=Path.Combine(AreaIndex.Folder,"food.json");
        var firePath=Path.Combine(AreaIndex.Folder,"fires.json");
        var village=ReadTrade<VillageProfile>(villagePath);
        var food=ReadTrade<Dictionary<int,int>>(foodPath);
        var fires=ReadTrade<HashSet<int>>(firePath);
        var courses=TradeCourses();
        var skills=courses.Select(x=>x.Skill).ToHashSet();
        var items=Rows("item_template").Select(TradeItem.From).ToDictionary(x=>x.Entry);
        var books=items.Values.Where(x=>x.Taught>0 && skills.Contains(x.Skill))
            .Select(x=>new TradeBook(x.Skill,x.Entry,x.Taught,x.Required,x.Level)).ToArray();
        var recipes=TradeRecipes(village,courses,books,items,food);
        var loot=new TradeLoot(TradeEdges(items),TradeVendors(items));
        foreach(var node in TradeGraphProfile.Nodes)
            if(!loot.For(node.Item).Any(s=>s.Kind==TradeOrigin.Node && s.Entry==node.Entry && s.Skill==node.Skill))
                throw new InvalidDataException("Unverified trade node "+node.Entry);
        var id=TradeFingerprint([..TradeTables.Select(Source),villagePath,foodPath,firePath],recipes);
        return new(id,courses,books,recipes,fires,loot);
    }

    private static T ReadTrade<T>(string path) where T:class=>
        JsonSerializer.Deserialize<T>(File.ReadAllBytes(path))??throw new InvalidDataException(Path.GetFileName(path));

    private static string TradeFingerprint(string[] paths,TradeRecipe[] recipes)
    {
        var manifest=paths.Select(path=>
        {
            using var stream=File.OpenRead(path);
            return new {Name=Path.GetFileName(path),Hash=Convert.ToHexString(SHA256.HashData(stream))};
        }).ToArray();
        var inputs=new {TradeGraph.Schema,manifest,TradeGraphProfile.Nodes,recipes};
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(inputs)));
    }

    private sealed record TradeItem(int Entry,int Price,int Count,int Level,int Skill,int Required,int Use,int Taught)
    {
        internal static TradeItem From(Row r)=>new(r.Int("entry"),r.Int("BuyPrice"),r.Int("BuyCount"),
            r.Int("RequiredLevel"),r.Int("RequiredSkill"),r.Int("RequiredSkillRank"),r.Int("spellid_1"),
            r.Int("class")==9 && r.Int("spelltrigger_2")==6 && r.Int("spellid_1")>0?r.Int("spellid_2"):0);
    }

    private static IEnumerable<TradeSource> TradeVendors(Dictionary<int,TradeItem> items)
    {
        foreach(var r in Rows("npc_vendor"))
        {
            if(r.Int("ExtendedCost")!=0 || r.Int("maxcount")!=0 || !items.TryGetValue(r.Int("item"),out var item) ||
                item.Price<=0 || item.Count<=0) continue;
            yield return new(TradeOrigin.Vendor,r.Int("entry"),item.Entry,item.Count,item.Count,item.Price);
        }
    }

    private static TradeLesson[] TradeCourses()
    {
        // Only the simulation catalog identifies the apprentice teaching
        // spell. A live menu token is never accepted as a spell here.
        var starts=StudyCatalog.Offers(32,[],[]).Where(l=>l.Trade>0).ToDictionary(l=>l.Token,l=>l.Trade);
        var skills=starts.Values.ToHashSet();
        var teachers=Rows("creature_default_trainer").ToLookup(r=>r.Int("TrainerId"),r=>r.Int("CreatureId"));
        var rows=Rows("trainer_spell").Where(r=>skills.Contains(r.Int("ReqSkillLine")) ||
            starts.ContainsKey(r.Int("SpellId"))).ToArray();
        var ranks=Rows("spell_ranks").ToDictionary(r=>r.Int("spell_id"),
            r=>(First:r.Int("first_spell_id"),Tier:r.Int("rank")));
        var next=ranks.ToDictionary(x=>x.Value,x=>x.Key);
        // Other chains (for example riding) can also be recipe prerequisites.
        // Infer the profession chain only from unambiguous first-rank evidence.
        var roots=rows.Where(r=>ranks.GetValueOrDefault(r.Int("ReqAbility1")).Tier==1)
            .GroupBy(r=>r.Int("ReqSkillLine")).ToDictionary(g=>g.Key,g=>g.Select(r=>r.Int("ReqAbility1")).Distinct().Single());
        List<TradeLesson> result=[];
        foreach(var r in rows)
        {
            int spell=r.Int("SpellId"),skill=starts.GetValueOrDefault(spell,r.Int("ReqSkillLine"));
            int[] requires=[r.Int("ReqAbility1"),r.Int("ReqAbility2"),r.Int("ReqAbility3")];
            var prior=ranks.GetValueOrDefault(requires[0]);
            int? tier=starts.ContainsKey(spell)?1:prior.First==roots[skill]?prior.Tier+1:null;
            int? learned=tier is int step?next[(roots[skill],step)]:null;
            foreach(int teacher in teachers[r.Int("TrainerId")])
                result.Add(new(skill,teacher,spell,r.Int("ReqLevel"),r.Int("ReqSkillRank"),r.Int("MoneyCost"),
                    requires.Where(id=>id>0).ToArray(),tier,learned));
        }
        return result.ToArray();
    }

    private static TradeRecipe[] TradeRecipes(VillageProfile village,TradeLesson[] courses,TradeBook[] books,
        Dictionary<int,TradeItem> items,Dictionary<int,int> foods)
    {
        var taught=village.Dishes.Single(d=>d.Item==village.TaughtDish);
        var pattern=village.Pattern;
        var fish=new TradeGraphProfile.DishSpec(taught.Item,pattern.Spell,pattern.Skill,1,
            taught.Materials.Select(id=>new TradeAmount(id,1)).ToArray(),taught.Bonus,
            "village-trials.json Pattern + TaughtDish, unit batch model");
        var binding=books.Single(b=>b.Item==pattern.Item);
        if(binding.Spell!=pattern.Spell || binding.Skill!=pattern.Skill || binding.Rank!=pattern.Required)
            throw new InvalidDataException("Unverified village recipe");
        return TradeGraphProfile.Dishes.Append(fish).Select(d=>
        {
            var ranks=courses.Where(l=>l.Skill==d.Skill && l.Spell==d.Spell).Select(l=>l.Rank)
                .Concat(books.Where(b=>b.Skill==d.Skill && b.Spell==d.Spell).Select(b=>b.Rank)).Distinct();
            var recipe=new TradeRecipe(d.Skill,d.Spell,ranks.Single(),d.Item,d.Yield,d.Inputs,foods[d.Item],d.Bonus,d.Evidence,true);
            if(!recipe.Valid || items[d.Item].Use!=recipe.UseSpell || d.Inputs.Any(m=>!items.ContainsKey(m.Item)))
                throw new InvalidDataException("Unverified ingredients or food spell "+d.Item);
            return recipe;
        }).ToArray();
    }

    private sealed record TradeOwner(TradeOrigin? Kind,int Entry,int? Skill=null,int? Required=null,int? Input=null);

    private static IEnumerable<TradeLoot.Edge> TradeEdges(Dictionary<int,TradeItem> items)
    {
        var mobs=Rows("creature_template").Select(r=>(Entry:r.Int("entry"),Loot:r.Int("lootid"),
            Skin:r.Int("skinloot"),Flags:r.Int("type_flags"))).ToArray();
        var corpses=mobs.Where(m=>m.Loot>0).ToLookup(m=>m.Loot,m=>new TradeOwner(TradeOrigin.Creature,m.Entry));
        var skins=mobs.Where(m=>m.Skin>0).ToLookup(m=>m.Skin,m=>
            new TradeOwner(TradeOrigin.Skinning,m.Entry,TradeGraphProfile.CorpseSkill(m.Flags)));
        var nodes=Rows("gameobject_template").Where(r=>r.Int("type")==3 && r.Int("Data1")>0)
            .ToLookup(r=>r.Int("Data1"),r=>
            {
                int entry=r.Int("entry");
                var hint=TradeGraphProfile.Nodes.SingleOrDefault(n=>n.Entry==entry && n.Lock==r.Int("Data0"));
                return new TradeOwner(TradeOrigin.Node,entry,hint?.Skill,hint?.Required);
            });
        var usable=items.Values.Where(i=>i.Use>0).ToLookup(i=>i.Use,i=>new TradeOwner(TradeOrigin.Item,i.Entry,Input:1));
        IEnumerable<TradeOwner> Process(TradeOrigin kind,int entry)=>items.TryGetValue(entry,out var item)?
            [new(kind,entry,item.Skill,item.Required,5)]:[];
        return TradeDrops("creature",id=>corpses[id])
            .Concat(TradeDrops("skinning",id=>skins[id]))
            .Concat(TradeDrops("gameobject",id=>nodes[id]))
            .Concat(TradeDrops("item",id=>[new(TradeOrigin.Item,id,Input:1)]))
            .Concat(TradeDrops("spell",id=>usable[id]))
            .Concat(TradeDrops("fishing",id=>[new(TradeOrigin.Fishing,id,TradeGraphProfile.Fishing)]))
            .Concat(TradeDrops("milling",id=>Process(TradeOrigin.Milling,id)))
            .Concat(TradeDrops("prospecting",id=>Process(TradeOrigin.Prospecting,id)))
            .Concat(TradeDrops("reference",id=>[new(null,id)]));
    }

    private static IEnumerable<TradeLoot.Edge> TradeDrops(string table,Func<int,IEnumerable<TradeOwner>> owners)
    {
        foreach(var r in Rows(table+"_loot_template"))
        {
            if(r.Int("QuestRequired")!=0 || r.Int("LootMode")!=1) continue;
            int min=r.Int("MinCount"),max=r.Int("MaxCount"),group=r.Int("GroupId");
            double chance=double.Parse(r.Get("Chance"),CultureInfo.InvariantCulture);
            if(min<1 || max<min || chance is <0 or >100 || group==0 && chance==0) continue;
            foreach(var source in owners(r.Int("Entry")))
                yield return new(source.Kind,source.Entry,r.Int("Item"),r.Int("Reference"),min,max,
                    group==0?chance/100:null,source.Skill,source.Required,source.Input);
        }
    }
}
