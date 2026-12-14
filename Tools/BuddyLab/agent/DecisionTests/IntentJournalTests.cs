internal static class IntentJournalTests
{
    public static void Run()
    {
        const int quest=8123;
        Snapshot state=new(1,0,default,Stage.Rewarded,Stage.Rewarded,[],new(),
            Journal:[],Completed:[],Last:new(1,new(Op.Claim,"test",quest),"claim",0));
        void Expect(Snapshot sample,QuestStep? expected,string description,string? preferred=null)
        {
            var actual=IntentJournal.Read(sample,quest,preferred);
            if(actual!=expected)
                throw new InvalidOperationException($"{description}: expected {expected}, got {actual}");
        }

        Expect(state,new(quest,"accept",0,1,Stage.Absent),"disappeared after claim");
        Expect(state with {Journal=null},null,"missing journal");
        Expect(state with {Completed=null},null,"unknown history");
        Expect(state with {Completed=[quest]},new(quest,"turn-in",1,1,Stage.Rewarded),"confirmed reward");
        Expect(state with {Journal=[new(quest,Stage.Ready)]},new(quest,"turn-in",0,1,Stage.Ready),"ready after claim");
        Expect(state with {Journal=[new(quest,Stage.Failed)]},new(quest,"failed",0,0,Stage.Failed),"failed");
        Expect(state with {Journal=[new(quest,Stage.Active,true)]},new(quest,"turn-in",0,1,Stage.Active),"delivery");
        Expect(state with {Journal=[new(quest,Stage.Ready),new(quest,Stage.Active)]},null,"contradictory journal");
        Expect(state with {Journal=[new(quest,Stage.Ready)],Completed=[quest]},null,"contradictory reward");

        QuestPart item=new(quest,52,1,3,[1,2],[4],[]);
        QuestPart other=new(quest,78,0,3,[],[],[]);
        QuestPart kill=new(quest,0,0,5,[70],[],[]);
        var active=state with {Journal=[new(quest,Stage.Active)]};
        var first=new QuestStep(quest,"item:52",1,3,Stage.Active);
        var second=new QuestStep(quest,"item:78",0,3,Stage.Active);
        var hunt=new QuestStep(quest,"kill:70",0,5,Stage.Active);
        var sibling=other with {Quest=quest+1};
        var original=active with {Work=[other,kill,item,sibling]};
        if(IntentJournal.ForSource(original,quest,first.Key,70,false)!=hunt ||
           IntentJournal.ForSource(original,quest,hunt.Key,4,true)!=first ||
           IntentJournal.ForSource(original,quest,hunt.Key,4,false)!=null ||
           IntentJournal.ForSource(active with {Work=[item,other with {Creatures=[1]}]},quest,second.Key,1,false)!=second)
            throw new InvalidOperationException("source changed unrelated work or selected a different step");
        Expect(active,null,"no work");
        Expect(active with {Work=[]},null,"empty work");
        Expect(active with {Work=[kill,other,item]},first,"stable work");
        Expect(active with {Work=[item with {Creatures=[2,1]},other,kill]},first,"reordered work");
        Expect(active with {Work=[other,kill,item]},hunt,"preferred work",hunt.Key);
        Expect(active with {Work=[item with {Current=2}]},first with {Current=2},"progress",first.Key);
        Expect(active with {Work=[item with {Current=0}]},first with {Current=0},"reset",first.Key);
        Expect(active with {Work=[other,item with {Quest=quest+1}]},null,"lost step",first.Key);
        Expect(active with {Work=[other,item with {Current=3}]},second,"confirmed next step",first.Key);
        Expect(active with {Work=[item with {Current=3}]},null,"complete count without ready",first.Key);
        Expect(active with {Work=[item,item with {Current=2}]},null,"conflicting counters");
        Expect(active with {Work=[kill,kill with {Creatures=[71]}]},null,"ambiguous monster counts");
        Expect(active with {Work=[kill with {Creatures=[70,71]}]},null,"ambiguous monster identity");
        Expect(active with {Work=[item with {Current=-1}]},null,"negative count");
        Expect(active with {Work=[item with {Current=4}]},null,"invalid count");
        Expect(active with {Work=[item with {Current=0,Need=0}]},null,"invalid requirement");
    }
}
