internal sealed partial class Camp
{
    // Bag fitting, class lessons, water and every safety action keep priority.
    internal bool TripKitchen {get;set;}
}

// M06 owns the route and Travel. This component proposes one optional stop
// and, only after it has won that search, owns its short dialog and receipt.
internal sealed class TripTrades(TradeGraph graph)
{
    private readonly TradePlanning selection=new(graph);
    private readonly HashSet<(TradeStep,int,ulong)> finished=[];
    private readonly HashSet<string> refusals=[];
    private readonly List<string> proofs=[];
    private TradeRequest? proposed,active,readyMeal;
    private Snapshot? baseline;
    private ActionPlan? command;
    private bool issued,closing,paused;
    private (Snapshot Before,ActionPlan Order)? waitingForGoods;
    internal TradeAlternative[] Alternatives {get;private set;}=[];
    private int owner,used;
    private double expires;
    private readonly Dictionary<int,(int old,int map,double expires)> measuring=[];
    internal IReadOnlyCollection<string> Refusals=>refusals;
    internal IReadOnlyList<string> Proofs=>proofs;
    internal int Attempts=>used;
    internal int Growth {get;private set;}
    internal int LateGrowth {get;private set;}
    internal TradeRequest? Proposed=>proposed;

    private void Reason(string why)
    {
        if(refusals.Count<24) refusals.Add(why);
    }
    private void End(string? reason=null)
    {
        if(reason!=null) Reason(reason);
        if(active!=null) finished.Add(active.Key);
        active=proposed=null;
        baseline=null;command=null;issued=closing=false;
    }

    internal TripService? Offer(Snapshot s,int quest)
    {
        if(active!=null || quest<=0 || s.Status(quest)!=Stage.Active || s.LinkRecovering ||
            s.Guarding || s.Parking || s.Returning || s.Combat) return null;
        if(quest!=owner)
        {
            owner=quest;
            used=0;finished.Clear();proposed=null;
            Alternatives=s.Camp?.Professions?.Primary is not {Length:>0}?selection.Compare(s):[];
        }
        if(paused || used>=8) {Reason(paused?"await settlement":"trip budget");return null;}
        var candidates=selection.Options(s,quest,Reason).Where(x=>!finished.Contains(x.Key))
            .Select(x=>(request:x,seconds:TradePlanning.Detour(s,x))).ToArray();
        // A milestone is worth a bounded detour. An out-of-the-way teacher
        // is not a reason to keep returning without new information.
        double Net(TradeRequest x,double added)=>x.Benefit-TripUtility.Cost(x.Service+added,x.Limit);
        var pick=candidates.Where(x=>x.seconds<=12 && Net(x.request,x.seconds)>0)
            .OrderByDescending(x=>Net(x.request,x.seconds)/(1+s.Pos.Flat(x.request.Site.At)/70))
            .ThenBy(x=>s.Pos.Flat(x.request.Site.At))
            .ThenBy(x=>x.request.Site.Entry).Select(x=>x.request).FirstOrDefault();
        if(pick==null && candidates.Length!=0) Reason("defer detour");
        if(proposed!=null && candidates.All(x=>x.request.Key!=proposed.Key))
            Reason("source or terms changed");
        proposed=pick;
        return pick?.Job(s);
    }

    internal ActionPlan? Start(Snapshot s,ExpeditionPlanner planner,TripLeg leg,Travel travel)
    {
        if(proposed is not {} r || planner.Active!=leg || r.Site!=leg.Site || leg.Leaf.Quest!=r.Skill ||
            !planner.Requests.Any(req=>req.Kind==TripKind.Profession && req.Key==r.Skill && req.Site==r.Site &&
                req.Cost==r.Limit && req.ValidUntil>s.Time && req.Evidence==r.Job(s).Evidence) ||
            (long)planner.Reserve+r.Limit>s.Camp?.Coins || s.Slots<=r.Slots) return null;
        if(Passage.Unsafe(s,r.Site.At)) {Reason("unsafe approach");return null;}
        var job=r.Step switch {TradeStep.Kitchen=>Job.Cook,TradeStep.Reagent=>Job.Vendor,
            TradeStep.Rank=>Job.Study,_=>Job.Gather};
        var goal=new Goal(job,r.Quest,r.Site.At,r.Site.Actor,"trade/"+r.Step+"/"+r.Site.Entry,3);
        if(s.Pos.Distance(r.Site.At)>4.2)
        {
            if(!travel.Allowed(goal.Key,s.Time)) return null;
            var move=travel.Go(s,[goal]);
            if(move.Op!=Op.Stop) return move;
            finished.Add(r.Key);Reason("blocked");return null;
        }
        travel.Complete();
        if(s.Moving) return new(Op.Halt,"остановка у места профессии");
        if(s.Vitals?.Gcd==true || s.Casting) return new(Op.Wait,"завершение действия у места профессии");
        active=r;
        used++;
        expires=s.Time+32;
        return Continue(s);
    }

    private static bool Closing(Op op)=>op is Op.LeaveService or Op.CloseKitchen;
    // Both snapshots must still satisfy the reservation. This also catches
    // newly arrived quest work, a cheaper pack in a different row or a sale.
    internal static bool Validate(Snapshot s,ActionPlan a)
    {
        if(!FieldSafety.Allowed(s,a,true) || a.Trade is not {} t) return false;
        if(Closing(a.Op)) return true;
        var plan=TradePlanning.Class(s);
        if(plan==null) return false;
        TradeClaim[] claims=[];
        if(a.Op is Op.Cook or Op.OpenKitchen or Op.StockReagent)
        {
            var d=s.Camp!.Kitchen!.Dishes.Single(x=>x.Item==t.Item);
            claims=[new(t.Spell,t.Batches,d.Needs!)];
        }
        var reserve=TradeReserve.Review(s,plan,claims);
        if(reserve.Training==null || reserve.WaterCost==null ||
            (long)reserve.Training+reserve.WaterCost>t.Reserve || reserve.CriticalWater) return false;
        return a.Op switch
        {
            Op.StockReagent=>a.Pack!=null && reserve.Purchase(t.Spell)==a.Pack,
            Op.Cook or Op.OpenKitchen=>reserve.Ready(t.Spell),
            Op.Learn=>a.Training is {} lesson && reserve.CanSpend(lesson.Price),
            _=>reserve.CanSpend(t.Ceiling)
        };
    }

    private ActionPlan Propose(Snapshot s,TradeRequest r,ActionPlan action)
    {
        var funds=TradePlanning.Budget(s,r);
        int limit=action.Op is Op.StockReagent or Op.Learn or Op.VisitTrainer or Op.VisitVendor?r.Limit:0;
        int held=(int)Math.Min(int.MaxValue,(long)(funds.Training??0)+(funds.WaterCost??0));
        var stamped=action with {Trade=new(r.Skill,r.Spell,r.Product,r.Quantity,r.Batches,s.Level,s.Camp!.Coins,
            held,limit,r.Quest,r.Site.Entry,r.Station,r.Formula)};
        if(!Validate(s,stamped))
        {
            if(Closing(action.Op)){End("cannot close");return new(Op.Wait,"окно уже недоступно");}
            return Leave(s,r,"stale conditions "+action.Op);
        }
        baseline=s;command=stamped;issued=false;
        return stamped;
    }

    // Called only after Director has matched the receipt with its actual sent
    // proposal. Never use a predicted gain, a missing row or a timer as success.
    internal void Observe(Snapshot s)
    {
        // An unloaded merchant may have debited the order before the stock
        // appeared. Keep the original amounts even after closing its window.
        if(!s.Combat && waitingForGoods is {} pending &&
            ServiceEvidence.Read(pending.Before,s,pending.Order) is {} payment)
        {
            proofs.Add(payment);
            paused=false;
            waitingForGoods=null;
        }
        int credited=0;
        foreach(var (skill,prior) in measuring)
        {
            if(s.Map!=prior.map || s.Time>prior.expires) {measuring.Remove(skill);continue;}
            if(s.Camp?.Professions?.Find(skill)?.Value is int observed && observed>prior.old)
            {
                Growth+=observed-prior.old;
                if(command?.Op is not (Op.HarvestTrade or Op.Cook) || active?.Skill!=skill) LateGrowth++;
                if(active?.Skill==skill) credited=skill;
                measuring.Remove(skill);
            }
        }
        if(active is not {} r) return;
        if(command!=null && baseline!=null && s.Seq>baseline.Seq)
        {
            if(!issued && s.Last is {Issued:true} receipt && receipt.Seq==baseline.Seq &&
                receipt.Command.Trade==command.Trade && receipt.Command.Op==command.Op)
                issued=true;
            if(command.Op is Op.VisitTrainer or Op.VisitVendor && s.Camp is {} town &&
                !town.Shops.Any(x=>x.Id==command.Id && x.Entry==r.Site.Entry))
            {
                End(command.Op==Op.VisitTrainer?"missing teacher":"missing merchant");
                return;
            }
            if(issued && ServiceEvidence.Read(baseline,s,command) is {} proof)
            {
                proofs.Add(proof);
                var current=s.Camp!.Professions!.Find(r.Skill)?.Value;
                var old=baseline.Camp!.Professions!.Find(r.Skill)?.Value;
                if(command.Op is Op.HarvestTrade or Op.Cook && old is int start && credited!=r.Skill)
                {
                    if(current>start) Growth+=current.Value-start;
                    else measuring[r.Skill]=(start,s.Map,s.Time+ServiceEvidence.CraftSeconds);
                }
                var op=command.Op;
                command=null;baseline=null;issued=false;
                if(op is Op.HarvestTrade or Op.EatBuff or Op.LeaveService || op==Op.CloseKitchen && closing)
                    End();
                if(op is Op.Learn or Op.StockReagent) closing=true;
            }
            else if(!issued || s.Time-baseline.Time>(command.Op==Op.EatBuff?ServiceEvidence.MealSeconds:8))
            {
                if(issued && command.Op is Op.StockReagent or Op.Learn)
                {
                    waitingForGoods=(baseline,command);
                    paused=true;
                }
                if(s.Last?.Effect=="pending-readback") paused=true;
                Reason(issued?"unresolved effect":s.Combat || !s.Calm?"unsafe at dispatch":
                    s.Slots<2?"slots at dispatch":command.Op==Op.Learn?"lesson changed":"dropped proposal");
                closing=true;command=null;baseline=null;issued=false;
            }
        }
        if(active==null) return;
        if(s.Combat || s.Units.Any(x=>x.Attacker && !x.Dead))
        {
            // Leave a debited service pending until it is reconciled. A craft
            // that actually completed is already in the observed product count.
            if(command!=null && issued && command.Op is Op.Learn or Op.StockReagent) return;
            Reason("interrupted");
            if(r.Step==TradeStep.Kitchen)
            {
                if(command?.Op==Op.EatBuff && issued &&
                    (s.ItemUnits(r.Product)==null || s.ItemUnits(r.Product)<baseline?.ItemUnits(r.Product)))
                {
                    End("portion spent, aura unknown");
                    return;
                }
                if(s.ItemUnits(r.Product)>=2 && s.Camp?.Kitchen?.Fed!=true) readyMeal=r;
            }
            active=proposed=null;
            baseline=null;command=null;issued=closing=false;
        }
    }

    private ActionPlan Leave(Snapshot s,TradeRequest r,string? why=null)
    {
        closing=true;
        if(why!=null) Reason(why);
        if(s.Ui.Pane is Pane.Trainer or Pane.Merchant)
            return Propose(s,r,new(Op.LeaveService,"закрыть обслуживание",Id:r.Site.Actor));
        if(s.Camp?.Kitchen is {Open:true,Owned:true})
            return Propose(s,r,new(Op.CloseKitchen,"закрыть кулинарию"));
        End();
        return new(Op.Wait,"возврат к заданию",r.Quest);
    }
    internal ActionPlan? Continue(Snapshot s)
    {
        if(active==null && readyMeal is {} meal && !s.Combat && !s.LocalLoot && !s.LinkRecovering &&
            s.Calm && s.Ui.Pane==Pane.None && !s.Guarding && !s.Returning && !s.Parking)
        {
            readyMeal=null;
            if(s.Status(meal.Quest)==Stage.Active && s.ItemUnits(meal.Product)>=2 &&
                s.Camp?.Kitchen is {Fed:false} kitchen && kitchen.Food==meal.Product && s.Time<expires+20)
            {
                active=meal with {Site=meal.Site with {At=s.Pos}};
                expires=s.Time+ServiceEvidence.MealSeconds+3;
            }
        }
        if(active is not {} r || s.Combat || s.Dead || s.Blocked || s.LinkRecovering ||
            s.Ui.Pane==Pane.Loot || s.LocalLoot || s.Guarding || s.Returning || s.Parking) return null;
        if(command!=null) return new(Op.Wait,"жду подтверждения профессии");
        if(s.Camp?.Professions==null) {End("observation lost");return null;}
        if(closing) return Leave(s,r);
        if(s.Time>=expires || s.Status(r.Quest)!=Stage.Active || !s.Calm || s.Pos.Distance(r.Site.At)>5 ||
            Passage.Unsafe(s,r.Site.At)) return Leave(s,r,"visit interrupted or expired");
        if(s.Casting || s.Vitals?.Gcd==true) return new(Op.Wait,"жду готовности после защиты");
        var town=s.Camp;
        var id=r.Site.Actor;
        switch(r.Step)
        {
            case TradeStep.Harvest:
                return Propose(s,r,new(Op.HarvestTrade,"собрать материал на пути",Id:id,Item:r.Product));
            case TradeStep.Rank:
                if(!town.Shops.Any(n=>n.Id==id && n.Entry==r.Site.Entry && n.Reach && n.Trainer))
                    return Leave(s,r,"missing teacher");
                if(s.Ui.Pane==Pane.None)
                    return Propose(s,r,new(Op.VisitTrainer,"проверить новый ранг",Id:id));
                if(s.Ui.Pane!=Pane.Trainer || town.Lessons.Where(l=>l.Trade==r.Skill &&
                    l.Rank?.Learned==r.Spell && l.Price<=r.Limit && TrainerMenu.MayLearn(town,id,l,s.Level,true))
                    .Take(2).ToArray() is not [var offer]) return Leave(s,r,"lesson changed");
                return Propose(s,r,new(Op.Learn,"следующий ранг",Id:id,Training:offer));
            case TradeStep.Reagent:
                if(s.Ui.Pane==Pane.None)
                    return Propose(s,r,new(Op.VisitVendor,"проверить запас для рецепта",Id:id));
                var funds=TradePlanning.Budget(s,r);
                if(s.Ui.Pane!=Pane.Merchant || funds.Purchase(r.Spell) is not {} pack ||
                    pack.Item!=r.Reagent || pack.Quantity!=r.Bundle || pack.Price>r.Limit)
                    return Leave(s,r,"vendor or terms changed");
                return Propose(s,r,new(Op.StockReagent,"пополнить запас для партии",Id:id,Item:pack.Item,Spell:r.Product,Pack:pack));
            case TradeStep.Kitchen:
                if(town.Kitchen is not {} k || s.ItemUnits(r.Product) is not int have || have<0 || k.Fed)
                    return Leave(s,r,"kitchen changed");
                if(have>=2)
                {
                    if(k.Open) return Propose(s,r,new(Op.CloseKitchen,"готово две порции"));
                    return Propose(s,r,new(Op.EatBuff,"сохранить запас и дождаться сытости",Item:r.Product));
                }
                active=r=r with {Batches=1+(1-have)/r.Quantity};
                return !k.Open?Propose(s,r,new(Op.OpenKitchen,"проверить огонь и рецепт")):
                    Propose(s,r,new(Op.Cook,"приготовить одну партию",Item:r.Product,Spell:r.Spell));
            default:return Leave(s,r,"unsupported");
        }
    }
}
