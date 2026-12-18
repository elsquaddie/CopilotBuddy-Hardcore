internal static class QuestEligibilityTests
{
    public static void Run()
    {
        var catalog=QuestEligibility.Load();
        var s=new Snapshot(1,0,default,Stage.Unknown,Stage.Unknown,[],new(),Journal:[],Completed:[]);
        void Expect(int id,int level,string? reason=null,params int[] completed)
            =>Check(catalog,s with {Level=level,Completed=completed},id,reason);

        // Real field trials, including the initial history required by ravine and objects.
        Expect(747,1);
        Expect(752,1);
        Expect(757,5,"prerequisite");
        Expect(757,5,null,755);
        Expect(3376,5);
        Expect(761,7);
        Expect(771,8,"prerequisite");
        Expect(771,8,null,767);
        Expect(761,8,null,767);
        Expect(844,13);
        Expect(1110,30);
        Expect(844,9,"min_level");
        Expect(103,11,"red");
        Expect(103,12);
        Expect(166,22,"instance");
        Expect(169,26,"group");
        Expect(987,30,"class");
        Expect(5,20,"race");
        Expect(int.MaxValue,30,"unknown_quest");
        Expect(747,2,"journal",747);

        var active=s with {Level=11,Journal=[new(103,Stage.Active),new(166,Stage.Active),new(169,Stage.Active),
            new(757,Stage.Active),new(999999,Stage.Active),new(214,Stage.Ready)]};
        Check(catalog,active,103,"red",true);
        Check(catalog,active,166,"instance",true);
        Check(catalog,active,169,"group",true);
        Check(catalog,active,757,null,true);
        Check(catalog,active,999999,"unknown_quest",true);
        Check(catalog,active,214,null,true);

        var rules=new QuestEligibility([
            new(1,Level:-1,Maximum:10,Classes:4,Races:2),new(2,Suggested:2),new(3,Flags:64),
            new(4,Previous:-1),new(5,Group:14),new(6,Group:14),
            new(7,Next:9,Group:-2),new(8,Group:-2),new(9,Previous:6),
            new(10,Flags:0x80000040),new(11,Flags:0x2000),new(12,Breadcrumb:13),new(13,RewardNext:14)
        ],classMask:4,raceMask:2);
        Check(rules,s,10,"instance");
        Check(rules,s,11,"pvp");
        Check(rules,s with {Completed=[13]},12,"chain");
        Check(rules,s with {Journal=[new(12,Stage.Active)]},13,"chain");
        Check(rules,s with {Completed=[12]},13,null);
        Check(rules,s with {Completed=[14]},13,"chain");
        Check(rules,s with {Level=10},1,null);
        Check(rules,s with {Level=11},1,"max_level");
        Check(rules,s,2,"group");
        Check(rules,s,3,"instance");
        Check(rules,s,4,"prerequisite");
        Check(rules,s with {Journal=[new(1,Stage.Active)]},4,null);
        Check(rules,s with {Journal=[new(5,Stage.Ready)]},6,"exclusive");
        Check(rules,s with {Completed=[6]},5,"exclusive");
        Check(rules,s with {Journal=[new(6,Stage.Ready)]},9,"prerequisite");
        Check(rules,s with {Completed=[6]},9,null);
        Check(rules,s with {Completed=[7]},9,"prerequisite");
        Check(rules,s with {Completed=[7,8]},9,null);
    }

    private static void Check(QuestEligibility catalog,Snapshot s,int id,string? reason,bool work=false)
    {
        string? actual=work?catalog.RejectWork(s,id):catalog.Reject(s,id);
        if(actual!=reason)
            throw new InvalidOperationException($"Quest {id} at {s.Level}: expected {reason??"eligible"}, got {actual??"eligible"}");
    }
}
