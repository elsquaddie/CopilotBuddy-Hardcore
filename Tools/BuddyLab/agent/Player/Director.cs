internal sealed partial class Director(bool includeDelivery, bool offline=false,bool rite=false,bool campOnly=false,bool secondary=false,bool autonomous=false,CombatExperience? experience=null)
{
    internal bool ServiceVisit {get;init;}
    internal LocalServicePlan? Services {get;private set;}
    internal TrialIntent? TrialIntent {get;init;}
    internal TrialEconomy? Economy {get;init;}
    internal CampaignPlan? Campaign {get;init;}
    internal TrialGrowth? Growth {get;init;}
    public QuestAgenda Agenda {get;init;}=new();
    private readonly FieldFallback fallback=new();
    private readonly ExperienceGrounds grounds=new(offline:offline);
    private readonly ExperienceHunt hunting=new();
    // A supervised field visit can track quest progress without enabling
    // unattended trade, training or cache collection.
    private QuestEligibility? fieldRules;
    private readonly QuestEligibility? trialRules;
    internal bool FieldQuests
    {
        get=>fieldRules!=null;
        init
        {
            if(!value) return;
            fieldRules=trialRules??QuestEligibility.Load();
            strategy.Atlas=discovery.Atlas=grounds.Atlas=new FieldAtlas();
            camp.KeepVisits=true;
            Services=new(LocalServiceCatalog.Sites.Where(site=>site.Lessons.Length>0).ToArray());
            discovery.OfferAllowed=CanTake;
            if(offline) discovery.OfferDeferred=(s,q)=>Expedition?.Deferred(s,q)==true;
            progress.RequireObjective=true;
        }
    }
    private bool CanTake(Snapshot s,int id)=>CanTake(s,id,true);
    private bool CanTake(Snapshot s,int id,bool execution)
    {
        if(!s.CanAccept(id) || discovery.Unconfirmed(id) || execution && !TripCanTake(s,id)) return false;
        if(fieldRules==null) return true;
        if(Agenda.Removed(id)) return false;
        if(s.Ui.Pane==Pane.Offer && s.Ui.Quest==id ||
            s.Ui.Pane==Pane.Gossip && s.Ui.Offers?.Contains(id)==true)
            return fieldRules.RejectOffer(s,id)==null;
        return fieldRules.CanStartTimer(s,id) && fieldRules.Reject(s,id)==null;
    }
    internal OpenAiStrategy? Advisor {get=>discovery.Advisor;init=>discovery.Advisor=value;}
    internal NeuralPolicy? Neural {get;init;}
    internal Terrain? Ground(Snapshot s)=>druid.Ground(s);
    internal CampaignStrategy? FieldStrategy {get;init;}
    internal float? FieldRemaining=>travel.Remaining;
    internal FieldAtlas? Atlas=>strategy.Atlas;
    internal Point[] FieldPath=>travel.Path;
    internal int[] PreviousJournal {get;init;}=[];
    internal int[] Withdrawn=>Agenda.Withdrawn;
    private long reconciled=-1;
    internal void ReconcileJournal(Snapshot s)
    {
        if(!FieldQuests || s.Seq<=reconciled || s.Journal==null || s.Completed==null) return;
        reconciled=s.Seq;
        int previous=Agenda.Primary;
        Agenda.Reconcile(s,PreviousJournal);
        if(previous!=0 && previous!=Agenda.Primary)
        {
            pull=0;
            if(travel.Focus?.Quest==previous) travel.Complete();
        }
    }
    private bool TrackQuests=>autonomous || FieldQuests;

    // The local simulator supplies a catalogue and a preloaded index. It runs the
    // Auto decision path without advancing game time during background queries.
    private readonly TrialTour? itinerary;
    internal Director(int map,Listing[] catalog,AreaIndex index,QuestAgenda agenda,CombatExperience memory,TrialTour? tour,
        QuestDistrict? district=null,QuestEligibility? trialRules=null)
        :this(false,true,true,autonomous:true,experience:memory)
    {
        this.trialRules=trialRules;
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
    internal FieldEpisodes episodes {get;init;}=new();
    private readonly FieldRecovery recovery=new();
    private readonly Discovery discovery=new();
    private QuestDistrict? District=>strategy.District;
    private readonly Camp camp=new();
    private Opportunity? provider;
    private Opportunity? claimedObject;
    private readonly QuestObjects objects=new();
    private ulong pull,gathered;
    private int pullQuest;
    private double gatherUntil;
    private Point? campOrigin;
    private double? safeSince;
    private int homeAttempts;
    private double pullExpires;
    private ActionPlan? openingWrath;
    private bool sawWrath;
    private bool recovering;
    private double nextDrink,nextFood,checkBodiesUntil;
    private double? parkingLootUntil;
    private (ulong body,double until)? lootMana;
    private double mergeAfter,bagReadback;
    private ulong openedLoot,discardedLoot;
    private double lootAttempt;
    private double? unseenSince;
    private readonly Dictionary<int,double> gear=[];
    private (Upgrade target,double until)? equipping;
    private (long seq,string key,(int tries,double next) previous)? provisional;
    private double spellSent=-10;
    private readonly HealStartup healing=new();
    private int beforeMana;
    private bool spellStarted;
    private ulong attackPending;
    private string? rejected;
    private double rejectedSince;
    private (Op op,int quest,ulong id,int item,int map,Point origin,double since,double last)? declined;

    internal string Declined(Snapshot s,ActionPlan action)
    {
        // A single refused proposal costs no attempt. Only a persistent
        // conflict at the same location warrants changing the route.
        if(declined is not { } d || d.op!=action.Op || d.quest!=action.Quest || d.id!=action.Id ||
            d.item!=action.Item || d.map!=s.Map || s.Time-d.last>2 || d.origin.Distance(s.Pos)>3)
            declined=(action.Op,action.Quest,action.Id,action.Item,s.Map,s.Pos,s.Time,s.Time);
        else if(s.Time-d.since>=1)
        {
            declined=null;
            return Divert(s,action);
        }
        else declined=d with {last=s.Time};
        return "переоценка · условия действия изменились · "+action.Op;
    }

    private string Divert(Snapshot s,ActionPlan action)
    {
        double retry=s.Time+12;
        if(action.Op==Op.Equip) gear[action.Item]=retry;
        if(action is {Op:Op.EquipBag,Pouch:{ } pack}) camp.DeferBag(pack,retry);
        if(action.Id!=0)
        {
            if(action.Op==Op.Gather) travel.Defer((action.Quest==0?"cache":"resource")+action.Id,retry);
            if(action.Op==Op.Interact)
            {
                travel.Defer("loot"+action.Id,retry);
                discovery.DeferContact(action.Id,retry);
            }
            if(action.Op==Op.Cast || action.HuntApproach) travel.Defer("hunt"+action.Id,retry);
        }
        if(action.Op==Op.Walk || action.Id!=0 && travel.Focus?.Id==action.Id)
        {
            if(travel.ActiveKey is { } key) travel.Defer(key,retry);
            else travel.Interrupt();
        }
        recovery.Reconsider(s);
        return "повторный отказ · ищу другой подход · "+action.Op;
    }

    private ActionPlan? Acknowledge(Snapshot s)
    {
        if(s.Last is not { } r) return null;
        var action=r.Command;
        if(offline && action.Trade!=null && Trades!=null) return null;
        if(action.Op==Op.MergeWater && r.Effect!="stale")
        {
            mergeAfter=r.At+(r.Issued?1:15);
            if(r.Issued) bagReadback=r.At+.45;
        }
        if(action.Op==Op.MakeRoom && r.Effect!="stale" && r.Effect!="held")
        {
            discardedLoot=action.Id;
            bagReadback=r.At+.55;
        }
        if(action.Op==Op.TakeLoot && r.Issued)
        {
            openedLoot=action.Id;
            lootAttempt=r.At;
        }
        if(action.Op==Op.LeaveLoot && r.Issued)
        {
            travel.Defer("loot"+action.Id,r.At+20);
            travel.Defer("resource"+action.Id,r.At+20);
        }
        druid.Sent(s,r);
        healing.Sent(s,r);
        readiness.Sent(s,r);
        if(r.Issued)
        {
            declined=null;
            if(action is {Op:Op.Cast,ExperiencePull:true}) extraHuntAt=r.At+5;
            if(action is {Op:Op.Cast,Forecast:not null})
            {
                if(roadFight?.id==action.Id) roadFight=null;
                if(preparing?.id==action.Id) preparing=null;
                pulls.TryAdd(action.Id,r.At);
                openingWrath=!sawWrath && pull==action.Id && s.Vitals?.Skills.Any(k=>
                    k.Base==5176 && k.Rank==action.Spell && k.CastMs>0)==true ? action : null;
            }
            // A close receipt only confirms dispatch. Conversation keeps ownership
            // until the pane disappears and Once bounds retries on unchanged UI.
            if(action is {Op:Op.Close,Id:>0} && provider?.Live?.Id==action.Id)
                dialogUntil=r.At;
            rejected=null;
            if(action.Op==Op.Fish)
            {
                fishingUntil=r.At+24;
                nextFishing=r.At+300;
                beforeFishing=s.Fishing?.BagCount??-1;
            }
            if(action.Op==Op.Reel)
            {
                gathered=action.Id;
                gatherUntil=r.At+3;
                fishingUntil=gatherUntil;
            }
            if(action.Op==Op.UseQuestItem)
            {
                itemAttempt=(action.Quest,r.At);
                travel.Complete();
            }
            // TrialGrowth owns the timed transfer and verifies the actual inn.
            // Do not start a second tracker based on minimum travel distance.
            if(Growth==null || action.Op!=Op.Hearth) discovery.Dispatched(s,r);
            if(action.Op==Op.Claim)
                claimedObject=provider is {Return:true,Live.Object:true} p0 && p0.Quest==action.Quest?p0:null;
            if(s.Returning && action.Op==Op.Hearth) homeAttempts++;
            camp.Dispatched(s,r);
            if(action.Op is Op.VisitTrainer or Op.VisitVendor or Op.VisitInn or Op.Gather or Op.Hearth) travel.Complete();
            if(action.Op is Op.Cast or Op.Heal)
            {
                spellSent=r.At;
                attackPending=action.Op==Op.Cast?action.Id:0;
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
        if(action is {Op:Op.EquipBag,Pouch:{ } bag} && r.Effect=="bag-changed")
        {
            camp.DeferBag(bag,r.At+5);
            return null;
        }
        if(action.Op==Op.Equip)
        {
            pendingWear=null;
            // Inventory may have changed before dispatch. Allow its next scan
            // without charging a failed quest/service attempt or blocking travel.
            if(r.Effect=="gear-changed") gear[action.Item]=r.At+2;
            return null;
        }
        if(action.Op==Op.Interact){provider=null;dialogQuest=0;}
        if(action.Op==Op.Cast && action.Forecast!=null)
        {
            if(pull!=action.Id) return null;
            if(sawWrath && openingWrath?.Id==pull && pull==action.Id && s.Time<nextContact &&
                r.Effect is "face" or "target" or "stale" or "held") return null;
            // Targeting, facing and discarded requests are not a pull.
            // Preparation has a wall-clock deadline even if every request
            // is dropped. Only an issued cast consumes a contact attempt.
            pull=0;
            nextContact=0;
            if(roadFight?.id==action.Id && r.Effect is not ("face" or "target")) roadFight=null;
            if(r.Effect=="exit-blocked")
            {
                if(s.Units.FirstOrDefault(x=>x.Id==action.Id && !x.Dead && x.Free) is {} blocked)
                    return RecheckExit(s,blocked,action.Quest,false);
                pulls.Remove(action.Id);
                return new(Op.Wait,"проверка поверхности закрыла путь отхода",action.Quest,action.Id);
            }
        }
        if(FieldProgress.Dropped(s)) return null;
        if(action.Op==Op.LightCampfire)
        {
            camp.FireDeclined();
            return null;
        }
        if(action.Op is Op.Cast or Op.Melee or Op.Focus or Op.Walk or Op.Heal or Op.Stomp or Op.Escape or Op.Kite or Op.CloseRange) return null;
        string key=$"{action.Op}/{action.Quest}/{action.Id}";
        if(rejected!=key){rejected=key;rejectedSince=s.Time;}
        if(s.Time-rejectedSince>8 && !s.Combat && !s.Units.Any(u=>u.Attacker))
        {
            if(!FieldQuests) return new(Op.Stop,"исполнитель не смог выполнить действие · "+r.Effect,action.Quest);
            rejected=null;
            return Hold(s,Divert(s,action)+" · "+r.Effect,action.Quest);
        }
        return null;
    }

    private bool AwaitSpell(Snapshot s)
    {
        if(s.Casting || s.Vitals is { } v && (v.Mana<beforeMana || v.Gcd)) spellStarted=true;
        // Some clients expose a false GCD for one or more frames after an instant cast.
        return s.Time-spellSent<(spellStarted?1.42:HealStartup.StartWindow);
    }
    private readonly IntentPlanner strategy=new(rite,includeDelivery,experience);
    private readonly HashSet<int> active=[],settled=[];
    private readonly Dictionary<string,(int tries,double next)> attempts=[];
    private readonly Dictionary<int,double> vanished=[];
    private readonly Dictionary<ulong,double> pulls=[];
    private double? dangerAt;
    private ulong objectChannel;
    private double lastTime=-1,lastChange,dialogUntil,nextContact;
    private readonly HashSet<(int,int)> visited=[];
    private long lastSeq=-1;
    private readonly ProposalWindow proposals=new();
    internal ActionPlan Prepared(Snapshot s,ActionPlan plan)
    {
        if(s.Seq!=lastSeq) return plan;
        if(FieldQuests) episodes.Select(s,Agenda.Primary);
        if(plan.Op is Op.SelectOffer or Op.Accept && fieldRules?.RejectWork(s,plan.Quest)=="red")
            plan=plan with {DeferredOffer=true};
        var final=episodes.Describe(s,plan);
        episodes.Budget.Plan(s,final,travel.Focus,travel.Remaining);
        return proposals.Keep(s.Seq,final);
    }
    private int dialogQuest;
    private string signature="";
    public void Warm(Snapshot s)=>druid.Warm(s);
    internal void Prime(int map,AreaIndex index)=>strategy.Prime(map,index);
    public int Replans=>travel.Replans;
    internal Goal? Destination=>travel.Focus;
    internal int QuestPickups=>objects.Confirmed;
    internal bool Retiring=>druid.Retreating;
    public long Plans=>strategy.Count;
    private int[] Quests=>strategy.Quests;
    private static bool Ready(Snapshot s,int id)=>s.CanTurnIn(id);
    public ActionPlan Step(Snapshot s)
    {
        if(s.Seq<=lastSeq || s.Time<lastTime || !double.IsFinite(s.Time)) return new(Op.Wait,"устаревший снимок");
        if(offline && Expedition?.Stopped==true)
        {
            Expedition.Stop();
            return new(Op.Stop,"ручная остановка похода");
        }
        if(offline && Expedition!=null)
        {
            camp.TripKitchen=Expedition.Enabled && Trades!=null;
            travel.ExpeditionSteps=Expedition.Enabled && Atlas?.Tasks is {Selected:null,Waiting:null};
            // In expedition trials the simulation may synchronize the index
            // between ticks. Do not block an attack behind the fallback scan.
            grounds.Background=Expedition.Enabled;
            if(Atlas!=null)
            {
                Atlas.Tasks.Journey.TerrainEnabled=Expedition.Enabled;
                Atlas.Tasks.Journey.TerrainRevision=Expedition.Version;
            }
            if(s.Combat || s.Blocked || s.Dead || s.LinkRecovering || s.Guarding || s.Returning || s.Parking ||
                s.Units.Any(u=>u.Attacker && !u.Dead || u.OwnLoot && u.Dead) ||
                Atlas?.Tasks is {Selected:not null} or {Waiting:not null})
                Expedition.Interrupt("defense, loot, manual or unavailable");
        }
        travel.Share(Agenda);
        Agenda.Priority=null;
        if(offline && TrialIntent!=null)
        {
            TrialIntent.Observe(s,Agenda,Economy!=null && !recovering);
            if(TrialIntent.Current?.Choice.Kind==IntentKind.Stop) return new(Op.Stop,"остановка испытания");
        }
        var action=Decide(s);
        if(action.Op is Op.OpenAid or Op.MakeBandage)
            action=action with {DeferredBodies=s.Units.Where(u=>u.OwnLoot && episodes.Deferred(u,s.Time))
                .Select(u=>u.Id).ToArray()};
        if(FieldQuests && pull==0 && action is {Op:Op.Walk,GuardedSource:0,HuntApproach:false} &&
            travel.Focus is {Job:Job.Vendor or Job.Water or Job.Trainer or Job.HandIn or Job.PickUp or
                Job.Bag or Job.Inn or Job.Search or Job.Gather} leg &&
            OpenPassage(s,leg,action) is {} passage)
            action=passage;
        if(FieldQuests && s.Seq==lastSeq && !s.Blocked) hunting.Track(s,action);
        if(TrackQuests && !s.Combat && !s.Dead && !s.Blocked && !s.Units.Any(u=>u.Attacker && !u.Dead))
            Agenda.Save(s.Time);
        return Prepared(s,action);
    }
    private readonly FieldMedicine medicine=new();
    private ActionPlan Decide(Snapshot s,bool defenseOnly=false)
    {
        if(s.Time<lastTime || s.Seq<=lastSeq || !double.IsFinite(s.Time)) return new(Op.Wait,"устаревший снимок");
        if(s.Blocked || s.LinkRecovering || s.Dead || preparing is {} aim && aim.map!=s.Map)
        {
            roadFight=null;
            preparing=null;checkingExit=null;
            pull=0;nextContact=0;
        }
        if(!s.Moving || defenseOnly || s.Combat || s.Blocked || s.LinkRecovering || s.Dead ||
            s.Units.Any(u=>u.Attacker && !u.Dead)) stopping=null;
        travel.EnterMap(s.Map);
        if(s.Last is {} receipt && !proposals.Accept(receipt,lastSeq))
            s=s with {Last=null};
        if(offline && Expedition!=null) Trades?.Observe(s);
        if(FieldQuests && !defenseOnly) Agenda.Resume(s,episodes.Budget);
        episodes.Observe(s,Agenda.Primary,travel.Focus,travel.Remaining);
        if(FieldQuests) episodes.Service(camp.ObserveService(s,travel.Focus,travel.Remaining));
        if(!defenseOnly)
        {
            if(s.Combat || s.Casting || s.LinkRecovering || s.Ui.Pane!=Pane.None ||
                s.Units.Any(u=>u.Attacker && !u.Dead) || s.Bag is {Eating:true} or {Drinking:true} ||
                travel.Focus?.Job==Job.Loot || episodes.Diverted)
                progress.PauseSearch(s);
            if(s.Units.Any(u=>u.OwnLoot && episodes.Deferred(u,s.Time)))
                s=s with {DeferredLoot=s.Units.Where(u=>u.OwnLoot && episodes.Deferred(u,s.Time)).Select(u=>u.Id).ToArray()};
        }
        var ack=Acknowledge(s);
        objects.Observe(s,travel);
        lastTime=s.Time;
        lastSeq=s.Seq;
        Services?.Observe(s,travel);
        bool serviceArea=offline && autonomous && s.Local is { } local &&
            LocalServiceCatalog.Contains(s.Map,s.Zone,s.Pos,local.City);
        if(s.Dead || s.Hp<=0 || !serviceArea && !(itinerary?.Valid(s.Map,s.Zone)??Pilot.Supported(s.Map,s.Zone)) || s.Level<1)
            return new(Op.Stop,"нет подходящего профиля для персонажа или зоны");
        if(s.Blocked || s.Units.Length>256 || !serviceArea && !(itinerary?.Contains(s.Map,s.Pos)??Pilot.Inside(s.Map,s.Pos)))
            return new(Op.Stop,"недостоверный снимок или недоступно управление");
        if(!defenseOnly && Atlas?.Observe(s,druid.Retreating)==true) priorities.Restart();
        if(episodes.Released.Count>0) ForgetRespawnedBodies();
        if(episodes.Replan && travel.Focus?.Job is Job.Hunt or Job.Search or Job.Gather or Job.Loot)
            travel.Interrupt();
        if(ack!=null && !s.Guarding && !s.Combat && !s.Units.Any(u=>u.Attacker)) return ack;
        if(s.Work!=null && s.ForecastPositions==null) s=patrols.Update(s);
        if(s.Work!=null && TrackQuests) Memory.Observe(s,druid.Retreating);
        camp.ObserveLevel(s);
        readiness.Observe(s);
        strategy.Observe(s);
        var threat=druid.Threat(s);
        bool fighting=threat!=null || s.Combat;
        if(FieldQuests || defenseOnly) druid.Response.Observe(s,fighting);
        if(threat!=null || s.Combat)
        {
            preparing=null;
            checkingExit=null;
            // Contact is confirmed even if the first response is a heal or control.
            roadFight=null;
            reposition=null;
            if(pull!=0) pulls.Remove(pull);
            pull=0;
            nextContact=0;
        }
        if(s.Combat || s.Mana>=90 || manaWait is { } pendingTarget && !s.Units.Any(u=>u.Id==pendingTarget.target))
            manaWait=null;
        if(!s.Calm || s.Moving || s.Casting) safeSince=null;
        if(FieldQuests && !defenseOnly && fighting && s.Medicine!=null)
        {
            medicine.Observe(s);
            if(medicine.Rescue(s) is { } potion) return potion;
        }
        bool casting=AwaitSpell(s);
        if(healing.Pending(s)) return new(Op.Wait,"жду начала произнесения лечения");
        bool fleeing=druid.Retreating;
        ActionPlan? response=null;
        if(fighting)
        {
            travel.Interrupt();
            fishingUntil=0;
            objectChannel=0;
            dangerAt??=s.Time;
            if(s.Vitals?.Stunned==true)
                return new(Op.Wait,"оглушён · проверяю снятие контроля на следующем снимке");
            if(s.Casting && s.Vitals is {CastingId:>0} life && FieldSafety.PeacefulCast(s,life.CastingId) &&
                FieldSafety.CanCancel(s,life.CastingId))
                return new(Op.CancelCast,"прервать мирное действие для защиты",Spell:life.CastingId);
            // A cast receipt precedes the observed GCD by several frames.
            // Do not let the previous swing's watchdog overwrite a new order.
            if(casting && !spellStarted && !fleeing && s.Hp>68 && !druid.Response.Imminent &&
                threat is {Elite:false} && attackPending==threat.Id && attackPending!=0 &&
                !s.Units.Any(u=>u.Attacker && !u.Dead && u.Id!=threat.Id) &&
                s.Signals?.Any(e=>e.Kind=="interrupted")!=true)
                return new(Op.Wait,"проверяю начало атаки");
            // A measured GCD or cast takes precedence over a guessed delay.
            if(druid.Response.Due || s.Vitals is {Gcd:false} && spellStarted && !s.Casting)
                casting=false;
            bool surrounded=Druid.Surrounded(s) || druid.BrokenPlan(s);
            if(!surrounded && !defenseOnly && !casting && (fleeing || druid.Response.Due) &&
                druid.LastImpact(s,threat) is {} finish) return finish;
            if(!surrounded && !casting && druid.FirstResponse(s,threat) is { } protection)
                return protection;
            if(FieldQuests && !surrounded && !defenseOnly && !casting && druid.SplitPair(s,threat) is { } separate)
                return separate;
            if(FieldQuests && !surrounded && !defenseOnly && !casting && druid.CloseRange(s,threat) is { } approach)
                return approach;
            bool stationary=defenseOnly && !FieldSafety.RecoveryExit(s);
            if(!surrounded || stationary) response=druid.Alternative(s,threat,stationary);
            if(response is {Op:not Op.Escape}) return response;
        }
        else if(druid.Response.Review && !defenseOnly)
        {
            // Orders which never reached the game must not own a vanished pane.
            // The next ordinary step reads the journal, inventory and camp again.
            if(s.Ui.Pane==Pane.None) {provider=null;dialogQuest=0;dialogUntil=0;}
            return Hold(s,"бой окончен · сверяю журнал, сумки и деньги");
        }
        else if(druid.Response.UnexplainedLoss && !s.Casting && !defenseOnly)
            return druid.Recover(s,true)??Hold(s,"снижение здоровья · проверяю источник без выбора новой цели");
        // Defense preempts dialog work. Reconcile the pane and journal after combat.
        if((!defenseOnly || FieldSafety.RecoveryExit(s)) && (response??druid.Disengage(s,threat,casting)) is { } retreat)
        {
            if(!fleeing)
            {
                travel.Complete();
                // A known pursuer owns the cooldown. Neither an identical
                // creature nor the remaining quest objectives inherit it.
                if(s.Units.Any(e=>e.Id!=0 && !e.Dead && e.Attacker))
                {
                    grounds.Reset();
                    foreach(var enemy in s.Units.Where(e=>e.Id!=0 && !e.Dead && e.Attacker))
                        travel.Defer("hunt"+enemy.Id,s.Time+120);
                }
                else
                {
                    grounds.Interrupt(s);
                    strategy.Avoid(s,s.Time+120);
                }
                dangerAt=s.Time;
                pull=0;
                nextContact=0;
            }
            return retreat;
        }
        if(threat!=null || s.Combat || s.Returning || s.Guarding) fishingUntil=0;
        if(fishingUntil>0 && s.Time<fishingUntil && s.Ui.Pane==Pane.None && s.Fishing is { } line)
        {
            if(gathered!=0 && beforeFishing>=0 && line.BagCount>beforeFishing)
            {
                fishingUntil=0;
                return Hold(s,"после подсечки предмет добавлен в сумку");
            }
            var reel=new ActionPlan(Op.Reel,"подсечь свой поплавок",Id:line.Bobber);
            if(line.Bobber!=gathered && FieldSafety.Allowed(s,reel)) return reel;
            if(line.Bobber!=0 || s.Casting || fishingUntil-s.Time>21 || gathered!=0)
                return Hold(s,"проверяю поклёвку и поступление добычи");
            fishingUntil=0;
        }
        // Start the response interval at the observed end of the object's cast.
        // A combat spell, another object or a lost source cannot extend ownership.
        if(objectChannel!=0 || s.Casting && s.Time<=dialogUntil)
        {
            bool same=threat==null && !s.Combat && provider?.Live is {Object:true} source &&
                (objectChannel==0 || source.Id==objectChannel) &&
                s.Sources?.Any(x=>x.Id==source.Id && x.Reach)==true;
            if(same && objectChannel!=0 && !s.Casting) dialogUntil=s.Time+1.2;
            objectChannel=same && s.Casting && s.Ui.Pane==Pane.None?provider!.Live!.Id:0;
        }
        if(s.Casting)
        {
            discovery.ObserveCast(s);
            if(pull!=0)
            {
                nextContact=s.Time+1.9;
                if(openingWrath is { } cast && cast.Id==pull && s.Target==pull &&
                    s.Vitals?.CastingId==cast.Spell) sawWrath=true;
            }
            return druid.DuringCast(s);
        }
        if(s.Vitals?.Stunned==true) return Hold(s,"оглушён, слежу за боем");
        if(!defenseOnly && threat!=null && druid.Kite(s,threat) is { } kite) return kite;
        if(threat!=null && s.Journal!=null && s.Target!=threat.Id && s.Hp>=69 &&
            !druid.Response.Due && s.Ui.Pane!=Pane.Other && s.Bag?.BindPrompt!=true)
        {
            if(s.Moving) return new(Op.Halt,"остановка для смены цели");
            return new(Op.Focus,"переключиться на нападающего",IntentPlanner.For(threat,s),threat.Id);
        }
        if(casting && s.Hp>=40) return new(Op.Wait,"подтверждение применения способности");
        if(threat!=null || s.Combat) return Fight(s,threat,defenseOnly);
        if(defenseOnly) return Hold(s,"защита завершена · жду изображение");
        if(dangerAt.HasValue && (s.Time-dangerAt.Value>=.3 || s.Units.Any(u=>u.Dead && u.OwnLoot)))
            checkBodiesUntil=s.Time+.75;
        dangerAt=unseenSince=null;
        if(discovery.AfterHearth(s) is { } loading)
        {
            if(!FieldQuests || loading.Op!=Op.Stop) return loading;
            travel.Complete();
            return Hold(s,loading.Reason+" · пересчитываю путь от фактического места");
        }
        if(s.Guarding && !s.Returning && s.Calm && s.Ui.Pane==Pane.None && s.Hp>=95 && s.Mana>=90 &&
            !s.Units.Any(u=>u.OwnLoot && u.Reach))
            return druid.Recover(s,false)??new(Op.Wait,"охрана · наблюдаю за окружением");
        if(FieldQuests && pull==0 && !camp.Visiting && provider==null && s.Medicine!=null &&
            (s.Medicine.Open || s.Hp<=72 || !Agenda.ReturningForReward && !camp.Committed && guardedVisit==null) &&
            medicine.Peace(s) is { } aid) return aid;
        if(s.Hp<60 && druid.Recover(s,false) is { } urgent) return urgent;
        // Stay at a just-observed objective until the source or right can
        // be reacquired. Ordinary safe travel away and defense remain possible.
        if(FieldQuests && s.LinkRecovering && !s.Moving && !s.Guarding && !s.Returning &&
            (s.Units.Any(u=>u.Dead && u.OwnLoot && u.Reach) ||
                Agenda.Primary>0 && s.Resources?.Any(r=>s.Wants(Agenda.Primary,r.Entry,true) &&
                    (s.Pos.Distance(r.Pos)<=s.OpeningRange+6 || s.Units.Any(u=>Passage.GuardsPath(s,u,r.Pos))))==true))
            return Hold(s,"жду устойчивой связи для повторной проверки цели",Agenda.Primary);
        bool live=s.Journal!=null && s.Sources!=null && s.Completed!=null;
        if(!live && CheckJournal(s) is { } check) return check;
        if(TrackQuests && live && s.Work!=null && !s.Guarding && !s.Returning)
        {
            if(FieldQuests) discovery.ObserveCamp(s);
            int previous=Agenda.Primary;
            ReconcileJournal(s);
            int pinned=episodes.Pinned(s,previous);
            Agenda.Nominate(pinned!=0?pinned:Atlas?.Tasks.Selected is {Kind:"Work"} main?main.Quest:0);
            Agenda.Observe(s,fieldRules);
            episodes.Select(s,Agenda.Primary);
            if(Agenda.Primary==0 && Agenda.Leveling && episodes.Budget.Parent is {} pending &&
                Agenda.WaitingForLevel(pending.Primary)) episodes.Budget.Leveling();
            if(FieldQuests && previous!=0 && Agenda.Primary!=previous) pull=0;
            if(previous!=0 && (Agenda.Primary!=previous || Agenda.Deliver) &&
                travel.Focus is {Job:Job.Search or Job.Hunt or Job.Gather} old && old.Quest==previous)
                travel.Complete();
        }
        if(live && !s.Guarding && discovery.Confirmation(s) is { } confirm) return confirm;
        if(offline && Expedition is {Enabled:true} && !camp.Visiting && provider==null &&
            Trades?.Continue(s) is {} trade) return trade;
        if(live && camp.Visiting && (!s.Guarding || s.Ui.Pane!=Pane.None))
            return offline && Expedition!=null?FinishTripVisit(s,Expedition):camp.FinishVisit(s);
        if(live && provider!=null && !s.Guarding) return Conversation(s);
        if(FieldQuests && live && s.Local is {City:>0} && Services!=null && (Services.Pending || !camp.Committed) && !s.Guarding && !s.Returning &&
            pull==0 && s.Hp>=85 && s.Calm && !s.Casting && (Services.Pending || !s.SpareMeal) &&
            Services.Step(s,travel) is { } lesson) return lesson;
        if(FieldQuests && s.Ui.Pane is Pane.None or Pane.Loot && !s.Returning && !s.Guarding)
        {
            if(s.Time<bagReadback) return Hold(s,"сверяю содержимое сумок");
            if(s.Ui.Pane==Pane.None && s.Time>=mergeAfter && s.Camp?.Merge is {Fits:true} merge &&
                (s.Slots<=3 || s.Calm && !s.Moving) && pull==0 && !s.LinkRecovering &&
                s.Bag is {Eating:false,Drinking:false})
            {
                if(s.Moving) return Hold(s,"остановка для объединения воды");
                var join=new ActionPlan(Op.MergeWater,"объединить одинаковую воду"){Merge=merge};
                if(FieldSafety.Allowed(s,join)) return join;
            }
        }
        if(s.Ui.Pane!=Pane.None) return HandleWindow(s);
        if(dialogQuest!=0 && s.Time<dialogUntil) return Hold(s,"жду обновления журнала",dialogQuest);
        if(!live && s.Time-lastChange>150) return new(Op.Stop,"нет продвижения задания");
        if(s.Time<nextContact) return FollowWrath(s) ?? Hold(s,"жду подтверждения контакта");
        if(objects.Pending) return Hold(s,"жду подтверждения добычи в журнале");
        if(gathered!=0 && s.Time<gatherUntil && s.Resources?.Any(x=>x.Id==gathered)==true)
            return Hold(s,"жду добычу из объекта");
        if(FieldQuests && pull==0 && s.Camp is { } bags && s.Ui.Pane==Pane.None && !camp.Visiting &&
            s.Calm && !s.Casting && !s.Guarding && !s.Returning &&
            camp.FitBag(s,bags) is { } fit) return fit;
        if(episodes.Waiting(s)) return Hold(s,"сверяю результат подбора");
        bool reserve=FieldQuests && QuestRanking.ReserveSpace(s);
        var loot=NearbyLoot(s,reserve);
        if(!s.Parking) parkingLootUntil=null;
        else parkingLootUntil??=s.Time+14;
        if(loot!=null && s.CanLoot(loot)) return Collect(s,loot);
        if(live && s.Time<checkBodiesUntil) return Hold(s,"проверяю добычу после боя");
        if(live && s.Parking && s.Returning && s.Time<parkingLootUntil && loot!=null &&
            !s.LinkRecovering && !FieldSafety.AtCamp(s) && pull==0 && s.Hp>=85 && s.Mana>=55 &&
            s.Bag is not ({Eating:true} or {Drinking:true}) && s.Pos.Distance(loot.Pos)<35 &&
            !Passage.Unsafe(s,LootSpot(s,loot),margin:2))
            return Collect(s,loot);
        if(live && travel.Focus?.Job==Job.Rest && s.Calm) travel.Complete();
        if(FieldQuests && live && pull==0 && !s.Returning && !s.Guarding && !s.Parking &&
            s.Hp>=85 && s.Mana>=55 && s.Bag is not ({Eating:true} or {Drinking:true}))
        {
            if(loot!=null) return BeforeLoot(s,loot)??Collect(s,loot);
            if(ClearLootPath(s) is { } patrol) return patrol;
            if(InspectLoot(s) is {} inspect) return inspect;
        }
        if(live && (autonomous || campOnly) && s.Hp>=76 && pull==0 && readiness.Meal(s) is { } meal)
        {
            if(meal.Op==Op.Halt) travel.Interrupt();
            return meal;
        }
        if(live && Rest(s) is { } rest) return rest;
        if(loot!=null && !s.Returning && !s.Guarding && s.Hp>=60) return Collect(s,loot);
        var heal=druid.Recover(s,false);
        if(heal!=null) {travel.Interrupt();return heal;}
        if(s.Hp<65) return Hold(s,"восстановление здоровья");
        if(live)
        {
            if(s.Returning || s.Guarding || s.Parking) roadFight=null;
            if(s.Returning) return Shelter(s);
            if(s.Guarding) return new(Op.Wait,"охрана · наблюдаю за окружением");
            // An accepted map request needs a fresh Field/MapPreference decision
            // before an earlier voluntary approach can turn into a new fight.
            var pendingTask=FieldQuests && pull==0 ? Atlas?.Tasks.Pending(s) : null;
            if(FieldQuests && pull==0 && pendingTask==null && ContinueSite(s) is {} nextGuard) return nextGuard;
            if(FieldQuests && pull==0 && pendingTask==null && roadFight is {} road)
            {
                if(s.Time<road.until && s.Map==road.map &&
                    (road.leg.Quest==0 || !Agenda.Cooling(road.leg.Quest,s.Time)) &&
                    OpenRoad(s,road.leg,road.walk,null,road.id) is {} order) return order;
                roadFight=null;
            }
            if(pendingTask is {Quest:>0} desired &&
                (s.Status(desired.Quest)==Stage.Active || s.CanTurnIn(desired.Quest))) camp.PauseTopUp(s,travel);
            if(FieldQuests && pull==0 && camp.Committed && travel.Focus?.Job is Job.Water or Job.Trainer or Job.Vendor &&
                discovery.ReturnToTown(s,travel,null,false) is {} shortcut) return shortcut;
            if(FieldQuests && pull==0 && camp.Resume(s,travel) is { } visitPlan) return visitPlan;
            if(serviceArea && pull==0)
            {
                Services??=new();
                if(Services.Step(s,travel) is { } visit) return visit;
                if(ServiceVisit) return new(Op.Done,"завершена проверка местных услуг");
            }
            if(Maintain(s) is { } upkeep) return upkeep;
            if(TrackQuests && pull==0)
            {
                if(s.MissingBuff && s.Moving && s.Calm) return Hold(s,"остановка для обновления защиты");
                if(readiness.WantsMeal(s) && !s.Calm && !Discovery.NeedsBagSpace(s) &&
                    readiness.Break(s,travel,false) is { } pause) return pause;
                if(autonomous && !reserve && s.Slots>1 && !Agenda.Deliver && !Discovery.NeedsBagSpace(s) && Treasure(s) is { } cache)
                    return cache;
            }
            if(itinerary!=null && Growth!=null) return Growth.Plan(s,travel,camp,itinerary)??itinerary.Next(s,travel);
            if(itinerary!=null && Economy?.AtShop(s,travel,camp) is { } service) return service;
            if(Campaign is {Active:true} && Agenda.Primary==0)
                return Campaign.Next(s,travel,mob=>Engage(s,mob,[]));
            var plan=itinerary?.Next(s,travel)??Field(s);
            // A strategic dead end keeps watch duty active until a fresh
            // opportunity or the next retry. Invalid input stays terminal.
            if(FieldQuests && plan.Op==Op.Stop)
            {
                travel.Complete();
                pull=0;
                return plan with {Op=Op.Done};
            }
            return plan;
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
        if(s.Parking && FieldSafety.AtCamp(s) && s.Calm)
            return Hold(s,"под охраной · жду безопасного обновления");
        bool near=s.Camp?.Shops.Any(u=>(u.Inn || u.Vendor || u.Trainer) && u.Pos.Distance(s.Pos)<24)==true;
        if(s.Calm && !s.Guarding && camp.Provision(s,travel,false,false) is { } buy) return buy;
        if(!s.Parking && (s.Guarding || near) && s.Calm && s.Hp>=90 && s.Mana>=75)
        {
            if(s.Moving){safeSince=null;return Hold(s,"останавливаюсь в лагере");}
            safeSince??=s.Time;
            return s.Time-safeSince>=(near?2.5:5)?new(Op.Done,"место проверено, поблизости нет агрессивных существ"):
                Hold(s,"проверяю безопасность места остановки");
        }
        safeSince=null;
        if((!s.Guarding || s.Parking) && !near && homeAttempts<2 && s.Bag is {CanHearth:true} bag && bag.Bind.Length>1 && bag.Bind!=bag.Area &&
            !Pilot.ZoneLabel(bag.Bind) && s.Calm && s.Ui.Pane==Pane.None)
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
                return s.Calm?Hold(s,"проверяю смену экипировки"):null;
            equipping=null;
        }
        if(s.Bag?.Wear is { } upgrade && gear.GetValueOrDefault(upgrade.Item)<=s.Time)
        {
            var swapAction=new ActionPlan(Op.Equip,upgrade.Slot==16?"улучшить оружие":"улучшить экипировку",Item:upgrade.Item);
            // An optional upgrade must pass the same gate as the executor
            // before it can interrupt movement. Reconsider on a safe frame.
            if(!FieldSafety.Allowed(s,swapAction)) return null;
            if(s.Moving || s.Vitals?.Gcd==true) return Hold(s,"готовлю смену экипировки");
            pendingWear=upgrade;
            return swapAction;
        }
        return null;
    }

    private ActionPlan? Rest(Snapshot s)
    {
        // Sit only after the nearby loot window is resolved. Re-evaluate threats every frame.
        var bag=s.Bag;
        var mana=s.Vitals;
        int Cost(int id)=>mana?.Skills.FirstOrDefault(a=>a.Base==id)?.Cost??0;
        int attack=Cost(5176),healCost=Cost(5185);
        int budget=attack*5+healCost*2+Cost(8921);
        bool reserve=mana is {Max:>0} && mana.Mana>=Math.Min(budget,mana.Max*.8);
        if(s.Hp<85 || s.Mana<75 || mana is {Max:>0} && !reserve)
            recovering=true;
        else if(s.Hp>=95 && s.Mana>=95 || FieldQuests && reserve &&
            bag is {Drinking:false,Eating:false} && !s.Guarding && !s.Returning) recovering=false;
        if(!recovering) return null;
        // On ordinary transit retain two heals and five attacks. An optional
        // extra DoT belongs to the pull budget, not the emergency reserve.
        // Keep the existing short supply/hand-in exception only on calm legs.
        bool journey=Discovery.NeedsBagSpace(s) || s.Slots<=1 && s.Camp?.Junk.Length>0 ||
            travel.Focus is {Job:Job.Vendor or Job.HandIn or Job.Trainer} destination && destination.Target.Flat(s.Pos)>90;
        int attacks=journey && s.Calm && s.Hp>=85?2:5;
        int emergency=healCost*2+Math.Max(attack*attacks,Cost(8921));
        bool spare=FieldQuests && s.Hp>=76 && mana is {Max:>0} && mana.Mana>=emergency && attack>0 && healCost>0 &&
            !s.Guarding && !s.Returning &&
            bag is {Drinking:false,Eating:false} && pull==0;
        if(spare && Readiness.CanRecoverEnRoute(s,travel,Agenda))
        {
            recovering=false;
            return null;
        }
        if(!Readiness.CanRefill(s))
        {
            if(s.Hp<76 && druid.Recover(s,false) is { } direct) return direct;
            if(TrackQuests && readiness.Break(s,travel,true) is { } back) return back;
            return Hold(s,"рядом угроза, не сажусь на отдых");
        }
        if(s.Moving || mana?.Gcd==true) return Hold(s,"подготовка к отдыху");
        if(readiness.WaitForManaTick(s,spare && s.Hp>=85 && s.Mana is >=70 and <75))
            return Hold(s,"жду естественного восстановления маны перед боем");
        if(bag is {Drink:>0,Drinking:false} && s.Mana<75 && s.Time>=nextDrink)
            return new(Op.Drink,"восполнить ману",Item:bag.Drink);
        if(bag is {Food:>0,Eating:false} && s.Hp<85 && s.Time>=nextFood)
            return new(Op.Eat,"восстановить здоровье едой",Item:bag.Food);
        if(bag is {Drinking:true} or {Eating:true}) return Hold(s,"отдыхаю до восстановления сил");
        if(s.Hp<76 && s.Mana>=55 && druid.Recover(s,false) is { } heal) return heal;
        return Hold(s,"естественное восстановление здоровья и маны");
    }

    private (int quest,double at)? itemAttempt;
    private double nextFishing,fishingUntil;
    private int beforeFishing;
    private ActionPlan? ShoreBreak(Snapshot s)
    {
        if(s.Time<nextFishing || s.Fishing is not {Bobber:0} rod) return null;
        var cast=new ActionPlan(Op.Fish,"рыбалка на безопасной стоянке",Spell:rod.Spell);
        if(!FieldSafety.Allowed(s,cast)) return null;
        foreach(float d in new[]{12f,18f})
        {
            var p=s.Pos with {X=s.Pos.X+d*MathF.Cos(s.Facing),Y=s.Pos.Y+d*MathF.Sin(s.Facing)};
            if(Waterways.Level(s.Map,p)==null || Passage.Unsafe(s,p)) return null;
        }
        return cast;
    }
    private ActionPlan? UseNearbyItem(Snapshot s)
    {
        if(itemAttempt is { } pending)
        {
            if(s.CanTurnIn(pending.quest) || s.Status(pending.quest)!=Stage.Active)
                itemAttempt=null;
            else if(s.Time-pending.at<14)
                return Hold(s,"проверяю прогресс задания после применения предмета",pending.quest);
        }
        foreach(var task in Pilot.ItemUses)
        {
            if(!s.ItemReady(task) || itemAttempt is { } last && last.quest==task.Quest && s.Time-last.at<55) continue;
            var recipient=s.Units.Where(u=>u.Entry==task.Target && !u.Dead && !u.Hostile && u.Sight &&
                !Passage.Unsafe(s,u.Pos)).MinBy(u=>u.Pos.Distance(s.Pos));
            if(recipient==null) continue;
            if(recipient.Pos.Distance(s.Pos)>task.Range)
            {
                var key="item"+recipient.Id;
                if(!travel.Allowed(key,s.Time)) continue;
                return travel.Go(s,[new(Job.Gather,task.Quest,recipient.Pos,recipient.Id,key,task.Range*.6f)]);
            }
            if(s.Moving) return Hold(s,"остановка для применения предмета задания",task.Quest);
            var action=new ActionPlan(Op.UseQuestItem,"применить предмет у цели задания",task.Quest,
                recipient.Id,Spell:task.Spell,Item:task.Item);
            if(FieldSafety.Allowed(s,action)) return action;
        }
        return null;
    }
    // Two to four drinks are a shopping reminder. They only justify a local
    // visit, never a trip through another district while out hunting.
    private bool WaterTrip(Snapshot s)=>camp.NeedsWater(s) &&
        (s.Bag?.Water<=1 || FieldSafety.AtCamp(s));

    private void MapPreference(Snapshot s,int[] work)
    {
        if(Atlas is not {} atlas || Agenda.Checking || pull!=0 || camp.Committed || s.Parking ||
            s.Casting || s.Ui.Pane!=Pane.None || s.Guarding || s.Returning || s.LinkRecovering) return;
        var tasks=atlas.Tasks;
        if(tasks.Returning)
        {
            if(travel.Focus?.Job is Job.Search or Job.Hunt or Job.HandIn or Job.Gather or Job.Recovery)
                travel.Complete();
            grounds.Release();
            Agenda.SwitchFromMap(s,0);
            tasks.Release();
        }
        if(tasks.Selected is {Quest:>0} selected && tasks.Waiting==null)
        {
            int id=selected.Quest;
            if(Agenda.Removed(id) && selected.Kind=="Work" && s.Status(id)==Stage.Absent)
                tasks.Finish("Задание убрано из журнала · Auto");
            else if(Agenda.Cooling(id,s.Time) || !(selected.Kind=="Work"?work.Contains(id):s.CanTurnIn(id)))
                tasks.Pause("жду доступного подхода");
            else if(progress.SeekReward || s.Slots<2 || WaterTrip(s)) tasks.Pause("обслуживание");
            else
            {
                if(Agenda.Primary!=id)
                {
                    travel.Complete();
                    priorities.Restart();
                    Agenda.SwitchFromMap(s,id);
                }
                tasks.Resume();
            }
        }
        if(tasks.Selected?.Kind=="Experience" && !grounds.HasSite) tasks.Finish("Район сменился · Auto");
        if(tasks.Pending(s) is not {} wanted || progress.SeekReward || s.Slots<=1 ||
            camp.NeedsWater(s) && s.Bag?.Water<2) return;
        if(wanted.Kind=="Experience")
        {
            if(!grounds.Select(s,wanted,travel,Memory))
            {
                if(s.Hp>=85 && s.Mana>=65) tasks.Reject("Район недоступен · обнови выбор");
                return;
            }
        }
        else
        {
            bool early=wanted.Kind=="Work" && Agenda.WaitingForLevel(wanted.Quest) &&
                Agenda.CanFightHere(wanted.Quest,s.Time) && District?.BlockedWork(s,wanted.Quest)==null &&
                fieldRules?.RejectWork(s,wanted.Quest)==null;
            if(!early && Agenda.Cooling(wanted.Quest,s.Time) || !tasks.Options.Any(o=>o.Stop.Key==wanted.Key) ||
                (wanted.Kind=="HandIn" ? !s.CanTurnIn(wanted.Quest) :
                 wanted.Kind!="Work" || !early && !work.Contains(wanted.Quest) || s.Status(wanted.Quest)!=Stage.Active))
            {tasks.Reject("Задача уже недоступна");return;}
            if(early) Agenda.Nominate(wanted.Quest);
            grounds.Release();
        }
        travel.Complete();
        priorities.Restart();
        guardedVisit=null;
        guardPosition=null;
        roadFight=null;
        Agenda.SwitchFromMap(s,wanted.Quest);
        tasks.Apply(s,wanted);
        tasks.Journey.Update(s,tasks,Agenda,atlas.Route,travel,strategy,CanTake,true);
    }

    private ActionPlan Field(Snapshot s)
    {
        if(s.Completed!.Length==0 && s.Level>1 && s.Hunt==Stage.Unknown)
            return Hold(s,"жду истории заданий");
        bool managed=TrackQuests && s.Work!=null;
        if(FieldQuests && managed && !campOnly && pull==0 && !s.Casting && s.Ui.Pane==Pane.None &&
            UseNearbyItem(s) is { } item) return item;
        if(FieldQuests && managed && pull==0 && recovery.Step(s,Agenda,travel,Neural,Advisor) is { } correction)
            return correction;
        if(District!=null && Agenda.Primary>0 && !Agenda.Deliver &&
            District.BlockedWork(s,Agenda.Primary) is { } blocked)
        {
            Agenda.Defer(s,blocked,90);
            travel.Complete();
        }
        var unfinished=s.Work?.Where(p=>p.Current<p.Need && (!s.CanTurnIn(p.Quest) || managed && Agenda.WorkOpen(s,p.Quest)) &&
            District?.BlockedWork(s,p.Quest)==null && fieldRules?.RejectWork(s,p.Quest)==null &&
                (!managed || Agenda.WorkOpen(s,p.Quest))).Select(t=>t.Quest).Distinct().ToArray() ??
            s.Journal!.Where(j=>j.Phase==Stage.Active && World.CombatQuest(j.Id)).Select(j=>j.Id).ToArray();
        if(Atlas!=null && managed && !campOnly && pull==0)
        {
            Atlas.Refresh(s,unfinished,Agenda,travel,strategy,fieldRules!,CanTake);
            MapPreference(s,unfinished);
            if(Atlas.Tasks.Selected is {Kind:"Work"} main && !unfinished.Contains(main.Quest) &&
                Agenda.Primary==main.Quest && !Agenda.Cooling(main.Quest,s.Time) &&
                District?.BlockedWork(s,main.Quest)==null && fieldRules?.RejectWork(s,main.Quest)==null &&
                s.Work!.Any(p=>p.Quest==main.Quest && p.Current<p.Need))
                unfinished=[main.Quest,..unfinished];
        }
        bool extraAllowed=episodes.MayDivert(s,Agenda.Primary);
        bool selectedHunt=extraAllowed && Atlas?.Tasks.Selected?.Kind=="Experience";
        bool selectedReward=Atlas?.Tasks.Selected?.Kind=="HandIn";
        bool working=FieldQuests && managed && !campOnly && unfinished.Length>0 && s.Slots>=2 &&
            !progress.SeekReward && !Agenda.ReturningForReward;
        bool transit=managed && FieldQuests && Agenda.PendingDelivery(s);
        bool rewardDue=managed && (transit || s.Journal!.Any(j=>s.CanTurnIn(j.Id) && !Agenda.Cooling(j.Id,s.Time)));
        bool idle=managed && FieldQuests && !campOnly && unfinished.Length==0 && !Agenda.Deliver &&
            !Agenda.Checking && !rewardDue;
        if(FieldQuests && !idle) fallback.Resume(s,travel,Advisor);
        campOrigin??=s.Pos;
        if(TrialIntent?.Current is {Choice.Kind:IntentKind.Review,Quest:>0} pending && pending.Quest==Agenda.Primary)
            return Hold(s,"сверяю сохранённый шаг",pending.Quest);
        if(managed && Agenda.Checking) return Hold(s,"сверяю этап основного задания",Agenda.Primary);
        progress.Primary=Agenda.Primary;
        if(FieldQuests && pull==0 && episodes.Budget.Current is {Exhausted:true,Reviewed:false} spent &&
            !s.Casting && !s.LinkRecovering && s.Calm && s.Ui.Pane==Pane.None &&
            s.Bag is not ({Eating:true} or {Drinking:true}))
            spent.Review("resume-primary","work-reward-or-route-review",Agenda.NextRetry(s));
        if(TrackQuests && pull==0 && progress.Watch(s,travel,strategy,FieldQuests?Agenda:null,
            FieldQuests?episodes.Budget.Current:null) is { } redirect)
        {
            if(FieldQuests && redirect.Quest==0) return redirect;
            if(managed && !FieldQuests && !Agenda.Deliver && (progress.SeekReward || redirect.Op==Op.Stop))
                Agenda.Defer(s,redirect.Reason,180);
            if(managed && FieldQuests) travel.Complete();
            return redirect;
        }
        bool lowWater=autonomous && WaterTrip(s);
        bool pinned=Atlas?.Tasks.Selected is {Kind:"Work"} focus && focus.Quest==Agenda.Primary;
        bool stay=FieldQuests && managed && !campOnly && !progress.SeekReward && !lowWater &&
            unfinished.Contains(Agenda.Primary) && (pinned && s.Slots>=2 || QuestRanking.InProgressHere(s,Agenda.Primary));
        bool training=autonomous && !stay && camp.NeedsTraining(s);
        // Look for a short finish before committing to a distant hand-in or
        // vendor. Keep local conversations, urgent supplies and the current hunt.
        int[] nearby=FieldQuests && managed && !campOnly && !selectedReward && !progress.SeekReward && !training && !lowWater &&
            s.Slots>=2 && s.Camp?.Shops.Any(v=>v.Vendor && v.Pos.Distance(s.Pos)<=115)!=true &&
            (Agenda.Deliver || Discovery.NeedsBagSpace(s) || s.Slots==2 && s.Camp?.Junk.Length>0)
            ? unfinished.Where(q=>(Agenda.Deliver || Agenda.Primary==0 || q==Agenda.Primary) &&
                QuestRanking.NearbyFinish(s,q)).ToArray() : [];
        bool homeDue=autonomous && !stay && nearby.Length==0 && discovery.NeedsTown(s,training,progress.SeekReward,lowWater);
        bool resupply=homeDue || autonomous && (progress.SeekReward || !stay && nearby.Length==0 && Discovery.NeedsBagSpace(s) ||
            s.Slots<=1 && s.Camp?.Junk.Length>0 || lowWater);
        if(pull==0 && (resupply || training) && travel.Focus?.Job is Job.Hunt or Job.Search or Job.Gather)
            travel.Complete();
        bool continuing=!resupply && !training && !Agenda.Deliver && travel.Focus is {Job:Job.Search or Job.Hunt or Job.Gather} field &&
            unfinished.Contains(field.Quest) && s.Slots>1 && !campOnly;
        bool serviceDue=training || resupply;
        if(offline && Expedition is {Enabled:true} plan && managed && FieldQuests && !campOnly &&
            !serviceDue && !camp.Committed && !progress.SeekReward && pull==0 && !Agenda.Checking &&
            !s.Casting && !s.MissingBuff && !s.Parking && !s.Returning && !s.Guarding && !s.LinkRecovering &&
            Atlas?.Tasks is {Selected:null,Waiting:null,Returning:false} && s.Slots>=2 &&
            ExpeditionStep(s,plan,unfinished) is {} suggested) return suggested;
        bool canPauseTrip=!s.CarefulHunt && !lowWater && s.Slots>2 && !camp.Committed && !progress.SeekReward &&
            s.Camp?.Shops.Any(shop=>shop.Reach)!=true;
        bool pickups=FieldQuests && s.Slots>=2 && s.Sources!.Any(x=>(x.Reach || x.Pos.Flat(s.Pos)<=110) &&
            (s.Journal!.Length<25 && discovery.Offered(s,x) || x.TurnIn && !x.Unavailable &&
                (x.Reach || FieldSafety.AtCamp(s) || travel.Focus?.Job==Job.HandIn)));
        Opportunity? opportunity=pickups && pull==0 ? discovery.Choose(s,!working,travel,Agenda,working:working):null;
        bool collecting=opportunity is {Return:false,Live:{ } offer} && opportunity.Local(s) && discovery.Offered(s,offer);
        bool handIn=Agenda.Deliver || transit && unfinished.Length==0 ||
            opportunity is {Return:true,Live.TurnIn:true} && opportunity.Local(s) ||
            s.CarefulHunt && (opportunity?.Return==true ||
            s.Sources!.Any(x=>x.TurnIn && x.Reach) || unfinished.Length==0 && rewardDue);
        bool free=FieldQuests && managed && !campOnly && !collecting && !handIn && !camp.Committed &&
            !s.Parking && !serviceDue && !progress.SeekReward && !Agenda.Checking && s.Slots>=2;
        bool earn=free && extraAllowed && (unfinished.Length==0 || selectedHunt) && (Agenda.Leveling || idle || s.CarefulHunt);
        if(!earn && !selectedHunt) grounds.Release();
        if(Atlas!=null && pull==0 && !campOnly && !serviceDue && managed && (grounds.HasSite || !earn))
            grounds.Preview(s,travel,Memory);
        if(selectedHunt && free && pull==0 && !readiness.WantsMeal(s) && !s.MissingBuff &&
            travel.Focus?.Job!=Job.Loot)
        {
            if(s.Pos.Flat(Atlas!.Tasks.Selected!.At)<85 &&
                PassingTarget(s,unfinished,true,true) is {} nearbyPrey) return nearbyPrey;
            if(grounds.Seek(s,travel,Memory) is {} directed) return directed;
        }
        if(FieldQuests && managed && (pull!=0 || free || !campOnly && !collecting && !handIn && canPauseTrip) &&
            PassingTarget(s,unfinished,!serviceDue,earn) is { } contact) return contact;

        if(continuing && !managed || managed && pull!=0 && Agenda.Primary!=0 && !Agenda.Deliver)
            return WorkOnQuest(s,unfinished,managed);
        bool returning=Agenda.Deliver || resupply || training || unfinished.Length==0 || s.Slots<2 ||
            !strategy.Combine(s,unfinished);
        opportunity??=discovery.Choose(s,returning,travel,managed?Agenda:null,continuing?travel.Focus:null,working);
        // A reward trip can outlive the failed search that started it. A visible
        // quest target needs no new search or detour. Keep the receiver and the
        // agenda intact and send only an already-in-range, screened opener.
        if(FieldQuests && managed && pull==0 && !campOnly && !camp.Committed && !collecting &&
            opportunity is {Return:true} delivery && delivery.Goal.Target.Flat(s.Pos)>90 &&
            !training && !lowWater && !Agenda.Checking && !s.Parking && !s.Returning && !s.Guarding &&
            !s.Combat && !s.Blocked && s.Ui.Pane==Pane.None && s.Hp>=90 && s.Mana>=85 && s.Slots>2 &&
            s.Bag is not ({Drinking:true} or {Eating:true}) && s.Travel is not ({Active:true} or {Swimming:true}) &&
            !s.Units.Any(u=>u.Attacker && !u.Dead) &&
            PassingTarget(s,unfinished,false,false,delivery.Goal.Target) is {} shot) return shot;
        if(FieldQuests && managed && !campOnly && !training && !resupply &&
            (opportunity==null || opportunity.Return && opportunity.Goal.Target.Distance(s.Pos)>110) &&
            AlongRoute(s,unfinished) is { } localWork) return localWork;
        if(continuing && opportunity==null) return WorkOnQuest(s,unfinished,managed);
        bool local=opportunity!=null && (opportunity.Local(s) ||
            campOnly && opportunity.Goal.Target.Flat(campOrigin.Value)<=205);
        if(travel.Focus is {Job:Job.PickUp or Job.HandIn} && travel.ActiveKey!=opportunity?.Key) travel.Complete();
        if(stay && !local && pull==0)
        {
            if(travel.Focus?.Job is Job.HandIn or Job.PickUp or Job.Trainer or Job.Vendor) travel.Complete();
            return WorkOnQuest(s,unfinished,true);
        }
        bool town=autonomous && s.Camp is { } here && (here.Shops.Any(v=>v.Inn) || here.Shops.Length>=2 ||
            s.Bag is { Bind.Length:>1 } home && home.Bind==home.Area && !Pilot.ZoneLabel(home.Bind));
        if(!local && !town && nearby.Length>0 && pull==0)
        {
            if(Agenda.Primary==0 || Agenda.Deliver)
            {
                var (id,reason)=QuestRanking.Choose(s,nearby,travel,strategy,FieldStrategy,fieldRules,Neural,Ground(s),Advisor);
                if(id==0 && strategy.Loading) return Hold(s,"сравниваю местную цель с дальней сдачей");
                if(id>0)
                {
                    Agenda.FinishBeforeReturn(s,id,reason);
                    travel.Complete();
                }
            }
            if(nearby.Contains(Agenda.Primary)) return WorkOnQuest(s,nearby,true);
        }
        if(!local && discovery.BeforeDeparture(s) is { } deferred) return deferred;
        if(!local && !town && !campOnly && pull==0 &&
            discovery.ReturnToTown(s,travel,opportunity,homeDue) is { } homeTrip) return homeTrip;
        bool claimHere=opportunity is {Return:true,Live:{TurnIn:true,Unavailable:false} receiver} &&
            (receiver.Reach || local && (FieldSafety.AtCamp(s) || travel.ActiveKey==opportunity.Key));
        bool sellHere=s.Slots<=3 && s.Camp is {Junk.Length:>0} market && market.Shops.Any(shop=>shop.Vendor && shop.Reach);
        if((!collecting && !claimHere || camp.Committed || s.Slots<2 || sellHere) &&
            camp.Plan(s,travel,local,!campOnly,opportunity?.Goal.Target,
                camp.TripKitchen?null:secondary?campOrigin:town?s.Pos:null) is { } service) return service;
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
        if(idle && opportunity==null && !serviceDue && pull==0 && !Agenda.Leveling &&
            s.Camp?.Shops.Any(u=>(u.Inn || u.Vendor || u.Trainer) && u.Pos.Distance(s.Pos)<24)==true &&
            Agenda.WaitForRetry(s) is {} sheltered) return sheltered;
        if(earn && !selectedHunt && s.CarefulHunt && !local && opportunity?.Return!=true && pull==0 &&
            !readiness.WantsMeal(s) && !s.MissingBuff && travel.Focus?.Job!=Job.Loot &&
            grounds.Seek(s,travel,Memory) is { } search) return search;
        if(opportunity!=null) return VisitSource(s,opportunity,managed,claimHere,unfinished);
        if(pull==0 && (training || lowWater) && camp.Resupply(s,travel,training,lowWater) is { } errand) return errand;
        if(idle && town && pull==0 && ShoreBreak(s) is { } fish) return fish;
        if(idle)
            return fallback.Step(s,Agenda,travel,Advisor)??Agenda.WaitForRetry(s)??new(Op.Done,"временно нет безопасной цели");
        if(managed && (unfinished.Length==0 || progress.SeekReward && !FieldQuests) &&
            Agenda.WaitForRetry(s) is { } retry) return retry;
        if(transit && unfinished.Length==0 && Agenda.Primary==0) return Hold(s,"проверяю безопасный проход к сдаче");
        if(progress.SeekReward && discovery.Remaining.Length>0 && (!FieldQuests || unfinished.Length==0))
            return new(Op.Stop,"нужна сдача, безопасный путь пока не найден");
        if(working && Agenda.Deliver) Agenda.ContinueWork();
        if(managed && Agenda.Deliver)
            return HandleDeadEnd(s,new(Op.Stop,QuestCatalog.MissingReceiver(Agenda.Primary,s.Map),Agenda.Primary),unfinished);
        if(unfinished.Length>0 && s.Slots>1) return WorkOnQuest(s,unfinished,managed);
        if(discovery.Remaining.Length>0) return new(Op.Stop,"сдача пока не подтверждена",discovery.Remaining[0]);
        if(unfinished.Length>0 && s.Slots<=1) return new(Op.Stop,"нужно освободить место в сумках",unfinished[0]);
        if(fieldRules!=null && s.Journal!.FirstOrDefault(j=>j.Phase==Stage.Active && !Agenda.WaitingForLevel(j.Id) &&
            fieldRules.RejectWork(s,j.Id)=="red") is { } red)
            return new(Op.Stop,$"задание №{red.Id} красное · уровень задания {fieldRules.Find(red.Id)!.Level}, героя {s.Level}",red.Id);
        if(s.Journal!.Length>0) return new(Op.Stop,"оставшиеся цели требуют другого действия",s.Journal[0].Id);
        return new(Op.Done,"журнал и ближайшие источники проверены");
    }

    private ActionPlan VisitSource(Snapshot s,Opportunity opportunity,bool managed,bool claimHere,int[] unfinished)
    {
        if(FieldQuests) fallback.Resume(s,travel,Advisor);
        if(managed && opportunity.Return && !claimHere) Agenda.BeginReturn(s,opportunity.Goal);
        if(GuardedApproach(s,opportunity) is { } approach) return approach;
        if(discovery.Navigate(s,opportunity,travel) is { } action)
            return managed && opportunity.Return && opportunity.Quest==Agenda.Primary
                ? HandleDeadEnd(s,action,unfinished) : action;
        var request=Once(s,new(Op.Interact,"проверить задания у источника",opportunity.Quest,
            opportunity.Live!.Id),opportunity.Key);
        if(request.Op==Op.Interact)
        {
            claimedObject=null;
            provider=opportunity;
            dialogUntil=s.Time+1.3;
            dialogQuest=0;
        }
        else if(request.Op==Op.Wait && !travel.Allowed(opportunity.Key,s.Time))
        {
            if(FieldQuests) discovery.CheckLater(opportunity.Key,s.Time+20);
            else discovery.RetryLater(opportunity.Key,s.Time+20);
        }
        return request;
    }

    private ActionPlan WorkOnQuest(Snapshot s,int[] unfinished,bool managed)
    {
        if(!managed) return Hunt(s,unfinished);
        if(pull==0 && !Agenda.Deliver && !Agenda.Checking && Atlas?.Tasks.Selected==null && Advisor?.ReviewQuest(Agenda.Primary)==true &&
            unfinished.Contains(Agenda.Primary) && unfinished.Length>1)
        {
            int original=Agenda.Primary;
            int before=Advisor.Trace.Changes;
            var alternative=QuestRanking.Choose(s,unfinished,travel,strategy,Campaign?.Strategy??FieldStrategy,
                fieldRules,Neural,Ground(s),Advisor);
            if(Advisor.Trace.Changes>before &&
                Agenda.ReviseApproach(s,original,alternative.quest,alternative.reason)) travel.Complete();
            Advisor.Discard("quest");
        }
        if(Agenda.Primary==0)
        {
            var (id,reason)=QuestRanking.Choose(s,unfinished,travel,strategy,Campaign?.Strategy??FieldStrategy,fieldRules,Neural,Ground(s),Advisor);
            if(id==0 && FieldQuests && !strategy.Loading &&
                s.Journal!.Any(j=>s.CanTurnIn(j.Id) && !Agenda.Cooling(j.Id,s.Time)))
            {
                // No target, resource or search area survived ranking. Only
                // suspend the route. Live opportunities can still interrupt.
                Agenda.DeferSearch(s,unfinished);
                travel.Complete();
                return Hold(s,"нет доступного подхода · проверяю награды");
            }
            if(id==0) return NoApproach(s);
            Agenda.Commit(s,id,reason);
        }
        if(Agenda.Primary==0 || Agenda.Deliver || !unfinished.Contains(Agenda.Primary))
            return Hold(s,"обновляю план по журналу");
        // The long-distance search remains scoped to the primary quest.
        return HandleDeadEnd(s,Hunt(s,[Agenda.Primary]),unfinished);
    }

    private ActionPlan HandleDeadEnd(Snapshot s,ActionPlan action,int[] unfinished)
    {
        if(action.Op!=Op.Stop || Agenda.Primary==0) return action;
        int blocked=Agenda.Primary;
        District?.Defer(blocked,action.Reason);
        Agenda.Defer(s,action.Reason,90,recoverable:FieldQuests);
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

    private ActionPlan LeaveDialog(Snapshot s,string why,bool close=true)
    {
        if(!FieldQuests) return new(Op.Stop,why,dialogQuest);
        var source=provider?.Live;
        int quest=dialogQuest;
        if(provider is {Return:true} delivery && quest>0 && delivery.Quest==quest && s.CanTurnIn(quest))
            travel.Defer(s,delivery.Goal,why,FieldProgress.DeliveryRetry,Agenda);
        else
        {
            if(provider!=null) discovery.CheckLater(provider.Key,s.Time+20);
            if(quest!=0 && Agenda.Primary==quest && s.CanTurnIn(quest))
                Agenda.Defer(s,why,FieldProgress.DeliveryRetry);
        }
        provider=null;
        dialogQuest=0;
        dialogUntil=0;
        travel.Complete();
        // Close only a still-owned quest pane. A foreign or changed window
        // is left untouched; defense remains active while waiting for it.
        if(close && source!=null && s.Sources!.Any(x=>x.Id==source.Id && x.Reach) &&
            quest!=0 && s.Ui.Quest==quest && s.Ui.Pane is Pane.Offer or Pane.Reward or Pane.Progress)
            return new(Op.Close,why,quest,source.Id);
        return Hold(s,why,quest);
    }
    private ActionPlan Conversation(Snapshot s)
    {
        var contact=provider!;
        var ui=s.Ui;
        if(discovery.Unconfirmed(dialogQuest)) return LeaveDialog(s,"жду подтверждения задания · проверю другие цели");
        if(ui.Pane==Pane.None)
        {
            bool changed=dialogQuest>0 && s.Status(dialogQuest) is Stage.Active or Stage.Ready or Stage.Rewarded;
            if(!changed && s.Time<dialogUntil) return Hold(s,"жду диалога или изменения журнала",dialogQuest);
            if(dialogQuest!=0 && s.Status(dialogQuest)==Stage.Absent)
                return LeaveDialog(s,"приём не подтверждён журналом");
            travel.Complete();
            provider=null;
            dialogQuest=0;
            return new(Op.Wait,"обновить предложения");
        }
        attempts.Remove(contact.Key+":"+Op.Interact);
        if(s.Sources!.All(p=>p.Id!=contact.Live!.Id || !p.Reach || District!=null && !contact.At.Matches(p)))
            return LeaveDialog(s,"источник диалога исчез");
        if(contact.Live is {Object:true} obj && ui.Pane==Pane.Offer && contact.Quest>0)
        {
            if(ui.Quest!=contact.Quest)
            {
                // A turn-in can switch directly to the next offer before the reward
                // history updates. Keep the same provider and use normal acceptance.
                if(!ReferenceEquals(claimedObject,contact) || TripOwner(contact) ||
                    !discovery.ObjectContinuation(s,contact,ui.Quest) ||
                    Agenda.Removed(ui.Quest) || !CanTake(s,ui.Quest) ||
                    District!=null && !District.CanTake(s,ui.Quest))
                    return Hold(s,"другое задание в окне объекта");
                claimedObject=null;
                contact=provider=contact with {Quest=ui.Quest,Return=false};
                dialogQuest=ui.Quest;
            }
            if(s.Status(ui.Quest) is Stage.Active or Stage.Ready)
                return Once(s,new(Op.Close,"задание объекта уже в журнале",ui.Quest,obj.Id),contact.Key);
        }
        int id=ui.Quest;
        if(FieldQuests && ui.Pane==Pane.Offer && id>0 && s.Status(id) is Stage.Ready or Stage.Active)
            return Once(s,new(Op.Close,"задание уже в журнале, проверю остальные предложения",id,contact.Live!.Id),NpcKey(id,false));
        if(ui.Pane==Pane.Gossip)
        {
            var offers=(ui.Offers??[]).Where(q=>CanTake(s,q)).ToArray();
            var delayed=offline && Expedition is {Enabled:true} plan
                ?(ui.Offers??[]).Where(q=>plan.Deferred(s,q) && CanTake(s,q,false)).ToArray():[];
            discovery.ObserveMenu(s,contact,[..offers,..delayed]);
            int accept=District?.Offer(s,contact.Quest)??offers.FirstOrDefault();
            int deliver=(ui.TurnIns??[]).Where(q=>!discovery.Unconfirmed(q) && s.CanTurnIn(q)).OrderByDescending(q=>q==Agenda.Primary).FirstOrDefault();
            id=FieldQuests && accept>0 && !contact.Return?accept:deliver>0?deliver:accept;
            if(TripOwner(contact))
                id=contact.Return
                    ? (ui.TurnIns?.Contains(contact.Quest)==true && s.CanTurnIn(contact.Quest)?contact.Quest:0)
                    : (offers.Contains(contact.Quest)?contact.Quest:0);
            if(id==0 && delayed.Length>0)
            {
                // The menu is real. Only the route was rejected. A generic
                // empty-menu cooldown would outlive a reopening or switch.
                discovery.CheckLater(contact.Key,s.Time);
                return Once(s,new(Op.Close,"маршрут отложен · предложение сохранено",ui.Quest),contact.Key);
            }
        }
        if(TripOwner(contact) && (id!=contact.Quest || contact.Return!=s.CanTurnIn(id) ||
            s.Completed?.Contains(id)!=false || !QuestAgenda.FreshJournal(s))) id=0;
        if(District!=null && id>0 && !s.CanTurnIn(id) &&
            (!District.CanTake(s,id) || ui.Pane==Pane.Offer && dialogQuest!=0 && id!=dialogQuest)) id=0;
        if(id>0 && !Agenda.Removed(id) && (CanTake(s,id) || s.CanTurnIn(id)))
        {
            dialogQuest=id;
            return HandleWindow(s);
        }
        if(s.Time<dialogUntil) return Hold(s,"сверяю предложения с журналом");
        if(ui.Pane==Pane.Other || ui.Pane==Pane.Loot) return LeaveDialog(s,"постороннее окно при поиске заданий");
        if(District!=null) dialogQuest=0;
        discovery.CheckLater(contact.Key,s.Time+90);
        string reason=ui.Pane==Pane.Gossip && ui.Offers is {Length:>0} || ui.Pane==Pane.Offer && ui.Quest>0
            ? "есть предложения, приём отложен" : "источник проверен, новых заданий нет";
        return Once(s,new(Op.Close,reason,ui.Quest),contact.Key);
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
    internal ActionPlan Defend(Snapshot s)=>Prepared(s,Decide(s,defenseOnly:true));

    private ActionPlan Fight(Snapshot s,Actor? enemy,bool defenseOnly=false)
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
        if(enemy==null) return !FieldQuests && !defenseOnly && s.Time-unseenSince>6 && !s.Guarding ? new(Op.Stop,"бой без наблюдаемого противника") :
            Hold(s,s.RecentEnemyHit?"нападающий не виден · проверяю лечение и свободный след":
                "источник не подтверждён · повторная проверка на следующем снимке");
        if(s.Ui.Pane==Pane.Other || s.Bag?.BindPrompt==true)
            return Hold(s,"неизвестное окно · проверяю возможность самозащиты");
        pulls.Remove(enemy.Id);
        return druid.Fight(s,enemy,true);
    }
    private ActionPlan Hold(Snapshot s,string reason,int quest=0)
    {
        travel.Interrupt();
        return HaltOnce(s,reason,quest);
    }
    private (ulong target,Point at,double until)? reposition;
    private readonly Dictionary<ulong,double> approachRetry=[];

    private (Goal leg,ActionPlan walk,ulong id,int map,double until)? roadFight;
    internal ActionPlan? OpenRoad(Snapshot s,Goal leg,ActionPlan planned,float? left,ulong committed=0,ulong blocker=0)
    {
        bool aged=!episodes.MayDivert(s,Agenda.Primary) && !episodes.Budget.Continuing(committed);
        if(aged && (leg.Job!=Job.HandIn || leg.Quest<=0 || leg.Quest!=Agenda.Primary ||
            !s.CanTurnIn(leg.Quest) || episodes.Budget.Current is not {Starts:0,Spent:0} budget ||
            budget.Primary!=leg.Quest || budget.SinceResult<ObjectiveBudget.ReviewAge)) return null;
        if(s.Parking || s.Guarding || s.Returning || s.Combat || s.Casting || s.Blocked ||
            s.LinkRecovering || s.MissingBuff || s.Hp<90 || s.Mana<85 || s.Ui.Pane!=Pane.None ||
            planned.Point is not Point step || planned.JumpExit!=null || planned.WaterLevel!=null ||
            s.Units.Any(u=>!u.Dead && u.Attacker)) return null;
        float direct=s.Pos.Flat(leg.Target);
        double extra=(left??direct)-direct;
        if(!aged && blocker==0 && committed==0 && extra<18 && step.Flat(leg.Target)<direct-.5f && !Passage.Unsafe(s,step)) return null;
        foreach(var mob in s.Units.Where(u=>u.Hostile && !u.Dead && u.Sight && u.Free)
            .OrderBy(u=>u.Pos.Flat(s.Pos)))
        {
            if(blocker!=0 && blocker!=mob.Id || committed!=0 && committed!=mob.Id || !Passage.BlocksRoad(s,mob,leg.Target) || !travel.Allowed("hunt"+mob.Id,s.Time) ||
                approachRetry.GetValueOrDefault(mob.Id)>s.Time || !s.CanPosition(mob,leg.Target) ||
                !strategy.SafeContact(s,mob,travel)) continue;
            // A long delivery can exceed the diversion clock without any fight.
            // Only the first actual obstruction on this leg can qualify. Never
            // give chase or spend another discretionary start on the way back.
            if(aged && (!mob.Blocker || mob.Pos.Distance(s.Pos)>s.OpeningRange ||
                s.Travel is {Grounded:false} or {Active:true} or {Swimming:true} ||
                s.Units.Any(u=>u.Id!=mob.Id && !u.Dead && u.Hostile && u.Pos.Distance(mob.Pos)<6) ||
                Passage.Clearance(mob.Pos,s.Pos,leg.Target)>=mob.Aggro ||
                Ground(s) is not {} surface || !surface.Straight(s.Pos,mob.Pos))) continue;
            var cost=BattleForecast.Estimate(s,mob,Memory);
            if(BattleForecast.Refuse(s,mob,cost)!=null ||
                !aged && blocker==0 && committed==0 && extra<Math.Min(64,cost.Seconds*5) && step.Flat(leg.Target)<direct && !Passage.Unsafe(s,step)) continue;
            // The route can disappear during a halt or a casting approach. Only
            // the observed blocker owns this brief window, checked on each frame.
            if(committed==0) roadFight=(leg,planned,mob.Id,s.Map,s.Time+6);
            if(s.Moving && reposition?.target!=mob.Id)
                return Hold(s,"путь перекрыт · остановка перед боем",leg.Quest);
            ActionPlan order=mob.Pos.Distance(s.Pos)>s.OpeningRange
                ? Reposition(s,mob,0,leg.Target)
                : Engage(s,mob,[],road:leg.Target,clearingDelivery:aged);
            // Selection and facing can take separate frames. Until the cast
            // is actually dispatched, re-evaluate this bounded road contact.
            if(order.Op==Op.Wait && order.Id!=0 || order.Op==Op.Walk && !FieldSafety.Allowed(s,order))
            {roadFight=null;return null;}
            return order with {Reason="расчищаю путь · "+order.Reason};
        }
        if(!aged && blocker==0 && committed==0 && (extra>=64 || Passage.Unsafe(s,step)) &&
            PreparedPair(s,[],false,leg.Target) is {} pair) return pair;
        return null;
    }

    private ActionPlan Reposition(Snapshot s,Actor enemy,int quest,Point? road=null)
    {
        if(approachRetry.GetValueOrDefault(enemy.Id)>s.Time)
            return new(Op.Wait,"проверяю дистанцию после смены позиции",quest,enemy.Id);
        if(druid.Loading) return Hold(s,"проверяю поверхность для смены позиции",quest);
        if(reposition is not { } move || move.target!=enemy.Id)
        {
            if(s.Moving) return Hold(s,"оцениваю позицию перед боем",quest);
            travel.Interrupt();
            if(druid.OpeningStep(s,enemy,road) is { } step)
                reposition=(enemy.Id,step,s.Time+4);
        }
        if(reposition is { } next && next.target==enemy.Id && s.Time<next.until &&
            s.Pos.Flat(next.at)>.6f && EscapeRoute.Suitable(s,enemy,next.at,road) &&
            !(s.Motion is {State:"blocked" or "stalled"} m && m.Requested.Flat(next.at)<.6f))
            return new(Op.Walk,"смена позиции · безопасная дистанция для заклинания",quest,enemy.Id,next.at)
                {HuntApproach=true,RoadEnd=road};
        reposition=null;
        // A missed stride excludes this approach, never a fresh shot from here.
        if(approachRetry.Count>64)
            foreach(var id in approachRetry.Where(p=>p.Value<=s.Time).Select(p=>p.Key).ToArray()) approachRetry.Remove(id);
        approachRetry[enemy.Id]=s.Time+2;
        return new(s.Moving?Op.Halt:Op.Wait,"проверяю дистанцию после смены позиции",quest,enemy.Id);
    }

    // While the first projectile is travelling, only its confirmed recipient
    // may receive one follow-up. Never turn a delayed receipt into another pull.
    private ActionPlan? FollowWrath(Snapshot s)
    {
        if(!FieldQuests || !sawWrath || openingWrath is not { } shot || shot.Id!=pull ||
            s.Target!=pull || s.Moving || s.Guarding || s.Returning || s.Parking || s.Time>=pullExpires ||
            s.Vitals is not {Gcd:false,CastingId:0} v || v.Mana>=beforeMana ||
            s.Signals?.Any(e=>e.Kind=="interrupted")==true ||
            !FieldSafety.Opening(s,shot)) return null;
        var mob=s.Units.First(u=>u.Id==pull);
        var strike=druid.Fight(s,mob,false,shot.GuardedSource!=0);
        if(strike.Op!=Op.Cast || strike.Spell!=shot.Spell) return null;
        bool resource=FieldSafety.ResourceGuard(s,shot.GuardedSource);
        var cost=BattleForecast.Estimate(s,mob,Memory,resource) with {Exit=shot.Forecast!.Exit};
        var second=shot with {Forecast=cost,Reason="второй гнев · первый уже летит"};
        return BattleForecast.Refuse(s,mob,cost,resource)==null && FieldSafety.Allowed(s,second) ? second : null;
    }

    private ActionPlan SkipOpening(Snapshot s,Actor enemy,int quest,string reason,Forecast? forecast=null)
    {
        travel.Defer("hunt"+enemy.Id,s.Time+5);
        pulls.Remove(enemy.Id);
        pull=0;
        nextContact=0;
        return new(s.Moving?Op.Halt:Op.Wait,reason,quest,enemy.Id,Forecast:forecast);
    }

    private GuardPosition? guardPosition;
    private (Opportunity offer,int map,double until)? guardedVisit;
    private (ulong id,int map,double until)? guardedCache;
    private ActionPlan? ContinueSite(Snapshot s)
    {
        if(s.Parking || s.LinkRecovering || s.Slots<2 || s.Ui.Pane!=Pane.None ||
            s.Travel is {Active:true} or {Swimming:true} || s.Casting) return null;
        if(guardedVisit is not { } visit) return null;
        var task=visit.offer;
        var source=s.Sources?.FirstOrDefault(x=>x.Id==task.Live?.Id && x.Entry==task.Live.Entry);
        if(visit.map!=s.Map || visit.until<=s.Time || source==null || source.Reach ||
            task.Return && (Agenda.Primary!=task.Quest || !source.TurnIn || !s.CanTurnIn(task.Quest)) ||
            !task.Return && (!source.Available || !s.CanAccept(task.Quest)) ||
            Atlas?.Tasks.Selected is {Quest:>0} manual && manual.Quest!=task.Quest)
        {
            guardedVisit=null;
            return null;
        }
        var refreshed=task with {Live=source};
        if(GuardedApproach(s,refreshed) is { } guard) return guard;
        guardedVisit=null;
        return discovery.Navigate(s,refreshed,travel);
    }
    private Actor? OuterGuard(Snapshot s,int quest,ulong site)
    {
        var ready=s.Mana<90 && !Passage.Unsafe(s,s.Pos) && s.Vitals is {Max:>0} v
            ?s with {Mana=100,Vitals=v with {Mana=v.Max}}:s;
        return s.Units.Where(u=>FieldSafety.Guarded(s,quest,site,u) && travel.Allowed("hunt"+u.Id,s.Time) &&
                ready.CanEngage(u,true) && ready.Neighbors(u)==0 && GuardPosition.Vantage(ready,u)!=null &&
                BattleForecast.Refuse(ready,u,BattleForecast.Estimate(ready,u,Memory))==null)
            .OrderByDescending(u=>guardPosition?.Current(site,u)==true || travel.Focus is {Job:Job.Hunt} g && g.Id==u.Id)
            .ThenBy(u=>s.Pos.Distance(u.Pos)).ThenBy(u=>u.Id).FirstOrDefault();
    }
    private ActionPlan? GuardedApproach(Snapshot s,Opportunity opportunity)
    {
        if(!FieldQuests || opportunity.Live is not {Reach:false} source ||
            !(source.Available || source.TurnIn) || s.Work==null) return null;
        if(!s.Units.Any(u=>Passage.Covers(u,source.Pos))) return null;
        if(s.LinkRecovering) return Hold(s,"восстанавливаю связь · сохраняю подход к сдаче",opportunity.Quest);
        var enemy=s.CarefulHunt?OuterGuard(s,opportunity.Quest,source.Id):
            s.Units.FirstOrDefault(u=>Passage.Covers(u,source.Pos) && s.Neighbors(u)==0 && !s.TooStrong(u,true));
        string key=opportunity.Key;
        int quest=opportunity.Quest;
        ActionPlan Defer(string why)
        {
            guardPosition=null;
            if(enemy!=null && s.CarefulHunt)
            {
                travel.Defer("hunt"+enemy.Id,s.Time+20);
                return Hold(s,why+" · проверяю другой подход к цели",quest);
            }
            discovery.DeferApproach(opportunity,s.Time+45);
            guardedVisit=null;
            travel.Defer(key,s.Time+45);
            if(opportunity.Return) Agenda.DelayGuarded(s,quest);
            return new(Op.Halt,"откладываю подход · "+why,quest);
        }
        if(enemy==null) return Defer("нет доступного охранника с края");
        if(s.CarefulHunt && guardedVisit?.offer.Live?.Id!=source.Id)
            guardedVisit=(opportunity,s.Map,s.Time+75);
        return ApproachGuard(s,quest,source.Id,enemy,"hunt"+enemy.Id,Defer);
    }

    private ActionPlan ApproachGuard(Snapshot s,int quest,ulong source,Actor enemy,string key,
        Func<string,ActionPlan> defer)
    {
        if(s.LinkRecovering) return Hold(s,"восстанавливаю связь · повторю проверку охранника",quest);
        if(!FieldSafety.Guarded(s,quest,source,enemy) ||
            !travel.Allowed("hunt"+enemy.Id,s.Time)) return defer("бой с охранником сейчас недоступен");
        bool resource=FieldSafety.ResourceGuard(s,source);
        if(!s.CanEngage(enemy,true,resource))
            return NeedPullMana(s,[quest],enemy,resource) ?? defer("бой с охранником сейчас недоступен");
        if(!s.GuardInRange(enemy) || !enemy.Sight)
        {
            if(s.Pos.Distance(enemy.Pos)<=Math.Max(s.OpeningRange+3,Passage.Buffer(enemy)+2))
            {
                if(druid.Loading) return Hold(s,"проверяю поверхность у охранника",quest);
                travel.Interrupt();
                if(guardPosition?.Current(source,enemy)!=true)
                    guardPosition=new(s,source,enemy);
                return guardPosition.Next(s,enemy,quest,Ground(s)) ??
                    defer("нет позиции с видимостью и запасом до агрессии");
            }
            // Approach the guard only to casting distance, never walk through it to the source.
            Point aim=enemy.Pos;
            if(resource || s.CarefulHunt)
            {
                if(GuardPosition.Vantage(s,enemy) is not Point vantage)
                    return defer("закрылся подход к позиции для выстрела");
                aim=vantage;
                if(Ground(s) is { } terrain)
                {
                    try {aim=terrain.Ground(aim);}
                    catch(InvalidDataException){return defer("не подтверждена поверхность для выстрела");}
                }
            }
            var approach=travel.Go(s,[new(Job.Hunt,quest,aim,enemy.Id,key,resource?1.5f:3.5f)]);
            if(approach.Op==Op.Stop || !travel.Allowed(key,s.Time)) return defer("нет безопасного подхода к охраннику");
            if(approach.Op!=Op.Walk) return approach;
            var stride=approach with {Reason="к позиции для боя с охранником",GuardedSource=source,HuntApproach=false};
            return FieldSafety.Allowed(s,stride)?stride:defer("нет безопасного шага к охраннику");
        }
        guardPosition=null;
        var command=Engage(s,enemy,[quest],source);
        if(!travel.Allowed("hunt"+enemy.Id,s.Time)) return defer(command.Reason);
        return command;
    }

    private ActionPlan? PreparationLimit(Snapshot s,Actor near)
    {
        if(!FieldQuests || pull!=0) return null;
        if(preparing is not {} p || p.id!=near.Id || p.map!=s.Map || s.Time<p.last)
            preparing=(near.Id,s.Map,s.Time,s.Time);
        else if(s.Time-p.since>=5)
        {
            preparing=null;
            travel.Defer("hunt"+near.Id,s.Time+2);
            return new(Op.Wait,"подготовка затянулась · проверю цель через две секунды",Id:near.Id);
        }
        else preparing=(near.Id,s.Map,p.since,s.Time);
        return null;
    }
    private ActionPlan Engage(Snapshot s,Actor near,int[] unfinished,ulong guardedSource=0,bool experiencePull=false,Point? road=null,bool clearingDelivery=false)
    {
        if(FieldQuests && !clearingDelivery && !episodes.MayDivert(s,Agenda.Primary) && !episodes.Budget.Continuing(near.Id) &&
            !StrategicProgress.Objective(s,Agenda.Primary,near,guardedSource==0?0:unfinished.FirstOrDefault()))
        {
            if(pull==near.Id){pull=0;nextContact=0;}
            return Hold(s,"предел попутных боёв · возвращаюсь к заданию",Agenda.Primary);
        }
        if(guardedSource==0 && road==null && s.Work!=null && readiness.WantsMeal(s))
            return readiness.Break(s,travel,true)??Hold(s,"жду безопасной возможности поесть");
        travel.Interrupt();
        if(PreparationLimit(s,near) is {} limited) return limited;
        // A final refill tick can precede the end of the client aura. Only
        // delay the opening spell. Loot and equipment remain independent.
        if(pull==0 && s.Bag is {Drinking:true} or {Eating:true})
            return Hold(s,"завершаю отдых перед первым выстрелом",IntentPlanner.For(near,s,unfinished));
        if(s.Moving) return HaltOnce(s,"остановка перед применением",IntentPlanner.For(near,s,unfinished),near.Id);
        if(checkingExit is {} pending && pending.id==near.Id && s.Time<pending.next)
            return new(Op.Wait,"жду нового замера прохода",IntentPlanner.For(near,s,unfinished),near.Id);
        if(s.Work!=null && s.MissingBuff) return Hold(s,"перед боем проверяю защитные эффекты");
        if(s.Work!=null && druid.Loading) return Hold(s,"проверяю поверхность для отхода");
        if(pulls.TryGetValue(near.Id,out var since) && s.Time-since>5)
        {
            travel.Defer("hunt"+near.Id,s.Time+20);
            pulls.Remove(near.Id);
            return new(Op.Wait,"нет контакта, меняю цель");
        }
        var cmd=druid.Fight(s,near,false,guardedSource!=0);
        if(road!=null) cmd=cmd with {Quest=0,RoadEnd=road};
        else if(experiencePull)
            cmd=cmd with {Quest=0,ExperiencePull=true,Reason="охота за опытом · "+cmd.Reason};
        else if(guardedSource!=0)
            cmd=cmd with {Quest=unfinished.Single(),GuardedSource=guardedSource};
        else if(s.Work!=null) cmd=cmd with {Quest=IntentPlanner.For(near,s,unfinished)};
        if(cmd.Op==Op.Cast)
        {
            if(s.Work!=null)
            {
                bool resource=FieldSafety.ResourceGuard(s,guardedSource);
                var forecast=BattleForecast.Estimate(s,near,Memory,resource);
                var problem=BattleForecast.Refuse(s,near,forecast,resource);
                if(problem==null)
                {
                    forecast=forecast with {Exit=druid.Prepare(s,near,strategy,resource)};
                    if(forecast.Exit==null)
                        return RecheckExit(s,near,cmd.Quest,guardedSource==0 && road==null && !experiencePull);
                    checkingExit=null;
                    if(!forecast.Fits(s,near)) problem="нужно подготовиться к бою";
                }
                if(problem!=null) return SkipOpening(s,near,cmd.Quest,problem,forecast);
                cmd=cmd with {Forecast=forecast};
                // Reuse the executor's complete gate before committing a voluntary pull.
                if(FieldQuests && !FieldSafety.Allowed(s,cmd))
                    return SkipOpening(s,near,cmd.Quest,"условия начала боя изменились · меняю цель",forecast);
            }
            TrialIntent?.Bind(s,cmd.Quest,near.Entry,false);
            if(FieldQuests && pull==0)
                episodes.Begin(s,Agenda.Primary,near,cmd.Quest,road!=null?"road":experiencePull?"experience":
                    guardedSource!=0?"guard":cmd.Quest==Agenda.Primary?"primary":"side-work");
            if(pull==0)
            {
                pull=near.Id;pullQuest=cmd.Quest;pullExpires=s.Time+6;
                openingWrath=null;
                sawWrath=false;
            }
            nextContact=s.Time+.15;
        }
        return cmd;
    }

    private (ulong target,double deadline)? manaWait;
    private ActionPlan? NeedPullMana(Snapshot s,int[] unfinished,Actor? guard=null,bool resource=false)
    {
        if(s.Combat || s.Dead || s.Blocked || s.Vitals is not {Max:>0} life || life.Mana>=life.Max || s.Mana>=90 ||
            s.Slots<2 || s.Hp<85 || s.MissingBuff) return null;
        // A stationary pause at casting distance is safe only outside the
        // current and predicted threat buffers. Drinking still requires Calm.
        if(!s.Calm && (guard==null || Passage.Unsafe(s,s.Pos))) return null;
        // Project only eligibility; estimate costs from the observed actor
        // and real vitals. Never engage using projected resources.
        var restored=s with {Mana=100,Vitals=life with {Mana=life.Max}};
        if(guard!=null && !restored.CanEngage(guard,true,resource)) return null;
        var candidate=guard??strategy.Targets(restored,unfinished,travel)
            .FirstOrDefault(u=>u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange);
        if(candidate==null) return null;
        var forecast=BattleForecast.Estimate(s,candidate,Memory,resource);
        int required=forecast.Mana+forecast.Reserve;
        if(required>life.Max || BattleForecast.ExcessiveLoss(s.Hp,forecast)) return null;
        if(manaWait?.target!=candidate.Id) manaWait=(candidate.Id,s.Time+15);
        if(s.Time>=manaWait.Value.deadline) return null;
        if((s.Calm || resource && Readiness.CanRefill(s)) && (required>life.Mana || resource && s.Mana<75) &&
            s.Mana<80 && s.Bag is {Drink:>0,Drinking:false} bag && s.Time>=nextDrink &&
            !life.Gcd)
            return s.Moving?Hold(s,"остановка для питья перед боем"):
                new(Op.Drink,"запас на бой и лечение перед выбранной целью",Item:bag.Drink);
        return Hold(s,"восстанавливаю ману перед боем с видимой целью",
            guard!=null?unfinished.Single():IntentPlanner.For(candidate,s,unfinished));
    }

    private readonly LocalHunt localHunt=new();
    private (string reason,int quest,ulong id,int map,Point? requested,double until)? stopping;
    private ActionPlan HaltOnce(Snapshot s,string reason,int quest=0,ulong id=0)
    {
        if(!s.Moving) return new(Op.Wait,reason,quest,id);
        if(!s.Combat && !s.Blocked && !s.LinkRecovering && !s.Units.Any(u=>u.Attacker && !u.Dead))
        {
            if(stopping is {} prior && prior.id==id && prior.reason==reason && prior.quest==quest &&
                prior.map==s.Map && prior.requested==s.Motion?.Requested && s.Time<prior.until)
                return new(Op.Wait,"жду подтверждения остановки",quest,id);
            stopping=(reason,quest,id,s.Map,s.Motion?.Requested,s.Time+1.25);
        }
        return new(Op.Halt,reason,quest,id);
    }
    private (ulong id,double since,double next)? checkingExit;

    private (ulong id,int map,double since,double last)? preparing;
    private ulong PreparedShot(Snapshot s)=>s.Last is
        {Effect:"target" or "face",Command:{Op:Op.Cast,Forecast:not null} a} r &&
        s.Time-r.At<=FieldLink.ReadBudget && preparing?.id==a.Id?a.Id:0;

    // The executor may have rejected a still-valid target. Recheck the
    // corridor, never reuse the previous command or renew its deadline.
    private ActionPlan RecheckExit(Snapshot s,Actor u,int quest,bool canMove)
    {
        double since=checkingExit is {} retry && retry.id==u.Id?retry.since:s.Time;
        pull=0;
        nextContact=0;
        checkingExit=(u.Id,since,s.Time+.20);
        if(s.Time-since<.75)
            return new(Op.Wait,"проверяю отход после смещения патруля",quest,u.Id);
        if(canMove && s.Time-since<3)
        {
            var angle=Reposition(s,u,quest);
            if(angle.Op==Op.Walk && FieldSafety.Allowed(s,angle)) return angle;
        }
        checkingExit=null;
        return SkipOpening(s,u,quest,"проход закрыт · проверю после смены позиции патруля");
    }

    private double extraHuntAt;
    private readonly FieldPriorities priorities=new();
    private ActionPlan? PatrolStep(Snapshot s)
    {
        if(!episodes.MayDivert(s,Agenda.Primary) || s.LinkRecovering || s.Time<extraHuntAt || Agenda.Primary<=0 || s.Casting ||
            s.Resources?.Any(r=>s.Wants(Agenda.Primary,r.Entry,true))==true) return null;
        bool Blocks(Actor u)
        {
            if(!u.Hostile || !u.Sight || u.Pos.Distance(s.Pos)>s.OpeningRange+5) return false;
            if(s.Target==u.Id && preparing is {} p && p.id==u.Id && s.Time-p.since<4) return true;
            if(travel.Focus is not {Job:Job.Search or Job.Gather} goal || goal.Quest!=Agenda.Primary) return false;
            var ahead=s.Pos.Toward(goal.Target,Math.Min(34,s.Pos.Distance(goal.Target)));
            return Passage.Clearance(u.Pos,s.Pos,ahead)<Passage.Buffer(u) && u.Pos.Flat(ahead)<u.Pos.Flat(s.Pos);
        }
        // Only a short checked step, never a detour to another hunting ground.
        if(hunting.Best(s,[],travel,strategy,approachRetry,Blocks) is not {quest:0} pick) return null;
        var step=Reposition(s,pick.mob,0);
        if(step.Op==Op.Wait && step.Id!=0 || step.Op==Op.Walk && !FieldSafety.Allowed(s,step)) return null;
        Agenda.Priority="патруль перекрыл путь · подхожу на дальность заклинания";
        return step with {Reason=Agenda.Priority};
    }

    private FieldPriorities.Choice RankLocal(Snapshot s,int[] work)
    {
        priorities.Observe(s);
        return priorities.Choose(s,Agenda,travel,work,strategy,hunting,
            s.Time>=extraHuntAt && episodes.MayDivert(s,Agenda.Primary));
    }

    private ActionPlan? LocalPriority(Snapshot s,FieldPriorities.Choice choice)
    {
        if(s.LinkRecovering && choice.Kind is FieldPriorities.Kind.Guard or FieldPriorities.Kind.Detour)
            return Hold(s,"восстанавливаю связь · сохраняю задачу у охраны",choice.Quest);
        ActionPlan NextGuard(string reason)
        {
            guardPosition=null;
            travel.Defer("hunt"+choice.Mob!.Id,s.Time+20);
            return Hold(s,reason+" · проверяю других охранников",choice.Quest);
        }
        ActionPlan OtherGrounds(string reason)
        {
            guardPosition=null;
            grounds.AvoidGuards(s,choice.Quest);
            string message=reason+" · охота в другом месте, вернусь за предметом";
            Agenda.DelayGather(s,message);
            priorities.Restart();
            travel.Complete();
            return Hold(s,message,choice.Quest);
        }
        switch(choice.Kind)
        {
            case FieldPriorities.Kind.Continue:
                return PatrolStep(s);
            case FieldPriorities.Kind.Guard:
                return ApproachGuard(s,choice.Quest,choice.Site,choice.Mob!,"hunt"+choice.Mob!.Id,NextGuard);
            case FieldPriorities.Kind.Detour:
                return OtherGrounds("нет безопасного одиночного боя у предмета");
            case FieldPriorities.Kind.Reward:
                if(!Agenda.PreferReward(s,choice.Quest)) return null;
                travel.Complete();
                return Hold(s,"готовая награда перед дальним поиском",choice.Quest);
            case FieldPriorities.Kind.Finish:
                var enemy=choice.Mob!;
                return travel.Go(s,[new(Job.Hunt,choice.Quest,enemy.Pos,enemy.Id,"hunt"+enemy.Id,3.5f)]);
            case FieldPriorities.Kind.Experience:
                return Engage(s,choice.Mob!,[],experiencePull:true);
            case FieldPriorities.Kind.Replan:
                const string why="повтор маршрута без прогресса · проверяю другие цели";
                Agenda.Defer(s,why,120,routeOnly:true);
                priorities.Restart();
                travel.Complete();
                return Hold(s,why,choice.Quest);
            default: return null;
        }
    }

    private int[] PassingWork(Snapshot s,int[] unfinished)=>
        unfinished.Concat(s.Work!.Where(w=>w.Current<w.Need && w.Creatures.Length>0 &&
            Agenda.Cooling(w.Quest,s.Time) && Agenda.CanFightHere(w.Quest,s.Time) &&
            s.Status(w.Quest)==Stage.Active && !s.CanTurnIn(w.Quest) &&
            District?.BlockedWork(s,w.Quest)==null && fieldRules?.RejectWork(s,w.Quest)==null)
            .Select(w=>w.Quest)).Distinct().ToArray();

    // A failed search suspends the route, not a newly observed safe shot.
    // No second search: allow only one checked stride to a casting position.
    private ActionPlan? PassingTarget(Snapshot s,int[] unfinished,bool allowApproach,bool earn,Point? receiver=null)
    {
        if(pull==0 && (s.Slots<2 || s.Casting || s.MissingBuff || readiness.WantsMeal(s) ||
            travel.Focus?.Job==Job.Loot || s.Sources?.Any(x=>(x.Available || x.TurnIn) &&
                (x.Reach || x.Object && x.Pos.Distance(s.Pos)<=s.OpeningRange+8))==true)) return null;
        var work=PassingWork(s,unfinished);
        if(pull!=0)
        {
            var contact=s.Units.FirstOrDefault(u=>u.Id==pull);
            if(contact!=null && pullQuest==0 && s.Time<pullExpires && !s.Objective(contact) && strategy.SafeContact(s,contact,travel) &&
                s.ExperienceTarget(contact) && s.CanEngage(contact) && hunting.Available(s,contact))
                return Engage(s,contact,[],experiencePull:true);
            int quest=contact==null?0:IntentPlanner.For(contact,s,work);
            return Hunt(s,quest>0?[quest]:[]);
        }
        if(s.LinkRecovering || s.Resources?.Any(r=>r.Reach && s.Wants(Agenda.Primary,r.Entry,true))==true) return null;
        // A sentry belongs to the objective it blocks. Rank that route before
        // treating the same opportunity as an unrelated experience shot.
        bool reviewed=allowApproach && !earn && s.CarefulHunt && !Agenda.Deliver && !Agenda.Checking &&
            !s.Parking && !s.Returning && !s.Guarding && unfinished.Contains(Agenda.Primary) &&
            s.Resources?.Any(r=>!r.Cache && s.Wants(Agenda.Primary,r.Entry,true))==true;
        FieldPriorities.Choice? local=reviewed?RankLocal(s,unfinished):null;
        if(local is {Kind:FieldPriorities.Kind.Guard} guard) return LocalPriority(s,guard);
        bool divert=episodes.MayDivert(s,Agenda.Primary);
        var pool=strategy.Targets(s,work,travel,contact:true).Where(u=>
            (u.Sight || allowApproach && s.CarefulHunt && !s.Wants(Agenda.Primary,u.Entry) && u.Pos.Distance(s.Pos)<=s.OpeningRange+6) &&
            (!s.CarefulHunt || unfinished.Any(id=>s.Wants(id,u.Entry)) ||
                (earn || u.Pos.Distance(s.Pos)<=s.OpeningRange && s.CanEngage(u)) &&
                u.Level>Snapshot.GrayLevel(s.Level) && hunting.Available(s,u)));
        if(earn && divert)
            pool=pool.Concat(s.Units.Where(u=>!s.Objective(u) && s.ExperienceTarget(u,allowApproach) &&
                s.CanPosition(u) && strategy.SafeContact(s,u,travel) && hunting.Available(s,u)));
        var targets=pool.Where(u=>approachRetry.GetValueOrDefault(u.Id)<=s.Time ||
            u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange && s.CanEngage(u) && s.CanPullGroup(u));
        if(receiver!=null) targets=targets.Where(u=>u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange &&
            work.Any(id=>s.Wants(id,u.Entry)) && s.Neighbors(u)==0 && hunting.Available(s,u));
        var options=localHunt.Rank(s,targets,work,Agenda.Primary,receiver??travel.Focus?.Target,Memory,
            Ground(s),divert,allowApproach,PreparedShot(s));
        if(Neural!=null && options is [{Shot:true} best,..] && options.Length>1 && PreparedShot(s)==0)
        {
            var safe=options.Where(o=>LocalHunt.EquivalentShot(best,o)).ToArray();
            var reserved=options.FirstOrDefault(o=>o.Shot && o.Mob.Id==travel.Focus?.Id &&
                o.Quest==best.Quest && o.Credits==best.Credits)??best;
            var shots=safe.Select(o=>o.Mob).Append(reserved.Mob).DistinctBy(u=>u.Id).ToArray();
            var choice=Neural.Target(s,reserved.Mob,shots,work,Agenda.Primary,Ground(s),Memory);
            int index=Array.FindIndex(options,o=>o.Mob.Id==choice.Id);
            if(index>0 && safe.Contains(options[index]))
                (options[0],options[index])=(options[index],best);
        }
        ActionPlan? declined=null;
        foreach(var option in options)
        {
            var mob=option.Mob;
            if(!option.Shot && travel.Focus is {Job:Job.Hunt} focus && focus.Id==mob.Id &&
                s.CanEngage(mob) && mob.Pos.Distance(s.Pos)>s.OpeningRange+6) continue;
            if(option.Shot)
            {
                reposition=null;
                episodes.Begin(s,Agenda.Primary,mob,option.Quest,
                    LocalHunt.Explain(option,options.FirstOrDefault(o=>o.Mob.Id!=mob.Id)));
            }
            var result=option.Shot?Engage(s,mob,option.Quest>0?[option.Quest]:[],experiencePull:option.Quest==0)
                :Reposition(s,mob,option.Quest);
            if(!option.Shot && result.Op==Op.Wait && result.Id!=0) {declined=result;continue;}
            if(!option.Shot && result.Op==Op.Walk)
                episodes.Begin(s,Agenda.Primary,mob,option.Quest,
                    LocalHunt.Explain(option,options.FirstOrDefault(o=>o.Mob.Id!=mob.Id)));
            return result;
        }
        if(declined!=null) return declined;
        if(receiver!=null) return null;
        if(EnablePairs && PreparedPair(s,divert?work:work.Where(q=>q==Agenda.Primary).ToArray(),earn && divert) is {} pair)
            return pair;
        if(EnablePairs && work.Contains(Agenda.Primary) && PairRecovery(s,Agenda.Primary) is {} pause) return pause;
        if(!allowApproach) return null;
        return s.CarefulHunt && !earn && !Agenda.Deliver && !Agenda.Checking &&
            !s.Parking && !s.Returning && !s.Guarding && unfinished.Length>0 ?
            LocalPriority(s,local??RankLocal(s,unfinished)) : null;
    }

    private ActionPlan? AlongRoute(Snapshot s,int[] work)
    {
        if(work.Length==0 || s.Slots<2 || Agenda.Primary==0 || s.Casting ||
            travel.Focus?.Job==Job.Loot || !Agenda.Deliver && work.Length==1) return null;
        int primary=Agenda.Primary;
        var secondary=work.Where(q=>q!=primary).OrderByDescending(q=>
            Atlas?.Tasks.Journey.Along.FirstOrDefault(t=>t.Stop.Quest==q)?.Weight??0).ToArray();
        if(secondary.Length==0) return null;
        if(s.Resources?.Any(r=>s.Wants(primary,r.Entry,true) && QuestRanking.CanGather(s,r,travel,District))==true)
            return null;
        if(travel.Focus?.Job!=Job.Hunt && s.Resources is {Length:>0} && objects.Choose(s,secondary,travel,District,null,local:true) is { } resource)
            return Gather(s,resource);
        return null;
    }

    private (ulong id,int map,double until)? waitingForObject;
    private ActionPlan Gather(Snapshot s,ActionPlan planned)
    {
        if(planned.Op!=Op.Gather) return planned;
        // A retreating patrol can clear the node before clearing our position.
        // Do not consume a retry until a safe readback is possible here.
        if(!FieldSafety.Allowed(s,planned))
        {
            if(waitingForObject is not {} blocked || blocked.id!=planned.Id || blocked.map!=s.Map)
                waitingForObject=(planned.Id,s.Map,s.Time+3);
            else if(s.Time>=blocked.until && !s.LinkRecovering && !s.Casting)
            {
                travel.Defer("resource"+planned.Id,s.Time+20);
                waitingForObject=null;
                return Hold(s,"подход к предмету закрыт · проверю другой источник",planned.Quest);
            }
            return Hold(s,"жду безопасного доступа к предмету",planned.Quest);
        }
        waitingForObject=null;
        var action=Once(s,planned,"resource"+planned.Id);
        objects.Begin(s,action);
        return action;
    }

    private ActionPlan Hunt(Snapshot s,int[] unfinished)
    {
        var targets=strategy.Targets(s,unfinished,travel);
        if(FieldQuests && pull==0 && !episodes.MayDivert(s,Agenda.Primary))
            targets=targets.Where(u=>s.Wants(Agenda.Primary,u.Entry)).ToArray();
        if(FieldQuests && pull==0 && approachRetry.Count>0)
            targets=targets.Where(u=>approachRetry.GetValueOrDefault(u.Id)<=s.Time ||
                u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange && s.CanPullGroup(u)).ToArray();
        if(FieldQuests && targets.Length==0 && pull==0 && NeedPullMana(s,unfinished) is { } rest)
            return rest;
        if(pull==0 && travel.Focus?.Job!=Job.Hunt &&
            objects.Choose(s,unfinished,travel,District,TrialIntent) is { } planned)
            return Gather(s,planned);
        if(pull!=0 && s.Time>=pullExpires)
        {
            travel.Defer("hunt"+pull,s.Time+20);
            pull=0;
            return Hold(s,"контакт не подтверждён, прекращаю попытку");
        }
        // A reserved approach is the incumbent before contact. Once a spell
        // has been sent, only its actual recipient owns the pending pull.
        var locked=pull==0?targets.FirstOrDefault(t=>travel.ActiveKey=="hunt"+t.Id):null;
        var preferred=targets.FirstOrDefault();
        var near=targets.FirstOrDefault(u=>(s.Work==null || pull!=0 || preferred==null || u.Level<=s.Level || u.Level<=preferred.Level) &&(pull==0 || pull==u.Id) && (locked==null || u.Id==locked.Id) &&
            u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange);
        if(pull!=0 && near==null) return Hold(s,"жду уже выбранную цель после потери видимости");
        if(FieldQuests && near==null && pull==0)
        {
            // A distant reservation cannot outrank an isolated shot from here.
            near=targets.FirstOrDefault(u=>u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange &&
                s.Neighbors(u)==0 && BattleForecast.Refuse(s,u,BattleForecast.Estimate(s,u,Memory))==null);
            if(near==null && !s.LinkRecovering && s.CarefulHunt && s.Slots>=2 && !s.MissingBuff &&
                !readiness.WantsMeal(s) && unfinished.Contains(Agenda.Primary))
            {
                // Walking to a cheaper, unseen spawn can take us out of range
                // of a visible objective. Give a short, checked stride priority.
                var close=targets.Where(u=>u.Sight && s.Wants(Agenda.Primary,u.Entry) &&
                    u.Pos.Distance(s.Pos)>s.OpeningRange && u.Pos.Distance(s.Pos)<=s.OpeningRange+6 &&
                    approachRetry.GetValueOrDefault(u.Id)<=s.Time && s.Neighbors(u)==0 && s.CanPosition(u))
                    .OrderByDescending(u=>reposition?.target==u.Id).ThenBy(u=>s.Pos.Distance(u.Pos))
                    .FirstOrDefault(u=>BattleForecast.Refuse(s,u,BattleForecast.Estimate(s,u,Memory))==null);
                if(close!=null)
                {
                    var stride=Reposition(s,close,Agenda.Primary);
                    if(stride.Op!=Op.Wait || stride.Id==0) return stride;
                }
            }
        }
        if(FieldQuests && near!=null && !s.CanPullGroup(near))
        {
            // Never open a second fight while awaiting the result of the first cast.
            if(pull!=0) return Hold(s,"угроза рядом · жду подтверждения начала боя");
            var alternative=targets.FirstOrDefault(u=>u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange &&
                (u.Level<=s.Level || u.Level<=near.Level) && s.Neighbors(u)==0);
            if(alternative==null) return Reposition(s,near,IntentPlanner.For(near,s,unfinished));
            travel.Complete();
            near=alternative;
        }
        reposition=null;
        bool choosing=near!=null && pull==0 && !s.Moving && !s.MissingBuff && !s.SpareMeal && targets.Length>1;
        if(near!=null && pull==0 && FieldQuests)
        {
            var ranked=localHunt.Rank(s,targets.Where(u=>u.Sight && u.Pos.Distance(s.Pos)<=s.OpeningRange),
                unfinished,Agenda.Primary,travel.Focus?.Target,Memory,Ground(s),
                episodes.MayDivert(s,Agenda.Primary),false,PreparedShot(s));
            near=ranked.FirstOrDefault()?.Mob;
            if(near!=null) unfinished=[ranked[0].Quest];
            if(near==null) targets=targets.Where(u=>!u.Sight || u.Pos.Distance(s.Pos)>s.OpeningRange).ToArray();
            choosing=false; // Learned ordering cannot overrule the field cost comparison.
        }
        if(choosing && near!=null && Neural!=null)
            near=Neural.Target(s,near,targets,unfinished,Agenda.Primary,Ground(s),Memory);
        if(choosing && near!=null && locked==null && Advisor?.Available(s,"hunt")==true &&
            (druid.Loading || Advisor.Pending("hunt")))
        {
            var preferredTarget=near;
            int coverage=unfinished.Count(q=>s.Wants(q,preferredTarget.Entry));
            bool Safe(Actor u)=>u.Level<=preferredTarget.Level && u.Sight &&
                u.Pos.Distance(s.Pos)<=s.OpeningRange && s.Neighbors(u)==0 &&
                unfinished.Count(q=>s.Wants(q,u.Entry))>=coverage &&
                BattleForecast.Refuse(s,u,BattleForecast.Estimate(s,u,Memory))==null;
            if(Safe(near))
            {
                var pool=targets.Where(u=>u.Id!=preferredTarget.Id && Safe(u)).Take(3).Prepend(near).ToArray();
                if(pool.Length>1)
                {
                    var pick=Advisor.Pick(s,"hunt",pool.Select(u=>new StrategyOption(u.Id.ToString(),"hunt",
                        IntentPlanner.For(u,s,unfinished),(int)Math.Round(s.Pos.Distance(u.Pos)),u.Level,
                        s.Work?.Count(w=>w.Current<w.Need && w.Creatures.Contains(u.Entry))??0,
                        s.Neighbors(u),u.Health,At:u.Pos,Target:u.Id,Example:new DecisionContext(s,Agenda.Primary,Ground(s))
                            .Describe(TaskChoice.Hunt,IntentPlanner.For(u,s,unfinished),u))).ToArray(),Agenda.Primary);
                    if(pick.HasValue) near=pool[pick.Value];
                    else if(!druid.Loading) Advisor.Discard("hunt");
                }
            }
        }
        if(near!=null) return Engage(s,near,unfinished);
        if(targets.Length>0)
            return travel.Go(s,targets.Take(4).Select(u=>new Goal(Job.Hunt,IntentPlanner.For(u,s,unfinished),u.Pos,u.Id,"hunt"+u.Id,3.5f,s.Work==null?0:AreaIndex.LevelCost(u.Level,s.Level)+(District?.Cost(s,u.Pos,u.Id)??0))),neural:Neural,advisor:Advisor,memory:Memory);
        // This pilot's live movement boundary is separate from the multi-map area index.
        var sites=strategy.Areas(s,unfinished).Where(g=>s.Work==null || Pilot.Inside(s.Map,g.Target,30)).ToArray();
        if(s.Work!=null && travel.Focus is {Job:Job.Search} task && unfinished.Contains(task.Quest) &&
            travel.Allowed(task.Key,s.Time))
        {
            // A moving patrol or the same cluster getting a new nearest spawn must not
            // cause two nearby searches to trade places every few seconds.
            if(!QuestObjects.Arrived(s,task) && !s.Units.Any(u=>u.Hostile && !u.Dead &&
                Math.Min(u.Pos.Flat(task.Target),s.Ahead(u).Flat(task.Target))<Passage.Buffer(u)) && sites.Any(g=>g.Key==task.Key))
                return travel.Go(s,[task]);
            travel.Defer(task.Key,s.Time+48);
        }
        foreach(var g in sites.Where(g=>QuestObjects.Arrived(s,g)))
            if(travel.Allowed(g.Key,s.Time)) travel.Defer(g.Key,s.Time+48);
        // A remote object may be nearby in Euclidean distance yet isolated
        // from this mesh. Let the agenda try other work instead of waiting
        // for the same rejected routes to come off cooldown indefinitely.
        if(FieldQuests && sites.Length>0 && sites.All(g=>!travel.Allowed(g.Key,s.Time)))
            return new(Op.Stop,"все найденные подходы временно недоступны",Agenda.Primary);
        if(TrackQuests && s.Work!=null && sites.Length==0) return NoApproach(s);
        if(Atlas is {} atlas)
            sites=sites.Select(g=>g with {Priority=g.Priority+atlas.Cost(g.Target)+atlas.Bias("Work",g.Quest,g.Target)}).ToArray();
        return travel.Go(s,sites,advisor:Advisor);
    }
    private ActionPlan? Treasure(Snapshot s)
    {
        // Look all around, including behind the player. Never chase a vanished or occupied container.
        var current=travel.Focus?.Job==Job.Cache;
        if(guardedCache is { } saved && (saved.until<=s.Time || s.Map!=saved.map ||
            !s.Combat && s.Resources?.Any(x=>x.Id==saved.id && x.Cache)!=true))
        {
            travel.Defer("cache"+saved.id,s.Time+90);
            guardedCache=null;
        }
        if(pull!=0 || s.Slots<1 || s.Hp<85 || s.Mana<45 || s.Camp?.Kitchen?.Open==true ||
            travel.Focus?.Job is Job.Loot or Job.Gather || travel.Focus?.Job==Job.Hunt && guardedCache==null)
        {
            if(current) travel.Complete();
            return null;
        }
        var options=(s.Resources??[]).Where(r=>r.Cache && (TrialIntent?.Allows(IntentKind.Cache,r.Id)??true) &&
            travel.Allowed("cache"+r.Id,s.Time) && r.Pos.Distance(s.Pos)<=45).ToArray();
        var cache=travel.Prefer(options.Where(r=>FieldSafety.CacheClear(s,r)),r=>"cache"+r.Id,r=>r.Pos.Distance(s.Pos));
        if(cache==null)
        {
            if(current) travel.Complete();
            if(options.Length==0 || !FieldQuests || s.LinkRecovering || s.Parking || s.Returning || s.Guarding ||
                Agenda.ReturningForReward || camp.Committed || s.Bag?.Water==0 ||
                s.Units.Any(u=>OwnBody(s,u)) || s.Resources?.Any(o=>!o.Cache)==true ||
                s.Units.Any(u=>s.Objective(u) && u.Free && !u.Dead && u.Sight)) return null;
            foreach(var candidate in options.OrderByDescending(r=>r.Id==guardedCache?.id).ThenBy(r=>s.Pos.Distance(r.Pos)))
            {
                if(OuterGuard(s,0,candidate.Id) is not { } mob) continue;
                if(guardedCache?.id!=candidate.Id) guardedCache=(candidate.Id,s.Map,s.Time+60);
                var plan=ApproachGuard(s,0,candidate.Id,mob,"hunt"+mob.Id,why=>
                {
                    travel.Defer("hunt"+mob.Id,s.Time+20);
                    return Hold(s,why+" · меняю подход к сундуку");
                });
                return plan with {Reason="расчищаю путь к сундуку · "+plan.Reason};
            }
            return null;
        }
        var key="cache"+cache.Id;
        var target=new Goal(Job.Cache,0,cache.Pos,cache.Id,key,3);
        if(!cache.Reach) return travel.Go(s,[target]);
        travel.Arrive(target);
        return Once(s,new(Op.Gather,"открыть ящик или сундук",Id:cache.Id),key);
    }

    // Spawn GUIDs recur. Keep retries for one corpse even across a fight,
    // but never charge the next life for a previous successful interaction.
    private void ForgetRespawnedBodies()
    {
        foreach(var id in episodes.Released)
        {
            string key="loot"+id;
            attempts.Remove(key+":"+Op.Interact);
            attempts.Remove(key+":"+Op.TakeLoot);
            travel.Forget(key);
            if(openedLoot==id) openedLoot=0;
            if(discardedLoot==id) discardedLoot=0;
        }
    }

    private bool OwnBody(Snapshot s,Actor u)=>u.Dead && u.OwnLoot && !s.LinkRecovering &&
        episodes.Find(u.Id) is {} b && b.Active(s.Time) &&
        s.LootCapacity(u) && travel.Allowed("loot"+u.Id,s.Time) &&
        (TrialIntent?.Allows(IntentKind.Loot,u.Id)??true);

    private Point LootSpot(Snapshot s,Actor u)=>episodes.Find(u.Id)?.Approach??u.Pos;

    private ActionPlan? ClearLootPath(Snapshot s)
    {
        if(s.LinkRecovering || !s.CarefulHunt || s.MissingBuff || s.Hp<90 || !episodes.MayClear ||
            s.Slots<2 || s.Travel is {Swimming:true} or {Active:true}) return null;
        var blocked=s.Units.Where(u=>OwnBody(s,u) && episodes.Find(u.Id) is {Approach:null,FromClear:false})
            .OrderByDescending(s.Objective).ThenBy(u=>s.Pos.Distance(u.Pos)).Take(8).ToArray();
        if(blocked.Length==0){lootMana=null;return null;}
        var ready=s.Mana<85 && s.Vitals is {Max:>0} v ? s with {Mana=100,Vitals=v with {Mana=v.Max}}:s;
        bool divert=episodes.MayDivert(s,Agenda.Primary);
        var screens=s.Units.Where(u=>u.Hostile && !u.Dead && u.Free && !u.Attacker &&
            (divert || episodes.Budget.Continuing(u.Id) || StrategicProgress.Objective(s,Agenda.Primary,u)) &&
            (u.Experience || u.Blocker || s.Objective(u)) && travel.Allowed("hunt"+u.Id,s.Time) &&
            approachRetry.GetValueOrDefault(u.Id)<=s.Time)
            .Select(u=>(Mob:u,Bodies:blocked.Where(b=>LootRoute.Screens(s,u,b.Pos)).ToArray()))
            .Where(x=>x.Bodies.Length>0)
            .OrderByDescending(x=>x.Bodies.Length).ThenByDescending(x=>s.Objective(x.Mob))
            .ThenByDescending(x=>x.Mob.Experience).ThenBy(x=>x.Mob.Pos.Flat(s.Pos)).ThenBy(x=>x.Mob.Id);
        foreach(var (mob,bodies) in screens)
        {
            var body=bodies[0];
            bool road=mob.Blocker && !mob.Experience && !s.Objective(mob);
            if(road ? !Passage.BlocksRoad(ready,mob,body.Pos) || mob.Pos.Distance(s.Pos)>s.OpeningRange :
                !ready.ExperienceTarget(mob,approach:true)) continue;
            if(!ready.CanPosition(mob) || ready.Neighbors(mob)>0 ||
                s.Units.Any(u=>u.Hostile && !u.Dead && u.Id!=mob.Id && u.Pos.Distance(mob.Pos)<5 &&
                    Passage.Clearance(u.Pos,s.Pos,body.Pos)<Passage.Buffer(u))) continue;
            var cost=BattleForecast.Estimate(s,mob,Memory);
            if(BattleForecast.Refuse(ready,mob,cost)!=null) continue;
            if(s.Mana<85)
            {
                if(lootMana?.body!=body.Id) lootMana=(body.Id,s.Time+7);
                return s.Time<lootMana.Value.until && !Passage.Unsafe(s,s.Pos)
                    ? Hold(s,"восстанавливаю ману перед расчисткой пути к добыче"):null;
            }
            int q=IntentPlanner.For(mob,s);
            if(s.Objective(mob) && (q<=0 || !s.Wants(q,mob.Entry))) continue;
            episodes.Begin(s,Agenda.Primary,mob,q,"clear",episodes.Find(body.Id));
            var order=road ? Engage(s,mob,[],road:body.Pos) :
                s.ExperienceTarget(mob) && s.CanEngage(mob)
                ? Engage(s,mob,q>0?[q]:[],experiencePull:q==0)
                : Reposition(s,mob,q);
            if(order.Op is Op.Walk or Op.Cast) order=order with {LootGuard=body.Id};
            if(order.Op==Op.Walk && !FieldSafety.Allowed(s,order)) continue;
            return order with {Reason="освобождаю путь к добыче · "+order.Reason};
        }
        foreach(var body in blocked)
        {
            if(EnablePairs && PreparedPair(s,[],false,body.Pos,body.Id) is {} pair) return pair;
            var b=episodes.Find(body.Id)!;
            if(s.Time-b.BlockedSince<2 && s.ForecastPositions?.Count>0 && !Passage.Unsafe(s,s.Pos))
                return Hold(s,"проверяю движение патруля у добычи");
        }
        return null;
    }

    private ActionPlan? InspectLoot(Snapshot s)
    {
        if(s.LinkRecovering || s.Slots<1) return null;
        foreach(var b in episodes.Bodies.Where(b=>b.Active(s.Time) && b.Seen<s.Time &&
            s.Time-b.Seen<=3 && b.Retry<=s.Time).OrderByDescending(b=>b.Objective))
        {
            if(s.Pos.Distance(b.Unit.Pos)<4 || LootRoute.Approach(s,b.Unit) is not {} spot) continue;
            episodes.Note(b,"verify-right",s.Time+.5);
            return travel.Go(s,[new(Job.Loot,b.Parent,spot,b.Unit.Id,"loot"+b.Unit.Id,3)]);
        }
        return null;
    }

    private Actor? NearbyLoot(Snapshot s,bool reserve)
    {
        var focus=travel.Focus is {Job:Job.Loot} goal ? goal : null;
        List<Actor> routes=[];
        foreach(var u in s.Units.Where(u=>u.Dead && u.OwnLoot))
        {
            if(episodes.Find(u.Id) is not {} b || !b.Active(s.Time)) continue;
            if(!OwnBody(s,u))
            {
                episodes.Note(b,!s.LootCapacity(u)?"bags":"deferred",s.Time+1);
                continue;
            }
            b.Approach=LootRoute.Approach(s,u);
            if(b.Approach==null)
            {
                if(double.IsNaN(b.BlockedSince)) b.BlockedSince=s.Time;
                episodes.Note(b,"corridor",b.BlockedSince+2);
                continue;
            }
            b.BlockedSince=double.NaN;
            if(b.Access!="route" || s.CanLoot(u))
                episodes.Note(b,s.Hp<85 || s.Mana<55?"recover":"reachable");
            routes.Add(u);
        }
        var loot=ChooseLoot(s,routes,focus,reserve);
        if(focus!=null && loot?.Id!=focus.Id) travel.Complete();
        return loot;
    }

    private ActionPlan Collect(Snapshot s,Actor loot)
    {
        string key="loot"+loot.Id;
        int q=IntentPlanner.For(loot,s);
        if(!s.CanLoot(loot))
        {
            var spot=LootSpot(s,loot);
            return travel.Go(s,[new(Job.Loot,q,spot,loot.Id,key,spot==loot.Pos?2.5f:.7f)]);
        }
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
    internal void Replaced(long seq,ActionPlan proposal)
    {
        Services?.Replaced(seq);
        if(seq==lastSeq && proposal.Op==Op.Halt) stopping=null;
        if(seq!=lastSeq) return;
        if(proposal.Op==Op.Equip) pendingWear=null;
        if(provisional is { } p && p.seq==seq) attempts[p.key]=p.previous;
        if(proposal.Op==Op.Interact) {provider=null;dialogQuest=0;dialogUntil=0;}
        if(seq==lastSeq && proposal.Op==Op.Cast && proposal.Forecast!=null && pull==proposal.Id) {pull=0;nextContact=0;}
        if(proposal.HuntApproach)
        {
            reposition=null;
            travel.Defer("hunt"+proposal.Id,lastTime+2);
        }
    }

    private ActionPlan Once(Snapshot s,ActionPlan action,string goal)
    {
        travel.Interrupt();
        if(s.Moving) return HaltOnce(s,"остановка для взаимодействия",action.Quest,action.Id);
        var key=goal+":"+action.Op;
        var (tries,next)=attempts.GetValueOrDefault(key);
        if(s.Time<next) return new(Op.Wait,"ожидание эффекта",action.Quest);
        if(tries>=3)
        {
            attempts.Remove(key);
            travel.Defer(goal,s.Time+20);
            if(action.Op is Op.Close or Op.Claim) return LeaveDialog(s,"нет подтверждения диалога",action.Op!=Op.Close);
            return new(s.Ui.Pane==Pane.None?Op.Wait:Op.Close,"нет эффекта, отложить повтор",action.Quest);
        }
        provisional=(s.Seq,key,(tries,next));
        attempts[key]=(tries+1,s.Time+(action.Op==Op.Interact?1.5:.9));
        return action;
    }
    private ActionPlan TakeOwned(Snapshot s,ActionPlan take,string key)
    {
        if(!FieldQuests) return Once(s,take,key);
        int questItem=FieldSafety.QuestLoot(s);
        // Try the actual quest drop first, even with no empty cells. It may
        // stack. Only a still-visible drop after the attempt can justify disposal.
        if(openedLoot==take.Id && s.Time-lootAttempt<.6)
            return Hold(s,"проверяю получение добычи");
        if(s.Slots==0 && openedLoot==take.Id && s.Time-lootAttempt<8)
        {
            if(s.Time<bagReadback || s.LinkRecovering) return Hold(s,"сверяю добычу и свободные места");
            if(s.Camp?.Merge is {Fits:true} merge && s.Time>=mergeAfter)
            {
                var stack=new ActionPlan(Op.MergeWater,"объединить воду для добычи",Id:take.Id){Merge=merge};
                if(FieldSafety.Allowed(s,stack)) return stack;
            }
            if(discardedLoot!=take.Id && questItem>0 && FieldSafety.CheapestTrash(s) is { } trash)
            {
                var room=new ActionPlan(Op.MakeRoom,"освободить место под квестовую добычу",Id:take.Id,
                    Item:questItem,Sale:trash);
                if(FieldSafety.Allowed(s,room)) return room;
            }
            return new(Op.LeaveLoot,"нет безопасного способа освободить место",Id:take.Id);
        }
        var next=Once(s,take with {Item=questItem},key);
        return next.Op==Op.Close?new(Op.LeaveLoot,"добыча не изменилась",Id:take.Id):next;
    }

    private ActionPlan HandleWindow(Snapshot s)
    {
        var ui=s.Ui;
        if(ui.Pane==Pane.Loot && gathered!=0 && ui.LootId==gathered)
        {
            if(s.Time>gatherUntil+3)
                return new(Op.LeaveLoot,"истёк срок подтверждения доступа к объекту",Id:gathered);
            var take=new ActionPlan(Op.TakeLoot,"забрать содержимое объекта",Id:gathered);
            return FieldSafety.Allowed(s,take)?TakeOwned(s,take,"resource"+gathered):
                Hold(s,"повторно проверяю позицию и право на содержимое объекта");
        }
        if(ui.Pane==Pane.Loot && ui.LootId!=0 && s.Units.FirstOrDefault(u=>u.Id==ui.LootId && u.OwnLoot && u.Dead) is { } own)
        {
            if(FieldQuests && (s.LinkRecovering || episodes.Find(own.Id) is not {} body ||
                !body.Active(s.Time) || !FieldSafety.BodyAccess(s,own)))
                return new(Op.LeaveLoot,"перепроверяю доступ к добыче",Id:own.Id);
            return TakeOwned(s,new(Op.TakeLoot,"подобрать добычу",IntentPlanner.For(own,s),ui.LootId),"loot"+ui.LootId);
        }
        if(FieldQuests && ui.Pane==Pane.Loot && ui.LootId!=0 && episodes.Find(ui.LootId)!=null)
            return new(Op.LeaveLoot,"право на прежнюю добычу не подтверждено",Id:ui.LootId);
        var id=dialogQuest;
        if(id==0 || provider==null && !Quests.Contains(id)) return Hold(s,"постороннее окно");
        if(discovery.Unconfirmed(id)) return LeaveDialog(s,"ожидаю подтверждения операции с заданием");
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
        if(offline && Expedition is {Enabled:true} &&
            (s.Completed?.Contains(id)!=false || !QuestAgenda.FreshJournal(s) ||
            op is Op.SelectOffer or Op.Accept && !CanTake(s,id))) op=Op.Wait;
        if(op==Op.Wait)
        {
            if(s.Time<dialogUntil) return Hold(s,"сверка диалога",id);
            travel.Defer(key,s.Time+18);
            return Once(s,new(Op.Close,"нет подходящей операции",id),key);
        }
        Choice? reward=null;
        if(op==Op.Claim && ui.Rewards!=0)
        {
            if(s.Slots<1) return LeaveDialog(s,"нет места для награды");
            reward=ui.Choices?.Where(c=>c.Usable && c.Item>0 && c.Index>=1 && c.Index<=ui.Rewards)
                .OrderByDescending(c=>c.Score).ThenBy(c=>c.Index).FirstOrDefault();
            if(reward==null || ui.Choices?.Length!=ui.Rewards || ui.Choices.Any(c=>c.Item<=0))
                return s.Time<dialogUntil+3?Hold(s,"сверяю предметы",id):LeaveDialog(s,"не удалось подтвердить награду");
        }
        var result=Once(s,new(op,turn?"подтверждение сдачи":"приём задания",id,
            Reward:reward?.Index??0,Item:reward?.Item??0),key);
        if(result.Op==op && provider==null) dialogUntil=s.Time+1.2;
        return result;
    }
}
