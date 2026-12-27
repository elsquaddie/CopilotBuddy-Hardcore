internal static class EffectOwnershipTests
{
    private static readonly Snapshot Start=new(1,1,default,Stage.Absent,Stage.Absent,[],new(),
        Camp:new([],[],100,[]),Moving:true);
    private static readonly ActionPlan Halt=new(Op.Halt,"stop");
    private static readonly Actor Body=new(77,3,default,Dead:true,OwnLoot:true,Reach:true);
    private static readonly ActionPlan Loot=new(Op.Interact,"own",Id:Body.Id);
    private static readonly Snapshot Corpse=Start with {Units=[Body],BagUnits=10};
    private static int failed;

    private static void Check(bool ok,string name)
    {
        Console.WriteLine($"{(ok?"PASS":"FAIL")} {name}");
        if(!ok) failed++;
    }
    private static void Issue(EffectLedger ledger,Snapshot s,ActionPlan a,string effect,long? seq=null)=>
        ledger.Start(new(seq??s.Seq,a,effect,s.Time),s);
    private static Snapshot Next(Snapshot s,double dt=.1)=>s with {Seq=s.Seq+1,Time=s.Time+dt};

    private static void Motion()
    {
        var ledger=new EffectLedger();
        var frame=Start;
        for(int i=0;i<71;i++)
        {
            Issue(ledger,frame,Halt,"halt");
            frame=Next(frame,.02);
            if(i<70) _=ledger.Observe(frame).ToArray();
        }
        frame=frame with {Moving=false};
        var rows=ledger.Observe(frame).ToList();
        for(int i=0;i<71;i++)
        {
            frame=Next(frame,.02);
            rows.AddRange(ledger.Observe(frame));
        }
        Check(rows.Count(r=>r.Evidence=="halted")==1 && rows.Count==71,
            $"halt orders=71 repeated=70 observedAgain=71 effects={rows.Count(r=>r.Evidence=="halted")}");
        Issue(ledger,Start,Halt,"halt");
        Check(!ledger.Observe(Next(frame)).Any(),"closed seq cannot receive the same stop again");
        frame=Next(frame) with {Moving=true};
        _=ledger.Observe(frame).ToArray();
        Issue(ledger,frame,Halt,"halt");
        Check(ledger.Observe(Next(frame) with {Moving=false}).SingleOrDefault()?.Evidence=="halted",
            "another stop after movement resumes");
        var move=new ActionPlan(Op.Walk,"go",Point:new(10,0,0));
        var step=Next(Start) with {Pos=new(.4f,0,0)};
        ledger=new();
        Issue(ledger,Start,move,"walk");
        _=ledger.Observe(step).ToArray();
        Issue(ledger,step,move,"walk");
        var advanced=Next(step) with {Pos=new(.8f,0,0)};
        var progress=ledger.Observe(advanced).Concat(ledger.Observe(Next(advanced) with {Pos=new(1,0,0)})).ToArray();
        Check(progress.Count(r=>r.Evidence=="progress_yd")==1,"overlapping movement deltas");
    }

    private static void Spells()
    {
        var target=Body with {Dead=false,OwnLoot=false};
        var basis=Start with {Units=[target],Vitals=new(100,100,[new(339,1062,10,0,30)],false,false,false,0,false)};
        var cast=new ActionPlan(Op.Cast,"control",Id:target.Id,Spell:1062);
        var rooted=Next(Next(basis)) with {Units=[target with {Rooted=true}]};
        var ledger=new EffectLedger();
        Issue(ledger,basis,cast,"cast");
        Issue(ledger,Next(basis),cast,"cast");
        Check(ledger.Observe(rooted).Count(r=>r.Result=="confirmed")==1,"one aura for two casts");
        ledger=new();
        Issue(ledger,basis,cast,"cast");
        Issue(ledger,Next(basis),cast,"cast");
        var signaled=rooted with {Signals=[new(1062,target.Id,"aura")]};
        Check(ledger.Observe(signaled).Count(r=>r.Result=="confirmed")==1,"combat signal and its aura");
        ledger=new();
        Issue(ledger,basis,cast,"cast");
        Issue(ledger,Next(basis),cast,"cast");
        var damaged=signaled with {Units=[target],Signals=[new(1062,target.Id,"damage")]};
        var effects=ledger.Observe(damaged).Concat(ledger.Observe(damaged)).ToArray();
        Check(effects.Count(r=>r.Result=="confirmed")==1,"one signal on a repeated frame");
    }

    private static void Looting()
    {
        var ledger=new EffectLedger();
        Issue(ledger,Corpse,Loot,"interact");
        var gone=Next(Corpse) with {Units=[]};
        Check(!ledger.Observe(gone).Any(),"disappearance gives no credit");
        var late=Next(gone,3.05);
        var timeout=ledger.Observe(late).ToArray();
        var paid=Next(late) with {Camp=late.Camp! with {Coins=102}};
        var correction=ledger.Observe(paid).ToArray();
        Check(timeout is [{Result:"unknown",Revision:1,Final:false}] && correction is
            [{Result:"confirmed",Evidence:"loot_received",Revision:2,Previous:"unknown",Late:true,Final:true}],
            "late autoloot coins correct an unknown result");
        Check(!ledger.Observe(Next(paid)).Any() && !ledger.End("stopped").Any(),"late change has one owner");
        ledger=new();
        Issue(ledger,Corpse,Loot,"interact");
        var partial=Next(Corpse) with {BagUnits=11};
        var first=ledger.Observe(partial).ToArray();
        var closed=ledger.Observe(Next(partial) with {Units=[]}).ToArray();
        Check(first is [{Result:"partial",Revision:1,Final:false}] && closed is
            [{Result:"confirmed",Previous:"partial",Revision:2,Final:true}],"partial stack then completion");
        ledger=new();
        Issue(ledger,Corpse,Loot,"interact");
        Check(!ledger.Observe(gone with {Slots=0}).Any(),"slot change alone is not loot");
        ledger=new();
        var a=Corpse with {Units=[Body,Body with {Id=88}]};
        Issue(ledger,a,Loot,"interact");
        Issue(ledger,Next(a),Loot with {Id=88},"interact");
        var both=ledger.Observe(Next(Next(a)) with {Units=[],BagUnits=11}).ToArray();
        Check(both.Length==2 && both.All(r=>r.Result=="unknown"),"two bodies, one ambiguous stack");
    }

    private static void Bodies()
    {
        var empty=Next(Corpse,3.1) with {Units=[Body with {OwnLoot=false,Exhausted=true}]};
        var ledger=new EffectLedger();
        Issue(ledger,Corpse,Loot,"interact");
        Check(ledger.Observe(empty).SingleOrDefault() is {Result:"empty",Evidence:"loot_empty"},
            "explicitly exhausted body without gain");
        var full=Corpse with {Slots=0};
        ledger=new();
        Issue(ledger,full,Loot,"interact");
        Check(ledger.Observe(Next(full,3.1)).SingleOrDefault() is
            {Result:"unknown",Evidence:"loot_no_capacity",Final:false},"no slot is not an empty body");
        var over=Next(Next(full,3.1),3) with {Units=[],Camp=full.Camp! with {Coins=108}};
        Check(ledger.Observe(over).SingleOrDefault() is {Result:"unknown",Final:true,Previous:"unknown"},
            "coins outside late window");

        var work=new QuestPart(11,22,0,1,[Body.Entry],[],[]);
        var quest=full with {Work=[work,work with {Quest=12}],OpenStacks=[22],ItemCounts=new(){{22,7}}};
        ledger=new();
        Issue(ledger,quest,Loot,"interact");
        var credited=Next(quest) with {Units=[],ItemCounts=new(){{22,8}},
            Work=quest.Work!.Select(w=>w with {Current=1}).ToArray()};
        Check(ledger.Observe(credited).SingleOrDefault()?.Evidence=="loot_received" &&
            credited.Work!.Sum(w=>w.Current)==2,"one stack with zero slots and two quest credits");
        var window=Corpse with {Ui=new(Pane.Loot,LootId:Body.Id){LootItems=[22]},ItemCounts=[]};
        var take=Loot with {Op=Op.TakeLoot};
        var other=Next(window) with {Ui=new(),Units=[],BagUnits=11,ItemCounts=new(){{23,1}}};
        ledger=new();
        Issue(ledger,window,take,"loot");
        Check(!ledger.Observe(other).Any(),"another item cannot prove the open stack");
        Check(ledger.Observe(Next(other) with {ItemCounts=new(){{22,1}}}).SingleOrDefault()?.Result=="confirmed",
            "the selected stack arrived");
        ledger=new();
        Issue(ledger,Corpse,Loot,"interact");
        var alive=Next(Corpse) with {Units=[Body with {Dead=false,OwnLoot=false}]};
        Check(ledger.Observe(alive).SingleOrDefault() is {Result:"unknown",Evidence:"loot_invalidated"},
            "observed respawn invalidates the previous life");
        var newBody=Next(alive) with {Units=[Body]};
        Issue(ledger,newBody,Loot,"interact");
        Check(ledger.Observe(Next(newBody) with {Units=[],BagUnits=11}).SingleOrDefault() is
            {Result:"confirmed",Seq:3},"new life can own new loot");
        ledger=new();
        Issue(ledger,Corpse,Loot with {Identity=new(4,1,1,1)},"interact");
        Issue(ledger,Next(Corpse),Loot with {Identity=new(4,1,2,2)},"interact");
        var lives=ledger.Observe(Next(Next(Corpse)) with {Units=[],BagUnits=11}).ToArray();
        Check(lives.Any(x=>x is {Seq:1,Result:"unknown"}) &&
            lives.Count(x=>x is {Seq:2,Result:"confirmed"})==1,"new life after a skipped respawn frame");
    }

    private static void Payments()
    {
        var pack=new WaterPack(1,159,25,5);
        var order=new ActionPlan(Op.StockWater,"purchase",Id:33,Item:pack.Item,Pack:pack);
        var start=Start with {Bag=new(false,"",159,false,null,0,Water:5),ItemCounts=new(){{159,5}},
            Ui=new(Pane.Merchant),Camp=Start.Camp! with {Shops=[new(33,3,default,true,true,false)],Water=[pack]}};
        var paid=Next(start) with {Bag=start.Bag! with {Water=10},Camp=start.Camp! with {Coins=75},
            ItemCounts=new(){{159,10}}};
        var ledger=new EffectLedger();
        Issue(ledger,start,order,"StockWater");
        var other=paid with {ItemCounts=new(){{159,5},{1179,5}}};
        Check(!ledger.Observe(other).Any(r=>r.Result=="confirmed"),"wrong water ID despite price and total");
        Check(ledger.Observe(Next(paid)).SingleOrDefault()?.Evidence=="stock_paid","quoted water arrives");
        ledger=new();
        Issue(ledger,start,order,"StockWater");
        var p1=ledger.Observe(paid).ToArray();
        Issue(ledger,start,order,"StockWater");
        var p2=ledger.Observe(Next(paid)).ToArray();
        Check(p1.Concat(p2).Count(r=>r.Result=="confirmed")==1,"closed payment repeated across frames");
        ledger=new();
        Issue(ledger,start,order,"StockWater");
        Issue(ledger,Next(start),order,"StockWater");
        var p3=ledger.Observe(Next(paid)).ToArray();
        Check(p3.Count(r=>r.Result=="confirmed")==1 && p3.Count(r=>r.Result=="unknown")==1,
            "overlapping water purchases");
        ledger=new();
        Issue(ledger,start,order,"StockWater");
        var delayed=Next(start,3.1);
        Check(ledger.Observe(delayed).SingleOrDefault() is {Result:"unknown",Final:false} &&
            ledger.Observe(paid with {Seq=3,Time=4.5}).SingleOrDefault() is
                {Result:"confirmed",Revision:2,Previous:"unknown",Late:true},"late exact payment");
        Check(!ServiceEvidence.Confirmed(start,paid with {Camp=start.Camp},order) &&
            !ServiceEvidence.Confirmed(start,paid with {ItemCounts=null},order) &&
            !ServiceEvidence.Confirmed(start,paid with {ItemCounts=new(){{159,9}}},order),
            "missing price, lost item map, wrong quantity");
        var lesson=new Lesson(1,321,"course",25);
        var train=new ActionPlan(Op.Learn,"lesson",Id:44,Training:lesson);
        var teacher=Start with {Ui=new(Pane.Trainer),Camp=new([new(44,4,default,true,false,true)],[],100,
            [lesson],true){KnownLessonTokens=[]}};
        var taught=Next(teacher) with {Camp=teacher.Camp! with {Lessons=[],Coins=75,KnownLessonTokens=[999]}};
        ledger=new();
        Issue(ledger,teacher,train,"Learn");
        Check(!ledger.Observe(taught).Any(r=>r.Result=="confirmed"),"unrelated learned rank");
        var learned=Next(taught) with {Camp=taught.Camp! with {KnownLessonTokens=[321]}};
        Check(ledger.Observe(learned).SingleOrDefault()?.Evidence=="lesson_known","exact paid rank");
        ledger=new();
        Issue(ledger,teacher with {Camp=teacher.Camp! with {KnownLessonTokens=null}},train,"Learn");
        var legacy=taught with {Camp=taught.Camp! with {KnownLessonTokens=null}};
        Check(ledger.Observe(legacy).SingleOrDefault() is {Result:"partial",Evidence:"trainer_offer_removed"},
            "legacy offer removal is indirect");
    }

    private static void Rewards()
    {
        var reward=new ActionPlan(Op.Claim,"reward",Quest:31,Reward:1,Item:411);
        var before=Start with {Ui=new(Pane.Reward,31,Rewards:1,Choices:[new(1,411,1,true)]),
            Journal=[new(31,Stage.Ready)],Completed=[],ItemCounts=[]};
        var journal=Next(before) with {Ui=new(),Journal=[],Completed=[31],ItemCounts=new(){{412,1}}};
        var ledger=new EffectLedger();
        Issue(ledger,before,reward,"claim",seq:9007199254741011L);
        Check(!ledger.Observe(journal).Any(r=>r.Result=="confirmed"),"journal alone cannot prove item reward");
        var received=Next(journal) with {ItemCounts=new(){{411,1}}};
        Check(ledger.Observe(received).SingleOrDefault() is {Seq:9007199254741011L,Result:"confirmed",
            Evidence:"rewarded",Previous:"partial",Revision:2},
            "chosen item with actual command seq");
        Check(!ServiceEvidence.Confirmed(before,received with {Journal=before.Journal},reward) &&
            !ServiceEvidence.Confirmed(before,received,reward with {Reward=2}) &&
            !ServiceEvidence.Confirmed(before,received with {ItemCounts=null},reward),
            "missing journal, wrong choice, missing item map");
        var direct=before with {Ui=new(Pane.Reward,31,DirectReward:true),Journal=[]};
        Check(ServiceEvidence.Confirmed(direct,journal,reward with {Item=0,Reward=0}),
            "direct reward without a selectable item");
    }

    private static void Boundaries()
    {
        var ledger=new EffectLedger();
        Issue(ledger,Start,Halt,"stale");
        Check(!ledger.Observe(Next(Start) with {Moving=false}).Any(),"dropped order has no effect");
        ledger=new();
        Issue(ledger,Start,Halt,"halt");
        Check(!ledger.Observe(Start with {Moving=false}).Any() &&
            !ledger.Observe(Next(Start) with {Moving=false,Time=double.NaN}).Any() &&
            ledger.Observe(Next(Start) with {Moving=false,Map=2}).SingleOrDefault()?.Result=="unknown",
            "stale, invalid and cross-map observations");
        ledger=new();
        Issue(ledger,Corpse,Loot,"interact");
        _=ledger.Observe(Next(Corpse) with {BagUnits=11}).ToArray();
        Check(ledger.End("cancelled").SingleOrDefault() is
            {Result:"cancelled",Previous:"partial",Revision:2,Final:true} &&
            !ledger.End("cancelled").Any(),"end preserves prior evidence exactly once");
    }

    internal static void Run()
    {
        failed=0;
        Motion();
        Spells();
        Looting();
        Bodies();
        Payments();
        Rewards();
        Boundaries();
        if(failed>0) throw new InvalidDataException($"Effect ownership failures: {failed}");
    }
}
