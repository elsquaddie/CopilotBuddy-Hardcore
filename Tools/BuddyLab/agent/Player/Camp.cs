// Town work belongs to the same planner as questing. A service is owned only
// after a successful interaction. Shifted inventories and menus are read afresh.
internal sealed partial class Camp
{
    private readonly Dictionary<ulong,double> unavailable=[];
    private readonly Dictionary<ulong,int> attempts=[];
    private ulong owner;
    private readonly Vendors vendors=new();
    private Kitchen kitchen=new();
    internal void FireDeclined()=>kitchen.FireDeclined();
    private double lastKitchen=-100;
    private readonly Dictionary<int,(int min,double until)> bagOffers=[];
    private int lastWater=-1,waterBudget=-1;
    private BagState? fitting;
    private double fitUntil;
    private (BagState bag,double until)? retryBag;
    private double? kitchenSince;
    private bool training,inn,bound;
    private string oldHome="";
    private double? confirmTime;
    private Shop? knownInn;
    private int trainedLevel,trade;
    private readonly HashSet<int> skipped=[];
    private readonly HashSet<(int vendor,int item,int rank)> noStock=[];
    private Recipe? studying;
    private double studyUntil,inspectUntil;
    private readonly Dictionary<int,int> inspections=[];
    private double opened,settle,waitUntil;
    private int choices,closes;
    private Snapshot? quote;
    private readonly HashSet<int> dry=[],missing=[];
    private Point? servicesAt;
    private ActionPlan? pending;
    private double verifyUntil;
    private string? issue;
    public bool Visiting=>owner!=0;
    internal bool Answered {get;private set;}
    public string? Issue=>issue;

    public void Dispatched(Snapshot s,Receipt receipt)
    {
        if(!receipt.Issued) return;
        kitchen.Sent(s,receipt);
        var a=receipt.Command;
        switch(a.Op)
        {
            case Op.VisitVendor or Op.VisitTrainer or Op.VisitInn:
                quote=null;
                Answered=false;
                inn=a.Op==Op.VisitInn;
                oldHome=s.Bag?.Bind??"";
                confirmTime=null;
                owner=a.Id;
                training=a.Op==Op.VisitTrainer;
                trade=training?s.Camp?.Shops.FirstOrDefault(v=>v.Id==owner)?.Trade??PlannedTrade:0;
                opened=receipt.At;
                choices=closes=0;
                settle=0;
                waitUntil=receipt.At+.15;
                attempts[owner]=attempts.GetValueOrDefault(owner)+1;
                break;
            case Op.ChooseService:
                choices++;
                waitUntil=receipt.At+.55;
                break;
            case Op.ConfirmHome:
                confirmTime=receipt.At;
                waitUntil=receipt.At+.3;
                break;
            case Op.InspectBook:
                inspectUntil=receipt.At+2;
                inspections[a.Item]=inspections.GetValueOrDefault(a.Item)+1;
                break;
            case Op.StudyRecipe:
                studying=a.Book;
                studyUntil=receipt.At+7;
                break;
            case Op.EquipBag:
                fitting=a.Pouch;
                fitUntil=receipt.At+4;
                break;
            case Op.BuyBag or Op.StockWater or Op.StockReagent or Op.Sell or Op.Learn or Op.BuyRecipe:
                pending=a;
                verifyUntil=receipt.At+3;
                break;
            case Op.LeaveService:
                quote=null;
                closes++;
                waitUntil=receipt.At+.35;
                break;
        }
    }

    private static ActionPlan Wait(string reason)=>new(Op.Wait,reason);

    private ActionPlan? Verify(Snapshot s)
    {
        if(pending==null) return null;
        bool done=quote!=null && pending.Id==owner && ServiceEvidence.Confirmed(quote,s,pending);
        if(!done) return s.Time<verifyUntil?Wait("проверяю изменение сумки, монет или навыка"):
            new(Op.Stop,"нет подтверждения операции, повторную покупку или продажу не делаю");
        if(pending.Op==Op.StockReagent) kitchen=new Kitchen();
        Answered=true;
        pending=null;
        quote=null;
        waitUntil=s.Time+.2;
        return Wait("операция подтверждена");
    }

    private ActionPlan Leave(string reason)=>closes>=3?new(Op.Stop,"окно обслуживания не закрылось"):
        new(Op.LeaveService,reason,Id:owner);

    private ActionPlan? Bind(Snapshot s,CampFrame town)
    {
        bool near=town.Shops.Any(x=>x.Id==owner && x.Inn && x.Reach);
        if(confirmTime is {} sent)
        {
            // The confirmation popup may survive a dispatched click. Never
            // click it twice, even if the bag snapshot arrives out of order.
            if(near && s.Bag is {BindPrompt:false,Bind.Length:>1} bag &&
                bag.Bind!=oldHome && bag.Bind==bag.Area)
            {
                Answered=bound=true;
                if(s.Ui.Pane==Pane.Gossip) return Leave("новый дом подтверждён");
                owner=0;
                return Wait("дом подтверждён · "+bag.Bind);
            }
            return s.Time-sent<4?Wait("сверяю место возвращения"):new(Op.Stop,"привязка камня не подтверждена");
        }
        if(choices>0 && near && s.Bag?.BindPrompt==true)
        {
            Answered=true;
            return new(Op.ConfirmHome,"привязать камень к этой таверне",Id:owner);
        }
        return choices>0 && s.Time-opened<4?Wait("жду предложение хозяина таверны"):null;
    }

    public ActionPlan Continue(Snapshot s)
    {
        if(s.Camp is not { } town)
        {
            double deadline=pending!=null?verifyUntil:confirmTime+4??Math.Max(opened+1.7,waitUntil);
            return s.Time<deadline?Wait("жду данные об услугах"):new(Op.Stop,"нет данных об услугах");
        }
        if(Verify(s) is { } verification) return verification;
        if(s.Time<waitUntil) return Wait("жду обновления диалога");
        if(s.Ui.Pane!=Pane.None && !(s.Ui.Pane==Pane.Gossip && !s.Ui.Greeting) &&
            (inn || s.Ui.Pane!=(training?Pane.Trainer:Pane.Merchant))) return new(Op.Stop,"открылось другое окно");
        if(s.Guarding && s.Ui.Pane!=Pane.None) return Leave("закрываю своё окно перед охраной");
        if(inn && Bind(s,town) is {} binding) return binding;
        if(s.Ui.Pane==Pane.None)
        {
            if(closes==0 && s.Time-opened<1.7) return Wait("жду ответа NPC");
            if(!Answered && closes==0 && attempts[owner]>=2)
            {
                unavailable[owner]=s.Time+30;
                issue="нет ответа от NPC";
            }
            owner=0;
            return Wait("сверяю оставшиеся дела в лагере");
        }
        if(town.Shops.FirstOrDefault(x=>x.Id==owner && x.Reach) is not {} contact)
            return s.Time-opened<1.7?Wait("сверяю собеседника"):new(Op.Stop,"не вижу собеседника рядом");
        if(inn && !contact.Inn || training && contact.Trade!=trade)
            return new(Op.Stop,"назначение собеседника изменилось");
        if(closes>0) return Leave("жду закрытия своего окна");
        if(s.Ui.Pane==Pane.Gossip && !s.Ui.Greeting)
        {
            if(choices>=2)
            {
                issue="NPC не открыл нужную услугу";
                unavailable[owner]=s.Time+30;
                return Leave(issue);
            }
            return new(Op.ChooseService,inn?"выбрать место возвращения":training?"открыть обучение класса":"открыть торговлю",Id:owner);
        }
        if(!town.Loaded) return s.Time-opened<4?Wait("жду данные об услугах"):new(Op.Stop,"нет данных об услугах");
        if(training && (town.Menu?.Owns(owner,contact.Entry)!=true ||
            (trade==0?town.KnownLessonTokens==null:town.Professions?.Find(trade)?.Known==null)))
            return s.Time-opened<4?Wait("сверяю учителя, книгу и версию меню"):
                new(Op.Stop,"не подтверждены учитель, книга или версия меню");
        Answered=true;
        if(settle==0) settle=s.Time+(training?.65:.25);
        if(s.Time<settle) return Wait("сверяю список услуг");
        quote=s;
        if(!training)
        {
            var junk=town.Junk.FirstOrDefault();
            if(junk!=null) return new(Op.Sell,junk.Kind switch {"future-food"=>"продать обычную еду выше уровня","food"=>"продать запасную еду","spare"=>"продать лишнее снаряжение","incompatible-armor"=>"продать неподходящую броню",_=>"продать серый предмет"},Id:owner,Item:junk.Item,Sale:junk);
            if(town.Shops.FirstOrDefault(x=>x.Id==owner) is { } merchant)
            {
                if(KitchenOrder.Choose(s,owner) is { } order) return order;
                if(town.Kitchen?.Dishes.Any(d=>FieldKitchenSafety.Missing(s,d)!=null)==true)
                    dry.Add(merchant.Entry);
                if(s.Bag is {Water:>=0 and <WaterPack.Target} bagState && !s.Guarding)
                {
                    var pack=WaterPack.Choose(s);
                    // A fresh affordable offer supersedes a previous failed search.
                    // The dry cache only prevents another speculative trip.
                    if(pack!=null)
                    {
                        return new(Op.StockWater,$"пополнить запас воды · {bagState.Water}/{WaterPack.Target}",
                            Id:owner,Item:pack.Item,Pack:pack);
                    }
                    if(s.Time<settle+1 && town.Water?.Length==0) return Wait("проверяю наличие воды");
                    dry.Add(merchant.Entry);
                }
                if(town.Pouch is {Owned:0,Equipped:0,EmptySlot:>=20 and <=23} pouch && !s.Guarding && !s.Returning)
                {
                    if(pouch.CanBuy(s)) return new(Op.BuyBag,"купить одну обычную сумку",Id:owner,Item:pouch.Item,Pouch:pouch);
                    if(pouch.Price>0) bagOffers[merchant.Entry]=(pouch.Price,s.Time+600);
                    else if(Vendors.Bags(s,s.Pos)?.Any(p=>p.Entry==merchant.Entry)==true)
                    {
                        if(s.Time<settle+1) return Wait("сверяю наличие сумок");
                        bagOffers[merchant.Entry]=(int.MaxValue,s.Time+300);
                    }
                }
                if(town.Pouch?.Owned>0) return Leave("примерить новую сумку");
                if(s.Returning || s.Guarding) return Leave("проверка запаса воды завершена");
                var offers=(town.Recipes??[]).Where(b=>b.Vendor==merchant.Entry && b.Checked && !b.Owned && !b.Known &&
                    b.Price<=town.Coins && !noStock.Contains((b.Vendor,b.Item,b.Rank))).ToArray();
                if(s.Slots>0 && offers.Where(b=>b.Slot>0).MinBy(b=>b.Price) is { } offer)
                {
                    if(TradeReserve.DeferRecipe(s,offer) is { } reason) return Leave(reason);
                    return new(Op.BuyRecipe,"купить один доступный рецепт",Id:owner,Item:offer.Item,Book:offer);
                }
                if(offers.Length>0 && s.Time<settle+1) return Wait("сверяю наличие и цену рецепта");
                foreach(var b in offers) noStock.Add((b.Vendor,b.Item,b.Rank));
            }
            return Leave("торговля завершена");
        }
        bool Permitted(Lesson lesson)=>TrainerMenu.MayLearn(town,owner,lesson,s.Level,
            simulation:lesson.TeachingSpell.HasValue || accepted?.Request.Kind==TripKind.Profession);
        if(trade!=0)
        {
            string title=Secondary.Trades.TryGetValue(trade,out var secondary)?secondary.title:$"профессия {trade}";
            if(town.Skills?.Contains(trade)==true) return Leave("обучение подтверждено · "+title);
            var courses=town.Lessons.Where(l=>l.Trade==trade && Permitted(l)).ToArray();
            if(courses.Length==1) return new(Op.Learn,"изучить "+courses[0].Name,Id:owner,Training:courses[0]);
            if(s.Time<settle+1.5) return Wait("проверяю доступность начального навыка");
            skipped.Add(trade);
            issue="нет подтверждённого урока · "+title;
            return Leave(issue);
        }
        var lesson=town.Lessons.Where(l=>l.Trade==0 && Permitted(l)).MinBy(l=>l.Price);
        if(lesson!=null) return new(Op.Learn,"изучить "+lesson.Name,Id:owner,Training:lesson);
        if(town.Lessons.Any(l=>l.Trade!=0 || !TrainerMenu.Matches(town,owner,l) ||
            town.KnownLessonTokens!.Contains(l.Token)))
            return s.Time-opened<4?Wait("сверяю изменившийся список уроков"):Leave("неоднозначный список уроков");
        if(town.Lessons.Length==0){ trainedLevel=s.Level;requiredCoins=0; }
        else
        {
            requiredCoins=town.Lessons.Min(l=>l.Price);
            issue="не хватает монет на оставшиеся навыки";
        }
        return Leave(town.Lessons.Length>0?issue!:"доступных навыков больше нет");
    }

    internal ActionPlan? Cook(Snapshot s,Travel travel,CampFrame town)=>kitchen.Plan(s,travel,town);

    internal ActionPlan? Recipes(Snapshot s,Travel travel,CampFrame town,bool local,Point? village)
    {
        if(town.Recipes?.FirstOrDefault(r=>!r.Checked && !r.Owned && !r.Known) is { } check &&
            (studying!=null || village!=null || town.Shops.Length>0))
        {
            if(s.Time<inspectUntil) return Wait("сверяю книгу профессии");
            if(inspections.GetValueOrDefault(check.Item)>=3) return new(Op.Stop,"не могу подтвердить список рецептов");
            if(s.Moving || s.Vitals?.Gcd==true) return new(s.Moving?Op.Halt:Op.Wait,"подготовка к проверке книги");
            return new(Op.InspectBook,"сверить рецепт с книгой профессии",Item:check.Item,Book:check);
        }
        if(studying is { } pending)
        {
            if(town.Recipes?.Any(b=>b.Item==pending.Item && b.Known && !b.Owned)!=true)
                return new(s.Time<studyUntil?Op.Wait:Op.Stop,"проверяю появление рецепта в книге",Item:pending.Item);
            studying=null;
        }
        if(town.Recipes==null) return village!=null?Wait("читаю каталог рецептов"):null;
        if(town.Recipes.FirstOrDefault(b=>b.Owned && !b.Known) is { } book)
        {
            if(s.Moving || s.Vitals?.Gcd==true) return new(s.Moving?Op.Halt:Op.Wait,"готовлюсь изучить рецепт");
            return new(Op.StudyRecipe,"изучить купленный рецепт",Item:book.Item,Book:book);
        }
        if(s.Slots<1 || local && travel.Focus?.Job!=Job.Recipe) return null;
        string Key(Recipe r)=>"recipe"+r.Vendor+"/"+r.Item;
        if(village==null && travel.Focus?.Job!=Job.Recipe && town.Shops.Length<2) return null;
        var offer=travel.Prefer(town.Recipes.Where(b=>RecipeTrip(s,b) &&
            !noStock.Contains((b.Vendor,b.Item,b.Rank)) && b.Position.Flat(village??s.Pos)<210 &&
            travel.Allowed(Key(b),s.Time)),Key,b=>s.Pos.Distance(b.Position));
        if(offer==null) return null;
        var shop=town.Shops.FirstOrDefault(x=>x.Vendor && x.Entry==offer.Vendor);
        var target=new Goal(Job.Recipe,0,shop?.Pos??offer.Position,shop?.Id??0,Key(offer),3.5f);
        if(shop==null && s.Pos.Distance(offer.Position)<6 || shop!=null && unavailable.GetValueOrDefault(shop.Id)>s.Time)
        {
            noStock.Add((offer.Vendor,offer.Item,offer.Rank));
            travel.Complete();
            return Wait("торговец сейчас недоступен");
        }
        return Approach(s,travel,target with {ServiceEntry=offer.Vendor},shop,"сверить рецепты у торговца",item:offer.Item);
    }

    private static bool RecipeTrip(Snapshot s,Recipe book)=>s.Slots>0 && book.Checked && !book.Owned &&
        !book.Known && TradeReserve.DeferRecipe(s,book)==null;

    // The map is a discovery hint. Only an actual reachable merchant or class trainer
    // can receive an interaction. Keep the same errand when a previously unseen NPC loads.
    private double tryServices;
    private int lastLevel,learnAt,requiredCoins;
    public void ObserveLevel(Snapshot s)
    {
        ReconcileServices(s);
        // Reconnecting is not a level-up. Check locally in town, but do not travel
        // back just because this process has no record of the last trainer visit.
        if(lastLevel>0 && s.Level>lastLevel && s.Level%2==0)
        {
            learnAt=s.Level;
            requiredCoins=0;
            tryServices=0;
        }
        lastLevel=s.Level;
        if(s.Camp?.ClassReviewed==s.Level) trainedLevel=s.Level;
    }
    private bool CanStudy(Snapshot s)=>s.Level>=2 && s.Level%2==0 && trainedLevel<s.Level &&
        s.Camp is { } c && c.Coins>=requiredCoins;
    internal int PlannedTrade {get;private set;}
    public bool NeedsTraining(Snapshot s)=>learnAt==s.Level && CanStudy(s) && s.Time>=tryServices;
    private bool WaterTripPaused(Snapshot s)=>waterRoute.Cooling(s) &&
        s.Camp?.Shops.Any(v=>v.Vendor && v.Pos.Flat(s.Pos)<100)!=true;
    public bool NeedsWater(Snapshot s)=>s.Bag is {Water:>=0 and <=4} && s.Camp is {Coins:>=25} &&
        s.Time>=tryServices && !WaterTripPaused(s) && (FieldSafety.AtCamp(s) || s.Bag.Water==0 || s.Time>=nextWaterTrip);

    public ActionPlan? Resupply(Snapshot s,Travel travel,bool training,bool water)
    {
        if(s.Time<tryServices || travel.Focus is {Job:not (Job.Trainer or Job.Water)}) return null;
        if(water && !training && WaterTripPaused(s)) return null;
        if(water && Provision(s,travel,false,true) is { } buy) return buy;
        if(training && Provision(s,travel,true,true) is { } lesson) return lesson;
        tryServices=s.Time+90;
        return null;
    }

    public ActionPlan? Provision(Snapshot s,Travel travel,bool training,bool explicitTrip,bool bag=false)
    {
        if(s.Camp is not { } town || s.Guarding) return null;
        if(s.Bag is {Water:>=0} supplies && (lastWater!=supplies.Water || waterBudget!=town.Coins))
        {
            dry.Clear();
            lastWater=supplies.Water;
            waterBudget=town.Coins;
        }
        var job=bag?Job.Bag:training?Job.Trainer:Job.Water;
        if(job==Job.Water && WaterTripPaused(s)) return null;
        bool shortage=kitchen.Reviewed && town.Kitchen?.Dishes.Any(d=>FieldKitchenSafety.Missing(s,d)!=null)==true;
        if(bag ? town.Pouch is not {Owned:0,Equipped:0,EmptySlot:>=20 and <=23} pack ||
                s.Slots<1 || town.Coins*5L<pack.ListPrice*4L || s.Returning :
            training ? !CanStudy(s) :
            !shortage && s.Bag is not {Water:>=0 and <=15} || s.Slots<1 && town.Junk.Length==0 || town.Coins<1)
        {
            if(travel.Focus?.Job==job) travel.Complete();
            return null;
        }
        bool committed=travel.Focus?.Job==job;
        if(!committed && travel.Focus!=null && !s.Returning) return null;
        bool inTown=town.Shops.Any(v=>v.Inn) || town.Shops.Length>=2 ||
            s.Bag is { Bind.Length:>1 } b && b.Bind==b.Area && !Pilot.ZoneLabel(b.Bind);
        if(!explicitTrip && !inTown && !committed) return null;
        if(servicesAt==null || servicesAt.Value.Flat(s.Pos)>250) servicesAt=s.Pos;
        var hints=bag?Vendors.Bags(s,servicesAt.Value):Vendors.Nearby(s,servicesAt.Value,training,
            explicitTrip && !inTown?1000:225);
        if(hints==null) return Wait("проверяю местных торговцев и учителей");
        string KeyFor(int entry)=>(bag?"bag":training?"class":"water")+entry;
        bool Available(int id)=>!missing.Contains(id) && (job!=Job.Water || !waterRoute.Cooling(s) ||
            town.Shops.Any(v=>v.Entry==id && v.Vendor && v.Pos.Flat(s.Pos)<100)) && (bag ?
            !bagOffers.TryGetValue(id,out var quote) || quote.until<s.Time || quote.min<=town.Coins :
            training || !dry.Contains(id)) && travel.Allowed(KeyFor(id),s.Time);
        var goals=new List<Goal>();
        foreach(var npc in town.Shops.Where(v=>Available(v.Entry) &&
            (training?v.Trainer:v.Vendor && (!bag && v.Inn || hints.Any(p=>p.Entry==v.Entry))) &&
            unavailable.GetValueOrDefault(v.Id)<=s.Time))
            goals.Add(new Goal(job,0,npc.Pos,npc.Id,KeyFor(npc.Entry),3.5f){ServiceEntry=npc.Entry});
        foreach(var hint in hints.Where(v=>Available(v.Entry) && !town.Shops.Any(n=>n.Entry==v.Entry)))
        {
            if(hint.Pos.Distance(s.Pos)<10)
            {
                missing.Add(hint.Entry);
                if(travel.ActiveKey==KeyFor(hint.Entry)) travel.Complete();
                continue;
            }
            goals.Add(new Goal(job,0,hint.Pos,0,KeyFor(hint.Entry),3.5f){ServiceEntry=hint.Entry});
        }
        if(goals.Count==0)
        {
            if(committed) travel.Complete();
            return null;
        }
        var goal=travel.Prefer(goals,g=>g.Key,g=>s.Pos.Distance(g.Target))!;
        return Approach(s,travel,goal,town.Shops.FirstOrDefault(v=>v.Id==goal.Id),
            bag?"проверить цену сумки":training?"проверить новые навыки класса":"проверить запас воды");
    }

    internal void DeferBag(BagState bag,double until)=>retryBag=(bag,until);
    internal ActionPlan? FitBag(Snapshot s,CampFrame town)
    {
        if(fitting is { } fit)
        {
            if(town.Pouch?.EquippedFrom(fit)!=true)
            {
                if(s.Time<fitUntil) return Wait("проверяю увеличение вместимости сумок");
                retryBag=(fit,s.Time+45);
                fitting=null;
                return Wait("сумка не подтверждена · проверю позже");
            }
            fitting=null;
            retryBag=null;
            return Wait("новые места в сумке подтверждены");
        }
        if(town.Pouch is {CanEquip:true} pouch && s.Calm && !s.Casting && !s.Guarding && !s.Returning &&
            s.Ui.Pane==Pane.None && !(retryBag is { } skip && skip.bag==pouch && s.Time<skip.until))
            return new(s.Moving?Op.Halt:Op.EquipBag,"надеть сумку в свободную ячейку",Item:pouch.Item,Pouch:pouch);
        return null;
    }

    private ActionPlan? ReviewCooking(Snapshot s,Travel travel,CampFrame town)
    {
        if(s.Time-lastKitchen>40 && town.Kitchen?.Owned!=true && !kitchen.Working)
        {
            kitchen=new Kitchen();
            kitchenSince=null;
        }
        lastKitchen=s.Time;
        kitchenSince??=s.Time;
        if(town.Kitchen==null && s.Time-kitchenSince<1.5) return Wait("проверяю место для готовки");
        return kitchen.Plan(s,travel,town);
    }

    public ActionPlan? Plan(Snapshot s,Travel travel,bool localQuest,bool allowTrip,Point? destination,Point? study)
    {
        if(s.Camp is not { } town) return null;
        ObserveLevel(s);
        if(FitBag(s,town) is { } equip) return equip;
        bool sell=town.Junk.Length>0 && (!KeepVisits || s.Slots<=3 || travel.Focus?.Job==Job.Vendor);
        if(study!=null && town.Skills?.Contains(185)==true && ReviewCooking(s,travel,town) is { } cooking) return cooking;
        if(sell && travel.Focus==null && town.Shops.FirstOrDefault(x=>x.Vendor && x.Reach &&
            unavailable.GetValueOrDefault(x.Id)<=s.Time && travel.Allowed(Key(x,false),s.Time)) is { } here)
            return Approach(s,travel,here,false);
        if(Provision(s,travel,false,!allowTrip) is { } water) return water;
        if(Provision(s,travel,true,!allowTrip) is { } trainingVisit) return trainingVisit;
        if(Provision(s,travel,false,!allowTrip,true) is { } packTrip) return packTrip;
        var keeper=town.Shops.Where(x=>x.Inn && x.Vendor && x.Pos.Flat(s.Pos)<=125).MinBy(x=>x.Pos.Flat(s.Pos));
        if(keeper!=null && (knownInn==null || keeper.Id!=knownInn.Id && knownInn.Pos.Flat(s.Pos)>125))
        {
            knownInn=keeper;
            bound=false;
        }
        bool atVillage=keeper!=null && town.Shops.Length>=2 && s.Calm && s.Bag is {Area.Length:>1} stop &&
            !Pilot.ZoneLabel(stop.Area) && !s.Returning && !s.Guarding;
        if((!allowTrip || atVillage) && knownInn!=null && !bound && s.Bag is { } bag)
        {
            if(bag.Area.Length>0 && bag.Bind==bag.Area && !Pilot.ZoneLabel(bag.Bind)) bound=true;
            else if(attempts.GetValueOrDefault(knownInn.Id)>=2 && unavailable.GetValueOrDefault(knownInn.Id)>s.Time)
                return new(Op.Stop,"хозяин таверны не подтвердил привязку");
            else if(travel.Focus is null or { Job:Job.Inn } || atVillage && !localQuest &&
                travel.Focus?.Job is Job.Search or Job.HandIn or Job.PickUp)
            {
                var live=town.Shops.FirstOrDefault(x=>x.Id==knownInn.Id && x.Inn);
                if(live==null && knownInn.Pos.Flat(s.Pos)<12) return new(Op.Stop,"не вижу хозяина таверны");
                var goal=new Goal(Job.Inn,0,knownInn.Pos,knownInn.Id,"inn"+knownInn.Id,3.5f){ServiceEntry=knownInn.Entry};
                return Approach(s,travel,goal,live,"обратиться к хозяину таверны");
            }
        }
        if(study is { } village && (!localQuest || travel.Focus?.Job==Job.Study) &&
            (!sell || s.Slots>3) && town.Skills!=null && Secondary.Trades.Keys.Except(town.Skills).Any())
        {
            var courses=Vendors.Instructors(s,village);
            if(courses==null) return Wait("проверяю учителей профессий");
            var place=travel.Prefer(courses.Where(p=>!town.Skills.Contains(p.Trade) && !skipped.Contains(p.Trade) &&
                travel.Allowed("trade"+p.Entry,s.Time)),p=>"trade"+p.Entry,p=>s.Pos.Distance(p.Pos));
            if(place!=null)
            {
                var teacher=town.Shops.FirstOrDefault(unit=>unit.Entry==place.Entry && unit.Trade==place.Trade);
                var point=teacher?.Pos??place.Pos;
                if(teacher==null && point.Distance(s.Pos)<7 || teacher!=null && attempts.GetValueOrDefault(teacher.Id)>=2)
                {
                    skipped.Add(place.Trade);
                    issue="нет подтверждения учителя · "+Secondary.Trades[place.Trade].title;
                    travel.Complete();
                    return Wait(issue);
                }
                var target=new Goal(Job.Study,0,point,teacher?.Id??0,"trade"+place.Entry,3.5f);
                return Approach(s,travel,target with {ServiceEntry=place.Entry},teacher,
                    "проверить урок · "+Secondary.Trades[place.Trade].title,place.Trade);
            }
        }
        if((!sell || s.Slots>3) && Recipes(s,travel,town,localQuest,study) is { } recipe) return recipe;
        if(localQuest && !(s.Slots<=3 && sell) && travel.Focus?.Job is not (Job.Vendor or Job.Trainer)) return null;
        Shop? Nearby(bool trainer)=>travel.Prefer(town.Shops.Where(x=>(trainer?x.Trainer:x.Vendor) &&
                s.Pos.Distance(x.Pos)<=115 && unavailable.GetValueOrDefault(x.Id)<=s.Time &&
                travel.Allowed(Key(x,trainer),s.Time)),x=>Key(x,trainer),x=>s.Pos.Distance(x.Pos)-(x.Reach?10:0));
        if(sell && Nearby(false) is { } merchant)
            return Approach(s,travel,merchant,false);
        if(allowTrip && sell && s.Slots<=2 && (!localQuest || s.Slots==0) &&
            vendors.Towards(s,travel,destination) is { } trip)
        {
            if(travel.Focus is {Job:Job.Vendor,ServiceEntry:>0} target)
                Reserve(s,target,"проверить торговца");
            return trip;
        }
        if(localQuest && travel.Focus?.Job!=Job.Trainer) return null;
        if(CanStudy(s) && Nearby(true) is { } classTrainer) return Approach(s,travel,classTrainer,true);
        return null;
    }

    private static string Key(Shop shop,bool train)=>(train?"train":"sell")+shop.Id;
    private ActionPlan Approach(Snapshot s,Travel travel,Shop shop,bool train)
    {
        var goal=new Goal(train?Job.Trainer:Job.Vendor,0,shop.Pos,shop.Id,Key(shop,train),3.5f){ServiceEntry=shop.Entry};
        return Approach(s,travel,goal,shop,train?"проверить навыки класса":"проверить торговца");
    }
}

// A quote comes from this merchant. A known vendor in the world index can
// suggest a trip, but only current stock and a live recipe justify spending.
internal static class KitchenOrder
{
    internal static ActionPlan? Choose(Snapshot s,ulong merchant)
    {
        if(s.Camp is not {Kitchen:{ } book,Reagents:{ } offers}) return null;
        if(s.Bag?.Water is >=0 and <=4 && WaterPack.Choose(s)!=null) return null;
        foreach(var dish in book.Dishes.OrderByDescending(d=>d.Bonus).ThenByDescending(d=>d.Trains))
        {
            var pack=offers.Where(p=>FieldKitchenSafety.Offer(s,dish,p)).MinBy(p=>p.Price);
            if(pack==null) continue;
            var order=new ActionPlan(Op.StockReagent,"докупить расходник для кулинарии",
                Id:merchant,Spell:dish.Item,Item:pack.Item,Pack:pack);
            if(FieldKitchenSafety.Allowed(s,order)) return order;
        }
        return null;
    }
}
