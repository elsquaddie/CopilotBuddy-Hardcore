// Independent counterexamples from the end-to-end review. Real admission and sender boundary,
// synthetic menu, clock, inventory and journal. No use of a live adapter.
internal static class OverlapProof
{
    private static Snapshot Initial()=>new Snapshot(1,1,default,Stage.Absent,Stage.Absent,[],new(),Level:6,
        Vitals:new(100,100,[new(5176,5177,9,1700,30)],false,false,false,0,false,MaxHealth:120),
        Journal:[new(31,Stage.Ready),new(32,Stage.Ready)],Completed:[],Work:[],Form:0)
        {ItemCounts=[],InventoryTracked=true};
    private static Snapshot Next(Snapshot s)=>s with {Seq=s.Seq+1,Time=s.Time+.05};
    private static Dialog Panel(int quest,int item)=>new(Pane.Reward,quest,Rewards:1,Choices:[new(1,item,1,true){Quantity=1}]);
    private static ActionPlan Claim(int quest,int item)=>new(Op.Claim,"claim",Quest:quest,Reward:1,Item:item);
    private static ExecutionLane Lane()=>new(Guid.NewGuid().ToString("N"),"audit");
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidDataException(message);
    }

    private static void History(bool reverse,bool same,int units,bool later)
    {
        int first=reverse?32:31,second=reverse?31:32;
        int item=same?411:412;
        var s=Initial() with {Ui=Panel(first,411)};
        var ledger=new EffectLedger();
        var rows=new List<Resolution>();
        void Issue(Snapshot before,ActionPlan order)
        {
            var live=Next(before);
            Check(FieldSafety.Allowed(before,order) && FieldSafety.Allowed(live,order),"inadmissible fixture");
            ledger.Start(new(before.Seq,order,"claim",live.Time),live);
        }
        Issue(s,Claim(first,411));
        var next=Next(Next(s)) with {Ui=Panel(second,item),Journal=[new(second,Stage.Ready)],Completed=[first]};
        rows.AddRange(ledger.Observe(next));
        Issue(next,Claim(second,item));
        var read=Next(Next(next)) with {Ui=new(),Journal=[],Completed=[first,second],ItemCounts=new(){{411,units}}};
        rows.AddRange(ledger.Observe(read));
        rows.AddRange(ledger.Observe(Next(read)));
        int count=rows.Count(r=>r.Result=="confirmed");
        int expected=same?(units==2?2:0):1;
        Console.WriteLine($"M02 replay reverse={reverse} shared={same} units={units} credited={count}/{expected}");
        Check(count==expected,"one physical arrival cannot prove two distinct payments");
        if(later)
        {
            var delivered=Next(Next(read)) with {Time=4.6,ItemCounts=new(){{411,2}}};
            rows.AddRange(ledger.Observe(delivered));
            Check(rows.Count(r=>r is {Result:"confirmed",Previous:"partial",Late:true})==2,
                "missing correction after second item");
        }
        else if(same && units==1)
        {
            var late=Next(Next(read)) with {Time=7.1};
            rows.AddRange(ledger.Observe(late));
            rows.AddRange(ledger.Observe(Next(late) with {Time=7.3}));
            Check(!rows.Any(r=>r.Result=="confirmed") && rows.Count(r=>r.Final && r.Result=="unknown")==2,
                "the first expired claim freed its evidence for the second");
        }
    }

    private static void Dispatch(int second)
    {
        using var lane=Lane();
        int sends=0;
        Receipt Send(Snapshot s,ActionPlan order)=>lane.Run(s,Next(s),new(s.Seq,order,5,Run:"audit"),
            50,false,_=>{sends++;return "claim";});
        var s=Initial() with {Ui=Panel(31,411)};
        Check(Send(s,Claim(31,411)).Issued,"first payment not issued");
        var held=Next(Next(s)) with {Ui=Panel(32,second),Journal=[new(32,Stage.Ready)],Completed=[31]};
        var late=Send(held,Claim(32,second));
        if(second==411)
        {
            Check(!late.Issued && late.Effect=="pending-readback" && sends==1,"ambiguous second issue");
            var delivered=Next(Next(held)) with {Time=21,ItemCounts=new(){{411,1}}};
            Check(Send(delivered,Claim(32,second)).Issued,"payment not released after actual arrival");
        }
        Check(sends==2,"distinct prize or late receipt suppressed");
        Console.WriteLine($"M02 dispatch second={second} waiting={late.Effect} total_issued={sends}");
    }
    internal static void Claims()
    {
        Pilot.UseLocalIndex();
        foreach(bool reverse in new[]{false,true})
        {
            History(reverse,true,0,false);
            History(reverse,true,2,false);
            History(reverse,false,1,false);
            History(reverse,true,1,false);
            History(reverse,true,1,true);
        }
        Dispatch(411);
        Dispatch(412);
        Stacks();
        CompetingLoot();
        SpecificSlot();
        Signals();
    }

    private static void Stacks()
    {
        var a=Claim(31,411);
        var b=Claim(32,411);
        Dialog Quote(int quest,int? n)=>new(Pane.Reward,quest,Rewards:1,Choices:[new(1,411,1,true){Quantity=n}]);
        var old=Initial() with {Ui=Quote(31,3),ItemCounts=new(){{411,2}}};
        var two=Next(old) with {Ui=new(),Journal=[new(32,Stage.Ready)],Completed=[31],ItemCounts=new(){{411,4}}};
        var three=Next(two) with {ItemCounts=new(){{411,5}}};
        Check(!ServiceEvidence.Confirmed(old,two,a) && ServiceEvidence.Confirmed(old,three,a),
            "partial stack was counted as the whole choice");
        int sent=0;
        using(var lane=Lane())
        {
            var changed=Next(old) with {Ui=Quote(31,2)};
            var r=lane.Run(old,changed,new(old.Seq,a,0,Run:"audit"),50,false,_=>{sent++;return "claim";});
            Check(!r.Issued && sent==0,"changed unit count");
        }
        foreach(int? quantity in new int?[]{null,3})
        {
            var first=old with {Ui=Quote(31,quantity)};
            var second=Next(first) with {Ui=Quote(32,1),Journal=[new(32,Stage.Ready)],Completed=[31]};
            var ledger=new EffectLedger();
            ledger.Start(new(first.Seq,a,"claim",first.Time),first);
            ledger.Start(new(second.Seq,b,"claim",second.Time),second);
            var received=Next(second) with {Ui=new(),Journal=[],Completed=[31,32],ItemCounts=new(){{411,5}}};
            Check(ledger.Observe(received).Count(r=>r.Result=="partial")==2,"ambiguous aggregate stack");
            var last=Next(received) with {ItemCounts=new(){{411,6}}};
            Check(ledger.Observe(last).Count(r=>r.Result=="confirmed")==(quantity==null?0:2),
                "bad split for quoted or unknown quantities");
        }
        Console.WriteLine("M02 prior=2 requested=3 incomplete=0 complete=1 menu_changed=0 combined=2 old_unknown=0");
    }

    private static void CompetingLoot()
    {
        foreach(bool same in new[]{true,false})
        {
            var source=Initial() with {Ui=Panel(31,411)};
            var body=new Actor(52,6,default,Dead:true,OwnLoot:true,Reach:true);
            var take=new ActionPlan(Op.TakeLoot,"body",Id:body.Id);
            var claim=Claim(31,411);
            var receipt=new Receipt(source.Seq,claim,"claim",source.Time);
            var ledger=new EffectLedger();
            var payments=new PendingPayments();
            ledger.Start(receipt,source);
            payments.Sent(source,receipt);
            var before=Next(source) with {Units=[body],Ui=new(Pane.Loot,LootId:52){LootItems=[same?411:412],LootSlots=1},
                Journal=[new(32,Stage.Ready)],Completed=[31],Xp=10};
            Check(ledger.Observe(before).Single().Result=="partial" && payments.Blocked(before,claim),
                "journal change cannot prove the item");
            var loot=new Receipt(before.Seq,take,"loot",before.Time);
            ledger.Start(loot,before);
            payments.Sent(before,loot);
            var read=Next(before) with {Ui=new(),Units=[],ItemCounts=new(){{411,1}}};
            var results=ledger.Observe(read).ToArray();
            Check(results.Count(r=>r.Seq==1 && r.Result=="confirmed")==(same?0:1) &&
                payments.Blocked(read,claim)==same,"loot incorrectly resolved reward");
            Console.WriteLine($"M02 loot shared={same} rewardHeld={payments.Blocked(read,claim)}");
        }
    }

    private static void SpecificSlot()
    {
        var body=new Actor(52,6,default,Dead:true,OwnLoot:true,Reach:true);
        var loot=Initial() with {Units=[body],Ui=new(Pane.Loot,LootId:52){LootItems=[411,412],LootSlots=2},
            Journal=[new(33,Stage.Active)],Work=[new(33,412,0,1,[6],[],[])]};
        var take=new ActionPlan(Op.TakeLoot,"targeted slot",Id:body.Id,Item:412);
        Check(FieldSafety.Allowed(loot,take) && FieldSafety.Allowed(Next(loot),take),"targeted loot not legal");
        var other=Next(loot) with {Ui=new(),Units=[],ItemCounts=new(){{411,1}}};
        var correct=Next(other) with {ItemCounts=new(){{411,1},{412,1}}};
        var ledger=new EffectLedger();
        ledger.Start(new(loot.Seq,take,"loot",loot.Time),loot);
        var unrelated=ledger.Observe(other).Count(r=>r.Result=="confirmed");
        var selected=ledger.Observe(correct).Count(r=>r.Result=="confirmed");
        var contested=RewardSelection.MayDeliver(loot,take,411);
        var partial=RewardSelection.MayDeliver(loot with {Ui=loot.Ui with {LootItems=[412]}},take with {Item=0},411);
        var legacy=loot with {Ui=loot.Ui with {LootItems=[412],LootSlots=null}};
        Check(RewardSelection.MayDeliver(legacy,take with {Item=0},411) &&
            RewardSelection.MayDeliver(loot,take with {Item=0},411) && RewardSelection.MayDeliver(loot,take,412),
            "unrecognised or shared slot lost its protection");
        Console.WriteLine($"M02 specific unrelated={unrelated} selected={selected} otherHeld={contested} unknownHeld={partial}");
        Check(unrelated==0 && selected==1 && !contested && partial,"mixed loot credited to the wrong source");
    }

    private static void Signals()
    {
        foreach(bool overlap in new[]{false,true})
        {
            var first=Initial() with {Combat=true,Target=4,Units=[new(4,11,new(5,0,0),5,Attacker:true,Health:44),
                new(5,12,new(-5,0,0),6,Attacker:true,Health:54)]};
            var ledger=new EffectLedger();
            ledger.Start(new(1,new(Op.Cast,"first",Id:4,Spell:5177),"cast",first.Time),first);
            var second=Next(first) with {Target=5,Time=3};
            if(overlap) ledger.Start(new(2,new(Op.Cast,"second",Id:5,Spell:5177),"cast",second.Time),second);
            var frame=Next(second) with {Signals=[new(5177,null,"interrupted")]};
            var results=ledger.Observe(frame).ToArray();
            Check(results.Count(r=>r.Evidence=="combat_log_interrupted")== (overlap?0:1),
                "unscoped interruption assigned by list order");
            if(!overlap) continue;
            Check(results.Count(r=>r is {Result:"unknown",Evidence:"ambiguous_interrupt",Final:false})==2,
                "ambiguous cast discarded without evidence");
            var fixedTarget=Next(frame) with {Signals=[new(5177,5,"damage")]};
            Check(ledger.Observe(fixedTarget).Single(r=>r.Result=="confirmed") is {Seq:2,Revision:2,Previous:"unknown"},
                "targeted evidence lost after ambiguous interrupt");
        }
        Console.WriteLine("M02 interrupt single=1 ambiguous_attributed=0 subsequent_targeted=1");
    }

    internal static void LastStop()
    {
        foreach(bool latch in new[]{true,false}) foreach(int at in new[]{0,1,2})
        {
            using var lane=Lane();
            var s=Initial() with {Moving=true};
            int reads=0,calls=0;
            bool stop=false;
            double Clock()
            {
                if(++reads==at) {stop=true;if(latch) lane.Cancel();}
                return 1.05;
            }
            Receipt Dispatch(Snapshot sent,Func<double> clock)=>lane.Run(sent,Next(sent),
                new(sent.Seq,new(Op.Halt,"stop"),5,Run:"audit"),50,false,_=>{calls++;return "halt";},
                clock,cancelled:()=>stop);
            var r=Dispatch(s,Clock);
            Console.WriteLine($"M01 cancelAt={at} latch={latch} calls={calls} effect={r.Effect}");
            if(at==0){Check(r.Issued && calls==1,"positive control");continue;}
            stop=false;
            var again=Dispatch(Next(Next(s)),()=>1.15);
            Check(calls==0 && r.Effect=="stopped" && again.Effect=="stopped","post-cancel dispatch");
        }
        using var delayed=Lane();
        var start=Initial() with {Moving=true};
        int samples=0,sends=0;
        var aged=delayed.Run(start,Next(start),new(start.Seq,new(Op.Halt,"stop"),5,Run:"audit"),
            220,false,_=>{sends++;return "halt";},()=>{samples++;return start.Time+.22;},
            cancelled:()=>{if(samples==2) Thread.Sleep(80);return false;});
        Console.WriteLine($"M01 delayed final callback effect={aged.Effect} expired={aged.AgeMs>250} sends={sends}");
        Check(aged.Effect=="stale" && sends==0 && aged.AgeMs>250,"slow veto after last clock");
    }
}
