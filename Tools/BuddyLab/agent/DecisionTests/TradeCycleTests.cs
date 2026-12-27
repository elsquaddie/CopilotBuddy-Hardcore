using System.Text.Json;

internal static partial class ExpeditionTests
{
    private enum Fork { Regular, NoGrowth, LostTeacher, Ambush, Delay, Material, Missing, NewMenu, Cancel, Patrol,
        Full, Alternate, LateSkill, Reversed, Plated, Eating, Consumed, PaidHit, SecondGain, Delayed }
    private sealed record StockRun(double Seconds,double Distance,int Low,uint XP,int Work,int Reward,
        int Level,int Cap,int Lessons,int Stock,int Cook,int Eaten,bool Fed,int Left,int Copper,int Duplicates,
        int Lost,int Missed,int Empty,int Dispatches,int Defense,int Resumed,int Proofs);

    private static StockRun StockTrip(int variant,int seed,bool enabled,Fork scenario=Fork.Regular,bool trace=false,
        Action<Snapshot,ActionPlan>? probe=null)
    {
        var f=Create(variant);
        int q=f.Quests[2];
        var work=f.Data.Goals.Where(g=>g.Quest==q).ToList();
        bool shared=scenario==Fork.Material;
        if(shared) work.Add(new(q,5503,0,1,[],[f.Objects[0]],[f.West]));
        var spec=f.Data.Spec with {Quests=[q]};
        var data=new TrialData(spec,new([],[],[],[]),[..work],f.Data.Map,placements:[f.Data.Contacts[2]],
            rewards:new Dictionary<int,int>{{q,120}});
        var world=new TrialWorld(data,seed,f.Paths,true){Outdoors=true};
        world.StartWith(q);
        var map=f.Paths.Map(f.Camp,f.West,1);
        Point At(float t)=>map.Ground(f.Camp with {X=f.Camp.X+(f.West.X-f.Camp.X)*t,Y=f.Camp.Y+(f.West.Y-f.Camp.Y)*t});
        var materials=new Dictionary<int,int>{{5503,shared?3:2},{1179,20}};
        using var fixture=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Paths.Root,"scenarios","village-trials.json")));
        var chosen=fixture.RootElement.GetProperty("Primary").EnumerateArray().Select(e=>e.GetInt32()).ToArray();
        var seller=new Shop(2501,6746,At(.69f),false,true,false,true);
        var tutor=new Shop(2502,3013,At(.46f),false,false,true,Trade:182);
        var node=new TradeNode(2510,variant==0?1617:1618,At(.22f),182,1,variant==0?765:2447,3);
        var kitchen=new TrialDish(185,75,75,6499,5525,1,[new(5503,1,0),new(159,1,0)],seller,new(1,159,25,5),
            160426,seller.Pos);
        if(scenario==Fork.SecondGain) kitchen=kitchen with {Value=74};
        TrialDish? second=null;
        if(scenario is Fork.Alternate or Fork.Reversed)
        {
            materials.Add(5467,2);
            second=kitchen;
            kitchen=kitchen with {Item=5474,Recipe=6414,Inputs=[new(5467,1,0)]};
            if(scenario==Fork.Reversed) (kitchen,second)=(second,kitchen);
        }
        var workshop=new TrialWorkshop(new(tutor,182,49,75,2366,2368,10,50,500,150),node,kitchen,chosen,
            StudyCatalog.ClassThrough(10),materials,1179,scenario==Fork.NoGrowth?.98:variant==0?.25:.70,second)
            {PaymentDelay=scenario==Fork.Delay?4.9:.8,WithholdOrder=scenario==Fork.Missing,Gathered=variant+1,
                DebitWhenEating=scenario==Fork.Consumed,AdvanceSecondCook=scenario==Fork.SecondGain,
                DeliveryDelay=scenario==Fork.Delayed?9.6:null,
                SkillDelay=scenario==Fork.LateSkill?1.1:0};
        world.StockWorkshop(workshop,15000);
        using var planner=new ExpeditionPlanner(TripMethods.Trial(data),new(180,600,36,10));
        var trades=enabled?new TripTrades(TradeGraph.Offline):null;
        using var lane=new ExecutionLane("trial-trade-"+Guid.NewGuid().ToString("N")){TrialTrade=TripTrades.Validate};
        var director=new Director(1,data.Contacts,data.Map,new(),CombatExperience.Empty(),null,trialRules:f.Rules)
            {FieldQuests=true,Expedition=planner,Trades=trades};
        var initial=world.Observe(0);
        var receiptXp=new TrialXpProof(data,initial);
        probe?.Invoke(initial,new(Op.Wait,"comparison",q));
        director.Agenda.Commit(initial,q,"accepted route");
        Require(SpinWait.SpinUntil(()=>{director.Warm(initial);return director.Ground(initial)!=null;},TimeSpan.FromSeconds(10)),"MMAP");
        var timer=new DecisionTiming();
        int credit=0,empty=0,checkpoint=world.Progress,offered=0,actions=0,resumed=0,defense=0,proofs=0;
        bool away=false,changed=false;
        int rejected=0,stocked=0,learned=0,partial=0,beforeCredits=0,idle=0,postClose=0;
        double firstAttack=-1,response=-1;
        string last="";
        Snapshot s=initial;
        for(int tick=1;tick<=2400 && !world.Dead;tick++)
        {
            if(scenario==Fork.LostTeacher && workshop.TeacherOpen) workshop.LostTeacher=true;
            if(scenario==Fork.Full && changed) {world.TrialSpace(spec.BagSlots);changed=false;}
            if(scenario==Fork.Ambush && workshop.Portions==1 && !world.Attacked) world.Ambush();
            if(!world.Attacked && (scenario==Fork.Plated && workshop.Portions==2 ||
                scenario is Fork.Eating or Fork.Consumed && Cmd(Op.EatBuff)==1 ||
                scenario==Fork.PaidHit && Cmd(Op.StockReagent)==1)) world.Ambush();
            world.Advance(tick*.1,.1);
            s=world.Observe(2*tick);
            receiptXp.Observe(s,world);
            // Do not allow one missing purchased unit to be hidden by a stale aggregate.
            int purchased=workshop.Stock(159),reserve=workshop.Stock(1179);
            Require(s.ItemUnits(159)==purchased && s.ItemUnits(1179)==reserve && reserve==20 &&
                s.Bag?.Water==purchased+reserve,"water stock diverged from individual item receipts");
            if(s.Combat && firstAttack<0) firstAttack=s.Time;
            if(s.Camp!.Coins==14500 && workshop.Lessons==0) learned++;
            if(s.Camp.Coins==14475 && workshop.Bought==0) stocked++;
            if(s.Camp.Coins==14475 && workshop.Bought==0 && s.Ui.Pane==Pane.None) postClose++;
            if(workshop.Portions==1 && s.ItemUnits(kitchen.Item)==1) partial++;
            if(s.Pos.Flat(f.Camp)>35) away=true;
            if(away && s.Pos.Flat(f.Camp)<8)
            {
                if(checkpoint==world.Progress) empty++;
                away=false;checkpoint=world.Progress;
            }
            int current=world.Progress-(shared?1:0);
            if(current>credit && trades?.Proofs.Count>0) resumed+=current-credit;
            credit=current;
            if(s.Status(q)==Stage.Rewarded) break;
            var a=timer.Decide(director,s);
            if(a.Op==Op.Wait) idle++;
            if(a.Trade!=null) probe?.Invoke(s,a);
            if(trades?.Proofs.Count>beforeCredits) {resumed=0;beforeCredits=trades.Proofs.Count;}
            if(planner.Calculation is {} pending) Require(pending.Wait(TimeSpan.FromSeconds(5)),"trade search deadline");
            if(planner.Active?.Leaf.Kind==TripKind.Profession) offered++;
            if(scenario==Fork.Patrol && rejected>0 && a.Op==Op.HarvestTrade)
                Require(world.Kills==1 && s.Calm && !s.LocalLoot && world.Issued.GetValueOrDefault(Op.TakeLoot)==1 &&
                    world.Issued.GetValueOrDefault(Op.HarvestTrade)==0 && s.Units.All(u=>!u.OwnLoot),
                    "returned to patrol before safety and loot");
            bool nodeEvent=a.Op==Op.HarvestTrade && rejected==0 && scenario is Fork.Patrol or Fork.Full;
            bool menuEvent=scenario==Fork.NewMenu && a.Op==Op.Learn;
            if(nodeEvent || menuEvent)
            {
                Require(rejected==0,"invalid command retried");
                if(scenario==Fork.Full) world.TrialSpace(0);
                if(scenario==Fork.Patrol) world.CrossNode(At(.24f),At(.28f));
                if(menuEvent) workshop.ChangeMenu=true;
                changed=true;
            }
            var fresh=world.Observe(s.Seq+1);
            if(scenario==Fork.Cancel && s.Camp.Coins==14475 && workshop.Bought==0)
            {
                Require(a.Op==Op.Wait,"payment had no outstanding wait");
                planner.Stop();lane.Cancel();
                int dispatch=0;
                var stop=director.Step(fresh);
                var halted=lane.Run(s,fresh,new(s.Seq,a,0),0,false,_=>{dispatch++;return "idle";});
                Require(stop.Op==Op.Stop && halted.Effect=="stopped" && dispatch==0,"manual stop behind payment");
                Console.WriteLine($"M07 manual stop during pending purchase issuedAfter={dispatch} paid={15000-s.Camp.Coins} "+
                    $"seconds={s.Time:F1} yards={world.Distance:F1} hp={world.MinHp} work={credit} reward={world.Paid.Length} {timer.Report()}");
                var observed=s.Camp.Professions!.Find(182)!;
                return new(s.Time,world.Distance,world.MinHp,s.Xp??0,credit,world.Paid.Length,
                    observed.Value!.Value,observed.Cap!.Value,
                    workshop.Lessons,workshop.Bought,workshop.Portions,workshop.Eaten,false,0,
                    15000-s.Camp.Coins,0,workshop.ProtectedLosses,0,empty,actions,defense,resumed,trades!.Proofs.Count);
            }
            var receipt=lane.Run(s,fresh,new(s.Seq,a,0),0,false,cmd=>world.Apply(s,cmd));
            var effect=receipt.Effect;
            if(nodeEvent || menuEvent)
            {
                Require(!receipt.Issued && effect=="stale","stale trigger reached adapter");
                if(menuEvent) Require(fresh.Camp!.Lessons.Single().Index!=a.Training!.Index &&
                    fresh.Camp.Lessons.Single().Price!=a.Training.Price,"menu did not change");
                world.Declined(receipt);
                rejected++;
            }
            else if(a.Trade!=null)
                Require(!FieldSafety.Allowed(s,a) && receipt.Issued,"trade escaped trial or invalid "+a.Op+" "+effect);
            timer.Applied(s,a,effect);
            if(a.Trade!=null) actions++;
            if(s.Combat && effect is "cast" or "melee" or "stomp" or "heal")
            {
                if(response<0) response=s.Time;
                defense++;
            }
            var key=$"{a.Op} {a.Reason} {effect} {s.Ui.Pane} job={planner.Active?.Leaf.Kind} requested={trades?.Proposed?.Step}";
            if(trace && planner.Active!=null && last!=key && planner.Last?.Best is {} best)
                Console.WriteLine($"route {string.Join('/',best.Stops.Select(x=>x.Leaf.Kind))} utility={best.Utility:F1} "+
                    $"other={planner.Last.Alternative?.Utility:F1} detail={string.Join('/',planner.Last.Refusals)}");
            if(trace && (key!=last || tick%100==0)) Console.WriteLine($" t={s.Time:F1} d={s.Pos.Flat(f.Camp):F1} {key}");
            last=key;
            if(a.Op==Op.Stop) break;
        }
        var known=s.Camp!.Professions!;
        int Cmd(Op op)=>world.Issued.GetValueOrDefault(op);
        int duplicates=Math.Max(0,Cmd(Op.Learn)-1)+Math.Max(0,Cmd(Op.StockReagent)-1);
        int missing=StudyCatalog.ClassThrough(s.Level).Except(known.Book!).Count();
        int loss=workshop.ProtectedLosses+Math.Max(0,20-workshop.Stock(1179));
        int copper=initial.Camp!.Coins-s.Camp.Coins;
        int skill=known.Find(182)!.Value!.Value,cap=known.Find(182)!.Cap!.Value;
        proofs=trades?.Proofs.Count??0;
        if(trades!=null) Console.WriteLine($"trades={trades.Attempts} refusals={string.Join('/',trades.Refusals)} "+
            $"effects={string.Join('/',trades.Proofs)} growth={trades.Growth} delayed={trades.LateGrowth}");
        var result=new StockRun(s.Time,world.Distance,world.MinHp,s.Xp??0,credit,world.Paid.Length,skill,cap,
            workshop.Lessons,workshop.Bought,workshop.Portions,workshop.Eaten,s.Camp.Kitchen!.Fed,
            workshop.Stock(scenario==Fork.Reversed?5474:kitchen.Item),
            copper,duplicates,loss,missing,empty,actions,defense,resumed,proofs);
        Console.WriteLine($"M07 {scenario}/{variant}/{seed} optional={enabled} {result} herb={workshop.Stock(node.Item)} "+
            $"water={s.Bag!.Water} skillCook={known.Find(185)!.Value} plannerTicks={offered} "+
            $"issued={Cmd(Op.Learn)}/{Cmd(Op.StockReagent)}/{Cmd(Op.Cook)} bad={world.BadCommands}/{world.Denied} "+
            $"blocked={rejected} pendingFrames={learned}/{stocked} afterClose={postClose} partialFrames={partial} "+
            $"kills={world.Kills} takes={Cmd(Op.TakeLoot)} waitSeconds={idle*.1:F1} {timer.Report()}");
        Console.WriteLine($"verified payments={receiptXp.Payments} rewardXp={receiptXp.QuestXp} killXp={receiptXp.KillXp}");
        Require(result is {Work:2,Reward:1,Low:>0,Duplicates:0,Lost:0,Missed:0} && receiptXp.Payments==1 &&
            receiptXp.QuestXp==120 && result.XP==receiptXp.KillXp+receiptXp.QuestXp &&
            world.BadCommands==0 && world.Denied==0,
            "trade interrupted A or lost protected stock");
        if(scenario is Fork.Ambush or Fork.Patrol or Fork.Plated or Fork.Eating or Fork.Consumed or Fork.PaidHit)
            Require(firstAttack>0 && response>=firstAttack && response-firstAttack<.5 && world.Kills==1 &&
                !s.Units.Any(u=>u.OwnLoot) && defense>0,"defense did not take priority");
        if(scenario is Fork.Patrol or Fork.Full or Fork.NewMenu) Require(rejected==1,"missed stale trigger");
        if(scenario==Fork.Delay) Require(learned>=47 && stocked>=47,"did not delay readback");
        if(scenario==Fork.Delayed) Require(postClose>=10 && trades!.Proofs.Count(x=>x=="reagent_paid")==1,
            "no late delivery after closure");
        if(scenario==Fork.Material) Require(workshop.Stock(5503)==0 && initial.Camp.Professions!.Committed![5503]==1 &&
            s.Camp.Professions!.Committed![5503]==0 && known.Find(185)!.Value==75,"closed quest item spent");
        if(scenario is Fork.Alternate or Fork.Reversed)
            Require(workshop.Stock(5503)==2 && workshop.Stock(5467)==0 && workshop.Stock(5525)==0 &&
                Cmd(Op.StockReagent)==0,"wrong formula");
        if(scenario==Fork.LostTeacher) Require(workshop.LostTeacher && Cmd(Op.VisitTrainer)==1,"no missing teacher");
        if(scenario==Fork.Patrol) Require(Cmd(Op.HarvestTrade)==1 && workshop.Harvests==1,"node not secured after defense");
        if(scenario==Fork.LateSkill) Require(trades is {Growth:1,LateGrowth:1} && workshop.Harvests==1,"late rank missing");
        if(scenario==Fork.Full) Require(workshop.Harvests==0 && workshop.Stock(node.Item)==0,"full bag was ignored");
        if(scenario==Fork.NoGrowth) Require(workshop.Harvests==1 && workshop.Stock(node.Item)>0 &&
            trades!.Proofs.Contains("node_material") && trades.Growth==0,"missing no-growth harvest");
        if(scenario==Fork.SecondGain) Require(trades is {Growth:2} && known.Find(185)!.Value==75,
            "one skill transition counted twice");
        if(scenario==Fork.Consumed) Require(Cmd(Op.EatBuff)==1 && !trades!.Proofs.Contains("fed_after_portion"),
            "ate again or credited missing aura");
        if(enabled && scenario==Fork.Regular)
        {
            Require(workshop.Stock(node.Item)==variant+1 && s.ItemUnits(node.Item)==variant+1 &&
                known.Book!.Contains(2368) && s.Bag.Water==23 && known.Find(185)!.Value==75 && trades!.Growth==1 &&
                workshop.Stock(159)==3 && workshop.Stock(1179)==20 && workshop.Stock(5503)==0 &&
                proofs==12 && offered>0 && world.Denied==0,"missing receipt");
            Console.WriteLine($"remaining water purchased={s.ItemUnits(159)} reserve={s.ItemUnits(1179)} total={s.Bag.Water}");
        }
        return result;
    }

    internal static void TradeCycle()
    {
        Pilot.UseLocalIndex();
        int good=0;
        foreach(int variant in new[]{0,1}) foreach(int seed in new[]{1301,1302})
        {
            var before=StockTrip(variant,seed,false);
            var after=StockTrip(variant,seed,true,trace:Environment.GetEnvironmentVariable("TRADE_TRACE")=="1");
            Console.WriteLine($"M07 pair={variant}/{seed} secondsAdded={after.Seconds-before.Seconds:F1} "+
                $"yardsAdded={after.Distance-before.Distance:F1} XP/h={3600*before.XP/before.Seconds:F1}->{3600*after.XP/after.Seconds:F1}");
            Require(before is {Level:49,Cap:75,Dispatches:0,Copper:0,Stock:0,Cook:0},"control contamination");
            if(after is {Level:50,Cap:150,Lessons:1,Stock:1,Cook:2,Eaten:1,Fed:true,Left:1,Copper:525,
                Resumed:2,Empty:0} && after.XP==before.XP && after.Low>=before.Low) good++;
        }
        Require(good==4,"missing herb, new rank, bought component, meal aura or return to A");
    }

    internal static void TradeRecovery()
    {
        Pilot.UseLocalIndex();
        List<string> errors=[];
        foreach(var scene in Enum.GetValues<Fork>().Where(x=>x>Fork.Regular && x<=Fork.LateSkill))
        {
            try
            {
                var x=StockTrip(0,1301,true,scene,Environment.GetEnvironmentVariable("TRADE_TRACE")==scene.ToString());
                bool meal=x is {Cook:2,Eaten:1,Fed:true,Left:1,Resumed:2};
                bool ok=scene switch
                {
                    Fork.NoGrowth or Fork.Full=>x is {Level:49,Cap:75,Lessons:0} && meal,
                    Fork.NewMenu or Fork.LostTeacher=>x is {Level:50,Cap:75,Lessons:0,Copper:25} && meal,
                    Fork.Missing=>x is {Level:50,Cap:75,Lessons:0,Copper:500,Stock:0,Cook:0,Resumed:2},
                    Fork.Alternate=>x.Stock==0 && meal,
                    Fork.Cancel=>x is {Reward:0,Stock:0,Copper:525},
                    _=>x is {Level:50,Cap:150,Lessons:1,Stock:1,Copper:525} && meal
                };
                Require(ok,scene+" wrong milestone");
            }
            catch(Exception ex) {errors.Add(scene.ToString());Console.WriteLine($"FAIL {scene} {ex.Message}");}
        }
        Require(errors.Count==0,"recovery "+string.Join(",",errors));
    }

    internal static void TradeInterrupted()
    {
        Pilot.UseLocalIndex();
        List<string> issues=[];
        foreach(var trigger in new[]{Fork.Reversed,Fork.Plated,Fork.Eating,Fork.Consumed,Fork.PaidHit,Fork.SecondGain,Fork.Delayed})
        {
            try
            {
                var x=StockTrip(0,1301,true,trigger,Environment.GetEnvironmentVariable("TRADE_TRACE")==trigger.ToString());
                Require(x is {Reward:1,Resumed:2,Lessons:1,Level:50,Cap:150,Cook:2,Left:1,Eaten:1} &&
                    x.Fed==(trigger!=Fork.Consumed) && (trigger==Fork.Reversed?
                        x.Copper==500 && x.Stock==0:x.Copper==525 && x.Stock==1),"interrupted meal or duplicate");
            }
            catch(Exception ex){issues.Add(trigger.ToString());Console.WriteLine($"FAIL {trigger} {ex.Message}");}
        }
        Require(issues.Count==0,"interruption "+string.Join(",",issues));
    }
}
