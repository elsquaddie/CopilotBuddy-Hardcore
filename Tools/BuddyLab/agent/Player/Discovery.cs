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
    public string? Instance {get;init;}
    public string Key=>(Return?"hand":"check")+At.Key+Instance;
    public Goal Goal=>new(Return?Job.HandIn:Job.PickUp,Quest,Live?.Pos??At.Pos,Live?.Id??0,Key,3.5f);
}

// A map mark is a location hint. Only a live provider can open a dialog, and only
// the dialog can name an offer. The journal confirms acceptance and reward.
internal sealed class Discovery(Listing[]? listings=null,QuestDistrict? district=null)
{
    private Listing[] Catalog(int map)=>listings??QuestCatalog.For(map);
    private readonly Dictionary<string,double> checkedUntil=[];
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
    private int level;
    private int lastMap=-1;
    private int[] history=[];
    private Point[] marks=[];
    private int completed=-1;
    private double refresh;
    private Opportunity? chosen;
    private (bool returning,int primary,string? route) selection;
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
    public ActionPlan? ReturnToTown(Snapshot s,Travel travel)
    {
        if(home is not { } target || s.Bag is not { CanHearth:true } || hearthOrigin!=null || s.Time<nextHome ||
           s.Units.Any(u=>u.Hostile && !u.Dead && Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u)+6)) return null;
        travel.Complete();
        if(s.Moving || s.Vitals?.Gcd==true) return new(s.Moving?Op.Halt:Op.Wait,"остановка перед возвращением в деревню");
        return new(Op.Hearth,"вернуться камнем за наградой и разгрузить сумки",Point:target.inn,Item:6948);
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
            if(s.Status(id) is Stage.Ready or Stage.Active or Stage.Rewarded){awaitingAccept.Remove(id);continue;}
            if(s.Time-when<1.4) return new(Op.Wait,"жду записи в журнале",id);
            if(s.Ui.Pane!=Pane.Offer) return new(Op.Stop,"приём не подтверждён журналом",id);
            awaitingAccept.Remove(id);
        }
        foreach(var (id,when) in awaitingReward.ToArray())
        {
            if(s.Status(id)==Stage.Rewarded){awaitingReward.Remove(id);continue;}
            if(s.Status(id)==Stage.Ready && s.Time-when<1.6) return new(Op.Wait,"жду выдачи награды",id);
            if(s.Status(id)==Stage.Ready){awaitingReward.Remove(id);continue;}
            return new(s.Time-when<12?Op.Wait:Op.Stop,"проверяю историю наград",id);
        }
        return null;
    }

    private IEnumerable<Opportunity> Options(Snapshot s,bool returning,int preferred)
    {
        var catalog=Catalog(s.Map);
        var visible=s.Sources??[];
        var hints=district==null?MinimapReader.Locations(s):marks;
        bool Marked(Point p)=>hints.Any(m=>m.Flat(p)<13);
        foreach(var source in visible)
        {
            var contact=Contact.From(source);
            float dist=source.Pos.Distance(s.Pos);
            Listing? receiver=catalog.Where(c=>c.End?.Matches(source)==true && s.CanTurnIn(c.Quest))
                .OrderByDescending(c=>c.Quest==preferred).FirstOrDefault();
            if(receiver!=null || source.TurnIn && s.Journal!.Any(j=>s.CanTurnIn(j.Id) && !catalog.Any(c=>c.Quest==j.Id && c.End!=null)))
                yield return new(contact,receiver?.Quest??0,true,true,source,dist-4-(source.Reach?35:0));
            if(s.Journal!.Length>=25 || source.Unavailable && !source.Available) continue;
            var start=catalog.FirstOrDefault(c=>c.Start?.Matches(source)==true && c.Possible(s) &&
                (district?.CanTake(s,c.Quest)??true));
            bool pin=Marked(source.Pos);
            if(!source.Available && !pin && (start==null || QuestCatalog.Seasonal(start.Quest))) continue;
            yield return new(contact,start?.Quest??0,false,source.Available || pin,source,
                dist+(source.Available?-6:pin?1:16)-(source.Reach?35:0));
        }
        foreach(var c in catalog)
        {
            if(c.End is { } end && s.CanTurnIn(c.Quest) && !visible.Any(end.Matches))
            {
                float distance=end.Pos.Distance(s.Pos);
                if((returning || distance<95) && Pilot.Inside(s.Map,end.Pos))
                    yield return new(end,c.Quest,true,false,null,distance+(distance>200?400:0));
            }
            if(c.Start==null || !c.Possible(s) || visible.Any(c.Start.Matches) || !Pilot.Inside(s.Map,c.Start.Pos)) continue;
            float dist=c.Start.Pos.Distance(s.Pos);
            bool pin=Marked(c.Start.Pos);
            if(!pin && QuestCatalog.Seasonal(c.Quest)) continue;
            if(dist<=(pin?255:205) && (district?.CanTake(s,c.Quest)??true))
                yield return new(c.Start,c.Quest,false,pin,null,dist+(pin?3:22));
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

    public Opportunity? Choose(Snapshot s,bool returning,Travel travel,QuestAgenda? agenda=null,Goal? route=null)
    {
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
        int preferred=agenda?.Deliver==true?agenda.Primary:0;
        var context=(returning,preferred,route?.Key);
        if(selection!=context || !providers.SequenceEqual(s.Sources!) || !journal.SequenceEqual(s.Journal!))
        {
            selection=context;
            providers=s.Sources!;
            journal=s.Journal!;
            refresh=0;
        }
        if(level!=s.Level || completed!=s.Completed!.Length ||
            district!=null && (lastMap!=s.Map || !history.SequenceEqual(s.Completed)))
        {
            if(district!=null)
            {
                history=s.Completed!.ToArray();
                district.Rescan();
                lastMap=s.Map;
                chosen=null;
                missing=null;
            }
            checkedUntil.Clear();
            missingCatalog.Clear();
            retry.Clear();
            retryOrigin=null;
            level=s.Level;
            completed=s.Completed!.Length;
            refresh=0;
        }
        if(s.Time<refresh && (district==null || chosen==null || district.Safe(s,chosen.Goal.Target)) && (chosen==null ||
            (chosen.Quest==0 || (chosen.Return?s.CanTurnIn(chosen.Quest) && agenda?.Cooling(chosen.Quest,s.Time)!=true:s.CanAccept(chosen.Quest))) &&
            (route==null || OnWay(s,chosen,route.Target,45,20)))) return chosen;
        refresh=s.Time+.25;
        Remaining=s.Journal!.Where(j=>s.CanTurnIn(j.Id)).Select(j=>j.Id).ToArray();
        var opportunities=Options(s,returning,preferred);
        if(district!=null) opportunities=district.Accessible(s,opportunities,marks);
        var candidates=opportunities
            .Where(o=>checkedUntil.GetValueOrDefault(o.Key)<=s.Time &&
                (!o.Return || agenda?.Cooling(o.Quest,s.Time)!=true) &&
                (route==null || OnWay(s,o,route.Target,45,20)) &&
                (o.Live!=null || o.Marked || !missingCatalog.Contains(o.Key)))
            .ToArray();
        // Local pickup or hand-in along the way is a bounded detour. A new
        // distant opportunity cannot displace an already earned reward.
        if(preferred>0)
        {
            var destination=candidates.FirstOrDefault(o=>o.Return && o.Quest==preferred);
            if(destination!=null)
            {
                var end=destination.Goal.Target;
                candidates=candidates.Where(o=>o==destination || OnWay(s,o,end,60,35)).ToArray();
            }
            else candidates=candidates.Where(o=>o.Return && (o.Quest==0 || o.Live!=null) ||
                o.At.Pos.Distance(s.Pos)<45 && o.Live!=null).ToArray();
        }
        if(district!=null) candidates=candidates.OrderBy(o=>o.Key,StringComparer.Ordinal).ToArray();
        var next=travel.Prefer(candidates,o=>o.Key,o=>o.Score);
        if(chosen?.Live is { } live && chosen.Key==travel.ActiveKey)
            next=candidates.FirstOrDefault(o=>o.Key==chosen.Key && o.Live?.Id==live.Id)??next;
        if(next?.Key!=chosen?.Key) missing=null;
        chosen=next;
        return chosen;
    }

    public ActionPlan? Navigate(Snapshot s,Opportunity o,Travel travel)
    {
        if(o.Live is not {Reach:true} && !travel.Allowed(o.Key,s.Time))
        {
            district?.Defer(o.Quest,"approach_blocked");
            RetryLater(o.Key,s.Time+4);
            return new(Op.Wait,"временно недоступен, проверяю другие цели рядом",o.Quest);
        }
        if(o.Live is {Reach:true} || retryOrigin?.Flat(s.Pos)>6) retryOrigin=null;
        var goal=o.Goal;
        if(o.Live==null && s.Pos.Distance(goal.Target)<5)
        {
            missing??=s.Time;
            if(s.Time-missing<2) return new(Op.Wait,"проверяю появление источника",o.Quest);
            if(district!=null)
            {
                district.Defer(o.Quest,"missing_contact");
                travel.Complete();
                CheckLater(o.Key,s.Time+30);
                return new(Op.Wait,"источник не появился, отложено",o.Quest);
            }
            if(o.Return || o.Marked)
                return new(Op.Stop,"не вижу ожидаемый источник рядом",o.Quest);
            travel.Complete();
            missingCatalog.Add(o.Key);
            CheckLater(o.Key,s.Time+1);
            return new(Op.Wait,"источник из каталога отсутствует",o.Quest);
        }
        if(o.Live is { Reach:true }) {travel.Arrive(goal);return null;}
        // A binding must resolve to an observed inn or a configured start on
        // this very map. A zone-wide label alone is not a destination.
        if(o.Return && hearthOrigin==null && s.Time>=nextHome && s.Bag is {CanHearth:true} bag &&
            s.Pos.Distance(goal.Target)>260 && s.Slots>0 &&
            s.Journal!.All(j=>s.CanTurnIn(j.Id)) &&
            !s.Units.Any(u=>u.Hostile && !u.Dead && Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos))<Passage.Buffer(u)+6))
        {
            Point? destination=home is { } h && h.name==bag.Bind ? h.inn : Pilot.DefaultHome(s,bag.Bind);
            if(destination is { } at && goal.Target.Flat(at)<120 && s.Pos.Flat(at)>235 &&
                (!Pilot.ZoneLabel(bag.Bind) || s.Journal!.All(j=>Catalog(s.Map)
                    .Any(c=>c.Quest==j.Id && c.End!=null && c.End.Pos.Flat(at)<120))))
            {
                travel.Interrupt();
                if(s.Moving || s.Vitals?.Gcd==true) return new(s.Moving?Op.Halt:Op.Wait,"готовлю возвращение");
                if(hearthAttempts>=3) return new(Op.Stop,"камень не сработал после трёх попыток");
                return new(Op.Hearth,"местные задания проверены, вернуться к сдаче",Point:at,Item:6948);
            }
        }
        var action=travel.Go(s,[goal]);
        if(district!=null && action.Op==Op.Stop && !o.Return)
        {
            district.Defer(o.Quest,"approach_unavailable");
            CheckLater(o.Key,s.Time+30);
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
            return null;
        }
        if(!returningHome && origin.Flat(s.Pos)>=80)
            return new(Op.Stop,"нет подтверждённого места возвращения");
        refresh=0;
        return null;
    }
}
