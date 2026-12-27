using System.Text.Json;
using System.Diagnostics;

// Local training world. Geometry is the installed map, actors, timers and drops are illustrative.
internal sealed class Practice(bool both,bool trouble,int trip=-1)
{
    private static Point Start(int k)=>k switch
    {
        0=>new(-3138.096f,-854.88745f,51.13958f),
        1=>new(-3155.4236f,-879.1657f,57.67692f),
        2=>new(-3112.668f,-835.7939f,50.58335f),
        _=>World.Spawn
    };
    private Point pos=Start(trip);
    private readonly Pathfinder physics=new();
    private int belts,heads;
    private Stage rite=trip>=0?Stage.Active:Stage.Absent,chief=trip>=0?Stage.Active:Stage.Absent;
    private double? arrived;
    private Point? walk;
    private Dialog ui=new();
    private Stage hunt=Stage.Absent,delivery=Stage.Absent;
    private const int MaxMana=116,MaxHealth=100,Hit=16;
    private static readonly Ability[] Skills=[new(5176,5176,6,1500,30),new(5185,5185,13,1500,40)];
    private static readonly Ability[] RavineSkills=[..Skills,new(8921,8921,14,0,30),new(774,774,14,0,40)];
    private int mana=MaxMana,meat,feathers;
    private double castingUntil;
    private ulong castingAt,target;
    private Ability? pending;
    private long tick;
    private bool interrupted;
    private double obstruction;
    private readonly List<Actor> units=[
        new(2980,2980,World.Gather.Giver.Pos),
        new(2981,2981,World.Letter.Giver.Pos),
        new(2991,2991,World.Letter.Receiver.Pos)
    ];
    private double Time=>tick*.1;
    private readonly List<object> log=[];
    private readonly List<double> latency=[];
    private int walks;
    private int spells,openings,defenses,denied;
    private int lootCount;

    private void Advance()
    {
        if(walk is Point point && Time>=obstruction)
        {
            pos=physics.Map(pos,point).Ground(pos.Toward(point,.7f));
            if(pos.Flat(point)<.15) walk=null;
        }
        if(castingAt!=0 && castingUntil<=Time)
        {
            int i=units.FindIndex(u=>u.Id==castingAt);
            if(i>=0)
            {
                var u=units[i];
                int remaining=Math.Max(0,u.Health-Hit);
                bool dead=remaining==0;
                units[i]=u with {Dead=dead,Attacker=!dead,OwnLoot=dead,Pos=pos.Toward(u.Pos,2),
                    Health=remaining,Hp=100*remaining/(2*Hit)};
                mana-=pending?.Cost??0;
            }
            castingAt=0;
            pending=null;
        }
        if(castingAt==0 && tick%2==0 && !units.Any(u=>u.Attacker)) mana=Math.Min(MaxMana,mana+1);
        if(trip>=0 && pos.Flat(World.Sharptusk.Sites[0])<50)
        {
            arrived??=Time;
            if(Time-arrived.Value>4 && units.FindIndex(u=>u.Entry==8554) is int i && i>=0)
                units[i]=units[i] with {Free=true};
        }
        if(trouble && !interrupted && (hunt==Stage.Active || trip==2) && Time>10 && walk!=null)
        {
            units.Add(new(999,trip>=0?2952:2955,pos with {X=pos.X+2},Attacker:true,Health:2*Hit));
            interrupted=true;
        }
    }

    private Snapshot Read()
    {
        var around=units.Where(u=>u.Pos.Distance(pos)<52).Select(u=>u with
            {Reach=u.Pos.Distance(pos)<4.25f,Melee=u.Pos.Distance(pos)<4.5f}).ToArray();
        JournalEntry[] book=[new(World.Hunt,hunt),new(World.Delivery,delivery,true),
            new(World.Rite,rite),new(World.Chief,chief)];
        List<QuestPart> work=[];
        if(hunt==Stage.Active)
        {
            work.Add(new(World.Hunt,4739,meat,7,[World.Gather.Mob],[],World.Gather.Sites));
            work.Add(new(World.Hunt,4740,feathers,7,[World.Gather.Mob],[],World.Gather.Sites));
        }
        if(rite==Stage.Active) work.Add(new(World.Rite,4770,belts,8,[2952,2953],[],World.Strength.Sites));
        if(chief==Stage.Active) work.Add(new(World.Chief,10459,heads,1,[World.Sharptusk.Mob],[],World.Sharptusk.Sites));
        // The lesson uses its existing scripted dialogue providers in Units.
        // Publish the actual log, health, spellbook and costs for every pull.
        return new(tick,Time,pos,hunt,delivery,around,ui,meat,feathers,15,trip>=0?4:1,100,100*mana/MaxMana,
            around.Any(u=>u.Attacker),walk!=null,castingAt!=0,Rite:rite,Chief:chief,Belts:belts,Heads:heads,
            Vitals:new(mana,MaxMana,trip<0?Skills:RavineSkills,castingAt!=0,false,false,pending?.Rank??0,false,MaxHealth:MaxHealth),
            Journal:book.Where(j=>j.Phase is Stage.Active or Stage.Ready).ToArray(),
            Completed:book.Where(j=>j.Phase==Stage.Rewarded).Select(j=>j.Id).ToArray(),Work:[..work],Target:target);
    }

    private void Apply(ActionPlan a,Snapshot f)
    {
        var actor=f.Units.SingleOrDefault(u=>u.Id==a.Id);
        switch(a.Op)
        {
            case Op.Walk:
                if(a.Point is not {} at || !FieldSafety.ClearWalk(f,a,at)){denied++;walk=null;break;}
                if(trouble && walks==0) obstruction=Time+6;
                walks++; walk=a.Point;
                break;
            case Op.Halt: walk=null; break;
            case Op.Focus when actor is {Attacker:true,Dead:false}:
                target=a.Id;
                break;
            case Op.Cast or Op.Melee when actor!=null && !actor.Dead && actor.Pos.Distance(pos)<30:
                if(!FieldSafety.Allowed(f,a)){denied++;break;}
                pending=a.Op==Op.Cast?f.Vitals!.Skills.Single(k=>k.Rank==a.Spell):null;
                castingAt=target=a.Id;
                castingUntil=Time+(pending?.CastMs??1500)/1000.0;
                if(actor.Attacker) defenses++;else openings++;
                spells++;
                break;
            case Op.Interact when actor is {Reach:true,Dead:true,OwnLoot:true}:
                ui=new(Pane.Loot,LootId:actor.Id); break;
            case Op.Interact when actor is {Reach:true}:
                if(actor.Entry==World.Quest(a.Quest).Giver.Entry && f.Status(a.Quest)==Stage.Absent)
                    ui=new(Pane.Gossip,Offers:[a.Quest]);
                else if(actor.Entry==World.Quest(a.Quest).Receiver.Entry && f.Status(a.Quest)==Stage.Ready)
                    ui=new(Pane.Gossip,TurnIns:[a.Quest]);
                break;
            case Op.SelectOffer when ui.Offers?.Contains(a.Quest)==true:
                ui=new(Pane.Offer,a.Quest); break;
            case Op.Accept when ui.Pane==Pane.Offer && ui.Quest==a.Quest:
                if(a.Quest==747) hunt=Stage.Active; else delivery=Stage.Ready;
                ui=new(); break;
            case Op.TakeLoot when ui.Pane==Pane.Loot && ui.LootId==a.Id:
                units.RemoveAll(u=>u.Id==a.Id);
                lootCount++;
                if(trip>=0)
                {
                    if(actor?.Entry==8554){heads=1;chief=Stage.Ready;}
                    else if(lootCount%5!=0 && belts<8 && ++belts==8) rite=Stage.Ready;
                    ui=new();break;
                }
                if(lootCount%3!=1) meat=Math.Min(7,meat+1);
                if(lootCount%3!=2) feathers=Math.Min(7,feathers+1);
                if(meat==7 && feathers==7) hunt=Stage.Ready;
                ui=new(); break;
            case Op.SelectTurnIn when ui.TurnIns?.Contains(a.Quest)==true:
                ui=new(Pane.Progress,a.Quest); break;
            case Op.Continue when ui.Pane==Pane.Progress && ui.Quest==a.Quest:
                ui=a.Quest switch
                {
                    747=>new(Pane.Reward,747,Rewards:2,Choices:[new(1,4954,1,true),new(2,4910,5,false)]),
                    757=>new(Pane.Reward,757,Rewards:5,Choices:[new(1,1382,5,true),new(2,1383,8,false),
                        new(3,2137,4,true),new(4,5776,12,true),new(5,5777,18,false)]),
                    3376=>new(Pane.Reward,3376,Rewards:2,Choices:[new(1,10635,7,false),new(2,10636,4,true)]),
                    _=>new(Pane.Reward,a.Quest)
                };break;
            case Op.Claim when ui.Pane==Pane.Reward && ui.Quest==a.Quest && f.Status(a.Quest)==Stage.Ready &&
                (a.Quest!=747 || a.Reward==1 && a.Item==4954):
                if(a.Quest==757 && a.Item==5776) rite=Stage.Rewarded;
                else if(a.Quest==3376 && a.Item==10636) chief=Stage.Rewarded;
                else if(a.Quest==747) hunt=Stage.Rewarded;
                else if(a.Quest==752) delivery=Stage.Rewarded;
                ui=new(); break;
            case Op.Close: ui=new(); break;
        }
    }

    public bool Run(string file)
    {
        Pilot.UseLocalIndex(Paths.Root);
        if(trip>=0)
        {
            hunt=delivery=Stage.Rewarded;
            units.Add(new(3209,3209,World.Sharptusk.Receiver.Pos));
            units.Add(new(8554,8554,World.Sharptusk.Sites[0],5,Free:trip!=1,Health:2*Hit));
            Point[] sites=[new(-3083.87f,-1019.11f,52.9628f),new(-3012.17f,-1034.03f,53.1447f),
                new(-2999.92f,-958.163f,56.8227f),new(-2950.77f,-946.561f,55.6038f),new(-2950.12f,-980.116f,54.7027f),
                new(-2916.31f,-1015.95f,54.1399f),new(-2982.22f,-1017.43f,55.2015f),new(-2996.75f,-1000.04f,58.735f),
                new(-2950.88f,-1046.46f,58.3794f),new(-2959.41f,-998.56f,54.7631f),new(-2953.77f,-998.909f,54.8332f),
                new(-2960.49f,-1011.18f,56.2975f),new(-3119.42f,-1023.77f,51.7617f),new(-2944.71f,-1004.2f,54.7164f),
                new(-2880.73f,-1048.54f,54.6294f),new(-2852.2f,-1019.84f,55.9633f)];
            for(int i=0;i<sites.Length;i++) units.Add(new((ulong)(100+i),i>=13?2953:2952,sites[i],3,Health:2*Hit));
        }
        else foreach(var (site,i) in World.Gather.Sites.Select((p,i)=>(p,i)))
        {
            units.Add(new((ulong)(100+i*2),2955,site,Health:2*Hit));
            units.Add(new((ulong)(101+i*2),2955,site with {X=site.X+3},Health:2*Hit));
        }
        var brain=new Director(both,true,trip>=0,experience:CombatExperience.Empty());
        brain.Prime(1,new(units.Where(u=>u.Health>0)
            .Select(u=>new Spawn(u.Entry,u.Pos,u.Level,u.Level,0,false,false)).ToArray()));
        var last="";
        var ok=false;
        for(tick=1;tick<=7200;tick++)
        {
            Advance();
            var frame=Read();
            var start=Stopwatch.GetTimestamp();
            var action=brain.Step(frame);
            latency.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            string label=$"{action.Op}/{action.Quest}/{action.Id}/{hunt}/{delivery}/{action.Reason}";
            if(last!=label || tick%10==0)
            {
                log.Add(new {t=Math.Round(Time,2),pos,hunt,delivery,meat,feathers,rite,chief,belts,heads,action});
                last=label;
            }
            if(action.Op is Op.Stop or Op.Done)
            {
                ok=action.Op==Op.Done && openings>0 && defenses>0 && denied==0 && (!trouble || interrupted) &&
                    hunt==Stage.Rewarded && (!both || delivery==Stage.Rewarded)
                    && (trip<0 || rite==Stage.Rewarded && chief==Stage.Rewarded && heads==1 && belts==8);
                break;
            }
            Apply(action,frame);
        }
        latency.Sort();
        var result=new {mode="simulation",ok,both,trouble,interrupted,brain.Replans,seconds=Math.Round(Time,2),
            trip,hunt,delivery,rite,chief,belts,heads,lootCount,meat,feathers,spells,openings,defenses,denied,walks,frames=latency.Count,
            p95ms=latency[(int)(latency.Count*.95)],maxMs=latency[^1]};
        File.WriteAllText(file,JsonSerializer.Serialize(new {result,log}));
        Console.WriteLine(JsonSerializer.Serialize(result));
        return ok;
    }
}
