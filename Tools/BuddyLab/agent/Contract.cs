using System.Text.Json.Serialization;

[JsonConverter(typeof(JsonStringEnumConverter<Stage>))]
internal enum Stage { Unknown, Absent, Active, Ready, Rewarded, Failed }
[JsonConverter(typeof(JsonStringEnumConverter<Pane>))]
internal enum Pane { None, Gossip, Offer, Progress, Reward, Loot, Other, Merchant, Trainer }
[JsonConverter(typeof(JsonStringEnumConverter<Op>))]
internal enum Op
{
    Wait, Stop, Walk, Halt, Interact, SelectOffer, SelectTurnIn, Accept, Continue, Claim,
    Close, Cast, Melee, Heal, TakeLoot, Done, CancelCast, Focus, Equip, Drink, Eat, Hearth,
    VisitVendor, VisitTrainer, ChooseService, Sell, Learn, LeaveService, Gather, VisitInn, ConfirmHome, BuyRecipe, StudyRecipe, InspectBook, Stomp, Escape, StockWater, OpenKitchen, Cook, CloseKitchen, EatBuff, BuyBag, EquipBag, Kite,
    DiscoverFlight, VisitMaster, StudySkill, LeaveMaster
}

internal sealed record Ability(int Base,int Rank,int Cost,int CastMs,float Range,bool Ready=true,
    string? RankLabel=null,int? RequiredForm=null,int? CooldownMs=null,double? CooldownAt=null)
{
    // Leave a small margin when starting a fight. In defense use the actual range.
    public float Reach(bool opening)=>Math.Max(0,Range-(opening?.5f:0));
    public bool InRange(double distance,bool opening=false)=>double.IsFinite(distance) &&
        distance>=0 && Range>0 && distance<=Reach(opening);
}
internal sealed record Choice(int Index,int Item,int Score,bool Usable);
internal sealed record Vision(long Frames,double Fps,double AgeMs,double Motion,double Left,double Center,
    double Right,int NameBands,int Markers,bool Repeated,Pin[]? Pins=null);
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
    int MerchantSlot=0,int Price=0)
{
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
internal sealed record Lesson(int Index,int Token,string Name,int Price,int Trade=0);
internal sealed record Recipe(int Vendor,Point Position,int Item,int Spell,int Skill,int Required,int Rank,
    int Price,int Slot,bool Owned,bool Known,bool Checked=false);
internal sealed record Dish(int Index,int Item,int Available,int Owned,bool Bonus,bool Trains,int[] Materials);
internal sealed record KitchenState(bool Open,bool Owned,bool Fed,int Skill,int Food,int Count,Point[] Fires,Dish[] Dishes);
internal sealed record CampFrame(Shop[] Shops,Junk[] Junk,int Coins,Lesson[] Lessons,bool Loaded=false,int[]? Skills=null,Recipe[]? Recipes=null,int[]? Ingredients=null,WaterPack[]? Water=null,KitchenState? Kitchen=null,int ClassReviewed=0,BagState? Pouch=null);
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
    Point[] Obstacles,int Tries);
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
    int Health=0,bool Elite=false,bool Stunned=false);
internal static class Pilot
{
    private sealed record Start(int Map,int Zone,float Radius,Point Center,string[] Homes,string[] Zones,int LastDefaultLevel);
    private sealed record Settings(string[] Profiles,string Catalog,float HubRadius,Start[] Starts);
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
    public static bool Supported(int map,int zone)=>zones.Value.Contains((map,zone));
    public static bool Catalog(int map,int zone,int quest)=>settings.Starts.Any(a=>a.Map==map && a.Zone==zone) ||
        quests.Value.Contains((map,zone,quest));
    public static bool Inside(int map,Point p,float margin=0)
    {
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
internal static class JumpWindow
{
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
    public static float Buffer(Actor u)=>Math.Clamp(u.Aggro+8,23,38);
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
    public static bool Unsafe(Snapshot s,Point p,ulong allowed=0,bool escaping=false)
    {
        bool Crosses(Point pos,float buffer)
        {
            float clear=Clearance(pos,s.Pos,p);
            return clear<buffer && (pos.Flat(p)<=pos.Flat(s.Pos) || clear<pos.Flat(s.Pos)-.05f);
        }
        foreach(var u in s.Units)
        {
            if(!u.Hostile || u.Dead || u.Id==allowed || escaping && u.Attacker) continue;
            if(Crosses(u.Pos,Buffer(u)) ||
                s.ForecastPositions?.TryGetValue(u.Id,out var future)==true && Crosses(future,Buffer(u))) return true;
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

    public static bool Supports(float expected,bool hit,float height)=>
        hit && float.IsFinite(expected) && float.IsFinite(height) && Math.Abs(height-expected)<=1.55f;
}

internal sealed record Dialog(Pane Pane=Pane.None,int Quest=0,int[]? Offers=null,int[]? TurnIns=null,
    ulong LootId=0,int Rewards=0,Choice[]? Choices=null,bool Greeting=false);
internal sealed record LocalCourse(int Spell,int Skill,int Level,int Cost);
internal sealed record LocalNpc(ulong Id,int Entry,Point Pos,bool Reach,int Node,LocalCourse[] Lessons);
internal sealed record LocalFrame(int City,int Coins,int Reserve,int[] Nodes,int[] Skills,LocalNpc[] Npcs,ulong Menu=0);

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
    int? Form=null,SpellSignal[]? Signals=null,LocalFrame? Local=null)
{
    [JsonIgnore] public IReadOnlyDictionary<ulong,Point>? ForecastPositions {get;init;}
    public Point Ahead(Actor u)=>ForecastPositions?.GetValueOrDefault(u.Id,u.Pos)??u.Pos;
    [JsonIgnore] public bool Calm=>!Combat && !Dead && !Blocked && !Units.Any(u=>!u.Dead &&
        (u.Attacker || u.Hostile && Math.Min(u.Pos.Flat(Pos),Ahead(u).Flat(Pos))<Math.Max(48,Passage.Buffer(u)+14)));
    [JsonIgnore] public bool CanStomp=>Vitals is {StompReady:true,Gcd:false,Stunned:false,Silenced:false} v &&
        v.Skills.Any(k=>k.Base==20549 && k.Ready) && !Moving && !Casting &&
        Units.Any(u=>u.Attacker && !u.Dead && !u.Stunned && u.Pos.Distance(Pos)<7) &&
        !Units.Any(u=>!u.Attacker && !u.Dead && u.Pos.Distance(Pos)<9);
    public bool SafeEscape(Point step,bool allowSideStep=true)
    {
        if(Vitals?.Rooted==true || !Pilot.Inside(Map,step) || Passage.Unsafe(this,step,escaping:true)) return false;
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
    [JsonIgnore] public float OpeningRange=>Work!=null &&
        Vitals?.Skills.FirstOrDefault(k=>k.Base==5176) is {Range:>0} spell
        ? spell.Reach(true) : 27.5f;

    [JsonIgnore] public bool MissingBuff=>Vitals is { } v && v.Skills.Any(k=>
        k.Ready && (k.Base==1126 && !v.Mark || k.Base==467 && !v.Thorns));
    [JsonIgnore] public bool SpareMeal=>Camp?.Kitchen is {Fed:false,Open:false,Food:>0,Count:>1} k &&
        Work!=null && !Work.Any(w=>w.Item==k.Food);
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
                    Math.Min(Passage.Clearance(u.Pos,start,end),Passage.Clearance(Ahead(u),start,end))<Passage.Buffer(u)+2))
                return false;
            start=end;
        }
        return Pos.Flat(start)>=22;
    }

    // Re-evaluate a voluntary pull before execution. Defense is independent.
    public int Neighbors(Actor enemy)=>Units.Count(u=>!u.Dead && u.Id!=enemy.Id && (u.Hostile || u.Attacker) &&
        (u.Pos.Flat(Pos)<Passage.Buffer(u)+12 || u.Pos.Flat(enemy.Pos)<23));
    public bool CanEngage(Actor mob)
    {
        if(!mob.Free || mob.Dead || mob.Elite || mob.Level<=0 || mob.Level>Level+1) return false;
        if(Work==null) return true;
        if(Hp<85 || Mana<75 || Slots<=1 || mob.Health<=0 || Vitals is not
            {Stunned:false,Silenced:false,Rooted:false,MaxHealth:>0,Max:>0} v) return false;
        int heal=v.Skills.FirstOrDefault(k=>k.Base==5185)?.Cost??0;
        int attack=v.Skills.FirstOrDefault(k=>k.Base==5176)?.Cost??0;
        if(attack==0 || v.Mana<attack*3+heal) return false;
        if(mob.Level>Level && (Hp<95 || Mana<90 || heal==0 || !v.Mark ||
            mob.Health<=0 || mob.Health>v.MaxHealth*1.10 || v.Mana<attack*6+heal*2)) return false;
        bool close=mob.Pos.Flat(Pos)<=OpeningRange+3;
        bool Crowded(Actor u,Point p)=>p.Flat(Pos)<Passage.Buffer(u)+(close?5:0) || p.Flat(mob.Pos)<14 ||
            close && Passage.Clearance(p,Pos,mob.Pos)<15;
        return !Units.Any(u=>u.Id!=mob.Id && u.Hostile && !u.Dead &&
            (Crowded(u,u.Pos) || ForecastPositions?.TryGetValue(u.Id,out var next)==true && Crowded(u,next)));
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
    public bool CanTurnIn(int quest)=>Status(quest)==Stage.Ready || Status(quest)==Stage.Active &&
        (Journal?.Any(j=>j.Id==quest && j.Delivery)==true || Journal==null && quest==752);
}

internal sealed record Forecast(double Seconds,int DamagePct,int Mana,int Reserve,double Risk,int Neighbors,
    int Similar,int Health,Point[]? Exit=null)
{
    public bool Fits(Snapshot s,Actor u)=>s.Vitals is { } v && v.Mana>=Mana+Reserve && s.Hp-DamagePct>=35 &&
        u.Health<=Health && s.Neighbors(u)<=Neighbors && !s.MissingBuff && !s.SpareMeal && s.ClearExit(u,Exit);
}
internal sealed record ActionPlan(Op Op, string Reason, int Quest=0, ulong Id=0, Point? Point=null,
    int Spell=0,int Reward=0,int Item=0,Junk? Sale=null,Lesson? Training=null,Recipe? Book=null,WaterPack? Pack=null,BagState? Pouch=null,Point? JumpExit=null,Forecast? Forecast=null,int Node=0,LocalCourse? Course=null);
// Dispatch and world effects are separate. A receipt reports only what the adapter did.
internal sealed record Receipt(long Seq,ActionPlan Command,string Effect,double At,double? AgeMs=null)
{
    [JsonIgnore] public bool Issued=>Command.Op switch
    {
        Op.Halt=>Effect=="halt",Op.CancelCast=>Effect=="cancel",
        Op.Interact=>Effect is "provider" or "interact",
        Op.SelectOffer=>Effect=="offer",Op.SelectTurnIn=>Effect=="turn-in",
        Op.Accept=>Effect=="accept",Op.Continue=>Effect=="continue",Op.Claim=>Effect=="claim",
        Op.Gather=>Effect=="gather",Op.TakeLoot=>Effect=="loot",Op.Close=>Effect=="close",Op.Cast=>Effect=="cast",
        Op.Stomp=>Effect=="stomp",Op.Heal=>Effect is "heal" or "buff",Op.Melee=>Effect=="melee",Op.Focus=>Effect=="focus",
        Op.Drink or Op.Eat or Op.Hearth or Op.Equip or Op.VisitVendor or Op.VisitTrainer or Op.ChooseService
            or Op.OpenKitchen or Op.Cook or Op.CloseKitchen or Op.EatBuff
            or Op.BuyBag or Op.EquipBag or Op.StockWater or Op.Sell or Op.Learn or Op.LeaveService or Op.VisitInn or Op.ConfirmHome or Op.BuyRecipe or Op.StudyRecipe or Op.InspectBook or
        Op.DiscoverFlight or Op.VisitMaster or Op.StudySkill or Op.LeaveMaster=>Effect==Command.Op.ToString(),
        Op.Walk or Op.Escape or Op.Kite=>Effect is "walk" or "following" or "retry" or "arrived" or "jump-approach" or "jump-pending" or "jump" or "jump-airborne" or "jump-landed",
        _=>false
    };
}
internal sealed record QuestDelay(int Quest,string Reason,double RetryIn);
internal sealed record QuestDecision(int Quest,Stage Phase,int Remaining,string Reason,QuestDelay[] Deferred);
internal sealed record Answer(long Seq,ActionPlan Action,double ComputeMs,Vision? View=null,long Plans=0,
    QuestDecision? Agenda=null);
