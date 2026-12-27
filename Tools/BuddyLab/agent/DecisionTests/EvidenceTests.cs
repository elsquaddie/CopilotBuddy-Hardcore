using System.Text.Json;

internal static class EvidenceTests
{
    private static readonly List<string> failures=[];
    private static void Check(bool ok,string msg){if(!ok) failures.Add(msg);}
    private static Snapshot Town(long seq=1)=>new(seq,seq,Pilot.Origin,Stage.Absent,Stage.Absent,[],new(Pane.Merchant),
        Level:6,Journal:[new(91,Stage.Ready)],Work:[],Completed:[],Bag:new(false,"",0,false,null,0,Water:0),
        Camp:new([new(70,1,Pilot.Origin,true,true,false)],[],200,[],true,[])){ItemCounts=[]};

    private static void Transactions()
    {
        var pack=new WaterPack(2,159,25,5);
        var buy=new ActionPlan(Op.StockWater,"stock",Id:70,Item:159,Pack:pack);
        var prize=new ActionPlan(Op.Claim,"claim",Quest:91,Item:890,Reward:1);
        using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"),"run");
        int pays=0,claims=0;
        Receipt Send(Snapshot input,ActionPlan order)
        {
            var f=input with {Seq=input.Seq+1,Time=input.Time+.05};
            return lane.Run(input,f,new(input.Seq,order,0,Run:"run"),50,false,a=>{
                if(a.Op==Op.StockWater){pays++;return "StockWater";}
                if(a.Op==Op.Claim){claims++;return "claim";}
                return "idle";
            });
        }
        var first=Send(Town(),buy);
        var incomplete=Town() with {InventoryTracked=true,ItemCounts=null};
        var unverifiable=incomplete with {Seq=2,Time=2,Camp=incomplete.Camp! with {Coins=175},
            Bag=incomplete.Bag! with {Water=5}};
        Check(!ServiceEvidence.Confirmed(incomplete,unverifiable,buy) &&
            new PendingPayments().Blocked(incomplete,buy),"failed inventory probe treated as legacy");
        var retry=Send(Town(3),buy with {Id=71});
        var other=Town(6) with {Camp=Town().Camp! with {Coins=175},Bag=Town().Bag! with {Water=5},
            ItemCounts=new(){{1179,5}}};
        var wrong=Send(other,buy);
        var paid=other with {Seq=9,Time=9,ItemCounts=new(){{159,5}}};
        var next=Send(paid,buy);
        Console.WriteLine($"payments first={first.Effect} delayed={retry.Effect} wrong={wrong.Effect} afterEvidence={next.Effect} calls={pays}");
        Check(first.Issued && !retry.Issued && !wrong.Issued && next.Issued && pays==2,"delayed or wrongly attributed purchase");
        Check(FieldProgress.Dropped(other with {Last=retry}),"pending readback charged as rejection");
        Snapshot Reward(long seq)=>Town(seq) with {Ui=new(Pane.Reward,91,Rewards:1,Choices:[new(1,890,5,true)])};
        var gift=Send(Reward(11),prize);
        var duplicate=Send(Reward(19),prize);
        var changed=Send(Reward(21),prize with {Item=891});
        Check(gift.Issued && !duplicate.Issued && !changed.Issued && claims==1,"late double reward");
        Console.WriteLine($"reward delays 8s/10s first={gift.Effect} late={duplicate.Effect} switched={changed.Effect} calls={claims}");
    }
    private static void Schema()
    {
        const ulong id=18446744073709551013UL;
        var shot=new ActionPlan(Op.Cast,"test",Id:id,Spell:5177){Identity=new(87,3,5,1)};
        var s=Town(11);
        var r=new Receipt(s.Seq,shot,"target",s.Time+.08);
        JsonElement Describe(Receipt x)=>JsonSerializer.SerializeToElement(DecisionV2.Describe(s,x,"session","actor",80));
        var row=Describe(r);
        Check(row.GetProperty("target_id").GetString()==id.ToString(),"lost GUID");
        Check(!row.GetProperty("sent").GetBoolean() && !row.GetProperty("accepted").GetBoolean(),"target as cast");
        Check(row.GetProperty("schema_version").GetInt32()>=3 && row.TryGetProperty("objective_revision",out _) &&
            row.TryGetProperty("episode_id",out _) && row.TryGetProperty("life_id",out _) &&
            row.TryGetProperty("receipt_id",out _) && row.GetProperty("attempt_id").ValueKind==JsonValueKind.Null,
            "missing identity");
        Check(Describe(r with {Effect="cast"}).TryGetProperty("attempt_id",out var attempt) &&
            attempt.ValueKind==JsonValueKind.String,"no attempt");
    }
    private static void LinkedInput()
    {
        var s=Town(10) with {Ui=new(),Journal=[new(91,Stage.Active)],View=new(8,30,10,0,0,0,0,0,0,false)};
        var a=new ActionPlan(Op.Walk,"walk",91,Point:Pilot.Origin with {X=Pilot.Origin.X+1});
        var reply=new Answer(s.Seq,a,5,s.View,Agenda:new(91,Stage.Active,1,"here",[]),Run:"one");
        var root=Path.Combine(Paths.Root,"builds","offline","archive-pair-test.jsonl");
        string Entry(string session,Snapshot f,Answer? answer=null,string? effect=null)=>
            JsonSerializer.Serialize(new {session,mode="f31",frame=f,answer,effect});
        var end=s with {Seq=13,Time=10.15,Last=new(10,a,"walk",10.12)};
        File.WriteAllLines(root,[Entry("one",s),Entry("one",s with {Seq=11,Time=10.06}),
            Entry("one",end,reply,"walk"),Entry("one",end with {Seq=14,Time=10.2},reply,"walk")]);
        var report=FieldReview.Replay(root);
        Console.WriteLine($"delayed answer.Seq=10 observed=13 then repeated=14 samples={report.Samples} gaps={report.Gaps}");
        Check(report.Samples==1,"delayed command lost/doubled");
        File.WriteAllLines(root,[Entry("one",s),Entry("two",s),Entry("two",end,reply,"walk")]);
        Check(FieldReview.Replay(root).Samples==0,"joined previous session");
        File.WriteAllLines(root,[Entry("one",s),Entry("one",end with {Last=new(10,a with {Op=Op.Gather},"walk",10.12)},reply,"walk")]);
        Check(FieldReview.Replay(root).Samples==0,"joined wrong operation");
        var proposals=new ProposalWindow();
        var reward=new ActionPlan(Op.Claim,"reward",Quest:91,Item:890,Reward:1);
        proposals.Keep(8,reward);
        proposals.Keep(9,a);
        proposals.Keep(10,a);
        var delivered=new Receipt(8,reward,"claim",10);
        Check(!proposals.Accept(delivered with {Command=reward with {Quest=92}},10) &&
            proposals.Accept(delivered,10) && !proposals.Accept(delivered,10) &&
            !proposals.Accept(new(9,a,"walk",10),10) && proposals.Accept(new(10,a,"walk",10),10),
            "late service, wrong task, old or duplicate tactical receipt");
        var bag=new BagState(1,6,80,21,0,0,16,2,80);
        var bagOrder=new ActionPlan(Op.BuyBag,"bag",Id:70,Item:1,Pouch:bag);
        proposals.Keep(12,bagOrder);
        Check(!proposals.Accept(new(12,bagOrder with {Pouch=bag with {Price=50}},"BuyBag",2),12) &&
            proposals.Accept(new(12,bagOrder,"BuyBag",2),12),"different bag price closed proposal");
    }
    private static void Observations()
    {
        Check(InventoryEvidence.Counts("159:5,1179:4,159:2",11) is {} counts && counts.Count==2 &&
            counts[159]==7 && counts[1179]==4,"count split stacks");
        Check(InventoryEvidence.Counts(null,0)==null && InventoryEvidence.Counts("159:2",4)==null &&
            InventoryEvidence.Counts("159:0",0)==null && InventoryEvidence.Counts("",0)?.Count==0,
            "partial inventory treated as complete");
        Check(InventoryEvidence.Token("А","1")==470078353 &&
            InventoryEvidence.Token("А","1")!=InventoryEvidence.Token("А","2"),"localized lesson rank");
        var a=new QuestPart(22,159,0,2,[5,6],[],[]);
        var b=a with {Quest=23,Current=1};
        var before=Town(20) with {Work=[a,b],Xp=2980,NextXp=3000};
        var after=before with {Seq=21,Time=20.2,Level=7,Xp=30,Work=[
            b with {Current=2,Creatures=[]},a with {Current=1,Creatures=[6,5]}]};
        var delta=ProgressDelta.Between(before,after);
        Check(delta.Count(d=>d.Kind=="work" && d.Units==1)==2 && delta.Single(d=>d.Kind=="xp").Units==50,
            "shared credit, reorder and rollover");
        Check(!ProgressDelta.Between(before with {Work=[a with {Item=0}]},
            after with {Work=[a with {Item=0,Current=1,Creatures=[7]}]})
            .Any(d=>d.Kind=="work"),"wrong objective credited");
        var episode=new FieldEpisodes();
        episode.Observe(before,22);
        var first=episode.Describe(before,new(Op.Wait,"idle")).Identity!;
        episode.Observe(after,22);
        var next=episode.Describe(after,new(Op.Wait,"idle")).Identity!;
        Check(first.Primary==22 && next.Revision>first.Revision,"objective revision missing");
        Console.WriteLine("inventory complete/partial, localized lesson, 2 work credits, 50 XP across level, revisions");
    }
    private static void CombatEvidence()
    {
        var actor=new Actor(10,45,Pilot.Origin,Level:6,Health:200,Hostile:true);
        var v=new Vital(150,150,[new(5176,5176,15,1400,30)],false,false,false,0,false,MaxHealth:200);
        Encounter Finish(int hp,CombatTotals? a,CombatTotals? b,long lost=0)
        {
            var model=CombatExperience.Empty();
            var s=Town() with {Vitals=v,Units=[actor],CombatTotals=a,LostSignals=0,HealthPoints=200};
            model.Observe(s);
            var fight=s with {Seq=2,Time=1.4,Combat=true,Units=[actor with {Attacker=true}],
                Hp=hp,HealthPoints=hp*2,CombatTotals=b,LostSignals=lost};
            model.Observe(fight);
            return model.Observe(fight with {Seq=3,Time=2,Combat=false,Units=[actor with {Dead=true,OwnLoot=true}]})!;
        }
        var hit=new CombatTotals(Damage:22,DamageEvents:1);
        var miss=Finish(89,new(),new());
        var mixed=Finish(94,new(),hit with {HealEvents=1,SelfHealing=10});
        Check(!miss.CostReliable && miss.HealthLost==11 && !Finish(100,null,null).CostReliable &&
            !Finish(100,new(),new()).CostReliable,"missing or zero counters taught perfect fight");
        Check(!Finish(89,hit,new()).CostReliable && !Finish(89,new(),hit,1).CostReliable,"counter drop/reset");
        Check(Finish(89,new(),hit).CostReliable && mixed.CostEvidence=="mixed" && mixed.HealthLost==6,
            "damage/heal mixed with health deficit");
        Check(Finish(30,null,null) is {Dangerous:true,CostReliable:false},"lost risk evidence");
        Console.WriteLine($"combat zero={miss.CostEvidence} observedDeficit={miss.HealthLost} mixed={mixed.CostEvidence} " +
            $"observedDeficit={mixed.HealthLost} reset/drop/absent excluded, danger retained");
    }
    internal static void Run()
    {
        failures.Clear();
        Transactions();
        Schema();
        LinkedInput();
        Observations();
        CombatEvidence();
        if(failures.Count>0) throw new InvalidDataException(string.Join(" | ",failures));
        Console.WriteLine("M02 payment, reward, identity and input pairing passed");
    }
}
