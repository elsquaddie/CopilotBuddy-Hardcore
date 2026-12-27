// A catalogue price has no merchant slot and can never be dispatched. A real
// WaterPack, with a slot and a new price, is required by the service owner.
internal sealed record TripDrink(int Item,int Price,int Quantity,int Level);
internal static partial class WorldCompiler
{
    private static readonly Lazy<Task<ILookup<int,TripDrink>>> drinks=new(()=>Task.Run(ReadDrinks));
    internal static Task<ILookup<int,TripDrink>> TripDrinks=>drinks.Value;

    private static ILookup<int,TripDrink> ReadDrinks()
    {
        var offers=Rows("item_template").Where(row=>WaterPack.Standard(row.Int("entry")))
            .Select(row=>new TripDrink(row.Int("entry"),row.Int("BuyPrice"),row.Int("BuyCount"),row.Int("RequiredLevel")))
            .Where(p=>p.Price>0 && p.Quantity is >0 and <=5 && p.Level>=0).ToDictionary(p=>p.Item);
        return Rows("npc_vendor").Where(row=>row.Int("ExtendedCost")==0 && row.Int("maxcount")==0 &&
            offers.ContainsKey(row.Int("item"))).ToLookup(row=>row.Int("entry"),row=>offers[row.Int("item")]);
    }
}

// The optional offline planner nominates an existing service owner. It does
// not acquire the dialog, verify its own payment or issue a second command.
internal sealed partial class Director
{
    // M07 may supply a single optional request. Profession.Key is the skill,
    // Site.Entry its trainer. No profession is inferred or enabled here.
    internal Func<Snapshot,TripService?>? ProfessionRequest {get;init;}
    internal int ConfirmedTripSupplies=>camp.ConfirmedSupplies;

    private bool TripServiceAllowed(Snapshot s,ExpeditionPlanner plan)=>
        offline && plan.Enabled && !plan.Stopped && s.Calm && !s.Guarding && !s.Returning &&
        !s.Parking && !s.LinkRecovering && !s.Casting && !s.LocalLoot &&
        Atlas?.Tasks is {Selected:null,Waiting:null,Returning:false};

    internal void RefreshTripServices(Snapshot s,ExpeditionPlanner plan)
    {
        if(!TripServiceAllowed(s,plan) || camp.Committed || s.Ui.Pane!=Pane.None) return;
        camp.RefreshTripRequests(s,plan,Trades?.Offer(s,Agenda.Primary)??ProfessionRequest?.Invoke(s));
    }

    internal ActionPlan? TripServiceStep(Snapshot s,ExpeditionPlanner plan,TripLeg leg)
    {
        if(plan.Active!=leg || !TripServiceAllowed(s,plan) || camp.Committed || s.Ui.Pane!=Pane.None) return null;
        if(camp.AcceptTrip(s,plan,leg,travel) is {} step) return step;
        plan.Reject(s,leg.Site,"условия обслуживания изменились");
        return Hold(s,"пересматриваю снабжение");
    }

    private ActionPlan FinishTripVisit(Snapshot s,ExpeditionPlanner plan)=>
        camp.FinishTripVisit(s,plan,TripServiceAllowed(s,plan));
}

internal sealed partial class Camp
{
    private const int WaterRequest=int.MaxValue,ClassRequest=int.MaxValue-1;
    private sealed record Quote(TripService Request,int Map,Shop Provider,int Reserve,
        int Water=0,TripDrink? Pack=null,int Token=0);
    private Quote[] suggestions=[];
    private TripService? profession;
    private Quote? accepted;
    private bool fulfilled;
    private int externalReserve,combinedReserve=-1;
    internal int ConfirmedSupplies {get;private set;}

    private static int AddCost(int first,int second)=>(int)Math.Min(int.MaxValue,(long)first+second);
    private static bool CurrentLevel(TripService request,Snapshot s)=>
        request.Kind==TripKind.Supply?request.Level==s.Level:request.Level<=s.Level;

    // Expiry is a lease, not a clock in the search identity. Identical fresh
    // facts reuse it until expiry. A price, stock or provider change does not.
    private Quote Keep(Quote fresh,double now)
    {
        var old=suggestions.FirstOrDefault(x=>x.Request.Key==fresh.Request.Key);
        if(old==null || old.Request.ValidUntil<=now) return fresh;
        var stable=fresh with {Request=fresh.Request with {ValidUntil=old.Request.ValidUntil}};
        return old==stable?old:fresh;
    }

    internal void RefreshTripRequests(Snapshot s,ExpeditionPlanner plan,TripService? additional)
    {
        var external=plan.Requests.Where(r=>!ReferenceEquals(r,profession) &&
            !suggestions.Any(q=>ReferenceEquals(q.Request,r))).ToList();
        if(plan.Reserve!=combinedReserve) externalReserve=plan.Reserve;
        int reserve=Math.Max(externalReserve,s.Local?.Reserve??0);
        var offered=Offers(s,ref reserve);
        suggestions=offered.Where(x=>external.All(r=>r.Key!=x.Request.Key)).Select(x=>Keep(x,s.Time)).ToArray();
        var incoming=additional is {Kind:TripKind.Profession} extra && extra.ValidUntil>s.Time &&
            !external.Any(r=>r.Key==extra.Key) && !suggestions.Any(q=>q.Request.Key==extra.Key)?extra:null;
        if(incoming==null || profession==null || profession.ValidUntil<=s.Time ||
            incoming.ValidUntil<profession.ValidUntil || profession with {ValidUntil=incoming.ValidUntil}!=incoming)
            profession=incoming;
        if(profession!=null) external.Add(profession);
        combinedReserve=reserve;
        plan.SetServices(external.Concat(suggestions.Select(x=>x.Request)),reserve);
    }

    private Quote[] Offers(Snapshot s,ref int reserve)
    {
        if(s.Camp is not {Loaded:true} town || town.Coins<0 || s.Slots<2 || s.Time<tryServices ||
            s.Bag is not {Drinking:false,Eating:false,BindPrompt:false} bag) return [];
        Shop? Nearby(Func<Shop,bool> provides)=>town.Shops.Where(n=>n.Id!=0 && n.Entry>0 && provides(n) &&
            unavailable.GetValueOrDefault(n.Id)<=s.Time && !Passage.Unsafe(s,n.Pos) &&
            n.Pos.Distance(s.Pos)<=115 && town.Shops.Count(x=>x.Id==n.Id)==1)
            .OrderBy(n=>n.Pos.Distance(s.Pos)).ThenBy(n=>n.Entry).FirstOrDefault();
        List<Quote> offers=[];
        int waterReserve=reserve;
        if(town.Professions is {DruidTrial:true,Book:{} known} && town.Skills is {} skills && s.Level is >=2 and <=30)
        {
            // The class catalogue reads actual spell IDs, never opaque menu tokens.
            var menu=town.Lessons.Length>0?town.Lessons:StudyCatalog.Offers(s.Level,known,skills);
            var review=StudyPlan.Review(s.Level,town.Coins,known,skills,[],null,menu,town.ClassReviewed);
            waterReserve=reserve=AddCost(reserve,review.Reserve);
            if(CanStudy(s) && town.ClassReviewed!=s.Level && review.Next is {Trade:0} lesson &&
                Nearby(n=>n.Trainer && n.Trade==0) is {} tutor && town.Coins>=reserve)
            {
                reserve-=lesson.Price; // This leaf pays the lesson once.
                var site=new TripSite(tutor.Entry,tutor.Pos,true,"class"){Actor=tutor.Id};
                var request=new TripService(ClassRequest,TripKind.Supply,site,
                    lesson.Price,4,40+5*s.Level,0,s.Level,s.Time+30,"class offer "+lesson.Token);
                offers.Add(new(request,s.Map,tutor,reserve,Token:lesson.Token));
            }
        }
        bool WaterSeller(Shop n)=>n.Vendor && !dry.Contains(n.Entry) &&
            (town.Water is {Length:>0}?town.Shops.Count(x=>x.Vendor)==1:
                WorldCompiler.TripDrinks.IsCompletedSuccessfully && WorldCompiler.TripDrinks.Result.Contains(n.Entry));
        if(bag.Water is >=0 and <WaterPack.Target && !WaterTripPaused(s) && s.Time>=nextWaterTrip &&
            Nearby(WaterSeller) is {} seller &&
            Refill(s,seller,waterReserve) is {} refill) offers.Add(refill);
        return [..offers];
    }

    private static Quote? Refill(Snapshot s,Shop seller,int reserve)
    {
        var town=s.Camp!;
        int free=town.Coins-reserve;
        if(free<=0) return null;
        int water=s.Bag!.Water;
        int missing=WaterPack.Target-water;
        bool catalog=town.Water is not {Length:>0};
        TripDrink? pack;
        if(catalog)
        {
            if(!WorldCompiler.TripDrinks.IsCompletedSuccessfully) return null;
            pack=WorldCompiler.TripDrinks.Result[seller.Entry].Where(p=>p.Level<=s.Level &&
                p.Quantity<=missing && p.Price<=free)
                .OrderByDescending(p=>(long)p.Price*(missing/p.Quantity)<=free?p.Level:0)
                .ThenBy(p=>p.Price/(double)p.Quantity).FirstOrDefault();
        }
        else
        {
            if(WaterPack.Choose(s with {Camp=town with {Coins=free}}) is not {} seen) return null;
            pack=new(seen.Item,seen.Price,seen.Quantity,0);
        }
        if(pack==null) return null;
        int count=Math.Min((WaterPack.Target-water)/pack.Quantity,free/pack.Price);
        if(count<1) return null;
        int amount=count*pack.Quantity;
        string source=catalog?"npc_vendor/item_template":"observed water";
        var site=new TripSite(seller.Entry,seller.Pos,true,source){Actor=seller.Id};
        var request=new TripService(WaterRequest,TripKind.Supply,site,
            count*pack.Price,2.5+.5*count,6*amount,1,s.Level,s.Time+30,$"{source} {water}+{amount}");
        return new(request,s.Map,seller,reserve,water,pack);
    }

    internal ActionPlan? AcceptTrip(Snapshot s,ExpeditionPlanner plan,TripLeg leg,Travel travel)
    {
        var leaf=leg.Leaf;
        var current=plan.Requests.FirstOrDefault(r=>r.Key==leaf.Quest && r.Kind==leaf.Kind);
        if(current==null || current.ValidUntil<=s.Time || current.Site!=leg.Site || current.Cost!=leaf.Copper ||
            !CurrentLevel(current,s) || current.Slots>=s.Slots || Passage.Unsafe(s,leg.Site.At) ||
            s.Camp is not {Loaded:true} town || (long)plan.Reserve+current.Cost>town.Coins) return null;
        var choice=suggestions.FirstOrDefault(x=>x.Request==current);
        if(current.Kind==TripKind.Profession && TrainerMenu.CanVisit(town,current.Key) &&
            !town.Skills!.Contains(current.Key) &&
            !skipped.Contains(current.Key) && town.Shops.Where(n=>n.Id!=0 && n.Trade==current.Key &&
                (current.Site.Actor==0 || current.Site.Actor==n.Id) && (n.Trainer || Secondary.Trades.ContainsKey(n.Trade)) &&
                n.Entry==current.Site.Entry && n.Pos.Distance(current.Site.At)<3).Take(2).ToArray() is [var teacher])
            choice=new(current,s.Map,teacher,plan.Reserve);
        if(choice==null || choice.Map!=s.Map || (long)choice.Reserve+current.Cost>town.Coins ||
            !town.Shops.Contains(choice.Provider) || town.Shops.Count(n=>n.Id==choice.Provider.Id)!=1 ||
            unavailable.GetValueOrDefault(choice.Provider.Id)>s.Time) return null;
        var npc=choice.Provider;
        int skill=current.Kind==TripKind.Profession?current.Key:0;
        var job=skill>0?Job.Study:choice.Pack!=null?Job.Water:Job.Trainer;
        var goal=new Goal(job,0,npc.Pos,npc.Id,"supply/"+job+"/"+npc.Entry,3.5f){ServiceEntry=npc.Entry};
        if(!travel.Allowed(goal.Key,s.Time) || job==Job.Water && s.Bag?.Water!=choice.Water ||
            job==Job.Trainer && !CanStudy(s)) return null;
        accepted=choice;
        fulfilled=false;
        return Approach(s,travel,goal,npc,"поход · проверить предложение",skill);
    }

    internal ActionPlan FinishTripVisit(Snapshot s,ExpeditionPlanner plan,bool allowed)
    {
        if(accepted is not {} request || visit?.Goal.Id!=request.Provider.Id ||
            !visit.Goal.Key.StartsWith("supply/",StringComparison.Ordinal))
        {
            accepted=null;
            return FinishVisit(s);
        }
        var order=pending;
        var before=quote;
        var next=FinishVisit(s);
        if(!Visiting) accepted=null;
        if(order!=null && before!=null && pending==null && ServiceEvidence.Confirmed(before,s,order))
        {
            ConfirmedSupplies++;
            fulfilled=request.Pack==null || s.Bag?.Water>=request.Water+
                request.Request.Cost/request.Pack.Price*request.Pack.Quantity;
        }
        if(next.Op is Op.Wait or Op.LeaveService or Op.Stop) return next;
        if(fulfilled) return Leave("поход · услуга подтверждена");
        if(allowed && ValidOffer(s,plan,request,next)) return next;
        if(allowed) plan.Reject(s,request.Request.Site,"цена или предложение изменились");
        return Leave("поход · перепроверить предложение и резерв");
    }

    private static bool ValidOffer(Snapshot s,ExpeditionPlanner plan,Quote quote,ActionPlan action)
    {
        var r=quote.Request;
        if(s.Map!=quote.Map || s.Time>=r.ValidUntil || !CurrentLevel(r,s) || s.Slots<=r.Slots ||
            s.Camp is not {Loaded:true} town || town.Shops.Count(x=>x.Id==action.Id)!=1 ||
            !plan.Requests.Contains(r) || !town.Shops.Any(x=>x.Id==action.Id && x.Id==quote.Provider.Id &&
                x.Entry==r.Site.Entry && x.Reach) || !FieldSafety.Allowed(s,action,simulation:true)) return false;
        if(action.Op==Op.ChooseService) return true;
        int reserve=Math.Max(quote.Reserve,Math.Max(plan.Reserve,s.Local?.Reserve??0));
        if(action.Op==Op.StockWater && action.Pack is {} pack && quote.Pack is {} offered &&
            s.Bag is {Water:>=0} bag && bag.Water>=quote.Water && pack.Item==offered.Item &&
            pack.Quantity==offered.Quantity && pack.Price<=offered.Price)
            return (long)reserve+pack.Price<=town.Coins &&
                bag.Water+pack.Quantity<=quote.Water+r.Cost/offered.Price*offered.Quantity;
        if(action.Op!=Op.Learn || action.Training is not {} lesson ||
            lesson.Price>r.Cost || (long)reserve+lesson.Price>town.Coins) return false;
        return r.Kind==TripKind.Profession?lesson.Trade==r.Key && town.Skills?.Contains(r.Key)==false:
            lesson.Trade==0 && lesson.Token==quote.Token && town.KnownLessonTokens?.Contains(lesson.Token)==false;
    }
}
