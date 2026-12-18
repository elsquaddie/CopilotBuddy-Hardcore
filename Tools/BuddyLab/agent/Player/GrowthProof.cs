// Dispatch is checked separately. A purchase, a learned spell and an aura
// each require a different observable change.
internal static class GrowthProof
{
    // A pending purchase can block another service, never defence or Stop.
    public static ActionPlan? Guard(Snapshot s,ActionPlan proposed,bool pending,string? error)
    {
        if(proposed.Op==Op.Stop || s.Dead || s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead))
            return proposed;
        if(error!=null) return new(Op.Stop,error);
        if(pending && proposed.Op!=Op.Wait) return new(Op.Wait,"дожидаюсь подтверждения услуги");
        return null;
    }

    public static bool PendingLocal(Snapshot s)=>s.Journal==null || s.Completed==null || s.Work==null ||
        s.Sources==null || s.Sources.Any(x=>x.Available || x.TurnIn || !x.Unavailable) ||
        s.View?.Pins is {Length:>0} || s.Resources==null || s.Resources.Any(x=>x.Cache) ||
        s.Camp?.Kitchen is {Open:true} || s.Camp?.Recipes?.Any(r=>r.Owned && !r.Known)==true;

    public static bool Effect(Snapshot before,Snapshot after,ActionPlan a,int[] spells)
    {
        if(before.Camp is not { } old || after.Camp is not { } now || before.Map!=after.Map ||
            after.Seq<=before.Seq || after.Time<=before.Time || after.Dead) return false;
        int cost=old.Coins-now.Coins;
        var k=now.Kitchen;
        return a.Op switch
        {
            Op.Learn when a.Training is { } lesson=>old.Lessons.Contains(lesson) &&
                cost==lesson.Price && !now.Lessons.Any(l=>l.Token==lesson.Token) &&
                (lesson.Trade==0?spells.Contains(lesson.Token):
                 old.Skills?.Contains(lesson.Trade)==false && now.Skills?.Contains(lesson.Trade)==true),
            Op.StockWater when a.Pack is { } pack=>cost==pack.Price && before.Bag?.Water>=0 &&
                after.Bag?.Water==before.Bag.Water+pack.Quantity && after.Bag.Water<=WaterPack.Target,
            Op.InspectBook=>now.Recipes?.Any(b=>b.Item==a.Item && b.Checked)==true,
            Op.BuyRecipe when a.Book is {Owned:false,Known:false} book=>cost==book.Price &&
                now.Recipes?.Any(b=>b.Item==book.Item && b.Spell==book.Spell && b.Owned)==true,
            Op.StudyRecipe when a.Book is {Owned:true,Known:false} used=>cost==0 &&
                now.Recipes?.Any(b=>b.Item==used.Item && b.Spell==used.Spell && b.Known && !b.Owned)==true,
            Op.Cook=>k?.Dishes.FirstOrDefault(d=>d.Item==a.Item)?.Owned==
                old.Kitchen?.Dishes.FirstOrDefault(d=>d.Item==a.Item)?.Owned+1 &&
                k?.Dishes.Any(d=>d.Item==a.Item)==true,
            Op.EatBuff=>old.Kitchen is {Fed:false,Count:>1} meal && meal.Food==a.Item &&
                k is {Fed:true,Count:>0} && k.Food==a.Item && k.Count==meal.Count-1,
            _=>false
        };
    }
}
