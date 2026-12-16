internal sealed class Director(bool includeDelivery, bool offline=false,bool rite=false,bool campOnly=false,bool secondary=false,bool autonomous=false,CombatExperience? experience=null)
{
    internal bool ServiceVisit {get;init;}
    internal LocalServicePlan? Services {get;private set;}
    internal TrialIntent? TrialIntent {get;init;}
    internal TrialEconomy? Economy {get;init;}
    internal CampaignPlan? Campaign {get;init;}
    internal TrialGrowth? Growth {get;init;}
    public QuestAgenda Agenda {get;init;}=new();

    // The local simulator supplies a catalogue and a preloaded index. It runs the
    // Auto decision path without advancing game time during background queries.
    private readonly TrialTour? itinerary;
    internal Director(int map,Listing[] catalog,AreaIndex index,QuestAgenda agenda,CombatExperience memory,TrialTour? tour,QuestDistrict? district=null)
        :this(false,true,true,autonomous:true,experience:memory)
    {
        itinerary=tour;
        discovery=new(catalog,district);
        strategy.District=district;
        strategy.Prime(map,index);
        Agenda=agenda;
    }
    private readonly Travel travel=new(offline);
    private CombatExperience Memory=>strategy.Memory;
    private readonly Druid druid=new();
    private readonly PatrolModel patrols=new();
    private readonly Readiness readiness=new();
    private readonly FieldProgress progress=new();
    private readonly Discovery discovery=new();
    private QuestDistrict? District=>strategy.District;
    private readonly Camp camp=new();
    private Opportunity? provider;
    private ulong pull,gathered;
    private int combatQuest;
    private double gatherUntil;
    private Point? campOrigin;
    private double? safeSince;
    private int homeAttempts;
    private double pullExpires;
    private bool recovering;
    private double nextDrink,nextFood,checkBodiesUntil;
    private double? unseenSince;
    private readonly Dictionary<int,double> gear=[];
    private (Upgrade target,double until)? equipping;
    private (long seq,string key,(int tries,double next) previous)? provisional;
    private double spellSent=-10;
    private int beforeMana;
    private bool spellStarted;
    private string? rejected;
    private double rejectedSince;

    private ActionPlan? Acknowledge(Snapshot s)
    {
        if(s.Last is not { } r || r.Seq!=lastSeq) return null;
        var action=r.Command;
        druid.Sent(s,r);
        readiness.Sent(s,r);
        if(r.Issued)
        {
            if(action is {Op:Op.Close,Id:>0} && provider?.Live?.Id==action.Id)
            {
                provider=null;
                dialogQuest=0;
                dialogUntil=0;
                travel.Complete();
            }
            rejected=null;
            // TrialGrowth owns the timed transfer and verifies the actual inn.
            // Do not start a second tracker based on minimum travel distance.
            if(Growth==null || action.Op!=Op.Hearth) discovery.Dispatched(s,r);
            if(s.Returning && action.Op==Op.Hearth) homeAttempts++;
            camp.Dispatched(s,r);
            if(action.Op is Op.VisitTrainer or Op.VisitVendor or Op.VisitInn or Op.Gather or Op.Hearth) travel.Complete();
            if(action.Op is Op.Cast or Op.Heal)
            {
                spellSent=r.At;
                beforeMana=s.Vitals?.Mana??0;
                spellStarted=false;
            }
            if(action.Op==Op.Gather)
            {
                gathered=action.Id;
                gatherUntil=r.At+(action.Quest==0?5:3);
                if(action.Quest==0) travel.Defer("cache"+gathered,r.At+45);
            }
            if(action.Op==Op.Equip && pendingWear is { } sent)
            {
                gear[action.Item]=r.At+15;
                equipping=(sent,r.At+2);
                pendingWear=null;
            }
            if(action.Op==Op.Drink) nextDrink=r.At+6;
            if(action.Op==Op.Eat) nextFood=r.At+6;
            if(action.Op is Op.Accept or Op.Claim or Op.Interact or Op.SelectTurnIn or Op.SelectOffer or Op.Continue)
                dialogUntil=r.At+1.2;
            return null;
        }
        // A declined command did not consume a game attempt. Resolve the next action
        // from the latest frame, never replay an old target or a stale coordinate.
        if(provisional is { } p && p.seq==r.Seq) attempts[p.key]=p.previous;
        if(action.Op==Op.Interact){provider=null;dialogQuest=0;}
        if(action.Op==Op.Cast && action.Forecast!=null)
        {
            // Targeting, facing and discarded requests are not a pull.
            pull=0;
            nextContact=0;
            if(r.Effect=="exit-blocked")
            {
                travel.Defer("hunt"+action.Id,s.Time+45);
                pulls.Remove(action.Id);
                return new(Op.Wait,"проверка поверхности закрыла путь отхода",action.Quest,action.Id);
            }
        }
        if(r.Effect=="stale") return null;
        if(action.Op is Op.Cast or Op.Melee or Op.Focus or Op.Walk or Op.Heal or Op.Stomp or Op.Escape or Op.Kite) return null;
        string key=$"{action.Op}/{action.Quest}/{action.Id}";
        if(rejected!=key){rejected=key;rejectedSince=s.Time;}
        if(s.Time-rejectedSince>8 && !s.Combat && !s.Units.Any(u=>u.Attacker))
            return new(Op.Stop,"исполнитель не смог выполнить действие · "+r.Effect,action.Quest);
        return null;
    }

    private bool AwaitSpell(Snapshot s)
    {
        if(s.Casting || s.Vitals is { } v && (v.Mana<beforeMana || v.Gcd)) spellStarted=true;
        // Some clients expose a false GCD for one or more frames after an instant cast.
        return s.Time-spellSent<(spellStarted?1.42:.48);
    }
    private readonly IntentPlanner strategy=new(rite,includeDelivery,experience);
    private readonly HashSet<int> active=[],settled=[];
    private readonly Dictionary<string,(int tries,double next)> attempts=[];
    private readonly Dictionary<int,double> vanished=[];
    private readonly Dictionary<ulong,double> pulls=[];
    private double? dangerAt;
    private double lastTime=-1,lastChange,dialogUntil,nextContact;
    private readonly HashSet<(int,int)> visited=[];
    private long lastSeq=-1;
    private int dialogQuest;
    private string signature="";
    public void Warm(Snapshot s)=>druid.Warm(s);
    public int Replans=>travel.Replans;
    internal Goal? Destination=>travel.Focus;
    internal bool Retiring=>druid.Retreating;
    public long Plans=>strategy.Count;
    private int[] Quests=>strategy.Quests;
    private static bool Ready(Snapshot s,int id)=>s.CanTurnIn(id);
    public ActionPlan Step(Snapshot s)
    {
        if(offline && TrialIntent!=null)
        {
            TrialIntent.Observe(s,Agenda,Economy!=null && !recovering);
            if(TrialIntent.Current?.Choice.Kind==IntentKind.Stop) return new(Op.Stop,"остановка испытания");
        }
        var action=Decide(s);
        if(autonomous && !s.Combat && !s.Dead && !s.Blocked && !s.Units.Any(u=>u.Attacker && !u.Dead))
            Agenda.Save(s.Time);
        return action;
    }
    private ActionPlan Decide(Snapshot s)
    {
        if(s.Time<lastTime || s.Seq<=lastSeq || !double.IsFinite(s.Time)) return new(Op.Wait,"устаревший снимок");
        var ack=Acknowledge(s);
        lastTime=s.Time;
        lastSeq=s.Seq;
        Services?.Observe(s,travel);
        bool serviceArea=offline && autonomous && s.Local is { } local &&
            LocalServiceCatalog.Contains(s.Map,s.Zone,s.Pos,local.City);
        if(s.Dead || s.Hp<=0 || !serviceArea && !(itinerary?.Valid(s.Map,s.Zone)??Pilot.Supported(s.Map,s.Zone)) || s.Level<1)
            return new(Op.Stop,"нет подходящего профиля для персонажа или зоны");
        if(s.Blocked || s.Units.Length>256 || !serviceArea && !(itinerary?.Contains(s.Map,s.Pos)??Pilot.Inside(s.Map,s.Pos)))
            return new(Op.Stop,"недостоверный снимок или недоступно управление");
        if(ack!=null && !s.Guarding && !s.Combat && !s.Units.Any(u=>u.Attacker)) return ack;
        if(s.Work!=null) s=patrols.Update(s);
        if(s.Work!=null && autonomous) Memory.Observe(s,druid.Retreating);
        camp.ObserveLevel(s);
        readiness.Observe(s);
        strategy.Observe(s);
        var threat=druid.Threat(s);
        bool engaging=pull!=0 || travel.Focus?.Job is Job.Hunt or Job.Gather or Job.Search;
        if(threat!=null || s.Combat)
        {
            if(engaging) combatQuest=Agenda.Primary;
            // Contact is confirmed even if the first response is a heal or control.
            if(pull!=0) pulls.Remove(pull);
            pull=0;
            nextContact=0;
        }
        if(!s.Calm || s.Moving || s.Casting) safeSince=null;
        bool casting=AwaitSpell(s);
        if(threat!=null && !s.Casting && provider?.Live is {Id:>0} contact &&
            s.Ui.Pane is Pane.Gossip or Pane.Offer or Pane.Progress or Pane.Reward)
            return new(Op.Close,"закрываю свой диалог при нападении",s.Ui.Quest,contact.Id);
        bool fleeing=druid.Retreating;
        if(druid.Disengage(s,threat,casting) is { } retreat)
        {
            if(!fleeing)
            {
                travel.Complete();
                foreach(var enemy in s.Units.Where(e=>!e.Dead && e.Attacker)) travel.Defer("hunt"+enemy.Id,s.Time+120);
                strategy.Avoid(s,s.Time+120);
                if(autonomous && !Agenda.Deliver && (engaging || combatQuest!=0 && combatQuest==Agenda.Primary))
                    Agenda.Defer(s,"отход от опасной группы",120);
                dangerAt=s.Time;
                pull=0;
                nextContact=0;
            }
            return retreat;
        }
        if(s.Casting)
        {
            discovery.ObserveCast(s);
            if(pull!=0) nextContact=s.Time+1.9;
            return druid.DuringCast(s);
        }
        if(s.Vitals?.Stunned==true) return Hold(s,"оглушён, слежу за боем");
        if(threat!=null && druid.Kite(s,threat) is { } kite) return kite;
        if(threat!=null && s.Journal!=null && s.Target!=threat.Id && s.Hp>=69)
        {
            if(s.Moving) return new(Op.Halt,"остановка для смены цели");
            return new(Op.Focus,"переключиться на нападающего",IntentPlanner.For(threat,s),threat.Id);
        }
        if(casting && s.Hp>=40) return new(Op.Wait,"подтверждение применения способности");
        if(threat!=null || s.Combat) return Fight(s,threat);
        if(dangerAt.HasValue) checkBodiesUntil=s.Time+.75;
        dangerAt=unseenSince=null;
        combatQuest=0;
        if(discovery.AfterHearth(s) is { } loading) return loading;
        if(s.Guarding && !s.Returning && s.Calm && s.Ui.Pane==Pane.None && s.Hp>=95 && s.Mana>=90 &&
            !s.Units.Any(u=>u.OwnLoot && u.Reach))
            return druid.Recover(s,false)??new(Op.Wait,"охрана · наблюдаю за окружением");
        if(s.Hp<60 && druid.Recover(s,false) is { } urgent) return urgent;
        bool live=s.Journal!=null && s.Sources!=null && s.Completed!=null;
        if(!live && CheckJournal(s) is { } check) return check;
        if(autonomous && live && s.Work!=null && !s.Guarding && !s.Returning)
        {
            int previous=Agenda.Primary;
            Agenda.Observe(s);
            if(previous!=0 && (Agenda.Primary!=previous || Agenda.Deliver) &&
                travel.Focus is {Job:Job.Search or Job.Hunt or Job.Gather} old && old.Quest==previous)
                travel.Complete();
        }
        if(live && !s.Guarding && discovery.Confirmation(s) is { } confirm) return confirm;
        if(live && camp.Visiting && (!s.Guarding || s.Ui.Pane!=Pane.None)) return camp.Continue(s);
        if(live && provider!=null && !s.Guarding) return Conversation(s);
        if(s.Ui.Pane!=Pane.None) return HandleWindow(s);
        if(dialogQuest!=0 && s.Time<dialogUntil) return Hold(s,"жду обновления журнала",dialogQuest);
        if(!live && s.Time-lastChange>150) return new(Op.Stop,"нет продвижения задания");
        if(s.Time<nextContact) return Hold(s,"жду подтверждения контакта");
        if(gathered!=0 && s.Time<gatherUntil && s.Resources?.Any(x=>x.Id==gathered)==true)
            return Hold(s,"жду добычу из объекта");
        var loot=travel.Prefer(s.Units.Where(u=>u.Dead && u.OwnLoot && s.Pos.Distance(u.Pos)<40 &&
                travel.Allowed("loot"+u.Id,s.Time) && (TrialIntent?.Allows(IntentKind.Loot,u.Id)??true)),u=>"loot"+u.Id,u=>s.Pos.Distance(u.Pos));
        if(loot is {Reach:true} && s.Slots>0) return Collect(s,loot);
        if(live && s.Time<checkBodiesUntil) return Hold(s,"проверяю добычу после боя");
        if(live && travel.Focus?.Job==Job.Rest && s.Calm) travel.Complete();
        if(live && (autonomous || campOnly) && s.Hp>=76 && pull==0 && readiness.Meal(s) is { } meal)
        {
            if(meal.Op==Op.Halt) travel.Interrupt();
            return meal;
        }
        if(live && Rest(s) is { } rest) return rest;
        if(loot!=null && !s.Returning && !s.Guarding && s.Slots>0 && s.Hp>=60) return Collect(s,loot);
        var heal=druid.Recover(s,false);
        if(heal!=null) {travel.Interrupt();return heal;}
        if(s.Hp<65) return Hold(s,"восстановление здоровья");
        if(live)
        {
            if(s.Returning) return Shelter(s);
            if(s.Guarding) return new(Op.Wait,"охрана · наблюдаю за окружением");
            if(serviceArea && pull==0)
            {
                Services??=new();
                if(Services.Step(s,travel) is { } visit) return visit;
                if(ServiceVisit) return new(Op.Done,"завершена проверка местных услуг");
            }
            if(Maintain(s) is { } upkeep) return upkeep;
            if(autonomous && pull==0)
            {
                if(s.MissingBuff && s.Moving && s.Calm) return Hold(s,"остановка для обновления защиты");
                if(s.SpareMeal && !s.Calm && !Discovery.NeedsBagSpace(s) &&
                    readiness.Break(s,travel,false) is { } pause) return pause;
                if(s.Slots>1 && !Agenda.Deliver && !Discovery.NeedsBagSpace(s) && Treasure(s) is { } cache)
                    return cache;
            }
            if(itinerary!=null && Growth!=null) return Growth.Plan(s,travel,camp,itinerary)??itinerary.Next(s,travel);
            if(itinerary!=null && Economy?.AtShop(s,travel,camp) is { } service) return service;
            if(Campaign is {Active:true} && Agenda.Primary==0)
                return Campaign.Next(s,travel,mob=>Engage(s,mob,[]));
            return itinerary?.Next(s,travel)??Field(s);
        }
        if(s.Mana<12) return Hold(s,"восстановление");
        var ready=Quests.Where(q=>Ready(s,q) && travel.Allowed(NpcKey(q,true),s.Time)).ToArray();
        var unfinished=Quests.Where(q=>s.Status(q)==Stage.Active && q!=752).ToArray();
        if(ready.Length>0 && (!strategy.Combine(s,unfinished) || s.Slots<=1)) return Meet(s,ready,true);
        if(unfinished.Length>0 && s.Slots<=1) return new(Op.Stop,"нужна разгрузка сумок");
        var offers=Quests.Where(q=>q is 747 or 752 && s.Status(q)==Stage.Absent &&
            !settled.Contains(q) && travel.Allowed(NpcKey(q,false),s.Time)).ToArray();
        if(offers.Length>0)
        {
            var adjacent=offers.Where(id=>World.Quest(id).Giver.Pos.Distance(s.Pos)<12).ToArray();
            if(adjacent.Length>0) return Meet(s,adjacent,false);
        }
        if(unfinished.Length>0) return Hunt(s,unfinished);
        if(offers.Length>0) return Meet(s,offers,false);
        return travel.Go(s,[]);
    }
    private ActionPlan Shelter(Snapshot s)
    {
        bool near=s.Camp?.Shops.Any(u=>(u.Inn || u.Vendor || u.Trainer) && u.Pos.Distance(s.Pos)<24)==true;
        if(s.Calm && !s.Guarding && camp.Provision(s,travel,false,false) is { } buy) return buy;
        if((s.Guarding || near) && s.Calm && s.Hp>=90 && s.Mana>=75)
        {
            if(s.Moving){safeSince=null;return Hold(s,"останавливаюсь в лагере");}
            safeSince??=s.Time;
            return s.Time-safeSince>=(near?2.5:5)?new(Op.Done,"место проверено, поблизости нет агрессивных существ"):
                Hold(s,"проверяю безопасность места остановки");
        }
        safeSince=null;
        if(!s.Guarding && !near && homeAttempts<2 && s.Bag is {CanHearth:true} bag && bag.Bind.Length>1 && bag.Bind!=bag.Area &&
            !Pilot.ZoneLabel(bag.Bind) && !s.Units.Any(u=>!u.Dead && u.Hostile &&
            u.Pos.Flat(s.Pos)<Passage.Buffer(u)))
        {
            if(s.Moving || s.Vitals?.Gcd==true) return Hold(s,"готовлю камень возвращения");
            return new(Op.Hearth,"завершение похода у хозяина таверны",Item:6948);
        }
        var goals=Vendors.Shelter(s,s.Pos).Where(g=>s.Pos.Distance(g.Target)>8).ToArray();
        var route=travel.Go(s,goals);
        return route.Op==Op.Stop && s.Guarding?Hold(s,"охрана · ищу доступное укрытие"):route;
    }

    private Upgrade? pendingWear;
    private ActionPlan? Maintain(Snapshot s)
    {
        if(equipping is { } swap)
        {
            var w=swap.target;
            if(s.Bag?.Equipped?.ElementAtOrDefault(w.Slot-1)!=w.Item && s.Time<swap.until)
                return Hold(s,"проверяю смену экипировки");
            equipping=null;
        }
        if(s.Bag?.Wear is { } upgrade && gear.GetValueOrDefault(upgrade.Item)<=s.Time)
        {
            if(s.Moving || s.Vitals?.Gcd==true) return Hold(s,"готовлю смену экипировки");
            pendingWear=upgrade;
            return new(Op.Equip,upgrade.Slot==16?"улучшить оружие":"улучшить экипировку",Item:upgrade.Item);
        }
        return null;
    }

    private ActionPlan? Rest(Snapshot s)
    {
        // Sit only after the nearby loot window is resolved. Re-evaluate threats every frame.
        var bag=s.Bag;
        var mana=s.Vitals;
        int Cost(int id)=>mana?.Skills.FirstOrDefault(a=>a.Base==id)?.Cost??0;
        int budget=Cost(5176)*5+Cost(5185)*2+Cost(8921);
        if(s.Hp<85 || s.Mana<75 || mana is {Max:>0} && mana.Mana<Math.Min(budget,mana.Max*.8))
            recovering=true;
        if(s.Hp>=95 && s.Mana>=95) recovering=false;
        if(!recovering) return null;
        bool exposed=s.Units.Any(u=>u.Hostile && !u.Dead && Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u)+5);
        if(exposed)
        {
            if(s.Hp<76 && druid.Recover(s,false) is { } direct) return direct;
            if(autonomous && readiness.Break(s,travel,true) is { } back) return back;
            return Hold(s,"рядом угроза, не сажусь на отдых");
        }
        if(s.Moving || mana?.Gcd==true) return Hold(s,"подготовка к отдыху");
        if(bag is {Drink:>0,Drinking:false} && s.Mana<75 && s.Time>=nextDrink)
            return new(Op.Drink,"восполнить ману",Item:bag.Drink);
        if(bag is {Food:>0,Eating:false} && s.Hp<85 && s.Time>=nextFood)
            return new(Op.Eat,"восстановить здоровье едой",Item:bag.Food);
        if(bag is {Drinking:true} or {Eating:true}) return Hold(s,"отдыхаю до восстановления сил");
        if(s.Hp<76 && s.Mana>=55 && druid.Recover(s,false) is { } heal) return heal;
        return Hold(s,"естественное восстановление здоровья и маны");
    }

    private ActionPlan Field(Snapshot s)
    {
        if(s.Completed!.Length==0 && s.Level>1 && s.Hunt==Stage.Unknown)
            return Hold(s,"жду истории заданий");
        bool managed=autonomous && s.Work!=null;
        if(District!=null && Agenda.Primary>0 && !Agenda.Deliver &&
            District.BlockedWork(s,Agenda.Primary) is { } blocked)
        {
            Agenda.Defer(s,blocked,90);
            travel.Complete();
        }
        var unfinished=s.Work?.Where(p=>p.Current<p.Need && !s.CanTurnIn(p.Quest) &&
                District?.BlockedWork(s,p.Quest)==null &&
                (!managed || !Agenda.Cooling(p.Quest,s.Time))).Select(t=>t.Quest).Distinct().ToArray() ??
            s.Journal!.Where(j=>j.Phase==Stage.Active && World.CombatQuest(j.Id)).Select(j=>j.Id).ToArray();
        campOrigin??=s.Pos;
        if(TrialIntent?.Current is {Choice.Kind:IntentKind.Review,Quest:>0} pending && pending.Quest==Agenda.Primary)
            return Hold(s,"сверяю сохранённый шаг",pending.Quest);
        if(managed && Agenda.Checking) return Hold(s,"сверяю этап основного задания",Agenda.Primary);
        progress.Primary=Agenda.Primary;
        if(autonomous && pull==0 && progress.Watch(s,travel,strategy) is { } redirect)
        {
            if(managed && !Agenda.Deliver && (progress.SeekReward || redirect.Op==Op.Stop))
                Agenda.Defer(s,redirect.Reason,180);
            return redirect;
        }
        bool training=autonomous && camp.NeedsTraining(s);
        bool lowWater=autonomous && camp.NeedsWater(s);
        bool homeDue=autonomous && discovery.NeedsTown(s,training,progress.SeekReward,lowWater);
        if(homeDue && pull==0 && discovery.ReturnToTown(s,travel) is { } homeTrip) return homeTrip;
        bool resupply=homeDue || autonomous && (progress.SeekReward || Discovery.NeedsBagSpace(s) ||
            s.Slots<=1 && s.Camp?.Junk.Length>0 || lowWater);
        if(pull==0 && (resupply || training) && travel.Focus?.Job is Job.Hunt or Job.Search or Job.Gather)
            travel.Complete();
        bool continuing=!resupply && !training && !Agenda.Deliver && travel.Focus is {Job:Job.Search or Job.Hunt or Job.Gather} field &&
            unfinished.Contains(field.Quest) && s.Slots>1 && !campOnly;
        if(continuing && !managed || managed && pull!=0 && Agenda.Primary!=0 && !Agenda.Deliver)
            return WorkOnQuest(s,unfinished,managed);
        bool returning=Agenda.Deliver || resupply || training || unfinished.Length==0 || s.Slots<2 ||
            !strategy.Combine(s,unfinished);
        var opportunity=discovery.Choose(s,returning,travel,managed?Agenda:null,continuing?travel.Focus:null);
        if(continuing && opportunity==null) return WorkOnQuest(s,unfinished,managed);
        bool local=opportunity!=null && (opportunity.Goal.Target.Distance(s.Pos)<=110 ||
            campOnly && opportunity.Goal.Target.Flat(campOrigin.Value)<=205);
        if(travel.Focus is {Job:Job.PickUp or Job.HandIn} && travel.ActiveKey!=opportunity?.Key) travel.Complete();
        bool town=autonomous && s.Camp is { } here && (here.Shops.Any(v=>v.Inn) || here.Shops.Length>=2 ||
            s.Bag is { Bind.Length:>1 } home && home.Bind==home.Area && !Pilot.ZoneLabel(home.Bind));
        if(camp.Plan(s,travel,local,!campOnly,opportunity?.Goal.Target,secondary?campOrigin:town?s.Pos:null) is { } service) return service;
        if(!local && discovery.BeforeDeparture(s) is { } deferred) return deferred;
        if(!local && campOnly)
        {
            if(s.Journal!.Any(j=>s.CanTurnIn(j.Id) && QuestCatalog.For(s.Map).Any(c=>
                c.Quest==j.Id && c.End!=null && c.End.Pos.Distance(s.Pos)<100)))
                return new(Op.Stop,"в лагере осталась неподтверждённая сдача");
            if(s.Camp?.Junk.Length>0) return new(Op.Stop,"остался мусор, доступного торговца не вижу");
            if(camp.Issue is { } problem) return new(Op.Stop,problem);
            if(secondary && Secondary.Trades.Keys.Except(s.Camp?.Skills??[]).Any())
                return new(Op.Stop,"не все побочные профессии подтверждены в списке навыков");
            return new(Op.Done,"местные задания и обслуживание проверены");
        }
        if(opportunity!=null)
        {
            if(managed && opportunity.Return) Agenda.Commit(s,opportunity.Quest,"к ожидающей награде");
            if(discovery.Navigate(s,opportunity,travel) is { } action)
                return managed && opportunity.Return && opportunity.Quest==Agenda.Primary
                    ? HandleDeadEnd(s,action,unfinished) : action;
            var request=Once(s,new(Op.Interact,"проверить задания у источника",opportunity.Quest,
                opportunity.Live!.Id),opportunity.Key);
            if(request.Op==Op.Interact)
            {
                provider=opportunity;
                dialogUntil=s.Time+1.3;
                dialogQuest=0;
            }
            else if(request.Op==Op.Wait && !travel.Allowed(opportunity.Key,s.Time))
            {
                discovery.RetryLater(opportunity.Key,s.Time+20);
            }
            return request;
        }
        if(pull==0 && (training || lowWater) && camp.Resupply(s,travel,training,lowWater) is { } errand) return errand;
        if(managed && (unfinished.Length==0 || progress.SeekReward) && Agenda.WaitForRetry(s) is { } retry) return retry;
        if(progress.SeekReward && discovery.Remaining.Length>0)
            return new(Op.Stop,"нужна сдача, безопасный путь пока не найден");
        if(managed && Agenda.Deliver)
            return HandleDeadEnd(s,new(Op.Stop,QuestCatalog.MissingReceiver(Agenda.Primary,s.Map),Agenda.Primary),unfinished);
        if(unfinished.Length>0 && s.Slots>1) return WorkOnQuest(s,unfinished,managed);
        if(discovery.Remaining.Length>0) return new(Op.Stop,"сдача пока не подтверждена",discovery.Remaining[0]);
        if(s.Journal!.Length>0) return new(Op.Stop,"оставшиеся цели требуют другого действия",s.Journal[0].Id);
        return new(Op.Done,"журнал и ближайшие источники проверены");
    }

    private ActionPlan WorkOnQuest(Snapshot s,int[] unfinished,bool managed)
    {
        if(!managed) return Hunt(s,unfinished);
        if(Agenda.Primary==0)
        {
            var (id,reason)=QuestRanking.Choose(s,unfinished,travel,strategy,Campaign?.Strategy);
            if(id==0) return NoApproach(s);
            Agenda.Commit(s,id,reason);
        }
        if(Agenda.Primary==0 || Agenda.Deliver || !unfinished.Contains(Agenda.Primary))
            return Hold(s,"обновляю план по журналу");
        // Once committed, even a temporary loss of sight leaves the entire
        // remaining search constrained to sources of this quest.
        return HandleDeadEnd(s,Hunt(s,[Agenda.Primary]),unfinished);
    }

    private ActionPlan HandleDeadEnd(Snapshot s,ActionPlan action,int[] unfinished)
    {
        if(action.Op!=Op.Stop || Agenda.Primary==0) return action;
        int blocked=Agenda.Primary;
        District?.Defer(blocked,action.Reason);
        Agenda.Defer(s,action.Reason,90);
        travel.Complete();
        if(unfinished.Any(id=>id!=blocked) || s.Journal!.Any(j=>j.Id!=blocked && s.CanTurnIn(j.Id)))
            return new(s.Moving?Op.Halt:Op.Wait,"отложено · "+action.Reason,blocked);
        return Agenda.WaitForRetry(s)??action;
    }

    private ActionPlan NoApproach(Snapshot s)
    {
        var wait=travel.Go(s,[]);
        if(wait.Op==Op.Stop && Agenda.WaitForRetry(s) is { } retry) return retry;
        return strategy.Loading && wait.Op!=Op.Stop
            ? wait with {Reason="рассчитываю подходящие районы",Quest=Agenda.Primary} : wait;
    }

    private ActionPlan Conversation(Snapshot s)
    {
        var contact=provider!;
        var ui=s.Ui;
        if(ui.Pane==Pane.None)
        {
            bool changed=dialogQuest>0 && s.Status(dialogQuest) is Stage.Active or Stage.Rewarded;
            if(!changed && s.Time<dialogUntil) return Hold(s,"жду диалога или изменения журнала",dialogQuest);
            if(dialogQuest!=0 && s.Status(dialogQuest)==Stage.Absent)
                return new(Op.Stop,"приём не подтверждён журналом",dialogQuest);
            travel.Complete();
            provider=null;
            dialogQuest=0;
            return new(Op.Wait,"обновить предложения");
        }
        attempts.Remove(contact.Key+":"+Op.Interact);
        if(s.Sources!.All(p=>p.Id!=contact.Live!.Id || !p.Reach || District!=null && !contact.At.Matches(p)))
            return new(Op.Stop,"источник диалога исчез");
        int id=ui.Pane==Pane.Gossip ? (ui.TurnIns??[]).Where(s.CanTurnIn)
            .OrderByDescending(q=>q==Agenda.Primary).FirstOrDefault():ui.Quest;
        if(ui.Pane==Pane.Gossip && id==0)
            id=District?.Offer(s,contact.Quest)??(ui.Offers??[]).FirstOrDefault(s.CanAccept);
        if(District!=null && id>0 && !s.CanTurnIn(id) &&
            (!District.CanTake(s,id) || ui.Pane==Pane.Offer && dialogQuest!=0 && id!=dialogQuest)) id=0;
        if(id>0 && (s.CanAccept(id) || s.CanTurnIn(id)))
        {
            dialogQuest=id;
            return HandleWindow(s);
        }
        if(s.Time<dialogUntil) return Hold(s,"сверяю предложения с журналом");
        if(ui.Pane==Pane.Other || ui.Pane==Pane.Loot) return new(Op.Stop,"постороннее окно при поиске заданий");
        if(District!=null) dialogQuest=0;
        discovery.CheckLater(contact.Key,s.Time+90);
        return Once(s,new(Op.Close,"источник проверен, новых заданий нет",ui.Quest),contact.Key);
    }

    private ActionPlan? CheckJournal(Snapshot s)
    {
        string state=$"{s.Hunt}/{s.Delivery}/{s.Rite}/{s.Chief}/{s.Meat}/{s.Feathers}/{s.Belts}/{s.Heads}";
        if(state!=signature){lastChange=s.Time;signature=state;visited.Clear();}
        if(s.Moving && visited.Add(((int)MathF.Floor(s.Pos.X/25),(int)MathF.Floor(s.Pos.Y/25))))
            lastChange=s.Time;
        foreach(int q in Quests)
        {
            var phase=s.Status(q);
            if(phase==Stage.Failed) return new(Op.Stop,"задание провалено",q);
            if(phase==Stage.Unknown) return Hold(s,"нет достоверного журнала",q);
            if(phase==Stage.Rewarded)
            {
                settled.Add(q);
                if(dialogQuest==q) dialogQuest=0;
            }
            else if(phase is Stage.Active or Stage.Ready)
            {
                if(active.Add(q) && q==dialogQuest) dialogQuest=0;
                vanished.Remove(q);
            }
            else if(active.Contains(q) && !settled.Contains(q))
            {
                vanished.TryAdd(q,s.Time);
                return s.Time-vanished[q]>12 ? new(Op.Stop,"исчезновение без подтверждения награды",q)
                    : Hold(s,"проверяю историю наград",q);
            }
            else if(q is 757 or 3376) return new(Op.Stop,"нет задания для похода",q);
        }
        return Quests.All(settled.Contains)?new(Op.Done,"сдачи подтверждены историей"):null;
    }
    private ActionPlan Fight(Snapshot s,Actor? enemy)
    {
        travel.Interrupt();
        dangerAt??=s.Time;
        // Combat and loot flags are independent. The missing-attacker timeout starts
        // on disappearance, even if the preceding fight took longer than six seconds.
        if(enemy==null) unseenSince??=s.Time;
        else unseenSince=null;
        if(enemy!=null && druid.Finish(s,enemy) is { } finish) return finish;
        if(enemy!=null && druid.CoverHeal(s,enemy) is { } cover) return cover;
        var heal=druid.Recover(s,true);
        if(heal!=null) return heal;
        if(enemy==null) return s.Time-unseenSince>6 && !s.Guarding ? new(Op.Stop,"бой без наблюдаемого противника") : Hold(s,"ищу нападающего");
        pulls.Remove(enemy.Id);
        return druid.Fight(s,enemy,true);
    }
    private ActionPlan Hold(Snapshot s,string reason,int quest=0)
    {
        travel.Interrupt();
        return new(s.Moving?Op.Halt:Op.Wait,reason,quest);
    }
    private ActionPlan Engage(Snapshot s,Actor near,int[] unfinished)
    {
        if(s.Work!=null && s.SpareMeal)
            return readiness.Break(s,travel,true)??Hold(s,"жду безопасной возможности поесть");
        travel.Interrupt();
        if(s.Moving) return new(Op.Halt,"остановка перед применением");
        if(s.Work!=null && s.MissingBuff) return Hold(s,"перед боем проверяю защитные эффекты");
        if(s.Work!=null && druid.Loading) return Hold(s,"проверяю поверхность для отхода");
        pulls.TryAdd(near.Id,s.Time);
        if(s.Time-pulls[near.Id]>5)
        {
            travel.Defer("hunt"+near.Id,s.Time+20);
            pulls.Remove(near.Id);
            return new(Op.Wait,"нет контакта, меняю цель");
        }
        var cmd=druid.Fight(s,near,false);
        if(s.Work!=null) cmd=cmd with {Quest=IntentPlanner.For(near,s,unfinished)};
        if(cmd.Op==Op.Cast)
        {
            if(s.Work!=null)
            {
                var forecast=BattleForecast.Estimate(s,near,Memory);
                var problem=BattleForecast.Refuse(s,near,forecast);
                if(problem==null)
                {
                    forecast=forecast with {Exit=druid.Prepare(s,near,strategy)};
                    if(forecast.Exit==null) problem="нет проверенного пути отхода";
                    else if(!forecast.Fits(s,near)) problem="нужно подготовиться к бою";
                }
                if(problem!=null)
                {
                    travel.Defer("hunt"+near.Id,s.Time+45);
                    pulls.Remove(near.Id);
                    pull=0;
                    return new(Op.Wait,problem,cmd.Quest,near.Id,Forecast:forecast);
                }
                cmd=cmd with {Forecast=forecast};
            }
            TrialIntent?.Bind(s,cmd.Quest,near.Entry,false);
            if(pull==0){pull=near.Id;pullExpires=s.Time+6;}
            nextContact=s.Time+.15;
        }
        return cmd;
    }

    private ActionPlan Hunt(Snapshot s,int[] unfinished)
    {
        var targets=strategy.Targets(s,unfinished,travel);
        if(pull==0 && travel.Focus?.Job!=Job.Hunt && s.Resources is { } nodes)
        {
            var options=nodes.Where(r=>QuestRanking.CanGather(s,r,travel,District) &&
                unfinished.Any(q=>s.Wants(q,r.Entry,true)));
            if(TrialIntent!=null) options=TrialIntent.Prefer(s,options);
            var node=travel.Prefer(options,r=>"resource"+r.Id,r=>r.Pos.Distance(s.Pos)+(District?.Cost(s,r.Pos)??0));
            if(node!=null)
            {
                int quest=unfinished.First(q=>s.Wants(q,node.Entry,true));
                TrialIntent?.Bind(s,quest,node.Entry,true);
                string key="resource"+node.Id;
                if(!node.Reach) return travel.Go(s,[new(Job.Gather,quest,node.Pos,node.Id,key,3)]);
                travel.Arrive(new(Job.Gather,quest,node.Pos,node.Id,key,3));
                return Once(s,new(Op.Gather,"собрать предмет задания",quest,node.Id),key);
            }
        }
        if(pull!=0 && s.Time>=pullExpires)
        {
            travel.Defer("hunt"+pull,s.Time+20);
            pull=0;
            return Hold(s,"контакт не подтверждён, прекращаю попытку");
        }
        var locked=targets.FirstOrDefault(t=>travel.ActiveKey=="hunt"+t.Id);
        var preferred=targets.FirstOrDefault();
        var near=targets.FirstOrDefault(u=>(s.Work==null || pull!=0 || preferred==null || u.Level<=s.Level || u.Level<=preferred.Level) &&(pull==0 || pull==u.Id) && (locked==null || u.Id==locked.Id) &&
            u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange);
        if(pull!=0 && near==null) return Hold(s,"жду уже выбранную цель после потери видимости");
        if(near!=null) return Engage(s,near,unfinished);
        if(targets.Length>0)
            return travel.Go(s,targets.Take(4).Select(u=>new Goal(Job.Hunt,IntentPlanner.For(u,s,unfinished),u.Pos,u.Id,"hunt"+u.Id,3.5f,s.Work==null?0:AreaIndex.LevelCost(u.Level,s.Level)+(District?.Cost(s,u.Pos,u.Id)??0))));
        // This pilot's live movement boundary is separate from the multi-map area index.
        var sites=strategy.Areas(s,unfinished).Where(g=>s.Work==null || Pilot.Inside(s.Map,g.Target,30)).ToArray();
        if(s.Work!=null && travel.Focus is {Job:Job.Search} task && unfinished.Contains(task.Quest) &&
            travel.Allowed(task.Key,s.Time))
        {
            // A moving patrol or the same cluster getting a new nearest spawn must not
            // cause two nearby searches to trade places every few seconds.
            if(task.Target.Flat(s.Pos)>=7 && !s.Units.Any(u=>u.Hostile && !u.Dead &&
                Math.Min(u.Pos.Flat(task.Target),s.Ahead(u).Flat(task.Target))<Passage.Buffer(u)) && sites.Any(g=>g.Key==task.Key))
                return travel.Go(s,[task]);
            travel.Defer(task.Key,s.Time+48);
        }
        foreach(var g in sites.Where(g=>g.Target.Flat(s.Pos)<7))
            if(travel.Allowed(g.Key,s.Time)) travel.Defer(g.Key,s.Time+48);
        if(autonomous && s.Work!=null && sites.Length==0) return NoApproach(s);
        return travel.Go(s,sites);
    }
    private ActionPlan? Treasure(Snapshot s)
    {
        // Look all around, including behind the player. Never chase a vanished or occupied container.
        var current=travel.Focus?.Job==Job.Cache;
        if(pull!=0 || s.Slots<1 || s.Hp<85 || s.Mana<45 || s.Camp?.Kitchen?.Open==true ||
            travel.Focus?.Job is Job.Hunt or Job.Loot or Job.Gather)
        {
            if(current) travel.Complete();
            return null;
        }
        var cache=travel.Prefer((s.Resources??[]).Where(r=>r.Cache && (TrialIntent?.Allows(IntentKind.Cache,r.Id)??true) && travel.Allowed("cache"+r.Id,s.Time) &&
            r.Pos.Distance(s.Pos)<=45 && !Passage.Unsafe(s,r.Pos) && !s.Units.Any(u=>u.Hostile &&
                !u.Dead && u.Pos.Flat(r.Pos)<Passage.Buffer(u))),r=>"cache"+r.Id,r=>r.Pos.Distance(s.Pos));
        if(cache==null)
        {
            if(current) travel.Complete();
            return null;
        }
        var key="cache"+cache.Id;
        var target=new Goal(Job.Cache,0,cache.Pos,cache.Id,key,3);
        if(!cache.Reach) return travel.Go(s,[target]);
        travel.Arrive(target);
        return Once(s,new(Op.Gather,"открыть ящик или сундук",Id:cache.Id),key);
    }

    private ActionPlan Collect(Snapshot s,Actor loot)
    {
        string key="loot"+loot.Id;
        int q=IntentPlanner.For(loot,s);
        if(!loot.Reach) return travel.Go(s,[new(Job.Loot,q,loot.Pos,loot.Id,key,3)]);
        return Once(s,new(Op.Interact,"открыть свою добычу",q,loot.Id),key);
    }
    private static string NpcKey(int q,bool turn)=>turn ? "return"+q : "get"+q;
    private ActionPlan Meet(Snapshot s,int[] ids,bool turn)
    {
        List<Goal> options=[];
        foreach(int id in ids)
        {
            var spec=World.Quest(id);
            var npc=turn?spec.Receiver:spec.Giver;
            string key=NpcKey(id,turn);
            var live=s.Units.Where(u=>!u.Dead && u.Entry==npc.Entry && !u.Hostile).MinBy(u=>s.Pos.Distance(u.Pos));
            if(live is {Reach:true})
            {
                var cmd=Once(s,new(Op.Interact,turn?"открыть сдачу":"проверить предложение",id,live.Id),key);
                if(cmd.Op==Op.Interact) {dialogQuest=id;dialogUntil=s.Time+1.2;}
                return cmd;
            }
            if(live==null && s.Pos.Distance(npc.Pos)<4) { travel.Defer(key,s.Time+15);continue; }
            options.Add(new(turn?Job.HandIn:Job.PickUp,id,live?.Pos??npc.Pos,live?.Id??0,key,3.7f));
        }
        return travel.Go(s,options);
    }
    private ActionPlan Once(Snapshot s,ActionPlan action,string goal)
    {
        travel.Interrupt();
        if(s.Moving) return new(Op.Halt,"остановка для взаимодействия");
        var key=goal+":"+action.Op;
        var (tries,next)=attempts.GetValueOrDefault(key);
        if(s.Time<next) return new(Op.Wait,"ожидание эффекта",action.Quest);
        if(tries>=3)
        {
            attempts.Remove(key);
            travel.Defer(goal,s.Time+20);
            if(action.Op is Op.Close or Op.Claim) return new(Op.Stop,"нет подтверждения диалога");
            return new(s.Ui.Pane==Pane.None?Op.Wait:Op.Close,"нет эффекта, отложить повтор",action.Quest);
        }
        provisional=(s.Seq,key,(tries,next));
        attempts[key]=(tries+1,s.Time+(action.Op==Op.Interact?1.5:.9));
        return action;
    }
    private ActionPlan HandleWindow(Snapshot s)
    {
        var ui=s.Ui;
        if(ui.Pane==Pane.Loot && gathered!=0 && ui.LootId==gathered && s.Time<=gatherUntil+3)
            return Once(s,new(Op.TakeLoot,"забрать содержимое объекта",Id:gathered),"resource"+gathered);
        if(ui.Pane==Pane.Loot && ui.LootId!=0 && s.Units.FirstOrDefault(u=>u.Id==ui.LootId && u.OwnLoot && u.Dead) is { } own)
            return Once(s,new(Op.TakeLoot,"подобрать добычу",IntentPlanner.For(own,s),ui.LootId),"loot"+ui.LootId);
        var id=dialogQuest;
        if(id==0 || provider==null && !Quests.Contains(id)) return Hold(s,"постороннее окно");
        bool turn=Ready(s,id);
        string key=NpcKey(id,turn);
        Op op=ui.Pane switch
        {
            Pane.Gossip when turn && ui.TurnIns?.Contains(id)==true => Op.SelectTurnIn,
            Pane.Gossip when !turn && ui.Offers?.Contains(id)==true => Op.SelectOffer,
            Pane.Offer when ui.Quest==id && s.Status(id)==Stage.Absent => Op.Accept,
            Pane.Progress when ui.Quest==id && turn => Op.Continue,
            Pane.Reward when ui.Quest==id && turn => Op.Claim,
            _ => Op.Wait
        };
        if(District!=null && op is (Op.SelectOffer or Op.Accept) && !District.CanTake(s,id)) op=Op.Wait;
        if(op==Op.Wait)
        {
            if(s.Time<dialogUntil) return Hold(s,"сверка диалога",id);
            travel.Defer(key,s.Time+18);
            return Once(s,new(Op.Close,"нет подходящей операции",id),key);
        }
        Choice? reward=null;
        if(op==Op.Claim && ui.Rewards!=0)
        {
            if(s.Slots<1) return new(Op.Stop,"нет места для награды",id);
            reward=ui.Choices?.Where(c=>c.Usable && c.Item>0 && c.Index>=1 && c.Index<=ui.Rewards)
                .OrderByDescending(c=>c.Score).ThenBy(c=>c.Index).FirstOrDefault();
            if(reward==null || ui.Choices?.Length!=ui.Rewards || ui.Choices.Any(c=>c.Item<=0))
                return s.Time<dialogUntil+3?Hold(s,"сверяю предметы",id):new(Op.Stop,"не удалось подтвердить награду",id);
        }
        var result=Once(s,new(op,turn?"подтверждение сдачи":"приём задания",id,
            Reward:reward?.Index??0,Item:reward?.Item??0),key);
        if(result.Op==op && provider==null) dialogUntil=s.Time+1.2;
        return result;
    }
}
