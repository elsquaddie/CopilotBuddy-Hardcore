// Test inputs come from the same WotLK tables as the field index. The simulator
// never changes the database and never imports a simulated outcome into Auto.
internal sealed record TrialMob(int Entry,int Class,int Loot,float Health,float Speed,float Swing);
internal sealed record TrialStat(int Class,int Level,int Health);
internal sealed record TrialDrop(int Loot,int Item,float Chance);
internal sealed record TrialLoot(int Cache,int Item,int Group,float Chance,int Min,int Max);
internal sealed record TrialTables(TrialMob[] Mobs,TrialStat[] Stats,TrialDrop[] Drops,TrialLoot[] Loot);
internal static partial class WorldCompiler
{
    public static string TrialFile=>Path.Combine(AreaIndex.Folder,"trial-tables.json");

    private static void BuildTrialTables(IEnumerable<int> caches)
    {
        var stats=Rows("creature_classlevelstats").Select(r=>
            new TrialStat(r.Int("class"),r.Int("level"),r.Int("basehp0"))).ToArray();
        var mobs=Rows("creature_template").Where(r=>r.Int("minlevel")<=35)
            .Select(r=>new TrialMob(r.Int("entry"),r.Int("unit_class"),r.Int("lootid"),
                r.Float("HealthModifier"),r.Float("speed_run")*7,r.Float("BaseAttackTime")/1000)).ToArray();
        var drops=Rows("creature_loot_template").Where(r=>r.Int("Reference")==0 && r.Int("QuestRequired")==1)
            .Select(r=>new TrialDrop(r.Int("Entry"),r.Int("Item"),r.Float("Chance"))).ToArray();
        var known=caches.ToHashSet();
        var chests=Rows("gameobject_template").Where(r=>known.Contains(r.Int("entry")))
            .ToLookup(r=>r.Int("Data1"),r=>r.Int("entry"));
        var loot=Rows("gameobject_loot_template").Where(r=>r.Int("Reference")==0 &&
                r.Int("QuestRequired")==0 && (r.Int("LootMode")&1)!=0)
            .SelectMany(r=>chests[r.Int("Entry")].Select(entry=>new TrialLoot(entry,r.Int("Item"),
                r.Int("GroupId"),r.Float("Chance"),r.Int("MinCount"),r.Int("MaxCount")))).ToArray();
        Write(TrialFile,new TrialTables(mobs,stats,drops,loot));
    }
}

internal sealed record AttackerSpec(int Health,float X,float Y,int RankDelta=0,bool Elite=false,
    float Speed=5,float Leash=85,bool OnRetreat=false,bool Ambient=false,float Swing=2,int Entry=99003);
internal sealed record TrialEncounter(AttackerSpec[] Enemies,int MinKills,int InitialHp=100,bool Dialog=false,
    bool InterruptHeal=false,bool RequireEscape=false,bool RequireKite=false,bool RequireRoots=false,
    bool RequireStomp=false,int MinEvaded=0,bool ForbidRetreat=false,DefenseConditions? Defense=null);
internal sealed record TrialSpec(string Name,int Map,int Zone,int Level,int Hp,int Mana,int[] Quests,
    int[] Delivery,Ability[] Skills,int Hit,int Damage,int[]? Prerequisites=null,Dictionary<int,Choice[]>? Rewards=null,
    Point? Start=null,bool Attack=false,bool Restart=false,bool Block=false,bool DropCommand=false,
    int Water=20,int InitialMana=100,int BagSlots=14,bool Merchant=false,bool Patrol=false,TrialEncounter? Encounter=null,TourSpec? Tour=null,
    MarketSpec? Market=null,VillageProfile? Village=null,ServiceProfile? Services=null);
internal sealed class TrialData
{
    public readonly TrialSpec Spec;
    public readonly Listing[] Contacts;
    internal IReadOnlyDictionary<int,int> RewardExperience {get;}
    public readonly AreaIndex Map;
    public readonly QuestPart[] Goals;
    public readonly Spawn[] Spawns;
    public readonly Point[] Stops;
    public readonly BagModel? Offer;
    public readonly RidePlan? Ride;
    public readonly TrialLoot[] Loot;
    public readonly Dictionary<int,TrialMob> Types;
    public readonly Dictionary<(int,int),int> Health;
    private readonly Dictionary<(int,int),float> chances;
    internal double? DropRate(int entry,int item)=>Types.TryGetValue(entry,out var mob) &&
        chances.TryGetValue((mob.Loot,item),out float percent) && percent is >0 and <=100?percent/100d:null;
    public float Chance(int entry,int item)=>chances.TryGetValue((Types[entry].Loot,item),out var chance)
        ? chance : throw new InvalidDataException($"Missing loot rate for {entry}/{item}");

    public TrialData(TrialSpec spec,TrialTables tables,QuestPart[] goals,AreaIndex map,CampaignAreas? campaign=null,
        Spawn[]? ambient=null,Listing[]? placements=null,IReadOnlyDictionary<int,int>? rewards=null)
    {
        Spec=spec;
        if(rewards!=null && (campaign!=null || rewards.Any(pair=>pair.Value<0 || !spec.Quests.Contains(pair.Key))))
            throw new InvalidDataException("Invalid trial reward");
        RewardExperience=rewards?.ToDictionary()??new Dictionary<int,int>();
        Map=map;
        Stops=TrialTour.Coordinates(spec,map);
        if(spec.Market!=null) Offer=WorldCompiler.MarketOffer(spec.Tour!.Residents[0]);
        if(spec.Tour?.Lift is int lift)
        {
            if(spec.Tour.Zones!=null || spec.Tour.Caches!=null) throw new InvalidDataException("Unexpected lift itinerary");
            Ride=RidePlan.Create(spec.Map,lift,Stops[^1]);
            Stops=[..Stops,Ride.Top,Ride.Bottom,Ride.Exit];
        }
        Loot=spec.Tour?.Caches is {Length:>0} requested ?
            (tables.Loot??throw new InvalidDataException("Rebuild index to include loot tables"))
                .Where(l=>requested.Contains(l.Cache)).ToArray():[];
        bool visit=spec.Services is { } profile && profile.Valid(spec);
        // A stand-alone local combat experiment has no quest director or Pilot.
        // Require an indexed map. TrialWorld samples the actual floor at spawn.
        bool defense=spec.Encounter?.Defense!=null;
        if(defense && (spec.Encounter!.Defense is not {Damage:>0,Reaction:>0,RootDuration:>0} ||
            spec.Quests.Length!=0 || spec.Start==null || campaign!=null || spec.Tour!=null ||
            spec.Services!=null || spec.Market!=null || !File.Exists(AreaIndex.PathFor(spec.Map)) || spec.Encounter!.Enemies.Any(e=>e.Entry<=0)))
            throw new InvalidDataException("Invalid isolated defense experiment");
        if(spec.Services!=null && !visit) throw new InvalidDataException("Invalid local service visit");
        if(spec.Quests.Intersect(spec.Prerequisites??[]).Any() || spec.Delivery.Except(spec.Quests).Any() ||
            (!visit && !defense && spec.Tour==null && !Pilot.Supported(spec.Map,spec.Zone)) || spec.Level is <1 or >30 ||
            !visit && spec.Tour==null && spec.Quests.Length==0 && (spec.Start==null || spec.Encounter==null && campaign==null) ||
            spec.InitialMana is <0 or >100 || spec.Encounter is {InitialHp:<1 or >100} or {Enemies.Length:0} ||
            spec.Quests.Distinct().Count()!=spec.Quests.Length || spec.Hp<1 || spec.Mana<1 || spec.Hit<=0 || spec.Damage<=0)
            throw new InvalidDataException("Invalid trial profile or character");
        if(placements!=null && (campaign!=null || placements.Length!=spec.Quests.Length ||
            placements.Any(c=>c.Map!=spec.Map || !spec.Quests.Contains(c.Quest) || c.Start==null || c.End==null ||
                !Pilot.Inside(spec.Map,c.Start.Pos) || !Pilot.Inside(spec.Map,c.End.Pos)) ||
            placements.SelectMany(c=>new[]{c.Start!,c.End!}).GroupBy(c=>c.Key).Any(g=>g.Distinct().Count()!=1)))
            throw new InvalidDataException("Invalid controlled trial contacts");
        Contacts=spec.Quests.Select(q=>(placements??QuestCatalog.For(spec.Map)).FirstOrDefault(c=>c.Quest==q && c.Start!=null && c.End!=null)
            ??throw new InvalidDataException($"Missing local pickup or receiver for {q}")).ToArray();
        Goals=goals.Where(p=>spec.Quests.Contains(p.Quest)).ToArray();
        foreach(int q in spec.Quests)
            if(spec.Delivery.Contains(q)==Goals.Any(g=>g.Quest==q))
                throw new InvalidDataException($"Unresolved or ambiguous objectives for {q}");
        var units=Goals.SelectMany(g=>g.Creatures).Distinct().ToArray();
        var entries=units.Concat(Goals.SelectMany(g=>g.Objects).Select(e=>-e)).Distinct();
        Spawns=entries.SelectMany(map.Sources).Where(p=>!p.Optional && Pilot.Inside(spec.Map,p.Pos))
            .OrderBy(p=>p.Entry).ThenBy(p=>p.Pos.X).ThenBy(p=>p.Pos.Y).ToArray();
        // Ambient spawns participate in aggro and movement without granting
        // unrelated quest credit. Their levels and abilities use the same SQL.
        if(ambient!=null && ambient.Any(m=>m.Entry<=0 || m.Optional || !Pilot.Inside(spec.Map,m.Pos)))
            throw new InvalidDataException("Invalid ambient spawn");
        foreach(var population in new[]{campaign?.Spawns,ambient}.OfType<Spawn[]>())
        {
            Spawns=Spawns.Union(population).ToArray();
            units=units.Union(population.Select(m=>m.Entry)).ToArray();
        }
        Types=tables.Mobs.Where(t=>units.Contains(t.Entry)).ToDictionary(t=>t.Entry);
        Health=tables.Stats.ToDictionary(t=>(t.Class,t.Level),t=>t.Health);
        chances=tables.Drops.GroupBy(d=>(d.Loot,d.Item)).ToDictionary(g=>g.Key,g=>g.Max(t=>t.Chance));
        foreach(var goal in Goals)
        {
            if(!Spawns.Any(p=>goal.Creatures.Contains(p.Entry) || goal.Objects.Contains(-p.Entry)))
                throw new InvalidDataException($"No in-bounds spawn for {goal.Quest}/{goal.Item}");
            foreach(int entry in goal.Creatures.Where(e=>Spawns.Any(s=>s.Entry==e)))
                if(goal.Item>0 && Chance(entry,goal.Item) is <=0 or >100)
                    throw new InvalidDataException($"Unsupported grouped drop {entry}/{goal.Item}");
        }
    }
}
