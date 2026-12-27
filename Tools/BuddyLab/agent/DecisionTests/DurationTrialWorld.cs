internal static partial class DurationTrial
{
    private sealed record Scene(TrialWorld World,Director Driver,AreaIndex Index,int Seed,string Start,TrialXpProof Proof);
    private static readonly Pathfinder PathsForTrial=new();
    private static readonly QuestEligibility Eligible=new([new(Quest,6,4)],1u<<10,1u<<5);

    private static Scene Create(int seed)
    {
        bool diagonal=seed%2==0;
        Point origin=diagonal?new(-2567.1753f,-291.4362f,-12.969118f):new(-2339.1753f,-103.43618f,-9.423974f);
        var floor=PathsForTrial.Map(origin,origin,1);
        var hero=floor.Ground(origin);
        Point At(float x,float y)=>floor.Ground(hero with {X=hero.X+x,Y=hero.Y+y});
        int level=8+seed%3;
        var random=new Random(seed);
        var types=new List<TrialMob>();
        var stats=new List<TrialStat>();
        Spawn Slot(int entry,int sign,int group)
        {
            float radius=sign*(10+17*random.NextSingle());
            float dx=diagonal?radius/MathF.Sqrt(2):radius;
            types.Add(new(entry,group,0,1,4,2));
            stats.Add(new(group,level-1,random.Next(50,111)));
            return new(entry,At(dx,diagonal?dx:0),level-1,level-1,0,false,false);
        }
        Spawn[] slots=[Slot(2956,1,1),Slot(2969,-1,2)];
        var map=new AreaIndex(slots);
        var npc=new Contact(71808,false,At(0,14));
        var work=new QuestPart(Quest,0,0,1,slots.Select(u=>u.Entry).ToArray(),[],slots.Select(u=>u.Pos).ToArray(),true);
        var spec=new TrialSpec("duration",1,215,level,230,300,[Quest],[],
            [new(5176,5177,20,1700,30),new(5185,5186,25,2000,40)],35,8,Start:hero,InitialMana:85+seed%16);
        var data=new TrialData(spec,new([..types],[..stats],[],[]),[work],map,
            placements:[new(1,Quest,6,0,npc,npc,215,215)],rewards:new Dictionary<int,int>{{Quest,120}});
        var world=new TrialWorld(data,seed,PathsForTrial,true)
            {TrialForm=0,PeriodicDamage=true,CorpseCopper=7,Outdoors=true,IndexedProfiles=true};
        world.StartWith(Quest);
        if(Surprise(seed)) world.ScheduleSpawn(slots[0] with {Pos=At(0,3),EnemyGroups=5},2);
        var d=new Director(1,data.Contacts,map,new(),CombatExperience.Empty(),null,trialRules:Eligible){FieldQuests=true};
        var first=Observe(world,0);
        d.Agenda.Commit(first,Quest,"контрольная задача");
        Require(SpinWait.SpinUntil(()=>{d.Warm(first);return d.Ground(first)!=null;},TimeSpan.FromSeconds(8)),
            $"missing terrain for {seed}");
        return new(world,d,map,seed,System.Text.Json.JsonSerializer.Serialize(first),new(data,first));
    }

    private static bool Surprise(int seed)=>seed==808001 || seed>=FirstComparison && seed%8==0;

    // This synthetic unarmed profile has no market and can never equip gear.
    // Ordinary TrialInventory supplies a worn-slot array only with a market.
    private static Snapshot Observe(TrialWorld world,int seq)
    {
        var frame=world.Observe(seq);
        return frame with {Bag=frame.Bag! with {Equipped=new int[18]}};
    }

    private sealed record Outcome(int Seed,string Arm,string End,bool Opened,int Rule,int Selected,int? Alternative,
        double? RuleEstimate,double? OtherEstimate,bool Switch,int MinHp,int EndHp,int MinMana,int EndMana,int SpentMana,
        int Added,int PeakAttackers,int Retreats,int Kills,int Bodies,int OpenedBodies,int Looted,int LostBodies,
        int Credited,bool Rewarded,int Xp,double Seconds,double XpPerHour,double Distance,int Ticks,int Issued,
        int Refused,double? FirstKill,double? Reaction,double? AddReaction);
    private sealed record Trace(ActionPlan Action,string Effect);
    private sealed record Trip(Outcome Metrics,DurationRow? Episode,List<Trace> Steps,string Start);

    private sealed class Events
    {
        internal Choice? First;
        internal DurationRow? Episode;
        internal int Peak,Issued,Retreats,MinMana=100;
        internal double? Attacked,Defended,Joined,Responded;
        internal readonly HashSet<ulong> Adds=[],Bodies=[],Opened=[],Looted=[];
        internal readonly List<Trace> Steps=[];
        private readonly Dictionary<ulong,int> receipts=[];

        internal void Read(Snapshot s,TrialWorld world)
        {
            MinMana=Math.Min(MinMana,s.Mana);
            int attackers=0;
            foreach(var mob in s.Units)
            {
                if(mob is {Dead:true,OwnLoot:true}) Bodies.Add(mob.Id);
                if(mob.Dead || !mob.Attacker) continue;
                attackers++;
                Attacked??=s.Time;
                if(mob.Id!=First?.Action.Id) {Adds.Add(mob.Id);Joined??=s.Time;}
            }
            Peak=Math.Max(Peak,attackers);
            foreach(var pair in receipts)
                if(s.Camp!.Coins>=pair.Value+7 && s.Units.All(m=>m.Id!=pair.Key)) Looted.Add(pair.Key);
            if(First!=null && Episode==null && Bodies.Contains(First.Action.Id))
                Finish(s,world,"kill");
        }

        internal void Finish(Snapshot s,TrialWorld world,string reason)
        {
            if(First==null || Episode!=null) return;
            var row=First.Before;
            double elapsed=Math.Round(s.Time-row.Time,3);
            bool killed=reason=="kill";
            Episode=row with {IssuedSeq=row.Seq,IssuedTime=row.Time,Result=new(reason,killed?elapsed:null,
                elapsed,world.MinHp,s.Mana,Adds.Count,!killed,killed?null:reason,(int)s.Xp!.Value,world.Progress)};
        }

        internal void Sent(Snapshot s,Receipt receipt)
        {
            var action=receipt.Command;
            Steps.Add(new(action,receipt.Effect));
            if(!receipt.Issued) return;
            Issued++;
            if(action.Op==Op.Escape) Retreats++;
            if(s.Combat && receipt.Effect is "heal" or "cast" or "melee" or "stomp" or "cancel")
            {
                Defended??=s.Time;
                if(Joined!=null) Responded??=s.Time;
            }
            if(receipt.Effect=="interact" && Bodies.Contains(action.Id)) Opened.Add(action.Id);
            if(receipt.Effect=="loot")
            {
                Require(Opened.Contains(action.Id) && Bodies.Contains(action.Id),"foreign or unopened body");
                receipts.Add(action.Id,s.Camp!.Coins);
            }
        }

        internal Trip Complete(Scene scene,Snapshot s,Arm arm,string end,Func<DurationRow,double?>? bench)
        {
            var w=scene.World;
            Finish(s,w,end);
            // Score the immutable pre-shot snapshots only after the last simulated tick.
            // No model inference can delay an urgent command or mutate the executed plan.
            if(arm==Arm.Shadow && First!=null && bench!=null) First=Evaluate(First,bench);
            int xp=checked((int)s.Xp!.Value);
            bool paid=w.Paid.Contains(Quest) && s.Status(Quest)==Stage.Rewarded && s.Completed!.Contains(Quest);
            Require(w.BadCommands==0 && w.Kills==Bodies.Count && w.Progress is 0 or 1 &&
                (end!="reward" || paid && w.Progress==1),"unverified kill, progress or reward");
            var stats=new Outcome(scene.Seed,arm.ToString(),end,First!=null,First?.RuleEntry??0,
                First?.Before.Input.Entry??0,First?.Alternative,First?.RuleEstimate,First?.OtherEstimate,
                First?.Switch??false,w.MinHp,s.Hp,MinMana,s.Mana,w.SpentMana,Adds.Count,Peak,Retreats,w.Kills,
                Bodies.Count,Opened.Count,Looted.Count,Bodies.Count-Looted.Count,w.Progress,paid,xp,s.Time,
                xp*3600/s.Time,w.Distance,Steps.Count,Issued,w.Denied,Episode?.Result.Seconds,
                Defended-Attacked,Responded-Joined);
            return new(stats,Episode,Steps,scene.Start);
        }
    }

    private static Trip Play(int seed,Arm arm,Func<DurationRow,double?>? bench)
    {
        var scene=Create(seed);
        var world=scene.World;
        var events=new Events();
        using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
        for(int tick=1; ;tick++)
        {
            world.Advance(tick*.1,.1);
            var s=Observe(world,2*tick-1);
            scene.Proof.Observe(s,world);
            events.Read(s,world);
            if(world.Dead || world.Won || tick==600)
                return events.Complete(scene,s,arm,world.Dead?"death":world.Won?"reward":"timeout",bench);
            var action=scene.Driver.Step(s);
            if(action.Op==Op.Stop) return events.Complete(scene,s,arm,"stop",bench);
            Choice? selected=null;
            if(events.First==null && action is {Op:Op.Cast,Forecast:not null})
            {
                selected=Opening(scene,s,action,arm,bench);
                action=selected.Action;
            }
            var fresh=Observe(world,2*tick);
            var receipt=lane.Run(s,fresh,new(s.Seq,action,0),0,false,a=>world.Apply(s,a),()=>fresh.Time);
            if(selected!=null)
            {
                Require(receipt.Issued && receipt.Effect=="cast" && FieldSafety.Opening(fresh,action) &&
                    FieldSafety.Allowed(fresh,action),$"opening not issued {seed}: {receipt.Effect}");
                events.First=selected;
            }
            events.Sent(s,receipt);
        }
    }
}
