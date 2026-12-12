using System.Xml.Linq;

internal sealed record Contact(int Entry,bool Object,Point Pos)
{
    public string Key=>(Object?"object":"npc")+Entry;
    public bool Matches(Source live)=>Entry==live.Entry && Object==live.Object;
    public static Contact From(Source live)=>new(live.Entry,live.Object,live.Pos);
}

internal sealed record Listing(int Quest,int Level,int Previous,Contact Start,Contact? End)
{
    public bool Possible(Snapshot s)=>s.CanAccept(Quest) && s.Level>=Level &&
        (Previous<=0 || s.Status(Previous)==Stage.Rewarded);
}

internal static class QuestCatalog
{
    private static readonly Lazy<Listing[]> cache=new(Read);
    public static Listing[] All=>cache.Value;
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
        string file=Path.GetFullPath(Path.Combine(Paths.Maps,"..","Hardcore Profiles","Mulgore-catalog.xml"));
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
            // Same map and zone boundary as the field adapter. Never follow a link beyond it.
            if(!Pilot.Catalog(Num(n,"HardcoreMap"),Num(n,"HardcoreZone"),Num(n,"QuestId")) || Place(n,"Giver") is not { } start) continue;
            int id=Num(n,"QuestId");
            var end=Pilot.Supported(Num(n,"HardcoreTurnInMap"),Num(n,"HardcoreTurnInZone"))
                ? ends[id].Select(x=>Place(x,"TurnIn")).FirstOrDefault(c=>c!=null) : null;
            if(id>0) listings.Add(new(id,Num(n,"HardcoreRequiredLevel"),Num(n,"HardcorePrevious"),start,end));
        }
        return listings.Distinct().ToArray();
    }
}

internal sealed record Opportunity(Contact At,int Quest,bool Return,bool Marked,Source? Live,double Score)
{
    public string Key=>(Return?"hand":"check")+At.Key;
    public Goal Goal=>new(Return?Job.HandIn:Job.PickUp,Quest,Live?.Pos??At.Pos,Live?.Id??0,Key,3.5f);
}

// A map mark is a location hint. Only a live provider can open a dialog, and only
// the dialog can name an offer. The journal confirms acceptance and reward.
internal sealed class Discovery
{
    private readonly Dictionary<string,double> checkedUntil=[];
    private readonly HashSet<string> missingCatalog=[];
    private readonly Dictionary<string,double> retry=[];
    private double? waitingSince;
    public ActionPlan? BeforeDeparture(Snapshot s)
    {
        if(retry.Values.All(t=>t<=s.Time)){waitingSince=null;return null;}
        waitingSince??=s.Time;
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
    private int completed=-1;
    private double refresh;
    private Opportunity? chosen;
    private double? missing;
    private Point? hearthOrigin;
    private double sent;
    private int hearthAttempts;
    private bool channelled,returningHome;
    private (string name,Point inn)? home;
    private Point? expectedInn;
    private double nextHome;
    public bool NeedsTown(Snapshot s)
    {
        if(s.Bag is not {Bind.Length:>1} b || b.Bind is "Мулгор" or "Mulgore") return false;
        if(home?.name!=b.Bind) home=null;
        if(b.Bind==b.Area && s.Camp?.Shops.Where(u=>u.Inn).MinBy(u=>u.Pos.Distance(s.Pos)) is { } inn)
            home=(b.Bind,inn.Pos);
        if(home is not { } known || known.inn.Flat(s.Pos)<155 || b.Area==b.Bind) return false;
        bool unload=s.Slots<=2 && s.Camp?.Junk.Length>0 || NeedsBagSpace(s);
        bool turnIn=QuestCatalog.All.Any(c=>c.End is { } end && s.CanTurnIn(c.Quest) && end.Pos.Flat(known.inn)<185);
        return unload && (turnIn || s.Slots<=1) || turnIn && b.Water is >=0 and <=4;
    }
    public static bool NeedsBagSpace(Snapshot s)=>s.Slots<=3 && s.Camp is {Junk.Length:>=3} &&
        s.Journal?.Any(q=>s.CanTurnIn(q.Id))==true;
    public ActionPlan? ReturnToTown(Snapshot s,Travel travel)
    {
        if(home is not { } target || s.Bag is not { CanHearth:true } || hearthOrigin!=null || s.Time<nextHome ||
           s.Units.Any(u=>u.Hostile && !u.Dead && u.Pos.Flat(s.Pos)<Passage.Buffer(u)+6)) return null;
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

    private static IEnumerable<Opportunity> Options(Snapshot s,bool returning)
    {
        var catalog=QuestCatalog.All;
        var visible=s.Sources??[];
        var marks=MinimapReader.Locations(s);
        bool Marked(Point p)=>marks.Any(m=>m.Flat(p)<13);
        foreach(var source in visible)
        {
            var contact=Contact.From(source);
            float dist=source.Pos.Distance(s.Pos);
            Listing? receiver=catalog.FirstOrDefault(c=>c.End?.Matches(source)==true && s.CanTurnIn(c.Quest));
            if(receiver!=null || source.TurnIn && s.Journal!.Any(j=>s.CanTurnIn(j.Id) && !catalog.Any(c=>c.Quest==j.Id && c.End!=null)))
                yield return new(contact,receiver?.Quest??0,true,true,source,dist-4-(source.Reach?35:0));
            if(s.Journal!.Length>=25 || source.Unavailable && !source.Available) continue;
            var start=catalog.FirstOrDefault(c=>c.Start.Matches(source) && c.Possible(s));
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
                if((returning || distance<95) && Pilot.Inside(end.Pos))
                    yield return new(end,c.Quest,true,false,null,distance+(distance>200?400:0));
            }
            if(!c.Possible(s) || visible.Any(c.Start.Matches) || !Pilot.Inside(c.Start.Pos)) continue;
            float dist=c.Start.Pos.Distance(s.Pos);
            bool pin=Marked(c.Start.Pos);
            if(!pin && QuestCatalog.Seasonal(c.Quest)) continue;
            if(dist<=(pin?255:205)) yield return new(c.Start,c.Quest,false,pin,null,dist+(pin?3:22));
        }
    }

    public Opportunity? Choose(Snapshot s,bool returning,Travel travel)
    {
        if(level!=s.Level || completed!=s.Completed!.Length)
        {
            checkedUntil.Clear();
            missingCatalog.Clear();
            retry.Clear();
            level=s.Level;
            completed=s.Completed!.Length;
            refresh=0;
        }
        if(s.Time<refresh && chosen!=null && (chosen.Quest==0 || (chosen.Return?s.CanTurnIn(chosen.Quest):s.CanAccept(chosen.Quest))) &&
            (chosen.Live is not { } prior || s.Sources!.Any(x=>x==prior))) return chosen;
        refresh=s.Time+.25;
        Remaining=s.Journal!.Where(j=>s.CanTurnIn(j.Id)).Select(j=>j.Id).ToArray();
        var candidates=Options(s,returning)
            .Where(o=>checkedUntil.GetValueOrDefault(o.Key)<=s.Time &&
                (o.Live!=null || o.Marked || !missingCatalog.Contains(o.Key)))
            .ToArray();
        var next=travel.Prefer(candidates,o=>o.Key,o=>o.Score);
        if(chosen?.Live is { } live && chosen.Key==travel.ActiveKey)
            next=candidates.FirstOrDefault(o=>o.Key==chosen.Key && o.Live?.Id==live.Id)??next;
        if(next?.Key!=chosen?.Key) missing=null;
        chosen=next;
        return chosen;
    }

    public ActionPlan? Navigate(Snapshot s,Opportunity o,Travel travel)
    {
        if(!travel.Allowed(o.Key,s.Time))
        {
            RetryLater(o.Key,s.Time+4);
            return new(Op.Wait,"временно недоступен, проверяю другие цели рядом",o.Quest);
        }
        var goal=o.Goal;
        if(o.Live==null && s.Pos.Distance(goal.Target)<5)
        {
            missing??=s.Time;
            if(s.Time-missing<2) return new(Op.Wait,"проверяю появление источника",o.Quest);
            if(o.Return || o.Marked)
                return new(Op.Stop,"не вижу ожидаемый источник рядом",o.Quest);
            travel.Complete();
            missingCatalog.Add(o.Key);
            CheckLater(o.Key,s.Time+1);
            return new(Op.Wait,"источник из каталога отсутствует",o.Quest);
        }
        if(o.Live is { Reach:true }) {travel.Arrive(goal);return null;}
        // New tauren have a zone-only bind label. Use it only in this starter area
        // when every recorded destination belongs to the camp, then verify the landing.
        if(o.Return && hearthOrigin==null && s.Bag is { CanHearth:true } bag &&
            s.Pos.Distance(goal.Target)>260 && goal.Target.Flat(World.Spawn)<120 &&
            (bag.Bind is "Лагерь Нараче" or "Camp Narache" or "Плато Красного Облака" or "Red Cloud Mesa" ||
             bag.Bind is "Мулгор" or "Mulgore" && s.Zone==215 && s.Level<=6 &&
             s.Journal!.All(j=>QuestCatalog.All.Any(c=>c.Quest==j.Id && c.End!=null && c.End.Pos.Flat(World.Spawn)<120))) &&
            s.Journal!.All(j=>s.CanTurnIn(j.Id)) && s.Slots>0)
        {
            travel.Interrupt();
            if(s.Moving || s.Vitals?.Gcd==true) return new(s.Moving?Op.Halt:Op.Wait,"готовлю возвращение");
            if(hearthAttempts>=3) return new(Op.Stop,"камень не сработал после трёх попыток");
            return new(Op.Hearth,"местные задания проверены, вернуться к сдаче",Item:6948);
        }
        var action=travel.Go(s,[goal]);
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
        if(!returningHome && s.Pos.Flat(World.Spawn)>145 && origin.Flat(s.Pos)>=80)
            return new(Op.Stop,"камень привёл за пределы лагеря");
        refresh=0;
        return null;
    }
}
