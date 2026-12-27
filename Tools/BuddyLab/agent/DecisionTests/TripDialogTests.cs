internal static partial class ExpeditionTests
{
    internal static void Dialog()
    {
        Pilot.UseLocalIndex();
        foreach(bool expensiveFirst in new[]{false,true}) MenuOrder(expensiveFirst);
        foreach(bool reverse in new[]{false,true}) AvailableWork(reverse);
        foreach(bool disabled in new[]{false,true}) AfterOpening(disabled);
    }

    private static void Warm(TrialWorld world,Director d)
    {
        var start=world.Observe(0);
        Require(SpinWait.SpinUntil(()=>{d.Warm(start);return d.Ground(start)!=null;},TimeSpan.FromSeconds(10)),"map");
    }

    private static void MenuOrder(bool expensiveFirst)
    {
        var f=Create(0);
        int a=f.Quests[0],b=f.Quests[1];
        int[] ids=expensiveFirst?[b,a]:[a,b];
        var spec=f.Data.Spec with {Quests=ids,Delivery=ids};
        var data=new TrialData(spec,new([],[],[],[]),[],new AreaIndex([]),
            placements:ids.Select(id=>f.Data.Contacts[0] with {Quest=id}).ToArray(),
            rewards:new Dictionary<int,int>{{a,25},{b,250}});
        var world=new TrialWorld(data,1301,f.Paths,true){Outdoors=true};
        var rules=new QuestEligibility(ids.Select(id=>new QuestEligibility.Rule(id,6,4,Group:100)),1u<<10,1u<<5);
        using var plan=new ExpeditionPlanner(TripMethods.Trial(data));
        var d=new Director(1,data.Contacts,data.Map,new(),CombatExperience.Empty(),null,trialRules:rules)
            {FieldQuests=true,Expedition=plan};
        Warm(world,d);
        List<int> choices=[],taken=[],journal=[],claims=[];
        int projected=0;
        for(int i=1;i<=100;i++)
        {
            world.Advance(.1*i,.1);
            var s=world.Observe(i);
            var cmd=d.Step(s);
            if(plan.Calculation is {} thinking) Require(thinking.Wait(4000),"menu time");
            if(projected==0 && plan.Active is {Leaf.Kind:TripKind.Accept} step) projected=step.Leaf.Quest;
            if(world.Apply(s,cmd) is {} effect)
            {
                if(effect=="offer") choices.Add(cmd.Quest);
                if(effect=="accept") taken.Add(cmd.Quest);
                if(effect=="claim") claims.Add(cmd.Quest);
            }
            foreach(var j in s.Journal!) if(!journal.Contains(j.Id)) journal.Add(j.Id);
        }
        var end=world.Observe(101);
        Console.WriteLine($"menu first={ids[0]} best={projected} offers={string.Join(',',choices)} taken={string.Join(',',taken)} "+
            $"journal={string.Join(',',journal)} claims={string.Join(',',claims)} paid={string.Join(',',world.Paid)} xp={end.Xp}");
        Require(projected==b && choices.SequenceEqual([b]) && taken.SequenceEqual([b]) && journal.SequenceEqual([b]) &&
            claims.SequenceEqual([b]) && world.Paid.SequenceEqual([b]) && end.Xp==250 && end.Status(a)==Stage.Absent,
            "dialog replaced the selected compatible offer");
    }

    private static void AvailableWork(bool reverse)
    {
        var f=Create(0);
        int q=f.Quests[2];
        var goals=f.Data.Goals.Where(g=>g.Quest==q).ToArray();
        if(reverse) Array.Reverse(goals);
        var data=new TrialData(f.Data.Spec with {Quests=[q]},new([],[],[],[]),goals,f.Data.Map,
            placements:[f.Data.Contacts[2]],rewards:new Dictionary<int,int>{{q,120}});
        using var planner=new ExpeditionPlanner(TripMethods.Trial(data));
        var world=new TrialWorld(data,1301,f.Paths,true){Outdoors=true};
        world.StartWith(q);
        var d=new Director(1,data.Contacts,data.Map,new(),CombatExperience.Empty(),null,trialRules:f.Rules)
            {FieldQuests=true,Expedition=planner};
        d.Agenda.Commit(world.Observe(0),q,"primary");
        Warm(world,d);
        var block=new TripSite(-f.Objects[0],f.West);
        planner.Reject(world.Observe(0),block,"blocked approach",80,obstacle:true);
        int first=0;
        for(int i=1;i<=500 && world.Progress==0;i++)
        {
            world.Advance(.1*i,.1);
            var s=world.Observe(i);
            var cmd=d.Step(s);
            if(planner.Calculation is {} thinking) Require(thinking.Wait(4000),"open subtask");
            if(planner.Active is {} step && first==0) first=step.Site.Entry;
            if(planner.Last?.Best is {} candidate) Require(candidate.Rewards==0,"early reward");
            world.Apply(s,cmd);
        }
        var remaining=world.Observe(501).Work!;
        Console.WriteLine($"parallel reverse={reverse} advised={first} confirmed={world.Progress} pending={remaining.Length} paid={world.Paid.Length}");
        Require(first==-f.Objects[1] && world.Progress==1 && world.Inventory!.Received==1 &&
            remaining.Length==1 && remaining[0].Objects.Contains(f.Objects[0]) && world.Paid.Length==0,
            "unblocked part disappeared");
    }

    private static void AfterOpening(bool disable)
    {
        var f=Create(0);
        int q=f.Quests[0];
        var data=new TrialData(f.Data.Spec with {Quests=[q]},new([],[],[],[]),[f.Data.Goals[0]],f.Data.Map,
            placements:[f.Data.Contacts[0]],rewards:new Dictionary<int,int>{{q,120}});
        var world=new TrialWorld(data,1301,f.Paths,true){Outdoors=true};
        bool closed=true;
        TripPath? Cost(Point a,Point b)=>a==b?new(0,0,0,0,true):closed?new(0,0,0,0,false,"bridge closed"):
            new(a.Distance(b),0,0,0,true);
        using var planner=new ExpeditionPlanner(TripMethods.Trial(data),geometry:_=>Cost);
        var d=new Director(1,data.Contacts,data.Map,new(),CombatExperience.Empty(),null,trialRules:f.Rules)
            {FieldQuests=true,Expedition=planner};
        Warm(world,d);
        int early=0,taken=0,observed=0;
        Op? previous=null;
        for(int i=1;i<=740 && !world.Won;i++)
        {
            if(i==80)
            {
                if(disable) planner.SetEnabled(false);
                else {closed=false;planner.WorldChanged("bridge open");}
            }
            world.Advance(.1*i,.1);
            var s=world.Observe(i);
            var cmd=d.Step(s);
            if(planner.Calculation is {} thinking) Require(thinking.Wait(4000),"closed");
            string effect=world.Apply(s,cmd);
            if(i<=150 && (previous!=cmd.Op || i==80))
                Console.WriteLine($"barrier {i} enabled={planner.Enabled} held={planner.Deferred(s,q)} state={s.Ui.Pane} op={cmd.Op} q={cmd.Quest} {effect} {cmd.Reason}");
            previous=cmd.Op;
            if(i<80 && (s.Status(q)!=Stage.Absent || effect is "accept" or "offer")) early++;
            if(effect=="accept") taken++;
            if(s.Status(q)==Stage.Active) observed++;
        }
        Console.WriteLine($"opening disable={disable} early={early} accepted={taken} active={observed} progress={world.Progress} paid={world.Paid.Length}");
        Require(early==0 && observed>0 && taken==1 && world.Progress==1 && world.Paid.Length==1 &&
            world.BadCommands==0,"fallback accepted a blocked quest or failed to recover");
    }
}
