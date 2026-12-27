// Offline planning facts only. No menu indices, live tokens or executable commands.
internal enum TradeOrigin { Vendor,Node,Creature,Item,Skinning,Fishing,Milling,Prospecting }

// Min/Max describe one successful loot row (or a sold bundle). Chance is a
// fraction, null for a competition group, unresolved odds or a catalog sale.
internal sealed record TradeSource(TradeOrigin Kind,int Entry,int Item,int Min,int Max,int Price=0,
    double? Chance=null,int? Skill=null,int? Required=null,int? Input=null);

internal sealed record TradeLesson(int Skill,int Teacher,int Spell,int Level,int Rank,int Price,
    int[] Requires,int? Tier,int? Learned)
{
    // SpellMgr::LoadSpellLearnSkills derives this from a normal skill step.
    // The actual cap after payment still has to be observed.
    internal int? Cap=>Tier*75;
    internal bool Ready(int level,int skill,int[] book)=>level>=Level && skill>=Rank && (Tier==1?skill==0:skill>0) &&
        Requires.All(book.Contains) && !book.Contains(Learned??Spell);
}

internal sealed record TradeBook(int Skill,int Item,int Spell,int Rank,int Level);
internal readonly record struct TradeAmount(int Item,int Quantity);
internal sealed record TradeBatch(int Item,int Batches,int Produced,TradeAmount[] Inputs);
internal sealed record TradeBreakdown(IReadOnlyList<TradeBatch> Steps,TradeAmount[] Materials);

internal sealed record TradeRecipe(int Skill,int Spell,int Rank,int Item,int Yield,TradeAmount[] Inputs,
    int UseSpell,bool Bonus,string Source,bool Fire=false)
{
    internal bool Valid=>Skill>0 && Spell>0 && Rank>=0 && Item>0 && Yield>0 && !string.IsNullOrWhiteSpace(Source) &&
        Inputs is {Length:>0 and <=8} && Inputs.All(m=>m.Item>0 && m.Quantity>0) &&
        Inputs.DistinctBy(m=>m.Item).Count()==Inputs.Length;

    internal TradeBatch Batch(int desired)
    {
        if(!Valid || desired<1) throw new ArgumentOutOfRangeException(nameof(desired));
        int count=1+(desired-1)/Yield;
        return new(Item,count,checked(count*Yield),
            Inputs.Select(m=>new TradeAmount(m.Item,checked(m.Quantity*count))).ToArray());
    }
}

internal sealed class TradeGraph
{
    internal const int Schema=1;
    private const int MaxDepth=6;
    private static readonly Lazy<TradeGraph> catalog=new(WorldCompiler.TradeIndex);
    internal static TradeGraph Offline=>catalog.Value;
    internal string Fingerprint {get;}
    internal IReadOnlyCollection<int> Skills=>lessons.Keys;
    internal IReadOnlyList<TradeRecipe> Formulas {get;}
    private readonly Dictionary<int,TradeLesson[]> lessons;
    private readonly Dictionary<int,TradeBook[]> books;
    private readonly HashSet<int> fires;
    private readonly TradeLoot loot;

    internal TradeGraph(string fingerprint,TradeLesson[] courses,TradeBook[] patterns,
        TradeRecipe[] recipes,HashSet<int> stations,TradeLoot sources)
    {
        Fingerprint=fingerprint;
        lessons=courses.GroupBy(x=>x.Skill).ToDictionary(x=>x.Key,x=>x.ToArray());
        books=patterns.GroupBy(x=>x.Skill).ToDictionary(x=>x.Key,x=>x.ToArray());
        Formulas=recipes;
        fires=stations;
        loot=sources;
    }

    internal IReadOnlyList<TradeLesson> Lessons(int skill)=>lessons.GetValueOrDefault(skill)??[];
    internal IReadOnlyList<TradeBook> Books(int skill)=>books.GetValueOrDefault(skill)??[];
    internal IReadOnlyList<TradeRecipe> Recipes(int item)=>Formulas.Where(r=>r.Item==item).ToArray();
    internal IReadOnlyList<TradeSource> Sources(int item)=>loot.For(item);
    internal bool Fire(int entry)=>fires.Contains(entry);

    // The caller selects at most one formula per product. Unselected leaves
    // are demand, never assumed stock. Aggregate shared demand before rounding.
    internal static TradeBreakdown? Expand(TradeAmount goal,IReadOnlyList<TradeRecipe> selected,int depth=MaxDepth)
    {
        if(depth is <1 or >MaxDepth || goal.Item<1 || goal.Quantity<1) return null;
        Dictionary<int,TradeRecipe> recipes=[];
        foreach(var recipe in selected)
            if(!recipe.Valid || !recipes.TryAdd(recipe.Item,recipe)) return null;
        Dictionary<int,int> heights=[];
        List<TradeRecipe> order=[];
        int Height(int item,int remaining)
        {
            if(!recipes.TryGetValue(item,out var recipe)) return 0;
            if(remaining==0) return MaxDepth+1;
            if(heights.TryGetValue(item,out var height)) return height;
            heights[item]=MaxDepth+1; // A back edge cannot fit any legal expansion.
            int result=1+recipe.Inputs.Max(m=>Height(m.Item,remaining-1));
            order.Add(recipe);
            return heights[item]=result;
        }
        if(Height(goal.Item,depth)>depth) return null;
        Dictionary<int,int> need=new() {[goal.Item]=goal.Quantity};
        List<TradeBatch> steps=[];
        foreach(var recipe in Enumerable.Reverse(order))
        {
            need.Remove(recipe.Item,out int wanted);
            var batch=recipe.Batch(wanted);
            steps.Add(batch);
            foreach(var input in batch.Inputs)
                need[input.Item]=checked(need.GetValueOrDefault(input.Item)+input.Quantity);
        }
        steps.Reverse();
        return new(steps,need.Select(x=>new TradeAmount(x.Key,x.Value)).ToArray());
    }
}
