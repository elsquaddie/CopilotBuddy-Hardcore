// Mandatory services and the journey compete in the existing planner. These
// alternatives have no access to movement, the action sink or the virtual world.
internal enum TradeStep { Harvest, Rank, Reagent, Kitchen }
internal sealed record TradeRequest(TradeStep Step,int Quest,int Skill,int Spell,int Product,int Quantity,
    int Batches,int Limit,int Slots,double Service,double Benefit,TripSite Site,string Confirmation,
    int Reagent=0,int Bundle=0,int Station=0,string Formula="")
{
    internal (TradeStep,int,ulong) Key=>(Step,Spell,Site.Actor);
    internal TripService Job(Snapshot s)=>new(Skill,TripKind.Profession,Site,Limit,Service,Benefit,
        Slots,s.Level,s.Time+40,$"{Step} skill={Skill} spell={Spell} need={Product}x{Quantity} "+
            $"source={Site.Entry} reagent={Reagent}x{Bundle} ceiling={Limit} service={Service:F1} "+
            $"value={Benefit:F1} station={Station} inputs={Formula} proof={Confirmation} resume={Quest}"){NextStopOnly=true};
}
internal sealed record TradeAlternative(int Skill,int Teachers,int Gatherable,int LessonCost,bool Selected);
internal sealed class TradePlanning(TradeGraph graph)
{
    private readonly Dictionary<int,IReadOnlyList<TradeSource>> lookups=[];
    private IReadOnlyList<TradeSource> Sources(int item)
    {
        if(!lookups.TryGetValue(item,out var result)) lookups[item]=result=graph.Sources(item);
        return result;
    }
    internal static StudyPlan? Class(Snapshot s)
    {
        if(s.Level is <1 or >30 ||
            s.Camp is not {Loaded:true,Skills:{} skills,Professions:{DruidTrial:true,Book:{} book} p} c) return null;
        // Rank menus are not part of the class catalog. Supply only actual
        // spell IDs and quotes for a class menu accepted by StudyPlan.
        var menu=c.Lessons.Where(l=>l.Trade==0).ToArray();
        return StudyPlan.Review(s.Level,c.Coins,book,skills,p.Primary??[],null,menu,c.ClassReviewed);
    }

    internal static TradeReserve Budget(Snapshot s,TradeRequest r)
    {
        var study=Class(s);
        if(r.Step is TradeStep.Kitchen or TradeStep.Reagent && s.Camp?.Kitchen is {} k &&
            k.Dishes.Where(d=>d.Item==r.Product).Take(2).ToArray() is [{Needs:{} m}])
            return TradeReserve.Review(s,study,new TradeClaim(r.Spell,r.Batches,m));
        return TradeReserve.Review(s,study);
    }

    // Unselected primary skills are compared, never nominated for execution.
    internal TradeAlternative[] Compare(Snapshot s)
    {
        if(s.Camp is not {Professions:{} f} c) return [];
        return ProfessionFrame.MainSkills.Select(skill=>
        {
            var teachers=c.Shops.Where(n=>n.Trainer && n.Trade==skill && !Passage.Unsafe(s,n.Pos)).ToArray();
            int cost=graph.Lessons(skill).Where(l=>l.Level<=s.Level && l.Tier==1 &&
                teachers.Any(t=>l.Teacher==t.Entry)).Select(l=>l.Price).DefaultIfEmpty(-1).Min();
            return new TradeAlternative(skill,teachers.Length,f.Nodes?.Count(n=>n.Skill==skill &&
                !Passage.Unsafe(s,n.Place))??0,cost,f.Primary?.Contains(skill)==true);
        }).OrderByDescending(x=>x.Gatherable).ThenByDescending(x=>x.Teachers).ThenBy(x=>x.Skill).ToArray();
    }

    private static TripSite Provider(Shop n,string kind)=>new(n.Entry,n.Pos,true,kind){Actor=n.Id};
    internal IEnumerable<TradeRequest> Options(Snapshot s,int q,Action<string> skip)
    {
        if(s.Camp is not {Professions:{Book:{} book} f,Skills:{} known} c || s.Work==null ||
            !s.InventoryTracked || s.ItemCounts==null || q<=0 || s.Status(q)!=Stage.Active) yield break;
        var money=TradeReserve.Review(s,Class(s));
        if(s.Slots<2){skip("slots");yield break;}
        if(!money.CanSpend(0) || money.CriticalWater){skip("reserve");yield break;}
        foreach(var skill in (f.Primary??[]).Where(ProfessionFrame.IsPrimary).Intersect(known).Take(2))
        {
            if(f.Find(skill) is not {Known:true,Value:int value,Cap:int cap} || value<1 || value>cap) continue;
            foreach(var n in (f.Nodes??[]).Where(x=>x.Skill==skill).Take(12))
            {
                if(n.Id==0 || n.Capacity<1 || value>=cap || n.Required<0 || value<n.Required ||
                    !Sources(n.Item).Any(x=>x.Kind==TradeOrigin.Node && x.Entry==n.Entry && x.Skill==skill &&
                        x.Required==n.Required && x.Min>0 && x.Max>=n.Capacity)) continue;
                if(Passage.Unsafe(s,n.Place)){skip("unsafe node");continue;}
                var gain=TradeGain.Gather(value,n.Required);
                if(gain.Probability<=0) continue;
                yield return new(TradeStep.Harvest,q,skill,0,n.Item,1,1,0,1,2.5,12+22*gain.Probability,
                    new(n.Entry,n.Place,true,"node"){Actor=n.Id},"node_material+observe_skill");
            }
            var ranks=graph.Lessons(skill).Where(x=>x.Cap>cap && x.Learned>0 && x.Ready(s.Level,value,book)).ToArray();
            if(ranks.Length>0 && !c.Shops.Any(t=>t.Trainer && t.Trade==skill)) skip("missing teacher");
            foreach(var tutor in c.Shops.Where(t=>t.Trainer && t.Trade==skill && t.Id>0).Take(6))
            {
                var course=ranks.Where(x=>x.Teacher==tutor.Entry).OrderBy(x=>x.Cap).ThenBy(x=>x.Price).FirstOrDefault();
                if(course==null) continue;
                if(!money.CanSpend(course.Price)){skip("training budget");continue;}
                if(Passage.Unsafe(s,tutor.Pos)){skip("unsafe teacher");continue;}
                // Value the next rank only once and account for the entire price.
                yield return new(TradeStep.Rank,q,skill,course.Learned!.Value,0,1,1,course.Price,0,3,
                    Math.Min(120,25+course.Cap!.Value-cap),Provider(tutor,"rank"),"rank_book_cap_paid");
            }
        }
        if(c.Kitchen is not {Fed:false,Open:false} k || f.Stations?.Any(graph.Fire)!=true) yield break;
        foreach(var d in k.Dishes.Where(x=>x.Bonus && x.Owned is >=0 and <2).Take(12))
        foreach(var recipe in graph.Recipes(d.Item).Where(x=>x.Bonus))
        {
            if(f.Find(recipe.Skill) is not {Known:true,Value:int value,Recipes:{} list} ||
                !list.Contains(recipe.Spell) || value!=k.Skill || value<recipe.Rank || !book.Contains(recipe.Spell) ||
                d.Needs is not {Length:>0} needs || !Match(needs,recipe.Inputs) ||
                needs.Any(m=>s.ItemUnits(m.Item)!=m.Owned) || s.ItemUnits(d.Item)!=d.Owned) continue;
            var batch=recipe.Batch(2-d.Owned);
            int station=f.Stations.First(graph.Fire);
            var formula=TradeEvidence.Formula(needs);
            var reserve=TradeReserve.Review(s,Class(s),new TradeClaim(recipe.Spell,batch.Batches,needs));
            if(reserve.Ready(recipe.Spell))
            {
                foreach(var fire in k.Fires.Where(p=>!Passage.Unsafe(s,p)).Take(6))
                    yield return new(TradeStep.Kitchen,q,recipe.Skill,recipe.Spell,d.Item,recipe.Yield,
                        batch.Batches,0,1,13+2*batch.Batches,60,new(station,fire,true,"cooking"),
                        "inputs_and_product+fed_after_portion",Station:station,Formula:formula);
                continue;
            }
            var missing=needs.Where(m=>reserve.Missing(recipe.Spell,m.Item)>0).ToArray();
            if(missing is not [var need] || !FieldKitchenSafety.Staple(need.Item) ||
                !needs.Any(x=>!FieldKitchenSafety.Staple(x.Item))) {skip("materials");continue;}
            var sources=Sources(need.Item).Where(x=>x.Kind==TradeOrigin.Vendor && x.Min==x.Max && x.Price>0 &&
                x.Min>=reserve.Missing(recipe.Spell,need.Item)).ToLookup(x=>x.Entry);
            foreach(var shop in c.Shops.Where(t=>t.Vendor && t.Id>0).Take(8))
            {
                var price=sources[shop.Entry].MinBy(v=>v.Price);
                if(price==null || !money.CanSpend(price.Price) || s.Slots<=2){skip("supply budget or slots");continue;}
                if(Passage.Unsafe(s,shop.Pos) || !k.Fires.Any(x=>!Passage.Unsafe(s,x))) {skip("unsafe kitchen");continue;}
                yield return new(TradeStep.Reagent,q,recipe.Skill,recipe.Spell,d.Item,recipe.Yield,batch.Batches,
                    price.Price,2,3,23,Provider(shop,"reagent"),"reagent_paid",need.Item,price.Min,station,formula);
            }
        }
    }

    private static bool Match(Material[] observed,TradeAmount[] expected)=>observed.Length==expected.Length &&
        expected.All(x=>observed.Count(m=>m.Item==x.Item && m.Required==x.Quantity)==1);

    // Only prune off-route proposals. Actual paths and their alternatives
    // (including no profession stop) are priced by the same M06 search.
    internal static double Detour(Snapshot s,TradeRequest opt)
    {
        double travel=s.Pos.Flat(opt.Site.At);
        var destinations=s.Work!.Where(x=>x.Quest==opt.Quest).SelectMany(w=>w.Sites).Take(16).ToArray();
        return destinations.Length==0?travel/7:Math.Max(0,destinations.Min(p=>
            travel+opt.Site.At.Flat(p)-s.Pos.Flat(p)))/7;
    }
}
