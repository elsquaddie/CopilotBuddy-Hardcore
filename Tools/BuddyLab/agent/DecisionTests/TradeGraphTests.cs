using System.Diagnostics;

internal static class TradeGraphTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("M07 graph "+reason);
    }

    internal static int Run()
    {
        Pilot.UseLocalIndex();
        var clock=Stopwatch.StartNew();
        var graph=TradeGraph.Offline;
        Console.WriteLine($"M07 graph schema={TradeGraph.Schema} sha256={graph.Fingerprint} loadMs={clock.ElapsedMilliseconds}");
        Lessons(graph);
        Sources(graph);
        Recipes(graph);
        Chances();
        Dependencies();
        Recording(graph);
        DelayedGain("20261221-151614",2731,2679,2672,8);
        DelayedGain("20261220-224818",95200,6888,6889,23);
        Console.WriteLine("skill,teachers,distinctLessons,tiers,books,completeRecipes");
        foreach(int skill in graph.Skills.Order())
        {
            var lessons=graph.Lessons(skill);
            var tiers=lessons.Where(l=>l.Tier!=null).Select(l=>l.Tier).Distinct().Count();
            Console.WriteLine($"{skill},{lessons.DistinctBy(l=>l.Teacher).Count()},{lessons.DistinctBy(l=>l.Spell).Count()},"+
                $"{tiers},{graph.Books(skill).Count},{graph.Formulas.Count(r=>r.Skill==skill)}");
            Check(tiers==6,"incomplete skill tiers "+skill);
        }
        Check(graph.Skills.Count==14 && graph.Fingerprint.Length==64,"incomplete source inventory");
        Console.WriteLine("PASS ranks, direct and indirect sources, bundles, food, skill gain and bounded dependencies");
        return 0;
    }

    private static void Lessons(TradeGraph graph)
    {
        var old=StudyCatalog.Offers(10,[2366,2550],[182,185]);
        Check(!old.Any(l=>l.Token is 2373 or 6499),"legacy catalog unexpectedly authorized a new tier");
        var herb=graph.Lessons(182).Single(l=>l.Teacher==3013 && l.Spell==2373);
        Check(herb is {Rank:50,Price:500,Level:10,Learned:2368,Tier:2,Cap:150,Requires:[2366]} &&
            !herb.Ready(10,49,[2366]) && !herb.Ready(9,50,[2366]) && !herb.Ready(10,50,[]) &&
            herb.Ready(10,50,[2366]) && !herb.Ready(10,50,[2366,2368]),"herbalism gates or learned spell");
        Check(graph.Lessons(185).Single(l=>l.Teacher==3026 && l.Spell==6499) is
            {Rank:50,Price:100,Tier:null,Learned:null},"trainer recipe is not a new tier");
        Check(graph.Lessons(129).Any(l=>l.Teacher==2798 && l.Spell==3280 && l.Learned==3274) &&
            graph.Lessons(356).Any(l=>l.Teacher==3028 && l.Spell==7734 && l.Learned==7731) &&
            graph.Lessons(171).Any(l=>l.Teacher==3009 && l.Spell==2280 && l.Learned==3101),"secondary and user profile");
        Check(graph.Lessons(197).Any(l=>l.Spell==60969 && l.Tier==null),"riding prerequisite confused with tailoring");
        var first=graph.Lessons(182).Single(l=>l.Teacher==3013 && l.Tier==1);
        Check(first.Ready(5,0,[]) && !first.Ready(5,1,[]) && !first.Ready(5,0,[2366]),
            "existing skill treated as a free apprentice slot");
        Check(graph.Lessons(0).Count==0 && graph.Sources(-1).Count==0 && graph.Recipes(0).Count==0,"unknown keys");
        Console.WriteLine("182 at 49/75 blocked, 50/75 level 10 + 2366 -> 3013 lesson=2373 cost=500 learned=2368 tier=2 cap=150");
    }

    private static void Sources(TradeGraph graph)
    {
        bool Herb(int item,int entry)=>graph.Sources(item).Any(s=>s is
            {Kind:TradeOrigin.Node,Min:1,Max:3,Chance:1,Skill:182,Required:1} && s.Entry==entry);
        Check(Herb(765,1617) && Herb(2447,1618),"harvesting sources");
        Check(graph.Sources(2770).Any(s=>s is {Kind:TradeOrigin.Node,Entry:1731,Min:1,Max:4}) &&
            graph.Sources(2318).Any(s=>s is {Kind:TradeOrigin.Skinning,Entry:1388,Max:2}),"mining and skinning");
        Check(graph.Sources(39151).Any(s=>s is {Kind:TradeOrigin.Milling,Entry:765,Min:2,Max:4,Input:5}) &&
            graph.Sources(774).Any(s=>s is {Kind:TradeOrigin.Prospecting,Entry:2770,Input:5,Chance:null}),
            "processing inputs, reference and grouped chance");
        Check(graph.Sources(6291).Any(s=>s is {Kind:TradeOrigin.Fishing,Entry:215,Chance:null}) &&
            graph.Sources(6291).Any(s=>s is {Kind:TradeOrigin.Fishing,Entry:1638}),"fishing via SQL references");
        Check(graph.Sources(5503).Any(s=>s is {Kind:TradeOrigin.Creature,Entry:126,Chance:.01}) &&
            graph.Sources(5503).Any(s=>s is {Kind:TradeOrigin.Item,Entry:5523,Chance:1}) &&
            graph.Sources(5523).Any(s=>s is {Kind:TradeOrigin.Creature,Entry:126,Chance:.33}),"direct and shell sources");
        Check(graph.Sources(159).Any(s=>s is {Kind:TradeOrigin.Vendor,Entry:6746,Price:25,Min:5,Max:5}) &&
            graph.Fire(160426) && !graph.Fire(1617),"village pack or brazier");
        var mixed=new TradeLoot([
            new(null,11,700,0,1,2,1),new(null,12,0,11,1,1,1),new(null,11,0,12,1,1,1),
            new(TradeOrigin.Creature,20,0,12,1,1,.5)],[]);
        Check(mixed.For(700) is [{Entry:20,Item:700,Chance:.5}],"reference cycle hid a valid sibling source");
        Console.WriteLine("1617 -> 765 x1..3, 1618 -> 2447 x1..3, 765 x5 -> 39151 x2..4, 126 -> 5523 -> 5503");
    }

    private static void Recipes(TradeGraph graph)
    {
        var clams=graph.Recipes(5525).Single();
        Check(clams is {Skill:185,Spell:6499,Rank:50,UseSpell:5005,Bonus:true,Yield:1,Fire:true} &&
            clams.Batch(2) is {Batches:2,Produced:2,Inputs:[{Item:5503,Quantity:2},{Item:159,Quantity:2}]},"boiled clams");
        Check(graph.Books(185).Any(b=>b is {Item:6325,Spell:7751,Rank:1}) &&
            graph.Sources(6325).Any(s=>s is {Kind:TradeOrigin.Vendor,Entry:3029,Price:40}) &&
            graph.Recipes(6290).Single() is {Spell:7751,Bonus:false,UseSpell:433,Inputs:[{Item:6291,Quantity:1}]},
            "village pattern, fish and non-bonus meal");
        Console.WriteLine("185 rank 50 spell=6499: 5503 x2 + 159 x2 -> 5525 x2 use=5005 bonus=fixture, 159 x5 list=25");
    }

    private static void Chances()
    {
        var herb=TradeGain.Gather(49,1);
        Check(herb is {Probability:.75,Error:.75} && herb.Predict(49,75,.749) && !herb.Predict(49,75,.75) &&
            !herb.Predict(75,75,0) && !herb.Predict(0,75,0),"gain draw or cap");
        Check(!herb.Predict(51,75,.5) && !herb.Predict(49,75,double.NaN) &&
            !herb.Predict(49,75,-.01),"stale gain forecast or invalid roll");
        Check(TradeGain.Gather(25,1).Probability==1 && TradeGain.Gather(51,1).Probability==.25 &&
            TradeGain.Gather(101,1).Probability==0,"gather cutoffs");
        Check(TradeGain.Craft(65,50,80).Probability==.5 && TradeGain.Craft(66,50,80).Probability==.466 &&
            TradeGain.Craft(80,50,80).Probability==0 && TradeGain.Craft(50,50,80).Probability==1,"craft interpolation");
        Check(TradeGain.Fishing(115).Probability==1 && TradeGain.Fishing(116).Probability==.5 &&
            TradeGain.Fishing(136).Probability==.33,"fishing integer percentages");
        Console.WriteLine($"gain={herb.Probability} absoluteError<={herb.Error} source={herb.Source}");
    }

    private static void Recording(TradeGraph graph)
    {
        var rows=AutoSafetyReplayTests.Read("20261221-124132",39,123,251,364);
        KitchenState Book(int seq)=>rows[seq].Frame.Camp?.Kitchen is {Open:true,Owned:true} k?k:
            throw new InvalidDataException("Missing owned cooking book "+seq);
        var first=Book(39);
        var kodo=graph.Recipes(5474).Single();
        Check(kodo is {Bonus:true,Spell:6414,Skill:185,Rank:35,UseSpell:5004} &&
            graph.Books(185).Any(b=>b is {Item:5484,Spell:6414,Rank:35}) &&
            graph.Sources(5484).Any(s=>s is {Kind:TradeOrigin.Vendor,Entry:3081,Price:240}) &&
            graph.Sources(5467).Any(s=>s is {Kind:TradeOrigin.Creature,Entry:2972}),"alternate food chain");
        foreach(var recipe in new[]{kodo,graph.Recipes(6290).Single()})
        {
            var dish=first.Dishes.Single(d=>d.Item==recipe.Item);
            Check(dish.Bonus==recipe.Bonus && dish.Needs!=null &&
                dish.Needs.Select(m=>new TradeAmount(m.Item,m.Required)).SequenceEqual(recipe.Inputs),
                "ingredient mismatch in f31 "+recipe.Item);
        }
        static bool Change(KitchenState a,KitchenState b,int item,int ingredient,int count)
        {
            Dish Before(KitchenState state)=>state.Dishes.Single(d=>d.Item==item);
            int Stock(KitchenState state)=>Before(state).Needs!.Single(m=>m.Item==ingredient).Owned;
            return Stock(a)-Stock(b)==count && Before(b).Owned-Before(a).Owned==count && b.Skill-a.Skill==count;
        }
        Check(Change(first,Book(123),6888,6889,1) && Change(Book(251),Book(364),2679,2672,2),
            "distinct product, ingredient and skill observations");
        Console.WriteLine("f31 20261221-124132 #39 owned: 5474 <- 5467 x1 bonus, 6290 <- 6291 x1 ordinary");
        Console.WriteLine("f31 #39->123: 6889 -1, 6888 +1, skill +1. #251->364: 2672 -2, 2679 +2, skill +2");
    }

    private static void Dependencies()
    {
        TradeRecipe Part(int item,int yield,params TradeAmount[] inputs)=>
            new(185,item,1,item,yield,inputs,0,false,"synthetic");
        var root=Part(10,2,new TradeAmount(11,1),new TradeAmount(12,1));
        var left=Part(11,1,new TradeAmount(13,1));
        var right=Part(12,1,new TradeAmount(13,2));
        var common=Part(13,4,new TradeAmount(14,3));
        TradeRecipe[] selected=[root,left,right,common];
        var plan=TradeGraph.Expand(new(10,3),selected,3);
        Check(plan is {Materials:[{Item:14,Quantity:6}]} && plan.Steps.Count==4 &&
            plan.Steps[0].Produced==8 && plan.Steps[^1].Produced==4,"shared intermediate rounded twice");
        Check(TradeGraph.Expand(new(10,3),selected,2)==null &&
            TradeGraph.Expand(new(10,1),[..selected,Part(14,1,new TradeAmount(10,1))])==null &&
            TradeGraph.Expand(new(10,1),[root,root])==null &&
            TradeGraph.Expand(new(10,1),[root with {Inputs=[new(11,1),new(11,2)]}])==null &&
            TradeGraph.Expand(new(10,1),[root with {Yield=0}])==null,"depth, cycle, duplicate or malformed selection");
    }

    // A new item can be visible one observation before a new skill value.
    // Neither the catalog chance nor the first unchanged value settles it.
    private static void DelayedGain(string date,int seq,int item,int material,int skill)
    {
        var rows=AutoSafetyReplayTests.Read(date,seq,seq+1,seq+19);
        (int Skill,int Item,int Stock) At(int n)
        {
            if(rows[n].Frame.Camp?.Kitchen is not {Open:true,Owned:true} k)
                throw new InvalidDataException("Missing recorded cooking book "+n);
            var dish=k.Dishes.Single(d=>d.Item==item);
            return (k.Skill,dish.Owned,dish.Needs!.Single(m=>m.Item==material).Owned);
        }
        var old=At(seq);
        var next=At(seq+1);
        Check(old.Skill==skill && next==(skill,old.Item+1,old.Stock-1) &&
            At(seq+19)==(skill+1,next.Item,next.Stock),"delayed skill change "+date);
        Console.WriteLine($"f31 {date} #{seq}->{seq+1}: {item} +1, {material} -1, skill {skill}; #{seq+19} skill {skill+1}");
    }
}
