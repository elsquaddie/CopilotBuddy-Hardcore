using System.Xml.Linq;

internal sealed record Contact(int Entry,bool Object,Point Pos)
{
    public string Key=>(Object?"object":"npc")+Entry;
    public bool Matches(Source live)=>Entry==live.Entry && Object==live.Object;
    public static Contact From(Source live)=>new(live.Entry,live.Object,live.Pos);
}

internal sealed record Listing(int Map,int Quest,int Level,int Previous,Contact? Start,Contact? End,int Zone,int EndZone)
{
    public bool Possible(Snapshot s)=>Start!=null && Map==s.Map && s.CanAccept(Quest) && s.Level>=Level &&
        (Previous<=0 || s.Status(Previous)==Stage.Rewarded);
}

internal static class QuestCatalog
{
    private static readonly Lazy<Listing[]> cache=new(Read);
    private static readonly Lazy<Dictionary<int,Listing[]>> perMap=new(()=>
        cache.Value.GroupBy(c=>c.Map).ToDictionary(g=>g.Key,g=>g.ToArray()));
    public static Listing[] Known(int map)=>perMap.Value.GetValueOrDefault(map)??[];
    // Catalogue knowledge survives a transfer. Only the contacts covered by
    // installed field profiles are candidates for live travel.
    private static readonly Lazy<Dictionary<int,Listing[]>> available=new(()=>
        cache.Value.Select(c=>c with {
            Start=Pilot.Catalog(c.Map,c.Zone,c.Quest)?c.Start:null,
            End=Pilot.Supported(c.Map,c.EndZone)?c.End:null
        }).Where(c=>c.Start!=null || c.End!=null).GroupBy(c=>c.Map).ToDictionary(g=>g.Key,g=>g.ToArray()));
    public static Listing[] For(int map)=>available.Value.GetValueOrDefault(map)??[];
    private static readonly Lazy<ILookup<(int Map,int Quest),Listing>> recipients=new(()=>
        available.Value.Values.SelectMany(x=>x).Where(x=>x.End!=null).ToLookup(x=>(x.Map,x.Quest)));
    internal static float? ClosestHandIn(Snapshot s)=>s.Journal?.Where(j=>s.CanTurnIn(j.Id))
        .SelectMany(j=>recipients.Value[(s.Map,j.Id)]).Select(q=>(float?)q.End!.Pos.Distance(s.Pos)).Min();
    internal static IEnumerable<Listing> Receivers(int map,int quest)=>recipients.Value[(map,quest)];
    public static string MissingReceiver(int quest,int map)
    {
        var end=cache.Value.FirstOrDefault(c=>c.Quest==quest && c.End!=null);
        if(end==null) return "получатель награды пока неизвестен";
        if(end.Map!=map) return $"для сдачи нужен переход на карту {end.Map}";
        if(!Pilot.Supported(map,end.EndZone)) return $"для сдачи нет профиля зоны {end.EndZone}";
        return "нет доступного подхода к получателю награды";
    }
    private static readonly Lazy<HashSet<int>> seasonal=new(()=>
    {
        var path=Path.Combine(Paths.Root,"repositories","game-cores","azerothcore--azerothcore-wotlk",
            "data","sql","base","db_world","game_event_seasonal_questrelation.sql");
        if(!File.Exists(path)) return [];
        return File.ReadLines(path).Where(l=>l.StartsWith('(')).Select(l=>int.TryParse(l[1..].Split(',')[0],out int id)?id:0)
            .Where(i=>i>0).ToHashSet();
    });
    public static bool Seasonal(int id)=>seasonal.Value.Contains(id);

    private static Listing[] Read()
    {
        string file=Pilot.CatalogPath(Paths.Maps);
        if(!File.Exists(file)) return [];
        var root=XDocument.Load(file);
        static int Num(XElement n,string attr)=>int.TryParse((string?)n.Attribute(attr),out int i)?i:0;
        static Contact? Place(XElement n,string key)
        {
            int entry=Num(n,key+"Id");
            string? kind=(string?)n.Attribute(key+"Type");
            if(entry<=0 || kind is not ("Object" or "Npc") ||
                (float?)n.Attribute("X") is not float x || (float?)n.Attribute("Y") is not float y ||
                (float?)n.Attribute("Z") is not float z || !float.IsFinite(x+y+z)) return null;
            return new(entry,kind=="Object",new(x,y,z));
        }
        var ends=root.Descendants("TurnIn").ToLookup(n=>Num(n,"QuestId"));
        List<Listing> listings=[];
        foreach(var n in root.Descendants("PickUp"))
        {
            if(!int.TryParse((string?)n.Attribute("HardcoreMap"),out int map) || map<0) continue;
            int id=Num(n,"QuestId"),zone=Num(n,"HardcoreZone"),endZone=Num(n,"HardcoreTurnInZone");
            if(id<=0) continue;
            int level=Num(n,"HardcoreRequiredLevel"),previous=Num(n,"HardcorePrevious");
            var start=Place(n,"Giver");
            var end=int.TryParse((string?)n.Attribute("HardcoreTurnInMap"),out int endMap) && endMap>=0
                ? ends[id].Select(x=>Place(x,"TurnIn")).FirstOrDefault(c=>c!=null) : null;
            if(start!=null || end!=null && map==endMap)
                listings.Add(new(map,id,level,previous,start,map==endMap?end:null,zone,endZone));
            if(end!=null && endMap!=map)
                listings.Add(new(endMap,id,level,previous,null,end,0,endZone));
        }
        return listings.Distinct().ToArray();
    }
}

internal sealed record Opportunity(Contact At,int Quest,bool Return,bool Marked,Source? Live,double Score)
{
    public bool Recheck {get;init;}
    public bool CampDelivery {get;init;}
    public bool Local(Snapshot s)=>Goal.Target.Distance(s.Pos)<=110 || (Recheck || CampDelivery) && s.Slots>=2;
    public string? Instance {get;init;}
    public string Key=>(Return?"hand":"check")+At.Key+Instance;
    public Goal Goal=>new(Return?Job.HandIn:Job.PickUp,Quest,Live?.Pos??At.Pos,Live?.Id??0,Key,3.5f);
}

// A map mark is a location hint. Only a live provider can open a dialog, and only
// the dialog can name an offer. The journal confirms acceptance and reward.
internal sealed class Discovery(Listing[]? listings=null,QuestDistrict? district=null)
{
    internal FieldAtlas? Atlas {get;set;}
    internal Func<Snapshot,int,bool>? OfferAllowed {get;set;}
    internal Func<Snapshot,int,bool>? OfferDeferred {get;set;}
    internal OpenAiStrategy? Advisor {get;set;}
    private bool Eligible(Snapshot s,int id)=>OfferAllowed?.Invoke(s,id)??true;
    private Listing[] Catalog(int map)=>listings??QuestCatalog.For(map);
    internal bool ObjectContinuation(Snapshot s,Opportunity from,int next)
    {
        if(next<=0 || !QuestAgenda.FreshJournal(s) || s.Completed?.Contains(from.Quest)!=true ||
            s.Journal!.Any(q=>q.Id==from.Quest) || from.Live is not {Object:true} original ||
            s.Sources?.FirstOrDefault(p=>p.Id==original.Id) is not {Object:true,Reach:true} live ||
            live.Entry!=original.Entry || !from.At.Matches(live)) return false;
        return Catalog(s.Map).Any(q=>q.Map==s.Map && q.Quest==next && q.Previous==from.Quest &&
            q.Start?.Matches(live)==true && q.Possible(s));
    }
    private readonly Dictionary<string,double> checkedUntil=[];
    private (int map,Point centre,double seen)? serviceArea;
    // Trading and training can finish at the opposite edge of the village.
    // Remember the arrival point, never a stale NPC, offer or interaction.
    internal void ObserveCamp(Snapshot s)
    {
        if(serviceArea is {} prior && (prior.map!=s.Map || s.Time<prior.seen ||
            s.Time-prior.seen>120 || s.Pos.Flat(prior.centre)>205))
        {
            serviceArea=null;
            refresh=0;
        }
        if(OfferAllowed==null || !QuestAgenda.FreshJournal(s) || !s.Calm || !FieldSafety.AtCamp(s)) return;
        if(serviceArea==null) refresh=0;
        serviceArea=(s.Map,serviceArea?.centre??s.Pos,s.Time);
    }

    private bool CampReward(Snapshot s,Opportunity o)
    {
        if(serviceArea is not {} visit || !o.Return || o.Quest<=0 || s.Slots<2 ||
            !s.CanTurnIn(o.Quest) || s.Returning || s.Guarding ||
            s.Parking || s.Combat || s.Casting || s.Units.Any(u=>u.Attacker && !u.Dead) ||
            o.Live is {Unavailable:true} or {TurnIn:false}) return false;
        // An unissued stride is not a failed delivery. Retain its intent only.
        if(!QuestAgenda.FreshJournal(s) &&
            !(chosen is {CampDelivery:true} prior && prior.Quest==o.Quest && prior.Key==o.Key)) return false;
        var at=o.Goal.Target;
        return at.Distance(visit.centre)<=110 && at.Distance(s.Pos)<=205 && !Passage.Unsafe(s,at);
    }
    private readonly Dictionary<string,Point> failedApproaches=[];
    private readonly HashSet<string> missingCatalog=[];
    private readonly Dictionary<string,double> retry=[];
    private double? waitingSince;
    private Point? retryOrigin;
    public ActionPlan? BeforeDeparture(Snapshot s)
    {
        if(retry.Values.All(t=>t<=s.Time)) return null;
        if(retryOrigin==null || retryOrigin.Value.Flat(s.Pos)>6)
        {
            retryOrigin=s.Pos;
            waitingSince=s.Time;
        }
        return new(s.Time-waitingSince>25?Op.Stop:Op.Wait,"местный источник ещё не проверен");
    }
    public void RetryLater(string key,double until)
    {
        retry[key]=until;
        CheckLater(key,until);
    }
    private readonly Dictionary<int,double> awaitingReward=[];
    private readonly Dictionary<int,double> awaitingAccept=[];
    private readonly HashSet<int> uncertain=[];
    internal bool Unconfirmed(int quest)=>uncertain.Contains(quest);
    private int level;
    private int lastMap=-1;
    private int[] history=[];
    private Point[] marks=[];
    private int completed=-1;
    private double refresh;
    private Opportunity? chosen;
    private (bool returning,int primary,string? route,bool space,bool working,bool canClaim) selection;
    private readonly Dictionary<ulong,(int map,int entry,int[] ids,double until)> menus=[];
    internal void ObserveMenu(Snapshot s,Opportunity source,int[] ids)
    {
        if(source.Live is not {Object:false} npc || OfferAllowed==null) return;
        if(ids.Length==0) menus.Remove(npc.Id);
        else menus[npc.Id]=(s.Map,npc.Entry,ids,s.Time+60);
        refresh=0;
    }
    internal int PendingOffer(Snapshot s,Source npc)
    {
        if(!menus.TryGetValue(npc.Id,out var menu)) return 0;
        if(menu.map!=s.Map || menu.entry!=npc.Entry || menu.until<s.Time || npc.Unavailable && !npc.Available)
        {
            menus.Remove(npc.Id);
            return 0;
        }
        return menu.ids.FirstOrDefault(s.CanAccept);
    }
    internal bool Offered(Snapshot s,Source npc)=>npc.Available || PendingOffer(s,npc)>0;
    // Only remember a search position. Interaction requires a fresh live source.
    private readonly Dictionary<(int Map,int Quest), (Contact At,double Until)> sightings=[];
    private Source[] providers=[];
    private JournalEntry[] journal=[];
    private double? missing;
    private Point? hearthOrigin;
    private double sent;
    private int hearthAttempts;
    private bool channelled,returningHome;
    private (string name,Point inn)? home;
    private Point? expectedInn;
    private double nextHome;
    private double settleUntil;
    public bool NeedsTown(Snapshot s,bool training,bool stalled,bool lowWater)
    {
        if(s.Bag is not {Bind.Length:>1} b || Pilot.ZoneLabel(b.Bind)) return false;
        if(home?.name!=b.Bind) home=null;
        if(b.Bind==b.Area && s.Camp?.Shops.Where(u=>u.Inn).MinBy(u=>u.Pos.Distance(s.Pos)) is { } inn)
            home=(b.Bind,inn.Pos);
        if(home is not { } known || known.inn.Flat(s.Pos)<155 || b.Area==b.Bind) return false;
        bool unload=s.Slots<=2 && s.Camp?.Junk.Length>0 || NeedsBagSpace(s);
        bool turnIn=Catalog(s.Map).Any(c=>c.End is { } end && s.CanTurnIn(c.Quest) && end.Pos.Flat(known.inn)<185);
        return unload && (turnIn || s.Slots<=1) || turnIn && stalled ||
            training && Vendors.Nearby(s,known.inn,true) is { Length:>0 } ||
            lowWater && Vendors.Nearby(s,known.inn,false) is {Length:>0};
    }
    public static bool NeedsBagSpace(Snapshot s)=>s.Slots<=3 && s.Camp is {Junk.Length:>=3} &&
        s.Journal?.Any(q=>s.CanTurnIn(q.Id))==true;
    private Point? RewardHome(Snapshot s,Opportunity? offer,string bind,Goal? route)
    {
        Point? destination=home is { } h && h.name==bind ? h.inn : Pilot.DefaultHome(s,bind);
        if(destination is not { } at || s.Pos.Flat(at)<=235 || s.Journal==null) return null;
        // Compare the actual selected return or service trip after the local sweep.
        // Unrelated incomplete journal entries say nothing about this destination.
        bool unload=(NeedsBagSpace(s) || s.Slots<=1 && s.Camp?.Junk.Length>0) &&
            s.Camp?.Shops.Any(v=>v.Vendor && v.Pos.Flat(s.Pos)<=115)!=true &&
            offer is not {Recheck:true} && offer?.Local(s)!=true;
        bool service=route is {Job:Job.Water} && s.Bag?.Water is >=0 and <=4 ||
            route is {Job:Job.Trainer} && s.Level%2==0;
        Point? target=service && !Pilot.ZoneLabel(bind)?route!.Target:
            unload && route is {Job:Job.Vendor}?route.Target:
            unload ? Catalog(s.Map).Where(c=>c.End!=null && s.CanTurnIn(c.Quest) &&
            c.End.Pos.Flat(at)<120).OrderBy(c=>c.End!.Pos.Flat(at)).Select(c=>(Point?)c.End!.Pos).FirstOrDefault():null;
        if(target==null)
        {
            if(offer is not {Return:true} || offer.Local(s) || s.Slots==0 || !s.CanTurnIn(offer.Quest)) return null;
            target=offer.Goal.Target;
            if(Pilot.ZoneLabel(bind) && !Catalog(s.Map).Any(c=>c.Quest==offer.Quest &&
                c.End!=null && c.End.Pos.Flat(at)<120)) return null;
        }
        var end=target.Value;
        if(end.Flat(at)>=120) return null;
        // Compare estimated run time with a ten-second cast and the remaining run.
        const double yardsPerSecond=7, castSeconds=10;
        if(s.Pos.Distance(end)/yardsPerSecond<=castSeconds+at.Distance(end)/yardsPerSecond) return null;
        return at;
    }
    public ActionPlan? ReturnToTown(Snapshot s,Travel travel,Opportunity? offer,bool homeDue)
    {
        if(s.Bag is not {CanHearth:true} bag || hearthOrigin!=null || s.Time<nextHome ||
            !s.Calm || s.Casting || bag.BindPrompt ||
            s.Ui.Pane!=Pane.None || s.LocalLoot) return null;
        var inn=homeDue && home is { } h && h.name==bag.Bind ? h.inn : (Point?)null;
        Point? target=inn ?? RewardHome(s,offer,bag.Bind,travel.Focus);
        if(target==null || hearthAttempts>=3) return null;
        travel.Interrupt();
        if(HearthState.Moving(s))
        {
            settleUntil=s.Time+.4;
            return new(Op.Halt,"отменяю шаг перед применением камня");
        }
        if(s.Time<settleUntil || s.Vitals?.Gcd==true) return new(Op.Wait,"остановка перед возвращением в деревню");
        if(bag.Drinking || bag.Eating) return new(Op.Wait,"закончить отдых перед возвращением камнем");
        return new(Op.Hearth,inn!=null?"вернуться камнем для обслуживания в деревне":
            "вернуться камнем за наградой",Point:target,Item:6948);
    }
    public void Dispatched(Snapshot s,Receipt receipt)
    {
        if(!receipt.Issued || receipt.Command.Op is not (Op.Hearth or Op.Claim or Op.Accept)) return;
        var command=receipt.Command;
        if(command.Op==Op.Hearth)
        {
            channelled=false;
            returningHome=s.Returning;
            expectedInn=command.Point;
            if(expectedInn!=null) nextHome=receipt.At+30;
            hearthOrigin=s.Pos;
            sent=receipt.At;
            hearthAttempts++;
        }
        if(command.Op==Op.Claim) awaitingReward[command.Quest]=receipt.At;
        if(command.Op==Op.Accept) awaitingAccept[command.Quest]=receipt.At;
        refresh=0;
    }

    public void ObserveCast(Snapshot s)
    {
        if(hearthOrigin!=null && s.Vitals?.CastingId==8690) channelled=true;
    }
    public int[] Remaining {get;private set;}=[];

    public void DeferApproach(Opportunity source,double until)
    {
        if(!source.Return) failedApproaches[source.Key]=source.Goal.Target;
        CheckLater(source.Key,until);
    }
    internal void DeferContact(ulong id,double until)
    {
        if(chosen?.Live?.Id==id) CheckLater(chosen.Key,until);
    }
    public void CheckLater(string key,double until)
    {
        checkedUntil[key]=until;
        chosen=null;
        refresh=0;
        missing=null;
    }

    public ActionPlan? Confirmation(Snapshot s)
    {
        foreach(var (id,when) in awaitingAccept.ToArray())
        {
            if(s.Status(id) is Stage.Ready or Stage.Active or Stage.Rewarded)
            {
                awaitingAccept.Remove(id);
                uncertain.Remove(id);
                continue;
            }
            if(s.Time-when<1.4) return new(Op.Wait,"жду записи в журнале",id);
            if(OfferAllowed!=null)
            {
                if(uncertain.Add(id)) return new(Op.Wait,"приём не подтверждён · проверю по журналу",id);
                continue;
            }
            if(s.Ui.Pane!=Pane.Offer) return new(Op.Stop,"приём не подтверждён журналом",id);
            awaitingAccept.Remove(id);
        }
        foreach(var (id,when) in awaitingReward.ToArray())
        {
            if(s.Status(id)==Stage.Rewarded){awaitingReward.Remove(id);uncertain.Remove(id);continue;}
            if(OfferAllowed!=null && s.Time-when>=(s.Status(id)==Stage.Ready?1.6:12))
            {
                if(uncertain.Add(id)) return new(Op.Wait,"награда не подтверждена · проверю по истории",id);
                continue;
            }
            if(s.Status(id)==Stage.Ready && s.Time-when<1.6) return new(Op.Wait,"жду выдачи награды",id);
            if(s.Status(id)==Stage.Ready)
            {
                if(uncertain.Add(id)) return new(Op.Wait,"жду подтверждения уже отправленной награды",id);
                continue;
            }
            return new(s.Time-when<12?Op.Wait:Op.Stop,"проверяю историю наград",id);
        }
        return null;
    }

    private IEnumerable<Opportunity> Options(Snapshot s,bool returning,int preferred)
    {
        var catalog=Catalog(s.Map);
        var visible=s.Sources??[];
        // Even a new session can compare a short inspection with travelling back
        // from a distant reward. A catalogue entry never authorizes interaction.
        var receivers=OfferAllowed!=null && s.Slots>=2 && s.Journal!.Length<25
            ? catalog.Where(x=>x.End!=null && s.CanTurnIn(x.Quest) && (preferred==0 || preferred==x.Quest))
                .Select(x=>x.End!.Pos).Where(p=>p.Distance(s.Pos)>205).ToArray() : [];
        foreach(var (key,seen) in sightings.ToArray())
            if(key.Map!=s.Map || seen.Until<=s.Time || !s.CanAccept(key.Quest) ||
                visible.Any(x=>seen.At.Matches(x) && x.Unavailable && !x.Available))
                sightings.Remove(key);
        var hints=district==null?MinimapReader.Locations(s):marks;
        bool Marked(Point p)=>hints.Any(m=>m.Flat(p)<13);
        foreach(var source in visible)
        {
            var contact=Contact.From(source);
            if(source.Unavailable && !source.Available) missingCatalog.Add("check"+contact.Key);
            if(source.Available) missingCatalog.Remove("check"+contact.Key);
            float dist=source.Pos.Distance(s.Pos);
            Listing? receiver=catalog.Where(c=>c.End?.Matches(source)==true && s.CanTurnIn(c.Quest) && !Unconfirmed(c.Quest))
                .OrderByDescending(c=>c.Quest==preferred).FirstOrDefault();
            if(receiver!=null || source.TurnIn && s.Journal!.Any(j=>s.CanTurnIn(j.Id) && !catalog.Any(c=>c.Quest==j.Id && c.End!=null)))
                yield return new(contact,receiver?.Quest??0,true,true,source,dist-4-(source.Reach?35:0));
            if(s.Journal!.Length>=25 || source.Unavailable && !source.Available) continue;
            if(PendingOffer(s,source) is >0 and var pending)
            {
                if(OfferDeferred?.Invoke(s,pending)==true) continue;
                yield return new(contact,pending,false,true,source,dist-60){Recheck=true};
                continue;
            }
            var start=catalog.FirstOrDefault(c=>c.Start?.Matches(source)==true && c.Possible(s) && Eligible(s,c.Quest) &&
                (district?.CanTake(s,c.Quest)??true));
            bool pin=Marked(source.Pos);
            if(!source.Available && !pin && (start==null || QuestCatalog.Seasonal(start.Quest))) continue;
            if(source.Available && start!=null && OfferAllowed!=null)
                sightings[(s.Map,start.Quest)]=(contact,s.Time+120);
            yield return new(contact,start?.Quest??0,false,source.Available || pin,source,
                dist+(source.Available?-6:pin?1:16)-(source.Reach?35:0))
                {Recheck=source.Available && start!=null && dist<=205 && OfferAllowed!=null};
        }
        foreach(var c in catalog)
        {
            if(c.End is { } end && s.CanTurnIn(c.Quest) && !visible.Any(end.Matches))
            {
                float distance=end.Pos.Distance(s.Pos);
                if((returning || distance<95) && Pilot.Inside(s.Map,end.Pos))
                    yield return new(end,c.Quest,true,false,null,distance+(distance>200?400:0));
            }
            if(c.Start==null || s.Journal!.Length>=25 || !c.Possible(s) || visible.Any(c.Start.Matches) ||
                !Pilot.Inside(s.Map,c.Start.Pos)) continue;
            if(sightings.TryGetValue((s.Map,c.Quest),out var seen) && seen.At.Key==c.Start.Key &&
                seen.At.Pos.Distance(s.Pos)<=205 && Eligible(s,c.Quest) && (district?.CanTake(s,c.Quest)??true))
            {
                yield return new(seen.At,c.Quest,false,false,null,seen.At.Pos.Distance(s.Pos)){Recheck=true};
                continue;
            }
            float dist=c.Start.Pos.Distance(s.Pos);
            if(dist>255 || !Eligible(s,c.Quest)) continue;
            bool pin=Marked(c.Start.Pos);
            if(!pin && QuestCatalog.Seasonal(c.Quest)) continue;
            if(dist<=(pin?255:205) && (district?.CanTake(s,c.Quest)??true))
            {
                bool shared=(pin || c.Start.Object) && dist<=205 && c.End is { } reward &&
                    receivers.Any(p=>p.Distance(reward.Pos)<=110 && dist*2<p.Distance(s.Pos));
                yield return new(c.Start,c.Quest,false,pin,null,dist+(pin?3:22)){Recheck=shared};
            }
        }
    }

    private static bool OnWay(Snapshot s,Opportunity o,Point destination,float radius,float extra)
    {
        if(!o.Marked && o.Live==null) return false;
        Point at=o.Goal.Target;
        float d=at.Distance(s.Pos);
        return d<radius && d+at.Distance(destination)<=s.Pos.Distance(destination)+extra &&
            !s.Units.Any(u=>!u.Dead && u.Hostile &&
                Math.Min(u.Pos.Flat(at),s.Ahead(u).Flat(at))<Passage.Buffer(u));
    }

    // The model can change inspection order, never authorize a pull or an
    // interaction. Compare only equally well evidenced, locally legal options.
    private Opportunity? CompareLocal(Snapshot s,Opportunity first,Opportunity[] candidates,Opportunity delivery)
    {
        if(Advisor?.Available(s,"sweep")!=true) return first;
        StrategyOption Describe(Opportunity o)
        {
            var at=o.Goal.Target;
            var end=delivery.Goal.Target;
            int guards=s.Units.Count(u=>Passage.Covers(u,at));
            int detour=(int)Math.Max(0,s.Pos.Distance(at)+at.Distance(end)-s.Pos.Distance(end));
            string job=(o.Live?.Available==true?"visible_":"inspect_")+(o.At.Object?"object":"npc");
            return new(o.Key+"/"+o.Quest+"/"+o.Live?.Id,job,o.Quest,(int)s.Pos.Distance(at),
                Nearby:candidates.Count(c=>c!=o && c.Goal.Target.Distance(at)<=65),
                Risk:guards,Cost:detour,At:at);
        }
        var local=Describe(first);
        var choices=candidates.Where(o=>o!=first && o.Recheck && o.Live?.Reach!=true &&
            o.Live?.Available==first.Live?.Available && o.Score<=first.Score+25 &&
            OpenAiStrategy.Comparable(local,Describe(o))).OrderBy(o=>o.Score)
            .Prepend(first).DistinctBy(o=>o.Key).Take(4).ToArray();
        if(choices.Length<2) return first;
        var index=Advisor.Pick(s,"sweep",choices.Select(Describe).ToArray(),delivery.Quest);
        return index.HasValue?choices[index.Value]:null;
    }

    public Opportunity? Choose(Snapshot s,bool returning,Travel travel,QuestAgenda? agenda=null,Goal? route=null,bool working=false)
    {
        ObserveCamp(s);
        if(district!=null)
        {
            var current=MinimapReader.Locations(s);
            if(!current.SequenceEqual(marks))
            {
                marks=current;
                refresh=0;
            }
        }
        // A cached empty scan cannot survive the moment an offer becomes eligible again.
        if(retry.Count!=0)
            foreach(var key in retry.Where(p=>p.Value<=s.Time).Select(p=>p.Key).ToArray())
            {
                retry.Remove(key);
                refresh=0;
            }
        int preferred=!working && agenda?.Deliver==true?agenda.Primary:0;
        // Cross a verified camp for live turn-ins before departing. Outside
        // camp, only a receiver at hand or an already selected visit qualifies.
        bool canClaim=working && OfferAllowed!=null && s.Slots>=2 && !s.Casting && !s.Guarding &&
            !s.Returning && s.Calm && s.Sources!.Any(p=>p is {TurnIn:true,Unavailable:false,Id:>0});
        bool camp=OfferAllowed!=null && s.Calm && FieldSafety.AtCamp(s);
        bool AtReceiver(Opportunity o)=>canClaim && o is
            {Return:true,Quest:>0,Live:{TurnIn:true,Unavailable:false,Id:>0} npc} &&
            (npc.Reach || (camp || travel.ActiveKey==o.Key) && o.Local(s) && !Passage.Unsafe(s,npc.Pos));
        bool LocalVisit(Opportunity o)=>OfferAllowed!=null && o.Live is {Unavailable:false} live &&
            o.Local(s) && (camp || travel.ActiveKey==o.Key) &&
            (o.Return?live.TurnIn:Offered(s,live)) && !Passage.Unsafe(s,live.Pos);
        // A visible marker can be local and still require leaving the active route.
        // Unrestricted district sweeps pass no route and continue to see it.
        bool FitsRoute(Opportunity o)=>route==null || AtReceiver(o) || LocalVisit(o) || OnWay(s,o,route.Target,45,20);
        var context=(returning,preferred,route?.Key,s.Slots>=2,working,canClaim);
        if(selection!=context || !providers.SequenceEqual(s.Sources!) || !journal.SequenceEqual(s.Journal!))
        {
            selection=context;
            providers=s.Sources!;
            journal=s.Journal!;
            refresh=0;
        }
        if(lastMap!=s.Map || level!=s.Level || completed!=s.Completed!.Length ||
            district!=null && !history.SequenceEqual(s.Completed))
        {
            lastMap=s.Map;
            if(district!=null)
            {
                history=s.Completed!.ToArray();
                district.Rescan();
                chosen=null;
                missing=null;
            }
            checkedUntil.Clear();
            failedApproaches.Clear();
            missingCatalog.Clear();
            retry.Clear();
            retryOrigin=null;
            level=s.Level;
            completed=s.Completed!.Length;
            refresh=0;
        }
        if(s.Time<refresh && Advisor?.Ready("sweep")!=true && (OfferAllowed==null || chosen==null || chosen.Live?.Reach==true || travel.Allowed(chosen.Key,s.Time)) && (district==null || chosen==null || district.Safe(s,chosen.Goal.Target)) && (chosen==null ||
            !Unconfirmed(chosen.Quest) &&
            (chosen.Quest==0 || (chosen.Return?s.CanTurnIn(chosen.Quest) && agenda?.DeliveryBlocked(s,chosen.Goal)!=true:s.CanAccept(chosen.Quest))) &&
            (!chosen.CampDelivery || !working && CampReward(s,chosen)) && FitsRoute(chosen))) return chosen;
        refresh=s.Time+.25;
        Remaining=s.Journal!.Where(j=>s.CanTurnIn(j.Id)).Select(j=>j.Id).ToArray();
        var opportunities=Options(s,returning,preferred);
        if(district!=null) opportunities=district.Accessible(s,opportunities,marks);
        var candidates=opportunities
            .Where(o=>!Unconfirmed(o.Quest) && checkedUntil.GetValueOrDefault(o.Key)<=s.Time &&
                (OfferAllowed==null || o.Live?.Reach==true || travel.Allowed(o.Key,s.Time)) &&
                (!o.Return || (!working || AtReceiver(o)) && agenda?.DeliveryBlocked(s,o.Goal)!=true) &&
                FitsRoute(o) &&
                (o.Live!=null || o.Marked || !missingCatalog.Contains(o.Key)))
            .ToArray();
        // Do not restart a failed detour just because its cooldown elapsed
        // while walking to a reward. A different location or a reachable
        // source is new evidence. No receiver means no reason to suppress it.
        if(failedApproaches.Count>0 && candidates.Any(o=>o.Return && o.Quest>0))
            candidates=candidates.Where(o=>o.Return || o.Live?.Reach==true ||
                !failedApproaches.TryGetValue(o.Key,out var at) || at.Distance(o.Goal.Target)>15).ToArray();
        // Local pickup or hand-in along the way is a bounded detour. A new
        // distant opportunity cannot displace an already earned reward.
        Opportunity? departure=null;
        if(preferred>0)
        {
            var destination=candidates.FirstOrDefault(o=>o.Return && o.Quest==preferred);
            if(destination!=null)
            {
                var end=destination.Goal.Target;
                if(!working && serviceArea!=null && end.Distance(s.Pos)>205)
                    candidates=candidates.Select(o=>CampReward(s,o)?o with {CampDelivery=true}:o).ToArray();
                bool sweep=s.Slots>=2 && end.Distance(s.Pos)>205 && candidates.Any(o=>o.Recheck);
                if(sweep) departure=destination;
                candidates=candidates.Where(o=>o.CampDelivery || LocalVisit(o) || (sweep ? o.Recheck || o.Return && o.Local(s) :
                    o==destination || OnWay(s,o,end,60,35))).ToArray();
            }
            else candidates=candidates.Where(o=>o.Return && (o.Quest==0 || o.Live!=null) ||
                o.At.Pos.Distance(s.Pos)<45 && o.Live!=null).ToArray();
        }
        if(OfferAllowed!=null)
        {
            // Finish a local reward round before starting the next batch. A
            // distant receiver must not pull us past a confirmed local offer.
            var rewards=candidates.Where(o=>o.Return && o.Local(s)).ToArray();
            if(rewards.Length>0) candidates=rewards;
            else if(s.Slots>=2)
            {
                var available=candidates.Where(o=>!o.Return && o.Live!=null && o.Local(s) && Offered(s,o.Live)).ToArray();
                if(available.Length>0) candidates=available;
            }
        }
        if(district!=null) candidates=candidates.OrderBy(o=>o.Key,StringComparer.Ordinal).ToArray();
        var next=travel.Prefer(candidates,o=>o.Key,o=>o.Score+
            (o.Live?.Reach==true?0:Atlas?.Bias(o.Return?"HandIn":"PickUp",o.Quest,o.Goal.Target)??0));
        if(next is {Return:true} && Advisor?.HasFollow==true && travel.ActiveKey==null)
            next=candidates.Where(o=>o.Return && o.Score<=next.Score && o.Quest>0 &&
                !Passage.Unsafe(s,o.Goal.Target)).FirstOrDefault(o=>Advisor.Continue(s,o.Quest))??next;
        if(chosen?.Live is { } live && chosen.Key==travel.ActiveKey)
            next=candidates.FirstOrDefault(o=>o.Key==chosen.Key && o.Live?.Id==live.Id)??next;
        if(departure!=null && next is {Recheck:true} && next.Live?.Reach!=true &&
            Advisor!=null && (next.Key!=travel.ActiveKey || Advisor.Pending("sweep")))
        {
            var selected=CompareLocal(s,next,candidates,departure);
            if(selected==null) return chosen=next;
            if(selected.Key!=next.Key && travel.ActiveKey==next.Key) travel.Complete();
            next=selected;
        }
        Advisor?.Discard("sweep");
        if(next?.Key!=chosen?.Key) missing=null;
        chosen=next;
        return chosen;
    }

    public ActionPlan? Navigate(Snapshot s,Opportunity o,Travel travel)
    {
        if(o.CampDelivery && !QuestAgenda.FreshJournal(s))
            return new(Op.Wait,"сверяю местную сдачу по свежему журналу",o.Quest);
        if(o.Live is not {Reach:true} && !travel.Allowed(o.Key,s.Time))
        {
            district?.Defer(o.Quest,"approach_blocked");
            if(OfferAllowed!=null) CheckLater(o.Key,s.Time+4);
            else RetryLater(o.Key,s.Time+4);
            return new(Op.Wait,"временно недоступен, проверяю другие цели рядом",o.Quest);
        }
        if(o.Live is {Reach:true} || retryOrigin?.Flat(s.Pos)>6) retryOrigin=null;
        var goal=o.Goal;
        if(o.Live==null && s.Pos.Distance(goal.Target)<5)
        {
            missing??=s.Time;
            if(s.Time-missing<2) return new(Op.Wait,"проверяю появление источника",o.Quest);
            if(district!=null || o.CampDelivery)
            {
                district?.Defer(o.Quest,"missing_contact");
                travel.Complete();
                CheckLater(o.Key,s.Time+30);
                return new(Op.Wait,"источник не появился, отложено",o.Quest);
            }
            if(o.Return || o.Marked && OfferAllowed==null)
                return new(Op.Stop,"не вижу ожидаемый источник рядом",o.Quest);
            travel.Complete();
            missingCatalog.Add(o.Key);
            CheckLater(o.Key,s.Time+1);
            return new(Op.Wait,"источник из каталога отсутствует",o.Quest);
        }
        if(o.Live is { Reach:true }) {travel.Arrive(goal);return null;}
        var action=travel.Go(s,[goal]);
        if((district!=null || OfferAllowed!=null) && action.Op==Op.Stop && !o.Return)
        {
            district?.Defer(o.Quest,"approach_unavailable");
            DeferApproach(o,s.Time+30);
            travel.Complete();
            return new(s.Moving?Op.Halt:Op.Wait,"нет подхода к источнику, откладываю",o.Quest);
        }
        return action.Op==Op.Walk && !o.Return ? action with
        {
            Reason=o.Marked?"к отмеченному источнику задания":"проверить местное задание"
        }:action;
    }

    public ActionPlan? AfterHearth(Snapshot s)
    {
        if(hearthOrigin is not { } origin) return null;
        if(origin.Flat(s.Pos)<80 && HearthState.Interrupted(s,s.Time-sent))
        {
            // Return control to the full local sweep before retrying, including
            // threat, inventory, destination and cost checks.
            hearthOrigin=expectedInn=null;
            refresh=nextHome=0;
            return null;
        }
        bool started=channelled || s.Bag?.CanHearth==false;
        if(origin.Flat(s.Pos)<80 && s.Time-sent<(started?16:1.6))
            return new(Op.Wait,started?"жду перемещения после камня":"проверяю начало применения камня");
        hearthOrigin=null;
        if(expectedInn is { } inn)
        {
            expectedInn=null;
            refresh=0;
            if(origin.Flat(s.Pos)>=80 && s.Pos.Flat(inn)>115)
            {
                home=null;
                return new(Op.Stop,"место возвращения не совпало с таверной");
            }
            if(origin.Flat(s.Pos)>=80) hearthAttempts=0;
            return null;
        }
        if(!returningHome && origin.Flat(s.Pos)>=80)
            return new(Op.Stop,"нет подтверждённого места возвращения");
        refresh=0;
        return null;
    }
}
