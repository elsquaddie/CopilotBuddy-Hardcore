using System.Text.Json.Serialization;

[JsonConverter(typeof(JsonStringEnumConverter<Stage>))]
internal enum Stage { Unknown, Absent, Active, Ready, Rewarded, Failed }
[JsonConverter(typeof(JsonStringEnumConverter<Pane>))]
internal enum Pane { None, Gossip, Offer, Progress, Reward, Loot, Other, Merchant, Trainer }
[JsonConverter(typeof(JsonStringEnumConverter<FieldWindow>))]
internal enum FieldWindow { Normal, MinimizedPending, MinimizedReady, TelemetryPending, TelemetryReady }
[JsonConverter(typeof(JsonStringEnumConverter<Op>))]
internal enum Op
{
    Wait, Stop, Walk, Halt, Interact, SelectOffer, SelectTurnIn, Accept, Continue, Claim,
    Close, Cast, Melee, Heal, TakeLoot, Done, CancelCast, Focus, Equip, Drink, Eat, Hearth,
    VisitVendor, VisitTrainer, ChooseService, Sell, Learn, LeaveService, Gather, VisitInn, ConfirmHome, BuyRecipe, StudyRecipe, InspectBook, Stomp, Escape, StockWater, OpenKitchen, Cook, CloseKitchen, EatBuff, BuyBag, EquipBag, Kite,
    DiscoverFlight, VisitMaster, StudySkill, LeaveMaster, Mount, TravelForm, Dismount, StockReagent, OpenFlight, TakeFlight, CloseFlight, LightCampfire, UseQuestItem, Fish, Reel, CloseRange,
    MergeWater, MakeRoom, LeaveLoot, Potion, Bandage, MakeBandage, OpenAid, CloseAid, HarvestTrade
}

internal sealed record Ability(int Base,int Rank,int Cost,int CastMs,float Range,bool Ready=true,
    string? RankLabel=null,int? RequiredForm=null,int? CooldownMs=null,double? CooldownAt=null)
{
    // Leave a small margin when starting a fight. In defense use the actual range.
    public float Reach(bool opening)=>Math.Max(0,Range-(opening?.5f:0));
    public bool InRange(double distance,bool opening=false)=>double.IsFinite(distance) &&
        distance>=0 && Range>0 && distance<=Reach(opening);
}
internal sealed record Choice(int Index,int Item,int Score,bool Usable)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? Quantity {get;init;}
}
internal sealed record Vision(long Frames,double Fps,double AgeMs,double Motion,double Left,double Center,
    double Right,int NameBands,int Markers,bool Repeated,Pin[]? Pins=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long CapturedAt {get;init;}
}
internal sealed record Pin(float East,float North);
internal sealed record Minimap(float Left,float Top,float Radius,float Aspect,int Zoom,bool Rotates,bool Indoors);
internal sealed record Source(ulong Id,int Entry,Point Pos,bool Object=false,bool Reach=false,
    bool Available=false,bool TurnIn=false,bool Unavailable=false);
internal sealed record JournalEntry(int Id,Stage Phase,bool Delivery=false);
internal sealed record Upgrade(int Item,int Slot,int Old,ulong Guid=0,float Gain=0);
internal sealed record Supplies(bool CanHearth,string Bind,int Drink,bool Drinking,Upgrade? Wear,int Chest,int Food=0,bool Eating=false,
    int Weapon=0,int[]? Weapons=null,int[]? Equipped=null,string Area="",bool BindPrompt=false,int Water=-1);
internal sealed record BagModel(int Item,int Capacity,int Price,int[] Vendors);
internal sealed record BagState(int Item,int Capacity,int ListPrice,int EmptySlot,int Equipped,int Owned,int Storage,
    int MerchantSlot=0,int Price=0,string? WornSlots=null)
{
    [JsonIgnore] public bool CanEquip=>Owned>0 && Capacity is >=4 and <=36 && Item>0 && EmptySlot is >=20 and <=23 &&
        (WornSlots==null || At(EmptySlot)==0);
    private int At(int slot)=>WornSlots?.Split('/') is {Length:4} ids && slot is >=20 and <=23 &&
        int.TryParse(ids[slot-20],out int n)?n:-1;
    public bool EquippedFrom(BagState before)=>before.CanEquip && Storage==before.Storage+before.Capacity &&
        (WornSlots!=null ? At(before.EmptySlot)==before.Item :
            before.WornSlots==null && Item==before.Item && Equipped==before.Equipped+1 && Owned==before.Owned-1);
    public bool CanBuy(Snapshot s)=>s.Calm && !s.Returning && !s.Guarding && Owned==0 && Equipped==0 &&
        EmptySlot is >=20 and <=23 && MerchantSlot>0 && Item>0 && Capacity>=6 && s.Slots>0 &&
        Price>0 && Price<=ListPrice && Price<=s.Camp?.Coins;
}
internal sealed record WaterPack(int Slot,int Item,int Price,int Quantity)
{
    public const int Target=20;
    // Regular merchant drinks. Level and upper price per serving come from item_template.
    private static readonly Dictionary<int,(int Level,int Price)> Grades=new()
    {
        [159]=(1,5),[1179]=(5,25),[1205]=(15,100),[1708]=(25,200),
        [1645]=(35,400),[8766]=(45,800)
    };
    public static bool Standard(int item)=>Grades.ContainsKey(item);
    public static readonly string CountLua=string.Join("+",Grades.Select(g=>
        $"(UnitLevel('player')>={g.Value.Level} and GetItemCount({g.Key}) or 0)"));
    public static readonly string EligibleLua=string.Join(" or ",Grades.Select(g=>
        $"(id=={g.Key} and UnitLevel('player')>={g.Value.Level})"));
    public bool Fits(Snapshot s)=>s.Bag is {Water:>=0} b && Grades.TryGetValue(Item,out var grade) &&
        s.Level>=grade.Level && Quantity is >0 and <=5 && b.Water+Quantity<=Target && Slot>0 && s.Slots>0 &&
        Price>0 && Price<=Quantity*grade.Price && Price<=s.Camp?.Coins;

    // Prefer the strongest grade that still funds the refill. With little money,
    // get the cheapest usable pack before considering optional purchases.
    public static WaterPack? Choose(Snapshot s)=>s.Camp?.Water?.Where(p=>p.Fits(s))
        .OrderByDescending(p=>p.Price*((Target-s.Bag!.Water)/p.Quantity)<=s.Camp!.Coins?Grades[p.Item].Level:0)
        .ThenBy(p=>p.Price/(double)p.Quantity).FirstOrDefault();
}
internal sealed record Shop(ulong Id,int Entry,Point Pos,bool Reach,bool Vendor,bool Trainer,bool Inn=false,int Trade=0);
internal sealed record Junk(ulong Guid,int Item,int Bag,int Slot,int Count,int Price,int Quality=0,string Kind="junk");
internal sealed record DrinkStack(ulong Guid,int Item,int Bag,int Slot,int Count);
internal sealed record WaterMove(DrinkStack From,DrinkStack To)
{
    private static bool Valid(DrinkStack x)=>x is {Guid:>0,Bag:>=0 and <=4,Slot:>0,Count:>0 and <20} &&
        WaterPack.Standard(x.Item);
    [JsonIgnore] public bool Fits=>Valid(From) && Valid(To) && From.Item==To.Item && From.Guid!=To.Guid &&
        (From.Bag,From.Slot)!=(To.Bag,To.Slot) && From.Count<=To.Count;
    internal static WaterMove? Choose(IEnumerable<DrinkStack> items)=>items.Where(Valid).GroupBy(x=>x.Item)
        .Where(g=>g.Count()>1).Select(g=>g.OrderBy(x=>x.Count).ThenBy(x=>x.Guid).ToArray())
        .Select(g=>new WaterMove(g[0],g[^1])).Where(m=>m.Fits)
        .OrderByDescending(m=>m.From.Count+m.To.Count<=20).FirstOrDefault();
}
// A missing observation is distinct from zero or an observed empty list.
// Recipe and Book entries are spell IDs. Trainer tokens are opaque.
internal sealed record ProfessionSkill(int Skill,bool? Known,int? Value=null,int? Cap=null,
    int[]? Recipes=null,int[]? Available=null);
internal sealed partial record ProfessionFrame(ProfessionSkill[]? Skills=null,int[]? Book=null,
    int[]? Tools=null,int[]? Equipment=null,int[]? Stations=null,int[]? Primary=null)
{
    [JsonIgnore] internal bool DruidTrial {get;init;}
    internal ProfessionSkill? Find(int skill)=>Skills?.Where(x=>x.Skill==skill).Take(2).ToArray()
        is [var one]?one:null;
    // SharedDefines.h SkillType. The catalogue also checks this set against trainer_spell.
    internal static readonly int[] MainSkills=[164,165,171,182,186,197,202,333,393,755,773];
    internal static bool IsPrimary(int skill)=>MainSkills.Contains(skill);
    internal static IEnumerable<int> Selected(int[] known,int[]? chosen)=>
        (chosen??[]).Where(IsPrimary).Except(known).Take(Math.Max(0,2-known.Distinct().Count(IsPrimary)));

    internal static int[]? Gear(string raw)
    {
        var slots=raw.Split(',');
        if(slots.Length!=18) return null;
        var result=new int[slots.Length];
        for(int i=0;i<slots.Length;i++)
            if(!int.TryParse(slots[i],out result[i]) || result[i]<0) return null;
        return result;
    }

    // Both adapters call this with the actual skill lines they could read.
    // The recipe arrays cover only the identified part of the local catalogue.
    internal static ProfessionFrame Observe((int Skill,int? Value,int? Cap)[]? lines,int[]? book,Recipe[]? recipes,
        int[]? tools=null,int[]? equipment=null,int[]? stations=null)
    {
        ProfessionSkill Read(int skill)
        {
            var found=lines?.Where(x=>x.Skill==skill).Take(2).ToArray();
            if(found==null || found.Length>1) return new(skill,null);
            if(found.Length==0) return new(skill,false);
            var (_,value,cap)=found[0];
            var rows=recipes?.Where(r=>r.Skill==skill && r.Spell>0).ToArray();
            if(rows is not {Length:>0} || rows.Any(r=>!r.Checked && !r.Known)) rows=null;
            return new(skill,true,value>=0?value:null,cap>=0?cap:null,
                rows?.Where(r=>r.Known).Select(r=>r.Spell).Distinct().ToArray(),
                rows?.Where(r=>!r.Known && (r.Owned || r.Slot>0)).Select(r=>r.Spell).Distinct().ToArray());
        }
        return new(MainSkills.Concat(Secondary.Trades.Keys).Select(Read).ToArray(),book,tools,equipment,stations);
    }
}
internal sealed record TradeRank(int Required,int Cap,int Level,int Learned);
internal sealed partial record TrainerMenu(ulong Owner,int Entry,long Version);

// A revision lives only as long as this instance of the adapter. Compare all
// rows including unavailable ones. Closing and reopening invalidates identical
// contents too. A partial read never retains the last payable revision.
internal sealed class TrainerWindow
{
    private long revision;
    internal TrainerMenu? Current {get;private set;}
    internal string? Signature {get;private set;}
    internal sealed record Row(int Index,int Price,int Key,int Token,string Label);
    internal Row[] Rows {get;private set;}=[];

    internal void Clear()
    {
        Current=null;
        Signature=null;
        Rows=[];
    }

    internal void Read(ulong owner,int entry,string? raw)
    {
        if(Current?.Owns(owner,entry)==true && raw==Signature) return;
        Clear();
        if(owner==0 || entry<=0 || string.IsNullOrEmpty(raw)) return;
        var fields=raw.Split('|');
        if(!int.TryParse(fields[0],out int count) || count!=fields.Length-1) return;
        List<Row> rows=[];
        for(int i=1;i<=count;i++)
        {
            if(fields[i].Split(',') is not [var price,var key,var name,var rank,var status] ||
                !int.TryParse(price,out int cost) || cost<0 || !int.TryParse(key,out int id) || id< -1 ||
                !Hex(name) || !Hex(rank) || !Hex(status) || name.Length==0 || status.Length==0) return;
            if(id<0) continue;
            string title=Decode(name),label=Decode(rank);
            if(Decode(status)!="available" || string.IsNullOrWhiteSpace(title)) return;
            rows.Add(new(i,cost,id,InventoryEvidence.Token(title,label),title+" "+label));
        }
        Current=new(owner,entry,++revision);
        Signature=raw;
        Rows=[..rows];
    }

    private static bool Hex(string s)=>s.Length%2==0 && s.All(char.IsAsciiHexDigit);
    private static string Decode(string s)=>System.Text.Encoding.UTF8.GetString(Convert.FromHexString(s));

    internal Lesson[] Lessons(int trade)=>Rows.Where(r=>r.Key==trade)
        .Select(r=>new Lesson(r.Index,r.Token,r.Label,r.Price,trade){Menu=Current}).ToArray();

    internal LocalCourse[] Courses(LocalCourse[] catalog)=>catalog.SelectMany(c=>Rows
        .Where(row=>row.Key==c.Spell && row.Price<=c.Cost && Rows.Count(r=>r.Key==c.Spell)==1)
        .Select(row=>c with {Menu=Current,Index=row.Index,Cost=row.Price})).ToArray();
}
internal sealed record Lesson(int Index,int Token,string Name,int Price,int Trade=0)
{
    // Only StudyCatalog sets this on its in-process simulation rows. Neither
    // live observations nor a serialized reply can turn a token into an ID.
    [JsonIgnore] internal int? TeachingSpell {get;init;}
    [JsonIgnore] internal int? TeachingLevel {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public TrainerMenu? Menu {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public TradeRank? Rank {get;init;}
}
internal sealed record Recipe(int Vendor,Point Position,int Item,int Spell,int Skill,int Required,int Rank,
    int Price,int Slot,bool Owned,bool Known,bool Checked=false);
internal sealed record Material(int Item,int Required,int Owned);
internal sealed record Dish(int Index,int Item,int Available,int Owned,bool Bonus,bool Trains,int[] Materials,Material[]? Needs=null);
internal sealed record KitchenState(bool Open,bool Owned,bool Fed,int Skill,int Food,int Count,Point[] Fires,Dish[] Dishes,
    bool CampfireReady=false);
internal sealed record CampFrame(Shop[] Shops,Junk[] Junk,int Coins,Lesson[] Lessons,bool Loaded=false,int[]? Skills=null,Recipe[]? Recipes=null,int[]? Ingredients=null,WaterPack[]? Water=null,KitchenState? Kitchen=null,int ClassReviewed=0,BagState? Pouch=null,WaterPack[]? Reagents=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? TrainerRead {get;init;}
    internal static int ReadCoins(string? raw)=>int.TryParse(raw,out int coins) && coins>=0?coins:-1;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ProfessionFrame? Professions {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public TrainerMenu? Menu {get;init;}
    public Dictionary<int,int>? Stock {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int[]? KnownLessonTokens {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public WaterMove? Merge {get;init;}
}
// Only the first rank of secondary professions is eligible in Village mode.
internal static class Secondary
{
    public static readonly Dictionary<int,(int spell,int lesson,string title)> Trades=new()
    {
        [129]=(3273,3279,"Первая помощь"),[185]=(2550,2551,"Кулинария"),[356]=(7620,7733,"Рыбная ловля")
    };
    public static Dictionary<int,int> Teachers(Func<string,IEnumerable<string[]>> rows)
    {
        var courses=new Dictionary<int,int>();
        foreach(var r in rows("trainer_spell"))
            if(r.Length>=5 && r[3]=="0" && int.TryParse(r[1],out int lesson) && int.TryParse(r[0],out int trainer))
                foreach(var pair in Trades)
                    if(pair.Value.lesson==lesson) courses[trainer]=pair.Key;
        var result=new Dictionary<int,int>();
        foreach(var row in rows("creature_default_trainer"))
            if(row.Length>=2 && int.TryParse(row[1],out int trainer) && courses.TryGetValue(trainer,out int trade)
                && int.TryParse(row[0],out int npc)) result[npc]=trade;
        return result;
    }
}

internal sealed record MotionReport(Point Requested,Point? Issued,string State,double Start,double? FirstMoveMs,
    Point[] Obstacles,int Tries)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Point? Runway {get;init;}
}
internal static class HearthState
{
    // A click may have been dispatched before the movement flag turns on.
    internal static bool Moving(Snapshot s)=>s.Moving || s.Motion is {Issued:not null,State:not "arrived"};
    internal static bool Interrupted(Snapshot s,double elapsed)=>elapsed is >=1.6 and <8 &&
        !s.Casting && s.Vitals is {CastingId:not 8690} && s.Bag?.CanHearth==true;
}
internal sealed record Objective(int Id,int Current,int Need,bool Monster=false);
internal sealed record QuestPart(int Quest,int Item,int Current,int Need,int[] Creatures,int[] Objects,Point[] Sites,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool BasicKill=false)
{
    // RequiredNpcOrGo can also mean a conversation, a cast or a scripted credit.
    // A shared count cannot identify a target from a different ordering in the journal.
    public static IEnumerable<QuestPart> SimpleKills(IEnumerable<QuestPart> data)=>data
        .GroupBy(p=>(p.Quest,p.Need)).Where(g=>g.Count()==1).Select(g=>g.First())
        .Where(p=>p is {Item:0,BasicKill:true,Need:>0,Creatures.Length:1,Objects.Length:0});
}
internal sealed record Resource(ulong Id,int Entry,Point Pos,bool Reach,bool Cache=false);
internal sealed record Vital(int Mana,int Max,Ability[] Skills,bool Gcd,bool Hot,bool Thorns,int CastingId,bool Rooted,bool Mark=false,
    int MaxHealth=0,bool Stunned=false,bool Silenced=false,bool StompReady=false);
internal sealed record Actor(ulong Id, int Entry, Point Pos, int Level=1,
    bool Attacker=false, bool Hostile=false, bool Free=true, bool Sight=true,
    bool Reach=false, bool Dead=false, bool OwnLoot=false, int Hp=100, bool Dotted=false,
    bool Rooted=false, float Aggro=0, bool Melee=false,
    int Health=0,bool Elite=false,bool Stunned=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Experience=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Beast=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool KnownMelee=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool Ranged=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool RootImmune=false)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Blocker {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Exhausted {get;init;}
}
internal sealed record FishingState(int Spell,ulong Bobber,bool Bite,int BagCount);
internal sealed record ItemTask(int Quest,int Item,int Target,int Spell,int[] Sources,float Range);
internal static class Pilot
{
    private sealed record Start(int Map,int Zone,float Radius,Point Center,string[] Homes,string[] Zones,int LastDefaultLevel);
    private sealed record Settings(string[] Profiles,string Catalog,float HubRadius,Start[] Starts,ItemTask[] ItemUses);
    public static ItemTask[] ItemUses=>settings.ItemUses;
    private sealed record Region(int Map,int Zone,int Quest,Point Hub);
    private static readonly Settings settings=ReadSettings();
    private static Settings ReadSettings()
    {
        using var stream=typeof(Pilot).Assembly.GetManifestResourceStream("BuddyLab.FieldWorld")
            ?? throw new System.IO.InvalidDataException("Missing world profile");
        return System.Text.Json.JsonSerializer.Deserialize<Settings>(stream)
            ?? throw new System.IO.InvalidDataException("Invalid world profile");
    }

    // The first origin is used only by the legacy single-zone practice scenarios.
    public static Point Origin=>settings.Starts[0].Center;
    public static string CatalogPath(string maps)=>Profile(maps,settings.Catalog);
    private static string Profile(string maps,string name)=>System.IO.Path.GetFullPath(
        System.IO.Path.Combine(maps,"..","Hardcore Profiles",System.IO.Path.GetFileName(name)));
    private static readonly Lazy<Region[]> routes=new(()=>
    {
        var pointer=System.IO.Path.Combine(AppContext.BaseDirectory,"terrain.txt");
        var maps=System.IO.File.Exists(pointer)?System.IO.File.ReadAllText(pointer).Trim():
            Environment.GetEnvironmentVariable("BUDDYLAB_MAPS");
        if(string.IsNullOrWhiteSpace(maps)) return [];
        return settings.Profiles.Select(name=>Profile(maps,name)).Where(System.IO.File.Exists)
            .SelectMany(path=>System.Xml.Linq.XDocument.Load(path).Descendants("PickUp"))
            .Select(p=>new Region((int?)p.Attribute("HardcoreMap")??-1,(int?)p.Attribute("HardcoreZone")??0,
                (int?)p.Attribute("QuestId")??0,
                new((float?)p.Attribute("X")??float.NaN,(float?)p.Attribute("Y")??float.NaN,(float?)p.Attribute("Z")??float.NaN)))
            .Where(r=>r.Map>=0 && r.Zone>0 && r.Quest>0 && float.IsFinite(r.Hub.X+r.Hub.Y+r.Hub.Z)).ToArray();
    });
    private static readonly Lazy<ILookup<int,Point>> hubs=new(()=>
        routes.Value.Select(r=>(r.Map,r.Hub)).Distinct().ToLookup(r=>r.Map,r=>r.Hub));
    private static readonly Lazy<HashSet<(int,int)>> zones=new(()=>
        routes.Value.Select(r=>(r.Map,r.Zone)).Concat(settings.Starts.Select(a=>(a.Map,a.Zone))).ToHashSet());
    private static readonly Lazy<HashSet<(int,int,int)>> quests=new(()=>
        routes.Value.Select(r=>(r.Map,r.Zone,r.Quest)).ToHashSet());
    // Opt in only in the local observer and its dedicated worker. The index
    // grants map coverage. Reachability is still checked on the navigation mesh.
    private static volatile HashSet<int>? localMaps;
    internal static void UseLocalIndex(string? lab=null)
    {
        lab??=Environment.GetEnvironmentVariable("BUDDYLAB_ROOT")??
            throw new InvalidOperationException("Missing local laboratory");
        var folder=System.IO.Path.Combine(lab,"datasets","world-index");
        var maps=new HashSet<int>();
        foreach(var file in new System.IO.DirectoryInfo(folder).EnumerateFiles("map-*.json"))
        {
            var name=System.IO.Path.GetFileNameWithoutExtension(file.Name);
            if(file.Length>2 && int.TryParse(name.AsSpan(4),out var id) && id>=0) maps.Add(id);
        }
        if(maps.Count==0) throw new System.IO.InvalidDataException("Empty world index");
        Assistance.Load(folder);
        localMaps=maps;
    }
    internal static bool LocalMap(int map)=>localMaps?.Contains(map)==true;
    internal static bool LocalPoint(int map,Point p)=>LocalMap(map) && float.IsFinite(p.X+p.Y+p.Z);
    public static bool Supported(int map,int zone)=>localMaps!=null?LocalMap(map):zones.Value.Contains((map,zone));
    public static bool Catalog(int map,int zone,int quest)=>localMaps!=null?quest>0 && LocalMap(map):settings.Starts.Any(a=>a.Map==map && a.Zone==zone) ||
        quests.Value.Contains((map,zone,quest));
    public static bool Inside(int map,Point p,float margin=0)
    {
        if(localMaps!=null) return LocalPoint(map,p);
        if(!float.IsFinite(p.X+p.Y+p.Z)) return false;
        foreach(var a in settings.Starts) if(map==a.Map && p.Flat(a.Center)<=a.Radius-margin) return true;
        foreach(var hub in hubs.Value[map]) if(p.Flat(hub)<=settings.HubRadius-margin) return true;
        return false;
    }

    public static bool ZoneLabel(string name)=>settings.Starts.Any(a=>a.Zones.Contains(name));
    public static Point? DefaultHome(Snapshot s,string name)
    {
        var area=settings.Starts.FirstOrDefault(a=>a.Map==s.Map && a.Zone==s.Zone);
        if(area==null || !(area.Homes.Contains(name) ||
            area.Zones.Contains(name) && s.Level<=area.LastDefaultLevel)) return null;
        return area.Center;
    }
}
// Only an offensive cast issued by this adapter may keep turning. Roots
// can have a secondary target without changing the player's selection.
internal sealed class CastHeading
{
    private ActionPlan? issued;
    private bool secondary,observed;
    private double start,expires,next;

    internal static bool Aligned(Snapshot s,Point target)
    {
        float range=target.Flat(s.Pos);
        if(range<.1f) return true;
        float forward=(target.X-s.Pos.X)*MathF.Cos(s.Facing)+(target.Y-s.Pos.Y)*MathF.Sin(s.Facing);
        return forward>=range*.985f;
    }
    internal void Clear()=>issued=null;
    internal void Start(Snapshot s,ActionPlan action,bool other)
    {
        Clear();
        if(action is not {Op:Op.Cast,Id:>0} ||
            s.Vitals?.Skills.FirstOrDefault(x=>x.Rank==action.Spell) is not {CastMs:>0,Base:5176 or 339} spell) return;
        issued=action;
        secondary=other;
        observed=false;
        next=start=s.Time;
        expires=start+spell.CastMs/1000d+2.5;
    }
    internal ulong Turn(Snapshot s)
    {
        if(issued is not {} a) return 0;
        if(s.Time>expires || s.Time<start || s.Moving || s.Dead || s.Blocked || s.Vitals is not {Stunned:false} v ||
            !secondary && s.Target!=a.Id || !FieldSafety.CombatPane(s,a) ||
            s.Units.FirstOrDefault(u=>u.Id==a.Id) is not {Dead:false} target ||
            s.Casting && v.CastingId!=a.Spell || !s.Casting && (observed || s.Time-start>.75))
        {Clear();return 0;}
        if(!s.Casting) return 0;
        observed=true;
        if(s.Time<next || Aligned(s,target.Pos)) return 0;
        next=s.Time+.09;
        return a.Id;
    }
}

internal static class JumpWindow
{
    internal static bool Advancing(Point before,double time,Snapshot s,Point exit)
    {
        double elapsed=s.Time-time;
        float length=exit.Flat(s.Pos),step=before.Flat(s.Pos);
        if(!s.Moving || elapsed is <=0 or >.32 || step<Math.Max(.08,elapsed*2.5) ||
            step>elapsed*13+.25 || length<1 || !CastHeading.Aligned(s,exit)) return false;
        return (s.Pos.X-before.X)*(exit.X-s.Pos.X)+(s.Pos.Y-before.Y)*(exit.Y-s.Pos.Y)>=.96f*length*step;
    }
    // Project impacts along the intended heading, independent of shoulder offset.
    public static float RunUp(float near,float far,float runway,bool aligned)
    {
        if(!float.IsFinite(near+far+runway) || near<.9f || far<near || far-near>1.6f || far>8.5f) return -1;
        float approach=Math.Max(0,far-2.65f);
        if(near-approach<.9f || runway-approach<6 || !aligned && near<1.9f) return -1;
        return far<=3.1f && aligned?0:Math.Max(.5f,near-1.05f);
    }
}
internal static class Passage
{
    // The entire interaction radius is inside this hostile's exclusion zone.
    public static bool Covers(Actor u,Point source)=>u.Hostile && !u.Dead && Covers(u.Pos,u.Aggro,source);
    public static bool Covers(Point unit,float aggro,Point source)=>aggro>0 &&
        unit.Distance(source)+3.5f<Buffer(aggro);
    // A front sentry can prevent reaching the guards of the object itself.
    // Measure the obstruction from the firing side, never behind the objective.
    internal static bool Screens(Point unit,float aggro,Point from,Point source)=>
        aggro>0 && unit.Flat(from)+4<source.Flat(from) && unit.Distance(source)<=Buffer(aggro)+26 &&
        Clearance(unit,from,source)<aggro+3 && Math.Abs(unit.Z-from.Z)<16;
    internal static bool Screens(Snapshot s,Actor mob,Point source)=>Covers(mob,source) ||
        s.CarefulHunt && mob is {Hostile:true,Dead:false} && Screens(mob.Pos,mob.Aggro,s.Pos,source);
    // A patrolling sentry can leave the interaction circle while still
    // blocking the last stretch between the caster and the quest object.
    public static bool GuardsPath(Snapshot s,Actor mob,Point source)
    {
        if(Covers(mob,source)) return true;
        if(!mob.Hostile || mob.Dead || mob.Aggro<=0 || !mob.Sight ||
            mob.Pos.Distance(source)>Buffer(mob)+5 || mob.Pos.Distance(s.Pos)>s.OpeningRange+5 ||
            mob.Pos.Flat(s.Pos)>=source.Flat(s.Pos)) return false;
        return Clearance(mob.Pos,s.Pos,source)<mob.Aggro+3;
    }
    internal static bool BlocksRoad(Snapshot s,Actor mob,Point end)=>
        RoadCandidate(s,mob,end) && s.Neighbors(mob)==0;
    internal static bool RoadCandidate(Snapshot s,Actor mob,Point end)=>
        s.CarefulHunt && !s.Returning && !s.Guarding && !s.Parking && !s.LinkRecovering &&
        !s.Combat && !s.Casting && !s.Blocked && s.Ui.Pane==Pane.None && s.Hp>=90 && s.Mana>=85 &&
        s.Slots>=0 && s.Bag is not ({Drinking:true} or {Eating:true}) &&
        s.Travel is not ({Active:true} or {Swimming:true}) &&
        Pilot.Inside(s.Map,end) && mob is {Hostile:true,Free:true,Dead:false,Elite:false,Attacker:false,Sight:true} &&
        mob.Level>0 && mob.Level<=s.Level+1 && mob.Aggro>0 &&
        mob.Pos.Distance(s.Pos)<=s.OpeningRange+6 && mob.Pos.Flat(end)+5<s.Pos.Flat(end) &&
        Clearance(mob.Pos,s.Pos,end)<Buffer(mob);
    // A small change in the lookahead point is not a new turn. Keep the already
    // checked destination only while its segment is still clear and aligned.
    internal static bool KeepStride(Snapshot s,Point issued,Point desired)
    {
        if(!s.Moving || s.Motion?.State is "blocked" or "stalled" or "arrived" ||
            Math.Abs(desired.Z-issued.Z)>1.5f) return false;
        float left=s.Pos.Flat(issued),next=s.Pos.Flat(desired);
        if(left<1.8f || next<left-1 || next<1.5f) return false;
        float dot=(issued.X-s.Pos.X)*(desired.X-s.Pos.X)+(issued.Y-s.Pos.Y)*(desired.Y-s.Pos.Y);
        return dot>left*next*.98f && Clearance(issued,s.Pos,desired)<1.1f &&
            !Unsafe(s,issued) && !s.Combat && !s.Units.Any(u=>u.Attacker && !u.Dead);
    }

    public static float Buffer(Actor u)=>Buffer(u.Aggro);
    private static float Buffer(float aggro)=>Math.Clamp(aggro+8,23,38);
    public static float Clearance(Point p,Point a,Point b)
    {
        float dx=b.X-a.X,dy=b.Y-a.Y;
        float t=Math.Clamp(((p.X-a.X)*dx+(p.Y-a.Y)*dy)/Math.Max(.01f,dx*dx+dy*dy),0,1);
        return p.Flat(new Point(a.X+dx*t,a.Y+dy*t,p.Z));
    }
    // The last stride should end within cast range while keeping the full aggro buffer.
    public static Point CastingStep(Point from,Point step,Actor target)
    {
        float stop=Math.Max(26,Buffer(target)+.2f);
        if(Clearance(target.Pos,from,step)>=stop) return step;
        float safe=Math.Max(0,from.Flat(target.Pos)-stop);
        return from.Toward(step,safe);
    }

    // An uphill enemy can still aggro. Inside its buffer only allow movement out.
    public static bool Unsafe(Snapshot s,Point p,ulong allowed=0,bool escaping=false,float margin=0)
    {
        bool Crosses(Point pos,float buffer)
        {
            float clear=Clearance(pos,s.Pos,p);
            return clear<buffer && (pos.Flat(p)<=pos.Flat(s.Pos) || clear<pos.Flat(s.Pos)-.05f);
        }
        foreach(var u in s.Units)
        {
            if(!u.Hostile || u.Dead || u.Id==allowed || escaping && u.Attacker) continue;
            float buffer=Buffer(u)+margin;
            if(Crosses(u.Pos,buffer) ||
                s.ForecastPositions?.TryGetValue(u.Id,out var future)==true && Crosses(future,buffer)) return true;
        }
        return false;
    }
}

internal static class Footing
{
    // Sample both sides throughout the move, including turns and the run-out.
    // The live adapter supplies collision hits. Trials use independent mesh queries.
    public static IEnumerable<Point> Sweep(Point from,Point to,float radius)
    {
        float d=from.Flat(to);
        if(d<.001f) {yield return to;yield break;}
        float dx=(to.X-from.X)*radius/d,dy=(to.Y-from.Y)*radius/d;
        int steps=Math.Clamp((int)Math.Ceiling(d/1.4f),2,12);
        for(int i=1;i<=steps;i++)
        {
            var p=from.Toward(to,from.Distance(to)*i/steps);
            yield return p;
            yield return p with {X=p.X-dy,Y=p.Y+dx};
            yield return p with {X=p.X+dy,Y=p.Y-dx};
        }
        yield return to with {X=to.X+dx,Y=to.Y+dy};
    }

    internal static bool Water(float expected,float surface,bool hit,float measured)=>
        hit && float.IsFinite(surface) && Math.Abs(expected-surface)<=2.6f && Math.Abs(measured-surface)<=.65f;

    public static bool Supports(float expected,bool hit,float height)=>
        hit && float.IsFinite(expected) && float.IsFinite(height) && Math.Abs(height-expected)<=1.55f;
}

internal sealed record Dialog(Pane Pane=Pane.None,int Quest=0,int[]? Offers=null,int[]? TurnIns=null,
    ulong LootId=0,int Rewards=0,Choice[]? Choices=null,bool Greeting=false,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool DirectReward=false)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int[]? LootItems {get;init;}
    // Total slots, including slots whose item link was unavailable.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? LootSlots {get;init;}
}
internal sealed record LocalCourse(int Spell,int Skill,int Level,int Cost)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public TrainerMenu? Menu {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int Index {get;init;}
}
internal sealed record LocalNpc(ulong Id,int Entry,Point Pos,bool Reach,int Node,LocalCourse[] Lessons);
internal sealed record LocalFrame(int City,int Coins,int Reserve,int[] Nodes,int[] Skills,LocalNpc[] Npcs,ulong Menu=0)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public TrainerMenu? Trainer {get;init;}
}

internal sealed record Snapshot(
    long Seq, double Time, Point Pos, Stage Hunt, Stage Delivery,
    Actor[] Units, Dialog Ui, int Meat=0, int Feathers=0, int Slots=10, int Level=1,
    int Hp=100, int Mana=100, bool Combat=false, bool Moving=false, bool Casting=false,
    bool CanHeal=false, bool Dead=false, int Map=1, int Zone=215, bool RepeatingScene=false,
    Stage Rite=Stage.Unknown, int Belts=0,Stage Chief=Stage.Unknown,int Heads=0,
    Vital? Vitals=null,Objective[]? Objectives=null,MotionReport? Motion=null,
    Vision? View=null,float Facing=0,bool Blocked=false,Source[]? Sources=null,
    JournalEntry[]? Journal=null,int[]? Completed=null,Minimap? Radar=null,
    Supplies? Bag=null,ulong Target=0,Receipt? Last=null,CampFrame? Camp=null,
    QuestPart[]? Work=null,Resource[]? Resources=null,bool Returning=false,bool Guarding=false,int GroupMask=5,
    int? Form=null,SpellSignal[]? Signals=null,LocalFrame? Local=null,TravelState? Travel=null,bool Parking=false)
{
    // The worker and bridge must evaluate the same predicted patrol positions
    // for this specific observation, including jump and interaction eligibility.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<ulong,Point>? ForecastPositions {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public MedicalStock? Medicine {get;init;}
    internal bool WorkItem(int item)=>Work?.Any(w=>w.Item==item)==true;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public FishingState? Fishing {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public uint? Xp {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public uint? NextXp {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public FieldWindow Window {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool LinkRecovering {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? HealthPoints {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public CombatTotals? CombatTotals {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public long? LostSignals {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int,int>? ItemCounts {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool InventoryTracked {get;init;}
    internal int? ItemUnits(int item)=>item>0?ItemCounts?.GetValueOrDefault(item):null;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoAttacking {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ulong HitBy {get;init;}
    public double MobHitAt {get;init;}=-1;
    [JsonIgnore] public bool RecentEnemyHit=>Combat && HitBy!=0 && MobHitAt>=0 && Time-MobHitAt is >=0 and <=2;
    [JsonIgnore] public bool CarefulHunt=>Level>=SoloHuntStart && Work!=null && Journal!=null;
    public bool SafeTrailEscape(Point step,Point origin)
    {
        if(!RecentEnemyHit || Units.Any(u=>u.Attacker && !u.Dead) ||
            Vitals is not {Rooted:false,Stunned:false} || Casting || !Pilot.Inside(Map,origin) ||
            !Pilot.Inside(Map,step) || Pos.Distance(step) is not (>=1 and <=13.5f)) return false;
        return Pos.Flat(origin)-step.Flat(origin)>=.75f && !Passage.Unsafe(this,step,escaping:true);
    }
    public Point Ahead(Actor u)=>ForecastPositions?.GetValueOrDefault(u.Id,u.Pos)??u.Pos;
    public bool ItemReady(ItemTask task)=>Status(task.Quest)==Stage.Active && !CanTurnIn(task.Quest) &&
        Objectives?.Any(o=>o.Id==task.Quest && o.Current<o.Need)==true &&
        Work?.Any(w=>w.Quest==task.Quest && w.Item==task.Item && w.Current>=w.Need)==true;
    internal const int SoloHuntStart=5;
    internal static int ExperienceCeiling(int level)=>level>=SoloHuntStart?level+QuestLevelGap:level;
    public static int GrayLevel(int level)=>level<=5?0:level<=39?level-5-level/10:level<=59?level-1-level/5:level-9;
    public bool ExperienceTarget(Actor u,bool approach=false)=>ExperienceCandidate(u,approach) && Neighbors(u)==0;
    internal bool ExperienceCandidate(Actor u,bool approach=false)=>(u.Experience || CarefulHunt && Objective(u)) && u.Free && !u.Dead && !u.Elite && !u.Attacker &&
        u.Level>GrayLevel(Level) && u.Level<=ExperienceCeiling(Level) &&
        (approach && CarefulHunt ? u.Pos.Distance(Pos)<=OpeningRange+10 : u.Sight && u.Pos.Distance(Pos)<=OpeningRange) &&
        Work!=null && !Returning && !Guarding && !Combat && !Casting &&
        Travel is not ({Swimming:true} or {Active:true}) && Hp>=90 && Mana>=85;
    [JsonIgnore] public bool Calm=>!Combat && !Dead && !Blocked && !Units.Any(u=>!u.Dead &&
        (u.Attacker || u.Hostile && Math.Min(u.Pos.Flat(Pos),Ahead(u).Flat(Pos))<Math.Max(48,Passage.Buffer(u)+14)));
    [JsonIgnore] public bool CanStomp=>Vitals is {StompReady:true,Gcd:false,Stunned:false,Silenced:false} v &&
        v.Skills.Any(k=>k.Base==20549 && k.Ready) && !Moving && !Casting &&
        Units.Any(u=>u.Attacker && !u.Dead && !u.Stunned && u.Pos.Distance(Pos)<7) &&
        !Units.Any(u=>!u.Attacker && !u.Dead && u.Pos.Distance(Pos)<9);
    public bool SafeEscape(Point step,bool allowSideStep=true)
    {
        // Every candidate, including the last successful heading, starts at the
        // current feet. A missed command can move its endpoint out of reach.
        if(Pos.Distance(step) is not (>=1 and <=13.5f) || Vitals?.Rooted==true ||
            !Pilot.Inside(Map,step) || Passage.Unsafe(this,step,escaping:true)) return false;
        int count=0;
        bool melee=false,strict=true;
        foreach(var u in Units)
        {
            if(!u.Attacker || u.Dead) continue;
            count++;
            melee|=u.Melee;
            float before=u.Pos.Flat(Pos),after=u.Pos.Flat(step),clear=Passage.Clearance(u.Pos,Pos,step);
            if(clear>=before-.7f && after>before+.5f) continue;
            if(!allowSideStep) return false;
            // Pinned against terrain, gain ground on every melee attacker. A distant
            // pursuer may get closer only while remaining well outside melee reach.
            strict=false;
            if(u.Melee)
            {
                if(clear<Math.Min(1,before) || after<before+2) return false;
            }
            else if(clear<18) return false;
        }
        return count>0 && (strict || count>1 && melee);
    }

    // The decision and the live adapter use the same 3D reach. Aggro clearance
    // on the ground is a separate constraint and is never waived to get in range.
    // A guarded interaction can put the aggro buffer within half a yard of
    // maximum range. Stop first, then check the actual spell range on both ends.
    public bool GuardInRange(Actor mob)=>Vitals?.Skills.FirstOrDefault(k=>k.Base==5176)
        ?.InRange(Pos.Distance(mob.Pos))==true;
    [JsonIgnore] public float OpeningRange=>Work!=null &&
        Vitals?.Skills.FirstOrDefault(k=>k.Base==5176) is {Range:>0} spell
        ? spell.Reach(true) : 27.5f;

    [JsonIgnore] public bool MissingBuff=>Vitals is { } v && v.Skills.Any(k=>
        k.Ready && (k.Base==1126 && !v.Mark || k.Base==467 && !v.Thorns));
    [JsonIgnore] public bool SpareMeal=>Camp?.Kitchen is {Fed:false,Open:false,Food:>0,Count:>0} k &&
        Work!=null && !Work.Any(w=>w.Item==k.Food) && (k.Count>1 ||
            Calm && Slots>=2 && Work.Any(w=>w.Current<w.Need && w.Creatures.Length>0 && Status(w.Quest)==Stage.Active));
    public bool ClearExit(Actor enemy,Point[]? route)
    {
        if(route is not {Length:3} || Vitals?.Rooted==true) return false;
        var start=Pos;
        foreach(var end in route)
        {
            if(!float.IsFinite(end.X+end.Y+end.Z) || !Pilot.Inside(Map,end) ||
                start.Distance(end) is <5 or >13.5f || Math.Abs(end.Z-start.Z)>start.Flat(end)*.46f ||
                end.Flat(enemy.Pos)<start.Flat(enemy.Pos)+1 ||
                Passage.Clearance(enemy.Pos,start,end)<start.Flat(enemy.Pos)-.5f ||
                Units.Any(u=>u.Id!=enemy.Id && !u.Dead && u.Hostile &&
                    (!ExitClearance(enemy,u,u.Pos,start,end) || !ExitClearance(enemy,u,Ahead(u),start,end))))
                return false;
            start=end;
        }
        return Pos.Flat(start)>=22;
    }

    public bool ExitClearance(Actor target,Actor other,Point pos,Point start,Point end)
    {
        float gap=Passage.Clearance(pos,start,end);
        if(gap>=Passage.Buffer(other)+2) return true;
        return Joining(target,other) && CanPullGroup(target) && gap>=Math.Max(12,other.Aggro)+2 &&
            end.Flat(pos)>start.Flat(pos) && gap>=start.Flat(pos)-.5f;
    }

    // Re-evaluate a voluntary pull before execution. Defense is independent.
    internal bool Objective(Actor enemy)=>Work?.Any(w=>w.Current<w.Need && w.Creatures.Contains(enemy.Entry)
        && Status(w.Quest)==Stage.Active)==true;
    // WithinInteractRange also reports corpses over five yards away.
    // Use the position of the specific corpse before attempting auto-loot.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int[]? OpenStacks {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? BagUnits {get;init;}
    [JsonIgnore] internal ulong[]? DeferredLoot {get;init;}
    [JsonIgnore] public bool LocalLoot=>Units.Any(u=>u.Dead && u.OwnLoot && DeferredLoot?.Contains(u.Id)!=true && LootCapacity(u) &&
        (CanLoot(u) || Pos.Distance(u.Pos)<40 && !Passage.Unsafe(this,u.Pos)));
    internal bool LootCapacity(Actor body)=>Slots>0 || Slots==0 && Objective(body) &&
        (Camp?.Merge is {Fits:true} || FieldSafety.CheapestTrash(this)!=null ||
         OpenStacks!=null && Work!.Any(w=>w.Current<w.Need && w.Creatures.Contains(body.Entry) && OpenStacks.Contains(w.Item)));
    internal bool CanLoot(Actor body)=>body is {Dead:true,OwnLoot:true,Reach:true} &&
        body.Pos.Distance(Pos)<=3.75f && LootCapacity(body);
    // Quest credit changes utility only. The same nearby patrol must cost
    // the same HP and mana before and after progress changes in the journal.
    private bool Joining(Actor enemy,Actor u)=>!u.Dead && u.Id!=enemy.Id &&
        (Assistance.Risk(this,enemy,u,23) || u.Hostile &&
            Math.Min(u.Pos.Flat(Pos),Ahead(u).Flat(Pos))<
                (u.Beast && enemy.Beast && !u.Elite && u.Level<=Level+2?Math.Max(12,u.Aggro)+3:
                SeparatePatrol(enemy,u)?Passage.Buffer(u):Passage.Buffer(u)+12));
    // Known, non-linked factions outside assistance range are not a pack.
    // Keep the entire personal aggro buffer, including a projected patrol.
    private bool SeparatePatrol(Actor mob,Actor other)=>Hp>=90 && Mana>=85 &&
        !mob.Elite && !other.Elite && mob.Level<=Level+QuestLevelGap && other.Level<=Level+QuestLevelGap &&
        // The extra 12-yard separation matters for actual social assistance.
        // Unrelated actors can stand together outside the shooter's buffer.
        (Assistance.Radius(mob,other) switch
        {
            0=>true,
            10=>Math.Min(mob.Pos.Flat(other.Pos),Ahead(mob).Flat(Ahead(other)))>12,
            _=>false
        }) && !Assistance.Risk(this,mob,other,23);
    public int Neighbors(Actor enemy)=>Units.Count(u=>Joining(enemy,u));
    internal IEnumerable<Actor> Helpers(Actor enemy)=>Units.Where(u=>Joining(enemy,u));
    public bool CanPullGroup(Actor enemy)
    {
        int adds=Neighbors(enemy);
        if(adds==0) return true;
        if(CarefulHunt) return false;
        if(adds!=1 || !Objective(enemy) || Level<2 || enemy.Level>Level+1 || Hp<90 || Mana<85 ||
            Vitals is not {MaxHealth:>0,Mark:true} v) return false;
        var helper=Units.First(u=>Joining(enemy,u));
        int heal=v.Skills.FirstOrDefault(k=>k.Base==5185)?.Cost??0;
        int hit=v.Skills.FirstOrDefault(k=>k.Base==5176)?.Cost??0;
        return !helper.Elite && !helper.Attacker && helper.Health>0 && helper.Level<=Level+1 &&
            helper.Health+enemy.Health<=v.MaxHealth*2 && heal>0 && hit>0 && v.Mana>=2*heal+8*hit;
    }
    internal const int QuestLevelGap=2;
    public bool TooStrong(Actor mob,bool blockedSource=false)=>mob.Elite ||
        mob.Level>Level+(blockedSource && !CarefulHunt?3:Work==null?1:QuestLevelGap) ||
        Work!=null && mob.Level>Level && Vitals is {MaxHealth:>0} v && mob.Health>v.MaxHealth*1.10;
    public bool CanEngage(Actor mob,bool blockedSource=false,bool resourceGuard=false,Point? road=null)=>
        ReadyToPull(mob,blockedSource,false,resourceGuard,road);
    // A neutral target can be given casting room without entering combat.
    // The final cast must still pass CanEngage at the observed position.
    public bool CanPosition(Actor mob,Point? road=null)=>ReadyToPull(mob,false,true,road:road);
    private bool ReadyToPull(Actor mob,bool blockedSource,bool positioning,bool resourceGuard=false,Point? road=null)
    {
        if(!mob.Free || mob.Dead || mob.Level<=0 || TooStrong(mob,blockedSource)) return false;
        if(Work==null || Journal==null) return false;
        if(CarefulHunt && Neighbors(mob)!=0) return false;
        if(Hp<85 || Mana<75 || Slots<=1 && (road is not Point end || !Passage.BlocksRoad(this,mob,end)) ||
            mob.Health<=0 || Vitals is not
            {Stunned:false,Silenced:false,Rooted:false,MaxHealth:>0,Max:>0} v) return false;
        int heal=v.Skills.FirstOrDefault(k=>k.Base==5185)?.Cost??0;
        int attack=v.Skills.FirstOrDefault(k=>k.Base==5176)?.Cost??0;
        if(attack==0 || v.Mana<attack*3+heal) return false;
        if(mob.Level>Level && (Hp<95 || Mana<90 || heal==0 || !v.Mark && v.Skills.Any(k=>k.Base==1126) ||
            v.Mana<attack*6+heal*2)) return false;
        // A voluntary uphill pull needs enough room for the first cast and
        // an actual control cooldown in reserve. Never apply this to defense.
        if((!blockedSource || CarefulHunt) && mob.Level>Level+1)
        {
            var opener=v.Skills.First(k=>k.Base==5176);
            // A passive creature does not charge during the wind-up of
            // the first hit. Keep room for reaction and reject melee pulls.
            double lead=7+8*((mob.Hostile?opener.CastMs/1000.0:0)+.35);
            bool control=v.Skills.Any(k=>k.Ready && k.CooldownMs is null or <=0 &&
                (k.Base==20549 && v.StompReady || k.Base==339 && k.Cost+attack*6+heal*2<=v.Mana));
            var setupDistance=positioning && !mob.Hostile && !mob.Attacker?12:0;
            if(!control || Math.Min(mob.Pos.Flat(Pos),Ahead(mob).Flat(Pos))+setupDistance<lead) return false;
        }
        // A nearby sentry may help, but proximity isn't evidence of aggro.
        // Keep linked packs, dangerous helpers and the shooter's own space
        // protected even for a single ranged shot at a resource guard.
        if(resourceGuard)
            return blockedSource && CarefulHunt && !Combat && !mob.Attacker && heal>0 &&
                !Units.Any(u=>u.Id!=mob.Id && !u.Dead && (u.Attacker ||
                    u.Hostile && Math.Min(u.Pos.Flat(Pos),Ahead(u).Flat(Pos))<Passage.Buffer(u) ||
                    Assistance.Radius(mob,u)==float.PositiveInfinity ||
                    (u.Elite || u.Level>Level+QuestLevelGap) && Assistance.Risk(this,mob,u,23)));
        bool close=mob.Pos.Flat(Pos)<=OpeningRange+3;
        bool Crowded(Actor u,Point p)=>p.Flat(Pos)<(mob.Beast && u.Beast && !u.Elite && u.Level<=Level+2
                ? Math.Max(12,u.Aggro)+3 : Passage.Buffer(u)+(close && !positioning && !SeparatePatrol(mob,u)?5:0)) ||
            close && Assistance.Radius(mob,u)==null && Passage.Clearance(p,Pos,mob.Pos)<15;
        bool pair=Objective(mob) && Neighbors(mob)==1 && CanPullGroup(mob);
        return !Units.Any(u=>u.Id!=mob.Id && !u.Dead && (pair && Joining(mob,u)
            ? Math.Min(u.Pos.Flat(Pos),Ahead(u).Flat(Pos))<Math.Max(12,u.Aggro)+2
            : Assistance.Risk(this,mob,u,14) || u.Hostile && (Crowded(u,u.Pos) ||
                ForecastPositions?.TryGetValue(u.Id,out var next)==true && Crowded(u,next))));
    }
    public bool Wants(int quest,int entry,bool resource=false)=>Status(quest)==Stage.Active &&
        Work?.Any(t=>t.Quest==quest && t.Current<t.Need &&
            (resource ? t.Objects : t.Creatures).Contains(entry))==true;
    public Stage Status(int quest)
    {
        if(Journal?.FirstOrDefault(x=>x.Id==quest) is { } live) return live.Phase;
        if(Completed?.Contains(quest)==true) return Stage.Rewarded;
        if(Journal!=null && Completed!=null && quest>0) return Stage.Absent;
        return quest switch {747=>Hunt,752=>Delivery,757=>Rite,3376=>Chief,
            _=>Journal!=null && quest>0 ? Stage.Absent : Stage.Unknown};
    }
    public bool CanAccept(int quest)=>quest>0 && Status(quest)==Stage.Absent && Journal?.Length is null or <25;
    public bool CanTurnIn(int quest)=>Status(quest)==Stage.Ready ||
        Ui is {Pane:Pane.Reward,DirectReward:true} && Ui.Quest==quest && quest>0 && Status(quest)==Stage.Absent ||
        Status(quest)==Stage.Active &&
        (Journal?.Any(j=>j.Id==quest && j.Delivery)==true || Journal==null && quest==752);
}

internal static class WearRules
{
    internal static bool Matches(int hero,int race,int level,int required,int classes,int races)=>
        hero is >0 and <=11 && race is >0 and <=11 && required>=0 && required<=level &&
        (classes & (1<<(hero-1)))!=0 && (races & (1<<(race-1)))!=0;

    internal static int WeaponSkill(int subclass)=>subclass switch
    {
        4=>54,5=>160,6=>229,10=>136,13=>473,15=>173,_=>0
    };
}

internal readonly record struct PairBudget(int CastMs,int HitCost,int RootMs,int RootCost,
    int HealCost,int HotCost,bool Hot,bool Thorns)
{
    public int HealRank {get;init;}
    public int HealMs {get;init;}
    public int MobileRank {get;init;}
    internal static PairBudget Read(Snapshot s,Ability hit,Ability? root)
    {
        var v=s.Vitals!;
        var book=new CombatBook(s);
        var heal=book.Ready(5185);
        var mobile=v.Hot?null:book.Ready(774);
        return new(hit.CastMs,hit.Cost,root?.CastMs??0,root?.Cost??0,heal?.Cost??0,
            CombatBook.Learned(v,774)?.Cost??0,v.Hot,v.Thorns)
            {HealRank=heal?.Rank??0,HealMs=heal?.CastMs??0,MobileRank=mobile?.Rank??0};
    }
}

// A short lease on one checked composition. A motivation (quest, loot,
// road...) is validated separately and can never increase the risk limit.
internal sealed record EncounterPlan(int Map,double At,Point Start,ulong Focus,ulong Other,
    int FocusEntry,int OtherEntry,int FocusHealth,int OtherHealth,int FocusLevel,int OtherLevel,
    int Hp,int Mana,int RootRank,double FirstKill,int MinHp,int ManaLeft,int FailedControlHp,
    int WrathRank,int Reserve,Point Separation,PairBudget Budget,float FocusGap,float OtherGap)
{
    public int FailureMana {get;init;}
    public bool BankMobile {get;init;}
    internal static float Gap(Snapshot s,Actor u)=>Math.Min(u.Pos.Flat(s.Pos),s.Ahead(u).Flat(s.Pos));

    internal static bool Candidate(Snapshot s,Actor u)=>u is
        {Id:>0,Level:>0,Free:true,Dead:false,Elite:false,Sight:true,Attacker:false,Health:>0,
         KnownMelee:true,Ranged:false} &&
        u.Level<=s.Level+1 && u.Pos.Distance(s.Pos)<=s.OpeningRange &&
        Gap(s,u)>=Math.Max(15,u.Aggro+2);

    internal static bool Controllable(Snapshot s,Actor other,Ability root)=>s.Travel?.Outdoors==true &&
        other is {KnownMelee:true,RootImmune:false,Ranged:false,Dotted:false,Rooted:false,Stunned:false,Sight:true} &&
        root.Base==339 && root.Rank>0 && root.InRange(s.Pos.Distance(other.Pos)) &&
        s.Vitals is {} v && DecisionV2.Unavailable(root,v,s)==null;

    internal bool Allows(Snapshot s,Actor mob,ActionPlan a)
    {
        if(!s.CarefulHunt || s.Map!=Map || s.Time-At is not (>=0 and <=.8) ||
            s.Pos.Distance(Start)>.75 || s.Slots<2 || s.Moving || s.Blocked || s.Casting ||
            s.Combat || s.Dead || s.Parking || s.Guarding || s.Returning || s.LinkRecovering ||
            s.Travel is {Active:true} or {Swimming:true} || s.Hp<Hp || s.Mana<85 ||
            s.Vitals is not {Rooted:false} v || v.Mana<Mana || v.Mana<Reserve ||
            MinHp<Forecast.SafetyReserve || FailedControlHp<Forecast.SafetyReserve || ManaLeft<Reserve ||
            Reserve<0 || FailureMana<Reserve || FailureMana>Mana || ManaLeft>Mana ||
            BankMobile && (Budget.MobileRank<=0 || Budget.Hot || Budget.HotCost<=0 ||
                Reserve<2L*Budget.HealCost+Budget.HotCost) ||
            s.Units.Any(u=>u.Attacker && !u.Dead) || s.Ui.Pane!=Pane.None ||
            a is not {Op:Op.Cast,Forecast:{Exit:{Length:3} path,Neighbors:1} f} ||
            path[0]!=Separation || !f.Fits(s,mob) || a.Spell!=WrathRank || a.Id!=Focus ||
            mob.Id!=Focus || mob.Entry!=FocusEntry || mob.Health>FocusHealth || mob.Level!=FocusLevel ||
            !Candidate(s,mob) || Gap(s,mob)<FocusGap ||
            v.Skills.FirstOrDefault(k=>k.Base==5176 && k.Rank==WrathRank) is not {} hit ||
            DecisionV2.Unavailable(hit,v,s)!=null || !hit.InRange(s.Pos.Distance(mob.Pos),true)) return false;
        var book=new CombatBook(s);
        if(book.Ready(5176)!=hit || book.Ready(5185) is not {Cost:>0}) return false;
        var root=RootRank==0?null:book.Ready(339);
        var other=s.Helpers(mob).FirstOrDefault();
        return other!=null && other.Id==Other && other.Entry==OtherEntry && other.Health<=OtherHealth &&
            other.Level==OtherLevel && Candidate(s,other) && Gap(s,other)>=OtherGap &&
            PairBudget.Read(s,hit,root)==Budget &&
            !s.Helpers(other).Any(u=>u.Id!=Focus) &&
            (RootRank==0 || root!=null && root.Rank==RootRank && Controllable(s,other,root));
    }
}

internal enum PullAdmission
{
    Missing, Defend, Threat, Unavailable, Purpose, Mana, Damage, Supplies, Exit, Approach, Open
}

internal sealed record Forecast(double Seconds,int DamagePct,int Mana,int Reserve,double Risk,int Neighbors,
    int Similar,int Health,Point[]? Exit=null)
{
    public const int SafetyReserve=35;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public EncounterPlan? Plan {get;init;}
    public bool Excessive(int hp)=>DamagePct>hp-SafetyReserve || !double.IsFinite(Risk) || Risk>=.6;
    // Used both when considering a fight (before route search) and at the
    // dispatch boundary. No goal can turn a solo estimate into a pair plan.
    internal PullAdmission? Refusal(Snapshot s)
    {
        if(s.Vitals is not {} v || DamagePct<0 || Mana<0 || Reserve<0 || Risk<0 || !double.IsFinite(Seconds))
            return PullAdmission.Missing;
        long total=(long)Mana+Reserve;
        if(v.Mana<total) return PullAdmission.Mana;
        if(Excessive(s.Hp)) return PullAdmission.Damage;
        if(Neighbors!=(Plan==null?0:1)) return PullAdmission.Threat;
        if(s.Bag is {Water:0} && total>v.Mana*.8) return PullAdmission.Supplies;
        return null;
    }
    internal PullAdmission Validate(Snapshot s,Actor u)
    {
        if(Refusal(s) is {} why) return why;
        if(u.Health>Health || s.Neighbors(u)!=Neighbors) return PullAdmission.Threat;
        if(s.MissingBuff || s.Bag is {Eating:true} or {Drinking:true}) return PullAdmission.Unavailable;
        return s.ClearExit(u,Exit)?PullAdmission.Open:PullAdmission.Exit;
    }
    public bool Fits(Snapshot s,Actor u)=>Validate(s,u)==PullAdmission.Open;
}
internal sealed partial record ActionPlan(Op Op, string Reason, int Quest=0, ulong Id=0, Point? Point=null,
    int Spell=0,int Reward=0,int Item=0,Junk? Sale=null,Lesson? Training=null,Recipe? Book=null,WaterPack? Pack=null,BagState? Pouch=null,Point? JumpExit=null,Forecast? Forecast=null,int Node=0,LocalCourse? Course=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ulong GuardedSource {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ulong LootGuard {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? Episode {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ActionIdentity? Identity {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LifeProof[]? LifeEvents {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ObjectiveProgress? Progress {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public TaskChange[]? TaskEvents {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ulong[]? DeferredBodies {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExperiencePull {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool HuntApproach {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlanningRoute {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool DeferredOffer {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Point? RoadEnd {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool TelemetryDefense {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public float? WaterLevel {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Point? TrailOrigin {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public WaterMove? Merge {get;init;}
}
// Dispatch and world effects are separate. A receipt reports only what the adapter did.
internal sealed record ActionIdentity(int Primary,long Revision,long Episode,int? Life,int? GuardLife=null);
// Node and Life are local to the run carried by the enclosing decision.
internal sealed record TaskChange(long Node,long Parent,int Quest,long Revision,int Map,int Zone,
    string Kind,string Expected,string Requires,int Priority,double Deadline,int StartsLeft,double SecondsLeft,
    string State,string Reason,string Wake,int? Life=null,double? RetryAt=null);
internal sealed record LifeProof(string Target,int Life,long Episode,string State,string? Attempt,bool Contact,bool Dead,bool Right);
internal sealed record ObjectiveProgress(int Primary,string Step,long Revision,string Quality,string Reason,
    double Age,double Search,double Travel,double Diversion,double Defense,double Service,double Recovery,double Gap,
    double Away,double WorkTime,int Starts,int RemainingStarts,double RemainingSeconds,int Credits,long Xp,
    int Sites,int EmptyVisits,int ExaminedKills,int Drops,double? EmptyRate,double? DropRate,
    double? ConfirmedAt,string Wake,double? RetryAt=null,int WaterGained=0,int SkillsGained=0,
    int CookingGained=0,int Advances=0)
{
    [JsonIgnore] internal double Total=>Search+Travel+Diversion+Defense+Service+Recovery+Gap+Away+WorkTime;
}
internal sealed record Receipt(long Seq,ActionPlan Command,string Effect,double At,double? AgeMs=null)
{
    [JsonIgnore] public bool Issued=>Command.Op switch
    {
        Op.Halt=>Effect=="halt",Op.CancelCast=>Effect=="cancel",
        Op.HarvestTrade=>Effect=="harvest",
        Op.UseQuestItem=>Effect=="quest-item",
        Op.Fish=>Effect=="fish",Op.Reel=>Effect=="reel",
        Op.Interact=>Effect is "provider" or "interact",
        Op.SelectOffer=>Effect=="offer",Op.SelectTurnIn=>Effect=="turn-in",
        Op.Accept=>Effect=="accept",Op.Continue=>Effect=="continue",Op.Claim=>Effect=="claim",
        Op.Gather=>Effect=="gather",Op.TakeLoot=>Effect=="loot",Op.Close=>Effect=="close",Op.Cast=>Effect=="cast",
        Op.Stomp=>Effect=="stomp",Op.Heal=>Effect is "heal" or "buff",Op.Melee=>Effect=="melee",Op.Focus=>Effect=="focus",
        Op.Potion or Op.Bandage or Op.MakeBandage or Op.OpenAid or Op.CloseAid or
        Op.MergeWater or Op.MakeRoom or Op.LeaveLoot or Op.Drink or Op.Eat or Op.Hearth or Op.Equip or Op.VisitVendor or Op.VisitTrainer or Op.ChooseService
            or Op.OpenKitchen or Op.Cook or Op.CloseKitchen or Op.EatBuff or Op.LightCampfire
            or Op.BuyBag or Op.EquipBag or Op.StockWater or Op.StockReagent or Op.Sell or Op.Learn or Op.LeaveService or Op.VisitInn or Op.ConfirmHome or Op.BuyRecipe or Op.StudyRecipe or Op.InspectBook or
        Op.DiscoverFlight or Op.VisitMaster or Op.StudySkill or Op.LeaveMaster or Op.Mount or Op.TravelForm or Op.Dismount or Op.OpenFlight or Op.TakeFlight or Op.CloseFlight=>Effect==Command.Op.ToString(),
        Op.Walk or Op.Escape or Op.Kite or Op.CloseRange=>Effect is "walk" or "following" or "retry" or "arrived" or "jump-approach" or "jump-pending" or "jump" or "jump-airborne" or "jump-landed",
        _=>false
    };
}
internal sealed record MedicalStock(int Potion=0,int Potions=0,int Bandage=0,int Bandages=0,int Cloth=0,int Material=0,
    int Recipe=0,bool CanTrain=false,int Owned=0,int Skill=0,bool Applying=false,
    bool PotionReady=false,bool RecentlyTreated=false,bool Open=false,int Required=0,int Row=0)
{
    internal static readonly int[] PotionsByGrade=[33447,22829,13446,3928,1710,929,858,118];
    internal static readonly (int Light,int Heavy,int Cloth)[] Grades=[
        (34721,34722,33470),(21990,21991,21877),(14529,14530,14047),(8544,8545,4338),
        (6450,6451,4306),(3530,3531,2592),(1251,2581,2589)];
    internal static int ClothFor(int item)=>Grades.FirstOrDefault(t=>t.Light==item || t.Heavy==item).Cloth;
    internal static bool Keep(int item)=>ClothFor(item)>0 || PotionsByGrade.Contains(item) || Grades.Any(t=>t.Cloth==item);
}
internal sealed record QuestDelay(int Quest,string Reason,double RetryIn)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int UntilLevel {get;init;}
}
internal sealed record RecoveryDecision(long Seq,int Quest,string Option,string Reason,double Idle,int Attempts,
    int Remaining,int Ready,int Visible,float? Distance,string? LastEffect,int ContextQuest=0);
internal sealed record QuestDecision(int Quest,Stage Phase,int Remaining,string Reason,QuestDelay[] Deferred,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] RecoveryDecision? Recovery=null);
internal sealed record CaptureStatus(int Attempt,string State,string? Error);
// Compiled into each side of the pipe. Never infer a remote identity on deserialization.
internal sealed record FieldBuild(string Schema,Guid Module,int Pid)
{
    internal static readonly FieldBuild Here=new("Circle01",typeof(FieldBuild).Module.ModuleVersionId,Environment.ProcessId);
}
internal sealed record Answer(long Seq,ActionPlan Action,double ComputeMs,Vision? View=null,long Plans=0,
    QuestDecision? Agenda=null,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] FieldAdvice? Advice=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] CaptureStatus? Capture=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] FieldBuild? PlayerBuild=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Run=null);
internal sealed record FieldAdvice(int PaceSamples,int Tactics,int Encounters,string Choice,int Changes,int[] Withdrawn,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] NeuralTrace? Neural=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] StrategyTrace? OpenAI=null);
internal sealed record StrategyTrace(string State="ready",int Requests=0,int Answers=0,int Accepted=0,int Changes=0,
    int RelatedProgress=0,int Tokens=0,long Seq=0,string Domain="",string Local="",string Pick="",int Quest=0,
    double Confidence=0,int LatencyMs=0,int AgreedProgress=0,int Unconfirmed=0,int Followed=0,
    int WindowSeconds=0,int Interval=0,int NextQuest=0,string Outcome="",
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] StrategyLesson? Lesson=null,
    string StaleReason="",int Invalidated=0,int Dispatched=0,long KnownInputNanoUsd=0,int PricedReplies=0);
internal sealed record StrategyLesson(long Seq,string Domain,string Action,bool Changed,double[] X);
internal sealed record FieldScores(string Tag,int QuestChoices=0,int QuestChanges=0,int TargetChoices=0,
    int TargetChanges=0,int Constrained=0,long Seq=0,string Domain="",int Options=0,int Eligible=0,
    string Rule="",string Selected="");
internal sealed record NeuralTrace(string Tag,int Evaluations,int Comparisons,int Legacy,int Differences,int Changes,
    long Seq,string Domain,string Rule,string Selected,double Baseline,double Best,bool Enabled,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] FieldScores? Field=null,
    int ShadowComparisons=0,int ActiveComparisons=0,string Gate="");
