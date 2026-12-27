// The optional expedition module supplies a destination. All actual dialog,
// loot, navigation and combat decisions stay in the ordinary director.
internal sealed partial class Director
{
    internal ExpeditionPlanner? Expedition {get;init;}
    internal TripTrades? Trades {get;init;}
    internal Task? AreaSurvey=>grounds.Ranking;
    private Opportunity? tripDialog;

    private bool TripOwner(Opportunity contact)=>offline && Expedition is {Enabled:true} &&
        ReferenceEquals(contact,tripDialog);

    private bool TripCanTake(Snapshot s,int id)
    {
        if(!offline || Expedition is not {Enabled:true} plan) return true;
        if(s.Completed?.Contains(id)==true || plan.Deferred(s,id)) return false;
        // An actual offer may repair an incomplete predecessor chain. It
        // cannot reserve an exclusive slot already used by another reward.
        return fieldRules?.Reject(s,id) is null or "prerequisite";
    }

    private ActionPlan? ExpeditionStep(Snapshot s,ExpeditionPlanner plan,int[] unfinished)
    {
        if(!QuestAgenda.FreshJournal(s) || s.Ui.Pane!=Pane.None || s.Combat || s.Dead ||
            s.Units.Any(u=>u.Attacker && !u.Dead) || travel.Focus?.Job==Job.Loot ||
            episodes.Bodies.Any(b=>b.Active(s.Time) && !b.Yielded && s.Units.Any(u=>u.Id==b.Unit.Id && u.OwnLoot)) ||
            objects.Pending) return null;
        // Attribute a wall only to a delivered approach to this precise stop.
        // A timeout, an old hit or movement of another owner is not a closure.
        if(plan.Active is {Leaf.Work:true} step &&
            travel.Focus is {Job:Job.Gather or Job.Search} approach && approach.Quest==step.Leaf.Quest &&
            approach.Target.Distance(step.Site.At)<2 &&
            s.Last is {Issued:true,Command:{Op:Op.Walk,Point:{} sent}} receipt &&
            s.Time-receipt.At is >=0 and <=1.5 && s.Motion is {State:"blocked",Obstacles.Length:>0} hit &&
            hit.Requested.Distance(sent)<.6 && TripTerrain.Barriers(s).Length!=0)
        {
            plan.Reject(s,step.Site,"blocked approach",obstacle:true);
            travel.Complete();
            return Hold(s,"препятствие на подтверждённом подходе",step.Leaf.Quest);
        }
        bool Consider(int id)
        {
            if(s.Completed?.Contains(id)==true || Agenda.Cooling(id,s.Time) || discovery.Unconfirmed(id)) return false;
            if(s.CanTurnIn(id)) return true;
            if(s.Status(id)==Stage.Absent) return CanTake(s,id,false);
            return unfinished.Contains(id) && Agenda.WorkOpen(s,id) &&
                District?.BlockedWork(s,id)==null && fieldRules?.RejectWork(s,id)==null;
        }
        bool local=s.Sources!.Any(n=>n.Reach && (n.TurnIn || discovery.Offered(s,n)));
        bool canLeave=!local && !s.LocalLoot && !Agenda.PendingDelivery(s) &&
            Agenda.NextReview(s)==null && !episodes.Bodies.Any(b=>b.Active(s.Time));
        int locked=unfinished.Contains(Agenda.Primary)?Agenda.Primary:0;
        RefreshTripServices(s,plan);
        var advice=plan.Suggest(s,locked,Consider,canLeave,Agenda.NextLevel,fieldRules);
        if(advice==null) return null;
        if(advice.Waiting) return Hold(s,advice.Reason,locked);
        if(advice.Leg is not {} leg) return null;
        var leaf=leg.Leaf;
        var site=leg.Site;
        int q=leaf.Quest;
        ActionPlan Reject(string why)
        {
            plan.Reject(s,site,why);
            travel.Complete();
            return Hold(s,"пересматриваю подход · "+why,q);
        }
        if(Passage.Unsafe(s,site.At)) return Reject("опасная цель");
        if(site.At.Flat(s.Pos)>24)
        {
            if(discovery.BeforeDeparture(s) is {} pending) return pending;
            if(!canLeave) return null;
        }
        if(leaf.Kind is TripKind.Accept or TripKind.Reward)
        {
            bool delivery=leaf.Kind==TripKind.Reward;
            if(delivery?!s.CanTurnIn(q):!CanTake(s,q)) return Reject("изменился журнал");
            var contact=new Contact(Math.Abs(site.Entry),site.Entry<0,site.At);
            var current=s.Sources!.Where(n=>n.Id!=0 && contact.Matches(n) && n.Pos.Distance(site.At)<=35).Take(2).ToArray();
            if(current.Length>1 || current is [var only] && (s.Sources!.Count(n=>n.Id==only.Id)!=1 ||
                site.Actor!=0 && only.Id!=site.Actor)) return Reject("неоднозначный источник");
            var seen=current.FirstOrDefault();
            if(seen!=null && (delivery?!seen.TurnIn:!discovery.Offered(s,seen)) ||
                seen==null && site.At.Distance(s.Pos)<5) return Reject("нет подтверждения источника");
            var offer=new Opportunity(contact,q,delivery,false,seen,leg.Seconds);
            if(!travel.Allowed(offer.Key,s.Time) || delivery && Agenda.DeliveryBlocked(s,offer.Goal))
                return Reject("источник отложен");
            var command=VisitSource(s,offer,true,delivery && seen?.Reach==true,unfinished);
            if(command.Op==Op.Interact) tripDialog=offer;
            return command;
        }
        if(leaf.Kind==TripKind.Level)
        {
            if(!episodes.MayDivert(s,Agenda.Primary) || !Agenda.Leveling || local || s.Time<extraHuntAt) return null;
            // The level method may use a mob that also grants quest credit.
            // Preserve its actual purpose all the way to FieldSafety.
            var target=hunting.Best(s,PassingWork(s,unfinished),travel,strategy,
                candidate:u=>u.Id==site.Actor && u.Entry==site.Entry && travel.Allowed("hunt"+u.Id,s.Time));
            if(target is not {} pick) return Reject("изменилась цель охоты");
            return Engage(s,pick.mob,pick.quest>0?[pick.quest]:[],experiencePull:pick.quest==0);
        }
        if(leaf.Kind==TripKind.Profession && Trades!=null && TripServiceAllowed(s,plan) && !camp.Committed)
            return Trades.Start(s,plan,leg,travel)??Reject("условия профессии изменились");
        // Supply/skill proposals are handed to the existing service owners.
        if(leaf.Kind is TripKind.Supply or TripKind.Profession) return TripServiceStep(s,plan,leg);
        if(!leaf.Work || !unfinished.Contains(q) || !Consider(q) || !s.Wants(q,Math.Abs(site.Entry),site.Entry<0))
            return Reject("этап изменился");
        if(Agenda.Deliver) Agenda.ContinueWork();
        if(Agenda.Primary==0) Agenda.Commit(s,q,"поход · общие источники");
        if(Agenda.Primary!=q && !s.Wants(Agenda.Primary,Math.Abs(site.Entry),site.Entry<0)) return null;
        if(site.Entry>0)
        {
            // A proposed mob is only a scouting lead until the current hunt
            // selector and the normal opener independently approve that actor.
            var focus=strategy.Targets(s,[q],travel).Where(u=>u.Entry==site.Entry &&
                (site.Actor!=0?u.Id==site.Actor:u.Pos.Flat(site.Source??site.At)<18))
                .OrderBy(u=>u.Pos.Flat(site.Source??site.At)).FirstOrDefault();
            if(focus!=null && s.CanEngage(focus) && focus.Sight && focus.Pos.Distance(s.Pos)<=s.OpeningRange &&
                s.Neighbors(focus)==0 && approachRetry.GetValueOrDefault(focus.Id)<=s.Time)
                return Engage(s,focus,[q]);
            if(site.Actor!=0 && focus==null || s.Pos.Distance(site.At)<4) return Reject("не подтверждена цель охоты");
            var walk=travel.Go(s,[new Goal(Job.Search,q,site.At,0,"trip-hunt"+site.Entry+"/"+site.At,2)]);
            return walk.Op==Op.Stop?Reject(walk.Reason):walk;
        }
        var observed=s.Resources?.Where(n=>!n.Cache && n.Entry==-site.Entry && (site.Actor==0 || n.Id==site.Actor) &&
            n.Pos.Distance(site.At)<8)
            .OrderBy(n=>n.Pos.Flat(site.At)).FirstOrDefault();
        if(observed==null && s.Pos.Distance(site.At)<5) return Reject("не найден в точке обзора");
        if(observed!=null && !QuestRanking.CanGather(s,observed,travel,District))
            return Reject("сбор отложен");
        var goal=new Goal(Job.Gather,q,observed?.Pos??site.At,observed?.Id??0,
            observed!=null?"resource"+observed.Id:"trip"+q+"/"+site.Entry+"/"+site.At,3,0,-site.Entry);
        if(!travel.Allowed(goal.Key,s.Time)) return Reject("закрыт путь к сбору");
        if(observed is {Reach:true} && QuestObjects.Arrived(s,goal))
        {
            travel.Arrive(goal);
            return Gather(s,new(Op.Gather,"поход · собрать предмет задания",q,observed.Id));
        }
        var movement=travel.Go(s,[goal]);
        return movement.Op==Op.Stop?Reject(movement.Reason):movement;
    }
}
