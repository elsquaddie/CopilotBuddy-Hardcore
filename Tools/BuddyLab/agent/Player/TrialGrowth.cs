using System.Text.Json;

// D4 is scoped to one local visit. Camp, Kitchen, Readiness and Travel remain
// the owners of dialogue, cooking, meals and movement respectively.
internal sealed class TrialGrowth
{
    private readonly VillageWorld world;
    private readonly VillageProfile profile;
    private readonly GrowthCase start;
    private readonly Pathfinder physics;
    private readonly List<object> effects=[];
    private readonly Dictionary<Op,int> counts=[];
    private readonly HashSet<int> seen=[];
    private readonly StudyPlan initial;
    private StudyPlan review;
    private Lesson[]? previousMenu;
    private (Snapshot before,ActionPlan action)? pending;
    private HomeDecision? choice;
    private string? error;
    private bool issued;
    private int coins,water,food;
    private bool fed,known;

    public TrialGrowth(TrialSpec spec,VillageWorld world,Pathfinder physics)
    {
        this.world=world;
        this.physics=physics;
        profile=spec.Village!;
        start=profile.Cases.Single(c=>c.Level==spec.Level);
        initial=review=StudyPlan.Review(spec.Level,start.Coins,world.Spells,[],profile.Primary,start.Talents,[]);
    }

    public Snapshot Prepare(Snapshot s)
    {
        var town=s.Camp!;
        if(pending!=null) Verify(s);
        bool trainer=s.Ui.Pane==Pane.Trainer;
        if(s.Last is {Issued:true,Command.Op:Op.VisitTrainer or Op.VisitVendor} visit &&
            town.Shops.FirstOrDefault(x=>x.Id==visit.Command.Id) is { } shop) seen.Add(shop.Entry);
        if(previousMenu!=town.Lessons || coins!=town.Coins || review.ShouldReview && town.ClassReviewed==s.Level)
        {
            review=StudyPlan.Review(s.Level,town.Coins,world.Spells,town.Skills!,profile.Primary,
                start.Talents,town.Lessons,town.ClassReviewed);
            previousMenu=town.Lessons;
        }
        if(trainer) town=town with {Lessons=review.Next==null?[]:[review.Next]};
        coins=town.Coins;
        water=s.Bag!.Water;
        food=town.Kitchen!.Count;
        fed=town.Kitchen.Fed;
        var recipes=town.Recipes??throw new InvalidDataException("Missing recipe observations");
        known=recipes.Any(r=>r.Known && r.Item==profile.Pattern.Item);
        // Never expose an unaffordable optional purchase to Camp. A missing
        // quote cannot clear the budget or mark a lesson as paid.
        if(s.Ui.Pane==Pane.Merchant)
            town=town with {Water=review.Refill(s,world.Spells,profile.Pattern) is { } pack?[pack]:[],
                Recipes=recipes.Where(b=>b.Owned || b.Known ||
                b.Required<=town.Kitchen.Skill && (long)b.Price+review.Reserve<=coins).ToArray()};
        return s with {Camp=town};
    }

    public ActionPlan Check(Snapshot s,ActionPlan action)
    {
        if(GrowthProof.Guard(s,action,pending!=null,error) is { } guarded) return guarded;
        if(action.Op==Op.Learn && (action.Training==null || action.Training!=review.Next))
            return new(Op.Stop,"урок изменился или нарушает резерв");
        if(action.Op is Op.ConfirmHome or Op.Learn or Op.StockWater or Op.InspectBook or Op.BuyRecipe
            or Op.StudyRecipe or Op.Cook or Op.EatBuff or Op.Hearth)
        {
            pending=(s,action);
            issued=false;
        }
        return action;
    }

    private void Verify(Snapshot after)
    {
        var (before,a)=pending!.Value;
        if(!issued && after.Last is {Issued:false} refused && refused.Seq==before.Seq && refused.Command==a)
        {
            pending=null;
            return;
        }
        if(!issued) issued=EconomyProof.Issued(before,after,a);
        bool ok=issued && a.Op switch
        {
            Op.ConfirmHome=>HomeChoice.Bound(before,after,world.Inn),
            Op.Hearth=>HomeChoice.Arrived(before,after,world.Inn),
            _=>GrowthProof.Effect(before,after,a,world.Spells)
        };
        if(!ok && issued && after.Time-before.Time<(a.Op is Op.EatBuff or Op.Hearth?17:3)) return;
        effects.Add(new{before.Seq,op=a.Op.ToString(),a.Item,lesson=a.Training?.Token,trade=a.Training?.Trade,
            cost=before.Camp!.Coins-after.Camp!.Coins,delay=after.Time-before.Time,ok});
        if(!ok) error=$"результат услуги {a.Op} не подтверждён";
        else counts[a.Op]=counts.GetValueOrDefault(a.Op)+1;
        pending=null;
    }

    public ActionPlan? Plan(Snapshot s,Travel travel,Camp camp,TrialTour tour)
    {
        if(tour.FinalLeg) return Return(s);
        int entry=tour.NextEntry;
        var town=s.Camp!;
        if(entry<0 && town.Kitchen is { } k && k.Fires.Any(f=>f.Distance(s.Pos)<=8))
        {
            travel.Complete();
            return camp.Cook(s,travel,town);
        }
        var shop=town.Shops.FirstOrDefault(v=>v.Entry==entry && v.Reach);
        if(shop==null) return null;
        travel.Complete();
        if(s.Moving) return new(Op.Halt,"остановка у места обучения или торговли");
        if(shop.Inn && s.Bag!.Bind!=world.Inn.Name)
            return new(Op.VisitInn,"проверить место возвращения",Id:shop.Id);
        if(shop.Trainer && !seen.Contains(entry) &&
            (shop.Trade==0?review.ShouldReview:review.MissingTrades.Contains(shop.Trade)))
        {
            return new(Op.VisitTrainer,"сверить доступные уроки",Id:shop.Id);
        }
        if(shop.Vendor)
        {
            if(town.Recipes!.Any(r=>r.Vendor==entry && (r.Owned || !r.Checked)) &&
                camp.Recipes(s,travel,town,true,s.Pos) is { } study) return study;
            if(!seen.Contains(entry)) return new(Op.VisitVendor,"проверить воду и рецепты",Id:shop.Id);
        }
        return null;
    }

    private ActionPlan? Return(Snapshot s)
    {
        if(choice is {Mode:HomeMode.Walk or HomeMode.Hearth}) return null;
        if(s.Moving) return new(Op.Halt,"завершить местные дела перед возвращением");
        var inn=world.Inn;
        double? walk;
        try {walk=physics.Map(s.Pos,inn.Pos,s.Map).Route(s.Pos,inn.Pos,false).Yards/7;}
        catch(InvalidDataException) {walk=null;}
        bool pendingWork=GrowthProof.PendingLocal(s) || pending!=null || review.ShouldReview ||
            review.MissingTrades.Length!=0 || !known || !fed || water<WaterPack.Target;
        choice=HomeChoice.Choose(s,pendingWork,inn,walk,0);
        return choice.Mode switch
        {
            HomeMode.Walk=>null,
            HomeMode.Hearth=>new(Op.Hearth,"после местных дел камень быстрее",Point:inn.Pos,Item:6948),
            _=>new(Op.Stop,"возвращение отложено · "+choice.Reason)
        };
    }

    public bool Complete=>error==null && pending==null && coins>=review.Reserve && !review.ShouldReview &&
        review.MissingTrades.Length==0 && review.MissingForms.SequenceEqual(review.QuestForms) &&
        review.Talents is not ("invalid" or "unknown") && water==WaterPack.Target && known && fed && food>=1 &&
        counts.GetValueOrDefault(Op.ConfirmHome)==1 && counts.GetValueOrDefault(Op.Cook)>0 &&
        counts.GetValueOrDefault(Op.Hearth)==(start.Hearth?1:0) &&
        choice?.Mode==(start.Hearth?HomeMode.Hearth:HomeMode.Walk);

    public void Finish(string path)=>File.WriteAllText(path,JsonSerializer.Serialize(new{
        initial,review,start,coins,water,food,fed,known,choice,counts,effects,error,complete=Complete}));
}
