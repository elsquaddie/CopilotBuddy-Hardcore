internal static class TripCompatibilityTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidDataException("M06 compatibility "+message);
    }

    private static readonly Snapshot Start=new(1,0,default,Stage.Absent,Stage.Absent,[],new(),
        Level:8,Journal:[],Completed:[],Work:[],Sources:[]);
    private static readonly QuestEligibility Rules=new([
        new(101,Group:10),new(102,Group:10),new(103,Group:20),new(104,Group:20),
        new(105),new(106),new(107,Breadcrumb:108),new(108),new(109,RewardNext:110),new(110),
        new(111,Previous:105),new(112,Previous:-105),new(113,Minimum:9),new(114,Maximum:7),
        new(115,Classes:2),new(116,Races:4),new(117,Level:13),new(118,Suggested:2),
        new(119,Group:-3,Next:121),new(120,Group:-3),new(121),new(122,Classes:4,Races:2),
        new(123,TimeAllowed:10,TimedDelivery:true)
    ],4,2);

    private static TripLeaf[] Leaves(params int[] ids)
    {
        List<TripLeaf> steps=[];
        foreach(int q in ids)
        {
            TripSite[] sites=[new(q,new(1,1,0),true)];
            int needs=1<<steps.Count;
            steps.Add(new(TripKind.Accept,q,0,sites,1));
            steps.Add(new(TripKind.Reward,q,needs,sites,1,Xp:100));
        }
        return [..steps];
    }

    private static TripResult Search(Snapshot frame,TripLeaf[] leaves)
    {
        var request=new TripRequest(frame,leaves,(a,b)=>new(a.Distance(b),0,0,0,true),new(1024,2000,16,12))
            {Rules=Rules};
        return TripSearch.Run(request);
    }

    private static void AssertCredit(Snapshot s,int expected,params int[] ids)
    {
        var result=Search(s,Leaves(ids));
        Check(result.End=="complete","inconclusive search "+result.End);
        Check((result.Best?.Rewards??0)==expected && (result.Best?.Xp??0)==expected*100 &&
            (result.Alternative?.Rewards??0)<=expected && (result.Alternative?.Xp??0)<=expected*100,
            $"quests={string.Join('/',ids)} expected={expected} actual={result.Best?.Rewards??0} xp={result.Best?.Xp??0}");
        if(expected==0) Check(result.Best==null && result.Alternative==null,"an unavailable pickup was still scheduled");
        foreach(var route in new[]{result.Best,result.Alternative}.OfType<TripRoute>())
        {
            var paid=route.Stops.Select(a=>a.Leaf).Where(a=>a.Kind==TripKind.Reward).Select(a=>a.Quest).ToArray();
            Check(paid.Length==paid.Distinct().Count() && !paid.Any(q=>s.Status(q)==Stage.Rewarded),"paid twice");
            var groups=paid.Select(q=>Rules.Find(q)!.Group).Where(g=>g>0).ToArray();
            Check(groups.Length==groups.Distinct().Count(),"projected two rewards from the same exclusive group");
        }
    }

    private static void Groups()
    {
        AssertCredit(Start,1,101,102);
        AssertCredit(Start,1,104,103);
        AssertCredit(Start,2,101,102,103,104);
        AssertCredit(Start,2,104,102,103,101);
        AssertCredit(Start,2,105,106);
        var masks=TripCompatibility.Exclusions(Rules,Start,Leaves(101,103,102,104));
        Check(masks.SequenceEqual([16,0,64,0,1,0,4,0]),"bits must refer to action indices");
        AssertCredit(Start with {Journal=[new(101,Stage.Active)]},0,102);
        AssertCredit(Start with {Completed=[101]},0,102);
        Console.WriteLine("groups=2 same-group=1/100xp two-groups=2/200xp reversed=2/200xp independent=2/200xp");
    }

    private static void Chains()
    {
        foreach(var (a,b) in new[]{(107,108),(109,110)})
        {
            AssertCredit(Start,1,a,b);
            AssertCredit(Start,1,b,a);
            AssertCredit(Start with {Completed=[b]},0,a);
            AssertCredit(Start with {Completed=[a]},1,b);
        }
        AssertCredit(Start,1,105,111);
        AssertCredit(Start with {Completed=[105]},1,105,111);
        AssertCredit(Start,2,119,120);
        AssertCredit(Start with {Completed=[119]},0,121);
        AssertCredit(Start with {Completed=[119,120]},1,121);

        var ready=Start with {Journal=[new(105,Stage.Ready)]};
        var next=Leaves(112);
        TripLeaf[] steps=[Leaves(105)[1] with {Needs=0},next[0],next[1] with {Needs=2}];
        var change=TripCompatibility.Exclusions(Rules,ready,steps);
        Check(change.SequenceEqual([0,1,0]),"negative prerequisite must precede the existing reward");
        var route=Search(ready,steps);
        Check(route.Best is {Rewards:2,Xp:200} best && best.Stops[0].Leaf.Kind==TripKind.Accept &&
            route.Alternative is {Rewards:1,Xp:100},"ordered pickup when predecessor is still active");
        Check(ready.Status(105)==Stage.Ready && ready.Status(112)==Stage.Absent,"planning changed the journal");
        Console.WriteLine("breadcrumb=1 reward-next=1 explicit-predecessor=wait all-of=2 required-active=pickup-first");
    }

    private static void Admission()
    {
        foreach(int id in new[]{113,114,115,116,117,118,123,999}) AssertCredit(Start,0,id);
        AssertCredit(Start,1,115,122);
        AssertCredit(Start with {Level=9},2,113,117);
        AssertCredit(Start with {Level=7},1,114);
        AssertCredit(Start with {LinkRecovering=true},0,105);
        AssertCredit(Start with {Completed=null},0,105);
        AssertCredit(Start with {Completed=[105]},0,105);
        AssertCredit(Start with {Journal=[new(105,Stage.Active)]},0,105);
        var entries=Enumerable.Range(500,25).Select(q=>new JournalEntry(q,Stage.Active)).ToArray();
        AssertCredit(Start with {Journal=entries},0,105);
        var last=Start with {Journal=entries[..24]};
        AssertCredit(last,2,105,106);
        Check(Search(last,Leaves(105,106)).Best!.Stops[1].Leaf.Kind==TripKind.Reward,"journal slot was not released");
        // Pickup restrictions must not revoke a valid reward in the live journal.
        var paid=Search(Start with {Journal=[new(115,Stage.Ready)]},[Leaves(115)[1] with {Needs=0}]);
        Check(paid.Best is {Rewards:1,Xp:100},"eligible hand-in was dropped");
        var unrelated=Start with {Journal=[new(106,Stage.Active)]};
        var lone=Leaves(105)[1] with {Needs=0};
        Check(Search(unrelated,[lone]).Best==null &&
            Search(unrelated with {Completed=[105]},[lone]).Best==null,"absent or previously paid reward");
        var inconsistent=Start with {Journal=[new(105,Stage.Ready)],Completed=[105]};
        Check(inconsistent.Status(105)==Stage.Ready && Search(inconsistent,[lone]).Best==null,
            "a lagging journal cannot override a confirmed payment");
        bool duplicate=false;
        try { Search(Start,Leaves(105,105)); }
        catch(InvalidDataException) {duplicate=true;}
        Check(duplicate,"duplicate reward returned a projection");
        Console.WriteLine("admission level/class/race/group/timer/unknown/freshness=checked full=0 one-slot=2 existing=1 "+
            "absent=0 paid=0 paid-and-ready=0 duplicate=refused");
    }

    internal static void Run()
    {
        Groups();
        Chains();
        Admission();
    }
}
