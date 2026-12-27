using DotRecast.Core.Numerics;

internal sealed partial class Terrain
{
    public bool TrialFloor(Point sample)
    {
        // A second floor directly below a bridge cannot support this footstep.
        var status=query.FindNearestPoly(Vec(sample),new RcVec3f(.07f,3,.07f),cost,
            out var poly,out var near,out _);
        bool hit=status.Succeeded() && poly!=0 && sample.Flat(World(near))<.08f;
        return Footing.Supports(sample.Z,hit,near.Y);
    }

    // Move along connected walkable polygons. Never snap a step through a wall,
    // onto another floor or across a missing tile.
    public Point WalkSurface(Point from,Point to)
    {
        var start=Snap(from);
        Span<long> crossed=stackalloc long[16];
        if(start.id==0 || !query.MoveAlongSurface(start.id,start.pos,Vec(to),cost,
            out RcVec3f point,crossed,out int count,crossed.Length).Succeeded() || count==0) return from;
        if(!query.GetPolyHeight(crossed[count-1],point,out float z).Succeeded())
        {
            // Detour can report a point exactly on the shared edge outside
            // the detail triangles. Only accept a correction on this same
            // visited polygon and within a centimetre of the swept endpoint.
            if(!query.ClosestPointOnPoly(crossed[count-1],point,out var edge,out _).Succeeded() ||
               World(edge).Flat(World(point))>.01f) return from;
            point=edge;
            z=point.Y;
        }
        var end=World(new RcVec3f(point.X,z,point.Z));
        return end.Flat(from)<=from.Distance(to)+.03f && Math.Abs(end.Z-from.Z)<1.25f?end:from;
    }
}

// Closed loop only. There is no window, live bridge, remote service or input stream.
internal sealed partial class TrialWorld
{
    private sealed class Unit(Actor actor,int health,double speed,double swing)
    {
        public Actor State=actor;
        public readonly int Full=health;
        public readonly double Speed=speed,Swing=swing;
        public double NextHit,StunnedUntil,RootUntil;
        public readonly Point Home=actor.Pos;
        public AttackerSpec? Challenge;
    }

    private readonly TrialData data;
    private TrialSpec Spec=>Journey?.Profile??data.Spec;
    private readonly Random random;
    private readonly Pathfinder physics;
    private readonly List<Unit> enemies=[];
    private readonly List<Resource> resources=[];
    private readonly Dictionary<ulong,Spawn> origins=[];
    private readonly PriorityQueue<(ulong id,Spawn origin),double> due=new();
    private ulong next=100;
    public int Respawns {get;private set;}
    private readonly List<(ulong id,Contact contact)> people=[];
    private readonly HashSet<int> paid,accepted=[];
    private readonly int[] counts;
    private readonly Queue<(double due,int quest)> rewards=[];
    private readonly Point camp;
    private Point pos;
    private Point? destination;
    private Point lastPosition;
    private double lastMotion,lastRequest=-1;
    private MotionReport? movement;
    private Dialog ui=new();
    private ulong target;
    private int slots,water,coins;
    private bool junk,mark,thorns;
    private readonly TrialRecovery recovery=new();
    private readonly Random healing;
    private double mana,hp,now,gcd,drinkUntil,foodUntil,stompUntil,blockUntil;
    private (Ability spell,ulong id,double end)? casting;
    private Receipt? receipt;
    private readonly PatrolModel observations=new();
    private readonly Dictionary<Op,int> issued=[];
    public IReadOnlyDictionary<Op,int> Issued=>issued;
    public bool Blocked {get;private set;}
    public bool Attacked {get;private set;}
    public bool Dropped {get;private set;}
    public bool SawPatrol {get;private set;}
    public bool Dead=>hp<=0;
    public TrialTour? Tour {get;}
    public bool Won=>(Tour?.Complete??true) && EncounterOver && !Dead && Spec.Quests.All(paid.Contains) && rewards.Count==0 &&
        !enemies.Any(u=>u.State.Attacker && !u.State.Dead);
    public int[] Paid=>Spec.Quests.Where(paid.Contains).ToArray();
    public int Progress=>counts.Sum();
    public int MinHp {get;private set;}=100;
    public int BadCommands {get;private set;}
    public int Kills {get;private set;}
    public int HitsTaken {get;private set;}
    internal bool LinkedMelee {get;init;}
    internal bool RootResisted {get;init;}
    internal double RootSeconds {get;init;}=7;
    internal Dictionary<ulong,int> HitsBy {get;}=[];
    internal int AppliedRoots=>Roots;
    public int Denied {get;private set;}
    public double Distance {get;private set;}

    public TrialInventory? Inventory {get;}
    public VillageWorld? Village {get;}
    // TrialWorld has one actor. Every spawned cache is initially unclaimed.
    public ulong[] FreeCaches()=>resources.Where(r=>r.Cache).Select(r=>r.Id).ToArray();

    public TrialWorld(TrialData scenario,int seed,Pathfinder terrain,bool economy=false)
    {
        data=scenario;
        physics=terrain;
        random=new Random(seed);
        healing=new Random(seed^0x13c798);
        hp=Spec.Hp*(Spec.Encounter?.InitialHp??100)/100.0;
        mark=Spec.Encounter!=null;
        mana=Spec.Mana*Spec.InitialMana/100.0;
        water=Spec.Water;
        slots=Spec.BagSlots;
        junk=Spec.Merchant;
        if(economy)
        {
            Inventory=new(data);
            coins=Spec.Market?.StartCoins??0;
            if(Spec.Village is { } profile)
            {
                Village=new(data);
                coins=profile.Cases.Single(c=>c.Level==Spec.Level).Coins;
            }
        }
        counts=new int[data.Goals.Length];
        paid=new(Spec.Prerequisites??[]);
        if(Spec.Services is { } startState) coins=startState.Coins;
        if(Spec.Tour!=null) Tour=new TrialTour(scenario,seed);
        var start=Spec.Start??Tour?.Start??data.Contacts[0].Start!.Pos;
        var floor=physics.Map(start,start,Spec.Map);
        float angle=(float)(random.NextDouble()*Math.Tau);
        float radius=3+random.NextSingle()*5;
        pos=Tour==null?floor.Ground(start):TrialTour.SpawnPoint(floor,start);
        for(int i=0;Spec.Services==null && i<8;i++,angle+=MathF.PI/4)
        {
            var candidate=new Point(start.X+MathF.Cos(angle)*radius,start.Y+MathF.Sin(angle)*radius,start.Z);
            try
            {
                var near=floor.Ground(candidate);
                if(Math.Abs(near.Z-pos.Z)>2 || !floor.Straight(pos,near)) continue;
                pos=near;
                break;
            }
            catch(InvalidDataException) { }
        }
        camp=pos;
        foreach(var c in data.Contacts.SelectMany(q=>new[]{q.Start!,q.End!}).DistinctBy(c=>c.Key))
            people.Add((++next,c));
        foreach(var spawn in data.Spawns) SpawnAt(spawn);
        if(Tour!=null)
            foreach(var c in Tour.Caches)
                resources.Add(new(++next,-c.Entry,c.Pos,false,Cache:true));
    }

    // Fork a test at a verified start with an already active quest log.
    // No commands, combat outcomes or inventory changes are injected.
    internal void StartWith(params int[] quests)
    {
        if(now!=0 || accepted.Count!=0 || issued.Count!=0 || quests.Except(Spec.Quests).Any() ||
            Spec.Start is not { } start || Tour!=null || Journey!=null)
            throw new InvalidDataException("Invalid trial boundary");
        pos=physics.Map(start,start,Spec.Map).Ground(start);
        accepted.UnionWith(quests);
    }

    private void SpawnAt(Spawn spawn)
    {
        ulong id=++next;
        if(spawn.Respawn>0) origins[id]=spawn;
        if(spawn.Entry<0){resources.Add(new(id,-spawn.Entry,spawn.Pos,false));return;}
        int level=random.Next(spawn.Low,spawn.High+1);
        var type=data.Types[spawn.Entry];
        int health=(int)Math.Ceiling(data.Health[(type.Class,level)]*type.Health);
        var actor=new Actor(id,spawn.Entry,spawn.Pos,level,Hostile:spawn.Hostile(5),
            Health:health,Elite:spawn.Elite);
        enemies.Add(new(actor,health,type.Speed,Math.Max(1,type.Swing)));
    }

    private void ScheduleRespawn(ulong id)
    {
        if(origins.Remove(id,out var source)) due.Enqueue((id,source),now+source.Respawn);
    }

    private bool Open(int id)=>accepted.Contains(id) && !paid.Contains(id);
    private bool Ready(int id)=>Open(id) && !data.Goals.Where((g,i)=>g.Quest==id && counts[i]<g.Need).Any();
    private bool Offered(Listing q)=>!paid.Contains(q.Quest) && !accepted.Contains(q.Quest) && Spec.Level>=q.Level &&
        (q.Previous<=0 || paid.Contains(q.Previous));
    private IEnumerable<int> Offers(Contact c)=>data.Contacts.Where(t=>t.Start!.Key==c.Key && Offered(t)).Select(t=>t.Quest);
    private IEnumerable<int> Returns(Contact c)=>data.Contacts.Where(t=>t.End!.Key==c.Key && Ready(t.Quest)).Select(t=>t.Quest);
    private bool Fighting=>enemies.Any(u=>u.State.Attacker && !u.State.Dead);
    private static int Percent(double current,int capacity)=>(int)Math.Ceiling(100*Math.Clamp(current,0,capacity)/capacity);
    private bool Near(Point location)=>pos.Distance(location)<=4.2f;

    public Snapshot Observe(long tick)
    {
        var book=accepted.Order().Select(id=>new JournalEntry(id,Ready(id)?Stage.Ready:Stage.Active,Spec.Delivery.Contains(id))).ToArray();
        var work=data.Goals.Select((g,i)=>g with {Current=counts[i]}).Where(g=>Open(g.Quest) && g.Current<g.Need).ToArray();
        var sources=people.Where(p=>pos.Distance(p.contact.Pos)<85).Select(p=>
            new Source(p.id,p.contact.Entry,p.contact.Pos,p.contact.Object,Near(p.contact.Pos),Offers(p.contact).Any(),
                Returns(p.contact).Any(),!Offers(p.contact).Any())).ToArray();
        var units=enemies.Where(u=>u.State.Pos.Distance(pos)<90 || u.State.Attacker).Select(u=>u.State with
        {
            Melee=u.State.Pos.Distance(pos)<4.5,Reach=Near(u.State.Pos),Rooted=now<u.RootUntil,
            KnownMelee=LinkedMelee || u.State.KnownMelee,Stunned=now<u.StunnedUntil,Hp=Percent(u.State.Health,u.Full)
        }).ToArray();
        var sites=resources.Where(r=>r.Pos.Distance(pos)<(r.Cache?45:85)).Select(r=>r with {Reach=Near(r.Pos)}).ToArray();
        var bag=new Supplies(false,"",water>0?159:0,now<drinkUntil,null,0,Journey==null?117:0,now<foodUntil,Water:water);
        var life=new Vital((int)mana,Spec.Mana,Spec.Skills,now<gcd,recovery.Active,thorns,
            casting?.spell.Rank??RescueSpell,now<snared,Mark:mark,MaxHealth:Spec.Hp,
            Stunned:now<incapacitated,StompReady:now>=stompUntil);
        var town=new CampFrame(Spec.Merchant && camp.Distance(pos)<60?[new(1,2,camp,Near(camp),true,false)]:[],
            junk?[new(7,8,0,0,1,15)]:[],coins,[],true,ClassReviewed:Spec.Level);
        if(Journey==null) Inventory?.Observe(pos,ui,ref bag,ref town);
        else Journey.Observe(pos,ui,Inventory!,ref town);
        Village?.Observe(pos,ui,ref bag,ref town);
        Tour?.Observe(pos,slots,water);
        var local=ObserveServices();
        return observations.Update(new(tick,now,pos,Stage.Absent,Stage.Absent,units,ui,Slots:slots,
            Level:Spec.Level,Hp:Percent(hp,Spec.Hp),Mana:Percent(mana,Spec.Mana),Combat:Fighting,Moving:destination!=null,
            Casting:casting!=null || rescue!=null || Village?.Casting==true,Dead:Dead,Map:Spec.Map,Zone:local!=null?ServiceZone:Journey?.Plan.Zone??Tour?.Zone??Spec.Zone,Vitals:life,Journal:book,Sources:sources,
            Motion:movement,Completed:paid.Order().ToArray(),Bag:bag,Target:target,Last:receipt,Camp:town,Work:work,Resources:sites,Local:local)
            {Travel=LinkedMelee?new(true,true,false,false,false,0,0,0,0,0):null});
    }

    private void Credit(int entry,bool item,bool node=false)
    {
        for(int i=0;i<counts.Length;i++)
        {
            var part=data.Goals[i];
            if(!Open(part.Quest) || counts[i]>=part.Need || item!=(part.Item>0) ||
                !(node?part.Objects:part.Creatures).Contains(entry)) continue;
            if(item && !node && random.NextDouble()*100>=data.Chance(entry,part.Item)) continue;
            if(item) Inventory?.Receive(part.Item);
            counts[i]++;
        }
    }

    private void Strike(Unit u,int damage)
    {
        if(u.State.Dead) return;
        int left=Math.Max(0,u.State.Health-damage);
        if(left==0)
        {
            if(Journey!=null && hp>0)
            {
                if(!origins.ContainsKey(u.State.Id)) throw new InvalidDataException("Kill without spawn");
                Journey.Kill(u.State,pos,(int)Math.Ceiling(hp),coins);
            }
            Credit(u.State.Entry,false);
            Kills++;
            ScheduleRespawn(u.State.Id);
        }
        if(!u.State.Attacker)
        {
            u.NextHit=now+u.Swing;
            if(LinkedMelee)
                foreach(var ally in enemies.Where(e=>e!=u && e.State is {Dead:false,Hostile:true,Attacker:false}))
                    if(Assistance.Radius(u.State,ally.State) is >0 and var radius &&
                        u.State.Pos.Distance(ally.State.Pos)<=radius)
                    {
                        ally.NextHit=now+ally.Swing;
                        ally.State=ally.State with {Attacker=true};
                    }
        }
        if(damage>0) u.RootUntil=0;
        u.State=u.State with {Health=left,Dead=left==0,Attacker=left>0,OwnLoot=left==0};
    }

    private void Complete(Ability spell,ulong id)
    {
        // Spell::TakePower occurs at release. An interrupted cast never
        // reaches this point and cannot restart the five-second timer.
        mana-=spell.Cost;
        if(spell.Cost>0) recovery.Spent(now);
        var u=enemies.Find(x=>x.State.Id==id);
        switch(spell.Base)
        {
            case 1126: mark=true;break;
            case 467: thorns=true;break;
            case 774: recovery.Apply(spell.Rank,now);break;
            case 5185: hp=Math.Min(Spec.Hp,hp+CampaignStats.Heal(Spec.Level,spell.Rank,healing));break;
            case 339 when u?.State is {Attacker:true,Dead:false,RootImmune:false} && !RootResisted:
                u.RootUntil=now+RootSeconds;
                Roots++;
                break;
            case 8921 when u!=null: Strike(u,Spec.Hit);u.State=u.State with {Dotted=true};break;
            case 5176 when u!=null: Strike(u,Journey==null?Spec.Hit+random.Next(-2,3):CampaignStats.Hit(Spec.Level,spell.Rank,random));break;
        }
    }

    private void Events()
    {
        ActivateEncounter();
        if(Spec.Attack && !Attacked && accepted.Count!=0 && now>=5 && !Fighting && destination!=null)
        {
            int health=Math.Max(10,Spec.Hit*2);
            enemies.Add(new(new(5,99001,pos with {X=pos.X+3},Spec.Level,Attacker:true,Hostile:true,Health:health),
                health,5,2){NextHit=now+.8});
            Attacked=true;
        }
        if(Spec.Patrol && !SawPatrol && accepted.Count!=0 && now>=3)
        {
            enemies.Add(new(new(6,99002,pos with {X=pos.X+32,Y=pos.Y-12},Spec.Level+1,Hostile:true,Health:Spec.Hp),
                Spec.Hp,5,2));
            SawPatrol=true;
        }
    }

    public void Advance(double time,double dt)
    {
        now=time;
        if(Spec.Encounter?.Defense!=null)
        {
            ResolveDefense();
            if(Dead) {MinHp=0;return;}
        }
        Village?.Advance(time,ref pos);
        while(due.TryPeek(out var nextSpawn,out double when) && when<=now)
        {
            due.Dequeue();
            enemies.RemoveAll(u=>u.State.Id==nextSpawn.id);
            SpawnAt(nextSpawn.origin);
            Respawns++;
        }
        while(rewards.TryPeek(out var reward) && now>=reward.due)
        {
            rewards.Dequeue();
            paid.Add(reward.quest);
            Journey?.Reward(reward.quest,pos,(int)Math.Ceiling(hp),ref coins);
        }
        if(Tour?.Ride is {Active:true} ride)
        {
            destination=null;
            var next=ride.Advance(pos,time,dt);
            Distance+=pos.Flat(next);
            pos=next;
        }
        if(destination is { } end && now>=blockUntil)
        {
            var map=physics.Map(pos,end,Spec.Map);
            var p=pos.Toward(end,(float)Math.Min(7*dt,pos.Distance(end)));
            try
            {
                var next=map.WalkSurface(pos,p);
                if(Tour!=null && next.Flat(pos)>.01f)
                {
                    if(!map.TrialFloor(next)){BadCommands++;destination=null;return;}
                    Tour.Measure(map,pos,next);
                }
                Distance+=pos.Flat(next);
                pos=next;
            }
            catch(InvalidDataException) {destination=null;}
            if(pos.Flat(end)<.15f || now-lastMotion>1.2) destination=null;
        }
        if(destination is { } goal)
        {
            if(pos.Flat(lastPosition)>.15f)
            {
                lastMotion=now;
                lastPosition=pos;
            }
            movement=now-lastMotion>.78?new(goal,goal,"stalled",lastMotion,null,[goal],1):null;
        }
        else movement=null;
        if(casting is { } cast && now>=cast.end)
        {
            casting=null;
            if(cast.spell.Base==5185 && Spec.Encounter?.InterruptHeal==true && !Interrupted)
                Interrupted=true;
            else Complete(cast.spell,cast.id);
        }
        Events();
        foreach(var unit in enemies)
        {
            var mob=unit.State;
            if(mob.Dead) continue;
            if(mob.Attacker && unit.Challenge is { } challenge && (mob.Pos.Flat(unit.Home)>challenge.Leash ||
                Spec.Encounter?.Defense!=null && pos.Flat(unit.Home)>challenge.Leash))
            {
                unit.State=mob with {Attacker=false,Dead=true,OwnLoot=false};
                Evaded++;
                continue;
            }
            if(now<unit.StunnedUntil) continue;
            if(mob.Id==6 && !mob.Attacker)
                mob=unit.State=mob with {Pos=mob.Pos with {Y=mob.Pos.Y+(float)(3.5*dt)}};
            var d=pos.Distance(mob.Pos);
            if(!mob.Attacker && mob.Hostile && d<Math.Clamp(18+mob.Level-Spec.Level,9,24))
            {
                if(unit.Challenge?.Ambient==true) Unexpected++;
                unit.NextHit=now+unit.Swing;
                mob=unit.State=mob with {Attacker=true};
            }
            if(!mob.Attacker) continue;
            drinkUntil=foodUntil=0;
            if(Spec.Encounter?.Defense is { } defense)
            {
                AdvanceThreat(unit,d,dt,defense);
                if(Dead) break;
                continue;
            }
            if(d>4 && now>=unit.RootUntil)
                unit.State=mob with {Pos=mob.Pos.Toward(pos,(float)Math.Min(unit.Speed*dt,d-3))};
            if(d<=4.5 && now>=unit.NextHit)
            {
                unit.NextHit=now+unit.Swing;
                hp-=Journey==null?Spec.Damage+Math.Max(0,mob.Level-Spec.Level):CampaignStats.Damage(mob.Entry,mob.Level);
                HitsTaken++;
                HitsBy[mob.Id]=HitsBy.GetValueOrDefault(mob.Id)+1;
                if(thorns) Strike(unit,3);
            }
        }
        MinHp=Math.Min(MinHp,Percent(hp,Spec.Hp));
        if(Dead) return;
        double drink=!Fighting && now<drinkUntil?dt*Spec.Mana*.095:0;
        mana=Math.Min(Spec.Mana,mana+recovery.Mana(Spec.Level,now,dt)+drink);
        double rest=Fighting?0:dt*Spec.Hp*(now<foodUntil?.12:.009);
        hp=Math.Min(Spec.Hp,hp+rest+recovery.Ticks(now));
    }
}
