// Town work belongs to the same planner as questing. A service is owned only
// after a successful interaction. Shifted inventories and menus are read afresh.
internal sealed class Camp
{
    private readonly Dictionary<ulong,double> unavailable=[];
    private readonly Dictionary<ulong,int> attempts=[];
    private ulong owner;
    private readonly Vendors vendors=new();
    private Kitchen kitchen=new();
    private double lastKitchen=-100;
    private readonly Dictionary<int,(int min,double until)> bagOffers=[];
    private int lastWater=-1,waterBudget=-1;
    private BagState? fitting;
    private double fitUntil;
    private double? kitchenSince;
    private bool training,inn,bound;
    private string oldHome="";
    private double confirmTime;
    private Shop? knownInn;
    private int trainedLevel,trade;
    private readonly HashSet<int> skipped=[];
    private readonly HashSet<(int vendor,int item,int rank)> noStock=[];
    private Recipe? studying;
    private double studyUntil,inspectUntil;
    private readonly Dictionary<int,int> inspections=[];
    private double opened,settle,waitUntil;
    private int choices,closes;
    private int before,beforeWater;
    private readonly HashSet<int> dry=[],missing=[];
    private Point? servicesAt;
    private ActionPlan? pending;
    private double verifyUntil;
    private string? issue;
    public bool Visiting=>owner!=0;
    public string? Issue=>issue;

    public void Dispatched(Snapshot s,Receipt receipt)
    {
        kitchen.Sent(s,receipt);
        var a=receipt.Command;
        switch(a.Op)
        {
            case Op.VisitVendor or Op.VisitTrainer or Op.VisitInn:
                inn=a.Op==Op.VisitInn;
                oldHome=s.Bag?.Bind??"";
                confirmTime=0;
                owner=a.Id;
                training=a.Op==Op.VisitTrainer;
                trade=training?s.Camp?.Shops.FirstOrDefault(v=>v.Id==owner)?.Trade??0:0;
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
            case Op.BuyBag or Op.StockWater or Op.Sell or Op.Learn or Op.BuyRecipe:
                pending=a;
                verifyUntil=receipt.At+3;
                break;
            case Op.LeaveService:
                closes++;
                waitUntil=receipt.At+.35;
                break;
        }
    }

    private static ActionPlan Wait(string reason)=>new(Op.Wait,reason);

    private ActionPlan? Verify(Snapshot s,CampFrame town)
    {
        if(pending==null) return null;
        bool done=pending switch
        {
            {Pouch:{ } bought}=>town.Pouch is {Owned:>0} actual && actual.Item==bought.Item && town.Coins==before-bought.Price,
            {Pack:{ } pack}=>s.Bag?.Water==beforeWater+pack.Quantity && town.Coins==before-pack.Price,
            {Book:{ } purchased}=>town.Recipes?.Any(b=>b.Item==purchased.Item && b.Owned)==true &&
                town.Coins==before-purchased.Price,
            {Sale:{ } sale}=>!town.Junk.Any(x=>x.Guid==sale.Guid) &&
                town.Coins>=before+(long)sale.Price*sale.Count,
            {Training:{Trade:>0} course}=>town.Skills?.Contains(course.Trade)==true &&
                town.Coins==before-course.Price,
            {Training:{ } lesson}=>town.Loaded && !town.Lessons.Any(x=>x.Token==lesson.Token) &&
                town.Coins==before-lesson.Price,
            _=>false
        };
        if(!done) return s.Time<verifyUntil?Wait("проверяю изменение сумки, монет или навыка"):
            new(Op.Stop,"нет подтверждения операции, повторную покупку или продажу не делаю");
        pending=null;
        waitUntil=s.Time+.2;
        return Wait("операция подтверждена");
    }

    private ActionPlan Leave(string reason)=>closes>=3?new(Op.Stop,"окно обслуживания не закрылось"):
        new(Op.LeaveService,reason,Id:owner);

    public ActionPlan Continue(Snapshot s)
    {
        if(s.Camp is not { } town) return new(Op.Stop,"нет данных об услугах");
        if(s.Guarding && s.Ui.Pane!=Pane.None) return Leave("закрываю своё окно перед охраной");
        if(Verify(s,town) is { } verification) return verification;
        if(s.Time<waitUntil) return Wait("жду обновления диалога");
        if(inn && s.Bag is { } bag)
        {
            if(!town.Shops.Any(x=>x.Id==owner && x.Inn && x.Reach)) return new(Op.Stop,"хозяин таверны вне доступа");
            if(choices>0 && bag.Bind.Length>0 && bag.Bind!=oldHome && bag.Bind!="!")
            {
                bound=true;
                if(s.Ui.Pane==Pane.Gossip) return Leave("новый дом подтверждён");
                owner=0;
                return Wait("дом подтверждён · "+bag.Bind);
            }
            if(confirmTime>0)
                return s.Time-confirmTime<4?Wait("сверяю место возвращения"):new(Op.Stop,"привязка камня не подтверждена");
            if(choices>0 && bag.BindPrompt) return new(Op.ConfirmHome,"привязать камень к этой таверне",Id:owner);
            if(choices>0 && s.Time-opened<4) return Wait("жду предложение хозяина таверны");
        }
        if(s.Ui.Pane==Pane.None)
        {
            if(closes==0 && s.Time-opened<1.7) return Wait("жду ответа NPC");
            if(closes==0 && attempts[owner]>=2)
            {
                unavailable[owner]=s.Time+30;
                issue="нет ответа от NPC";
            }
            owner=0;
            return Wait("сверяю оставшиеся дела в лагере");
        }
        if(!town.Shops.Any(x=>x.Id==owner && x.Reach)) return new(Op.Stop,"не вижу собеседника рядом");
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
        if(s.Ui.Pane!=(training?Pane.Trainer:Pane.Merchant)) return new(Op.Stop,"открылось другое окно");
        if(!town.Loaded) return s.Time-opened<4?Wait("жду данные об услугах"):new(Op.Stop,"нет данных об услугах");
        if(settle==0) settle=s.Time+(training?.65:.25);
        if(s.Time<settle) return Wait("сверяю список услуг");
        before=town.Coins;
        if(!training)
        {
            var junk=town.Junk.FirstOrDefault();
            if(junk!=null) return new(Op.Sell,junk.Kind switch {"future-food"=>"продать обычную еду выше уровня","food"=>"продать запасную еду","spare"=>"продать лишнее снаряжение","incompatible-armor"=>"продать неподходящую броню",_=>"продать серый предмет"},Id:owner,Item:junk.Item,Sale:junk);
            if(town.Shops.FirstOrDefault(x=>x.Id==owner) is { } merchant)
            {
                if(s.Bag is {Water:>=0 and <WaterPack.Target} bagState && !s.Guarding)
                {
                    var pack=WaterPack.Choose(s);
                    // A fresh affordable offer supersedes a previous failed search.
                    // The dry cache only prevents another speculative trip.
                    if(pack!=null)
                    {
                        beforeWater=bagState.Water;
                        return new(Op.StockWater,$"пополнить запас воды · {beforeWater}/{WaterPack.Target}",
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
                    return new(Op.BuyRecipe,"купить один доступный рецепт",Id:owner,Item:offer.Item,Book:offer);
                if(offers.Length>0 && s.Time<settle+1) return Wait("сверяю наличие и цену рецепта");
                foreach(var b in offers) noStock.Add((b.Vendor,b.Item,b.Rank));
            }
            return Leave("торговля завершена");
        }
        if(trade!=0)
        {
            string title=Secondary.Trades.TryGetValue(trade,out var secondary)?secondary.title:$"профессия {trade}";
            if(town.Skills?.Contains(trade)==true) return Leave("обучение подтверждено · "+title);
            var courses=town.Lessons.Where(l=>l.Trade==trade && l.Price is >=0 and <=100 && l.Price<=town.Coins).ToArray();
            if(courses.Length==1) return new(Op.Learn,"изучить "+courses[0].Name,Id:owner,Training:courses[0]);
            if(s.Time<settle+1.5) return Wait("проверяю доступность начального навыка");
            skipped.Add(trade);
            issue="нет подтверждённого урока · "+title;
            return Leave(issue);
        }
        var lesson=town.Lessons.Where(l=>l.Price>=0 && l.Price<=town.Coins).MinBy(l=>l.Price);
        if(lesson!=null) return new(Op.Learn,"изучить "+lesson.Name,Id:owner,Training:lesson);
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
        var offer=travel.Prefer(town.Recipes.Where(b=>b.Checked && !b.Owned && !b.Known && b.Price<=town.Coins &&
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
        if(shop?.Reach!=true) return travel.Go(s,[target]);
        travel.Arrive(target);
        return new(s.Moving?Op.Halt:Op.VisitVendor,"сверить рецепты у торговца",Id:shop.Id);
    }

    // The map is a discovery hint. Only an actual reachable merchant or class trainer
    // can receive an interaction. Keep the same errand when a previously unseen NPC loads.
    private double tryServices;
    private int lastLevel,learnAt,requiredCoins;
    public void ObserveLevel(Snapshot s)
    {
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
    public bool NeedsTraining(Snapshot s)=>learnAt==s.Level && CanStudy(s) && s.Time>=tryServices;
    public bool NeedsWater(Snapshot s)=>s.Bag is {Water:>=0 and <=4} && s.Camp is {Coins:>=25} &&
        s.Time>=tryServices;

    public ActionPlan? Resupply(Snapshot s,Travel travel,bool training,bool water)
    {
        if(s.Time<tryServices || travel.Focus is {Job:not (Job.Trainer or Job.Water)}) return null;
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
        if(bag ? town.Pouch is not {Owned:0,Equipped:0,EmptySlot:>=20 and <=23} pack ||
                s.Slots<1 || town.Coins*5L<pack.ListPrice*4L || s.Returning :
            training ? !CanStudy(s) :
            s.Bag is not {Water:>=0 and <=15} || s.Slots<1 && town.Junk.Length==0 || town.Coins<1)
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
        bool Available(int id)=>!missing.Contains(id) && (bag ?
            !bagOffers.TryGetValue(id,out var quote) || quote.until<s.Time || quote.min<=town.Coins :
            training || !dry.Contains(id)) && travel.Allowed(KeyFor(id),s.Time);
        var goals=new List<Goal>();
        foreach(var npc in town.Shops.Where(v=>Available(v.Entry) &&
            (training?v.Trainer:v.Vendor && (!bag && v.Inn || hints.Any(p=>p.Entry==v.Entry))) &&
            unavailable.GetValueOrDefault(v.Id)<=s.Time))
            goals.Add(new(job,0,npc.Pos,npc.Id,KeyFor(npc.Entry),3.5f));
        foreach(var hint in hints.Where(v=>Available(v.Entry) && !town.Shops.Any(n=>n.Entry==v.Entry)))
        {
            if(hint.Pos.Distance(s.Pos)<10)
            {
                missing.Add(hint.Entry);
                if(travel.ActiveKey==KeyFor(hint.Entry)) travel.Complete();
                continue;
            }
            goals.Add(new(job,0,hint.Pos,0,KeyFor(hint.Entry),3.5f));
        }
        if(goals.Count==0)
        {
            if(committed) travel.Complete();
            return null;
        }
        var goal=travel.Prefer(goals,g=>g.Key,g=>s.Pos.Distance(g.Target))!;
        if(goal.Id==0 || !town.Shops.Any(v=>v.Id==goal.Id && v.Reach)) return travel.Go(s,[goal]);
        travel.Arrive(goal);
        if(s.Moving) return new(Op.Halt,"остановка у NPC");
        return new(training?Op.VisitTrainer:Op.VisitVendor,bag?"проверить цену сумки":training?"проверить новые навыки класса":"проверить запас воды",Id:goal.Id);
    }

    public ActionPlan? Plan(Snapshot s,Travel travel,bool localQuest,bool allowTrip,Point? destination,Point? study)
    {
        if(s.Camp is not { } town) return null;
        // Preserve a confirmed empty class menu across runs of the same character.
        // Unaffordable lessons stay eligible on the next visit.
        ObserveLevel(s);
        if(fitting is { } fit)
        {
            if(town.Pouch is not {Equipped:>0} live || live.Item!=fit.Item || live.Storage<fit.Storage+fit.Capacity)
                return new(s.Time<fitUntil?Op.Wait:Op.Stop,"проверяю увеличение вместимости сумок");
            fitting=null;
            return Wait("новые места в сумке подтверждены");
        }
        if(town.Pouch is {Owned:>0,Equipped:0,EmptySlot:>=20 and <=23} pouch && s.Calm)
            return new(s.Moving?Op.Halt:Op.EquipBag,"надеть сумку в свободную ячейку",Item:pouch.Item,Pouch:pouch);
        bool sell=town.Junk.Length>0;
        if(study!=null && town.Skills?.Contains(185)==true)
        {
            if(s.Time-lastKitchen>40 && town.Kitchen?.Owned!=true)
            {
                kitchen=new Kitchen();
                kitchenSince=null;
            }
            lastKitchen=s.Time;
            kitchenSince??=s.Time;
            if(town.Kitchen==null && s.Time-kitchenSince<1.5) return Wait("проверяю место для готовки");
            if(kitchen.Plan(s,travel,town) is { } cooking) return cooking;
        }
        if(sell && travel.Focus==null && town.Shops.FirstOrDefault(x=>x.Vendor && x.Reach &&
            unavailable.GetValueOrDefault(x.Id)<=s.Time && travel.Allowed(Key(x,false),s.Time)) is { } here)
            return Approach(s,travel,here,false);
        if(Provision(s,travel,false,!allowTrip) is { } water) return water;
        if(Provision(s,travel,true,!allowTrip) is { } trainingVisit) return trainingVisit;
        if(Provision(s,travel,false,!allowTrip,true) is { } packTrip) return packTrip;
        var keeper=town.Shops.Where(x=>x.Inn && x.Vendor && x.Pos.Flat(s.Pos)<=125).MinBy(x=>x.Pos.Flat(s.Pos));
        knownInn??=keeper;
        if(!allowTrip && knownInn!=null && !bound && s.Bag is { } bag)
        {
            if(bag.Area.Length>0 && bag.Bind==bag.Area) bound=true;
            else if(attempts.GetValueOrDefault(knownInn.Id)>=2 && unavailable.GetValueOrDefault(knownInn.Id)>s.Time)
                return new(Op.Stop,"хозяин таверны не подтвердил привязку");
            else if(travel.Focus is null or { Job:Job.Inn })
            {
                var live=town.Shops.FirstOrDefault(x=>x.Id==knownInn.Id && x.Inn);
                if(live==null && knownInn.Pos.Flat(s.Pos)<12) return new(Op.Stop,"не вижу хозяина таверны");
                if(live?.Reach!=true)
                    return travel.Go(s,[new(Job.Inn,0,knownInn.Pos,knownInn.Id,"inn"+knownInn.Id,3.5f)]);
                travel.Arrive(new(Job.Inn,0,live.Pos,live.Id,"inn"+live.Id,3.5f));
                if(s.Moving) return new(Op.Halt,"останавливаюсь у хозяина таверны");
                return new(Op.VisitInn,"обратиться к хозяину таверны",Id:knownInn.Id);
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
                if(teacher?.Reach!=true) return travel.Go(s,[target]);
                travel.Arrive(target);
                if(s.Moving) return new(Op.Halt,"остановка у учителя профессии");
                return new(Op.VisitTrainer,"проверить урок · "+Secondary.Trades[place.Trade].title,Id:teacher.Id);
            }
        }
        if((!sell || s.Slots>3) && Recipes(s,travel,town,localQuest,study) is { } recipe) return recipe;
        if(localQuest && !(s.Slots<=3 && sell) && travel.Focus?.Job is not (Job.Vendor or Job.Trainer)) return null;
        Shop? Nearby(bool trainer)=>travel.Prefer(town.Shops.Where(x=>(trainer?x.Trainer:x.Vendor) &&
                s.Pos.Distance(x.Pos)<=115 && unavailable.GetValueOrDefault(x.Id)<=s.Time &&
                travel.Allowed(Key(x,trainer),s.Time)),x=>Key(x,trainer),x=>s.Pos.Distance(x.Pos)-(x.Reach?10:0));
        if(sell && Nearby(false) is { } merchant) return Approach(s,travel,merchant,false);
        if(allowTrip && sell && s.Slots<=2 && (!localQuest || s.Slots==0) &&
            vendors.Towards(s,travel,destination) is { } trip) return trip;
        if(localQuest && travel.Focus?.Job!=Job.Trainer) return null;
        if(CanStudy(s) && Nearby(true) is { } classTrainer) return Approach(s,travel,classTrainer,true);
        return null;
    }

    private static string Key(Shop shop,bool train)=>(train?"train":"sell")+shop.Id;
    private static ActionPlan Approach(Snapshot s,Travel travel,Shop shop,bool train)
    {
        if(!shop.Reach) return travel.Go(s,[new Goal(train?Job.Trainer:Job.Vendor,0,shop.Pos,
            shop.Id,Key(shop,train),3.5f)]);
        travel.Arrive(new(train?Job.Trainer:Job.Vendor,0,shop.Pos,shop.Id,Key(shop,train),3.5f));
        if(s.Moving) return new(Op.Halt,"останавливаюсь у NPC");
        return new(train?Op.VisitTrainer:Op.VisitVendor,train?"проверить навыки класса":"проверить торговца",Id:shop.Id);
    }
}
