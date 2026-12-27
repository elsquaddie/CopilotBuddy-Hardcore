// A route may be replaced by a fight, a detour or a different view of town.
// A visit is identified by the selected provider and service, never by nearby shops.
internal sealed partial class Camp
{
    private sealed record Visit(int Map,Goal Goal,string Purpose,int Trade,int Item,double Until);
    private Visit? visit;
    private double? absentSince;
    private double nextWaterTrip;
    private double retryEmpty;
    private float nearest,walked;
    private Point last;
    internal bool KeepVisits {get;set;}
    internal bool Committed=>visit!=null || Visiting || fitting!=null || studying!=null || kitchen.Working;
    internal bool PauseTopUp(Snapshot s,Travel travel)
    {
        if(visit?.Goal.Job!=Job.Water || s.Bag is not {Water:>=2} || s.Slots<2 || Visiting ||
            s.Ui.Pane!=Pane.None || s.LinkRecovering || s.Combat || s.Casting || s.Guarding || s.Returning ||
            s.Camp?.Shops.Any(u=>u.Vendor && u.Pos.Distance(s.Pos)<100)==true) return false;
        nextWaterTrip=s.Time+180;
        if(travel.ActiveKey==visit.Goal.Key) travel.Complete();
        ReleaseVisit();
        return true;
    }

    private void Reserve(Snapshot s,Goal goal,string purpose,int skill=0,int item=0)
    {
        PlannedTrade=skill;
        if(!KeepVisits) return;
        absentSince=null;
        last=s.Pos;
        nearest=last.Flat(goal.Target);
        walked=0;
        visit=new(s.Map,goal,purpose,skill,item,s.Time+30+s.Pos.Distance(goal.Target)/3);
    }

    private ActionPlan Approach(Snapshot s,Travel travel,Goal goal,Shop? shop,string purpose,int skill=0,int item=0)
    {
        Reserve(s,goal,purpose,skill,item);
        return Contact(s,travel,goal,shop,purpose);
    }

    private static ActionPlan Contact(Snapshot s,Travel travel,Goal goal,Shop? shop,string purpose)
    {
        if(shop?.Reach!=true) return travel.Go(s,[goal]);
        travel.Arrive(goal);
        if(s.Moving) return new(Op.Halt,"остановка у NPC");
        if(!s.Calm) return Wait("проверяю безопасность у NPC");
        var op=goal.Job switch
        {
            Job.Inn=>Op.VisitInn,
            Job.Study or Job.Trainer=>Op.VisitTrainer,
            _=>Op.VisitVendor
        };
        return new(op,purpose,Id:shop.Id);
    }

    internal ActionPlan FinishVisit(Snapshot s)
    {
        ReconcileServices(s);
        var result=Continue(s);
        if(KeepVisits && (result.Op==Op.Stop || unverified.Exists(x=>SameOperation(x.action,result))))
            return SuspendVisit(s,result);
        // A delayed/failed open may retry the same provider. A transaction with
        // an unknown outcome stays with Continue, never with the approach.
        if(!Visiting && Answered && (closes>0 || bound && inn))
            ReleaseVisit();
        return result;
    }

    // Keep the original quote until evidence arrives, even if the visit
    // ends. A different NPC or bag slot must not authorize a second payment.
    private readonly List<(Snapshot before,ActionPlan action)> unverified=[];
    private void ReconcileServices(Snapshot s)
    {
        if(unverified.Count!=0) unverified.RemoveAll(x=>ServiceEvidence.Read(x.before,s,x.action)!=null);
    }
    private static bool SameOperation(ActionPlan sent,ActionPlan proposed)=>sent.Op==proposed.Op &&
        (sent.Op switch
        {
            Op.Sell=>sent.Sale?.Guid==proposed.Sale?.Guid,
            Op.Learn=>sent.Training?.Token==proposed.Training?.Token,
            _=>sent.Item==proposed.Item
        });

    private ActionPlan SuspendVisit(Snapshot s,ActionPlan result)
    {
        string why=result.Op==Op.Stop?result.Reason:"откладываю неподтверждённую операцию · "+result.Op;
        if(confirmTime!=null || s.Bag?.BindPrompt==true) return Wait(why);
        var leave=new ActionPlan(Op.LeaveService,why,Id:owner);
        bool owned=!inn && s.Ui.Pane==(training?Pane.Trainer:Pane.Merchant) &&
            s.Camp?.Shops.Any(shop=>shop.Id==owner && shop.Reach &&
                (training?shop.Trade==trade && (shop.Trainer || trade>0):shop.Vendor))==true;
        if(owned && closes<3 && !FieldSafety.Allowed(s,leave)) return Wait(why);
        if(pending!=null)
        {
            if(quote==null) return Wait(why);
            unverified.Add((quote,pending));
        }
        unavailable[owner]=s.Time+60;
        issue=why;
        owner=0;
        pending=null;
        quote=null;
        ReleaseVisit();
        return owned && closes<3?leave:Wait(why);
    }

    private void ReleaseVisit()
    {
        visit=null;
        absentSince=null;
        PlannedTrade=0;
    }

    private static bool Provides(Shop npc,Visit task)=>npc.Entry==task.Goal.ServiceEntry &&
        (task.Goal.Id==0 || npc.Id==task.Goal.Id) && task.Goal.Job switch
        {
            Job.Study=>npc.Trade==task.Trade,
            Job.Trainer=>npc.Trainer && npc.Trade==0,
            Job.Inn=>npc.Inn,
            _=>npc.Vendor
        };

    private bool Needed(Snapshot s,CampFrame town,Visit task)=>task.Goal.Job switch
    {
        Job.Study=>town.Skills?.Contains(task.Trade)!=true && !skipped.Contains(task.Trade),
        Job.Trainer=>CanStudy(s),
        Job.Inn=>!bound && !(s.Bag is {Bind.Length:>1} bag && bag.Bind==bag.Area),
        Job.Vendor=>town.Junk.Length>0,
        Job.Bag=>town.Pouch is not {Owned:>0} and not {Equipped:>0},
        Job.Water=>s.Bag is {Water:<WaterPack.Target} ||
            town.Kitchen?.Dishes.Any(d=>FieldKitchenSafety.Missing(s,d)!=null)==true,
        Job.Recipe=>town.Recipes?.Any(r=>r.Item==task.Item && (r.Owned || r.Known))!=true,
        _=>false
    };

    // Called after defense, UI ownership and rest, before ordinary errands.
    // Arrival advances to interaction only on fresh, matching evidence.
    internal ActionPlan? Resume(Snapshot s,Travel travel)
    {
        if(visit is not {} task) return FollowUp(s,travel);
        var goal=task.Goal;
        ActionPlan End(string why,bool defer)
        {
            if(defer && s.Map==task.Map) travel.Defer(goal.Key,s.Time+60);
            if(travel.ActiveKey==goal.Key) travel.Complete();
            ReleaseVisit();
            return new(s.Moving?Op.Halt:Op.Wait,why+" · "+task.Purpose);
        }
        if(task.Map!=s.Map || s.Time>=task.Until || !travel.Allowed(goal.Key,s.Time))
            return End("откладываю недоступный подход",true);
        if(s.Camp is not {} town || goal.Job==Job.Study && town.Skills==null)
            return new(s.Moving?Op.Halt:Op.Wait,"сверяю состояние услуги");
        if(!Needed(s,town,task)) return End("услуга больше не требуется",false);
        if(goal.Job==Job.Water && s.Bag is {Water:>=0} supplies && goal.Target.Flat(s.Pos)>110 &&
            !town.Shops.Any(x=>x.Vendor && x.Pos.Flat(s.Pos)<100))
        {
            // Count real backtracking. A stop to heal, an old frame, a flight
            // or a long straight road is not a failed visit.
            float delta=s.Pos.Flat(last);
            last=s.Pos;
            if(delta>45 || s.Pos.Flat(goal.Target)<nearest-12)
            {
                nearest=s.Pos.Flat(goal.Target);
                walked=0;
            }
            else if(delta>.15f) walked+=delta;
            if(walked>70)
            {
                if(supplies.Water==0)
                {
                    retryEmpty=s.Time+60;
                    return End("нет пути за водой · восстанавливаюсь на месте, сменю подход",true);
                }
                nextWaterTrip=s.Time+180;
                return End("петля на пути за водой · пока есть запас, продолжаю задание",true);
            }
        }
        var npc=town.Shops.Where(x=>Provides(x,task)).MinBy(x=>x.Pos.Distance(goal.Target));
        if(npc!=null)
        {
            absentSince=null;
            if(unavailable.GetValueOrDefault(npc.Id)>s.Time)
                return End("нет подтверждения от NPC",true);
            goal=goal with {Id=npc.Id,Target=npc.Pos};
            visit=task with {Goal=goal};
        }
        else if(goal.Target.Distance(s.Pos)<12)
        {
            absentSince??=s.Time;
            if(s.Time-absentSince>=2) return End("NPC не найден после повторной проверки",true);
            return new(s.Moving?Op.Halt:Op.Wait,"повторно проверяю присутствие NPC");
        }
        else absentSince=null;
        var next=Contact(s,travel,goal,npc,task.Purpose);
        return next.Op==Op.Stop?End(next.Reason,true):next;
    }

    private ActionPlan? FollowUp(Snapshot s,Travel travel)
    {
        if(s.Camp is not {} town) return null;
        if(fitting!=null || town.Pouch is {CanEquip:true} && s.Calm)
            return FitBag(s,town);
        if(studying!=null || town.Recipes?.Any(b=>b.Owned && !b.Known)==true)
            return Recipes(s,travel,town,true,null);
        if(kitchen.Working || town.Kitchen?.Owned==true || travel.Focus?.Job==Job.Cook)
            return kitchen.Plan(s,travel,town);
        if(s.Calm && !s.Casting && s.Bag is {Drinking:false,Eating:false} &&
            travel.Focus==null &&
            town.Skills?.Contains(185)==true && town.Kitchen is {Open:false} k &&
            (FieldKitchenSafety.Warm(s,k) || FieldKitchenSafety.CanPrepare(s,k)) &&
            FieldKitchenSafety.CanReview(s,k))
            return ReviewCooking(s,travel,town);
        return null;
    }
}
