internal static class HomeChoiceTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException("Return: "+message);
    }

    public static void Run()
    {
        var inn=new HomeInn("Hillside",1,new(100,30,20));
        var bag=new Supplies(true,inn.Name,0,false,null,0,Area:"Forest");
        var s=new Snapshot(7,3,new(100,430,20),Stage.Unknown,Stage.Unknown,[],new(),Bag:bag);
        HomeDecision Plan(Snapshot frame)=>HomeChoice.Choose(frame,false,inn,60,7);
        void Expect(HomeDecision plan,HomeMode mode,string reason)
        {
            Check(plan.Mode==mode && plan.Reason==reason,$"{plan.Mode}/{plan.Reason} instead of {mode}/{reason}");
        }

        var quick=Plan(s);
        Expect(quick,HomeMode.Hearth,"hearth_faster");
        Check(quick.WalkSeconds==60 && quick.HearthSeconds==17,"missing onward travel");
        Expect(HomeChoice.Choose(s,false,inn,16,7),HomeMode.Walk,"walk_faster");
        Expect(HomeChoice.Choose(s,false,inn,17,7),HomeMode.Walk,"equal_cost");
        Expect(HomeChoice.Choose(s,false,inn,null,7),HomeMode.Hearth,"walk_unavailable");
        Expect(HomeChoice.Choose(s,false,inn,null,null),HomeMode.Defer,"onward_unavailable");
        Expect(HomeChoice.Choose(s,false,inn,-1,double.NaN),HomeMode.Defer,"onward_unavailable");
        Expect(HomeChoice.Choose(s,false,inn,60,0,0),HomeMode.Walk,"cast_unavailable");
        Expect(HomeChoice.Choose(s,false,inn,double.PositiveInfinity,7),HomeMode.Hearth,"walk_unavailable");
        Expect(HomeChoice.Choose(s,false,inn,60,double.MaxValue,double.MaxValue),HomeMode.Walk,"onward_unavailable");

        Expect(HomeChoice.Choose(s,null,inn,60,7),HomeMode.Defer,"local_unchecked");
        Expect(HomeChoice.Choose(s,true,inn,60,7),HomeMode.Defer,"local_work");
        Expect(Plan(s with {Combat=true}),HomeMode.Defer,"threat");
        var hostile=new Actor(5,15,inn.Pos,Hostile:true);
        Expect(Plan(s with {Units=[hostile],ForecastPositions=new Dictionary<ulong,Point>{{5,s.Pos}}}),
            HomeMode.Defer,"threat");
        var corpse=new Actor(6,16,s.Pos,Dead:true,OwnLoot:true);
        Expect(Plan(s with {Units=[corpse]}),HomeMode.Defer,"own_loot");
        Expect(Plan(s with {Units=[corpse with {OwnLoot=false}]}),HomeMode.Hearth,"hearth_faster");
        Expect(Plan(s with {Ui=new(Pane.Loot)}),HomeMode.Defer,"own_loot");
        Expect(Plan(s with {Casting=true}),HomeMode.Defer,"busy");
        Expect(Plan(s with {Moving=true}),HomeMode.Defer,"busy");
        Expect(Plan(s with {Ui=new(Pane.Gossip)}),HomeMode.Defer,"busy");

        Expect(HomeChoice.Choose(s,false,null,60,7),HomeMode.Walk,"unknown_inn");
        Expect(Plan(s with {Bag=bag with {Bind="Other"}}),HomeMode.Walk,"wrong_bind");
        Expect(Plan(s with {Bag=bag with {CanHearth=false}}),HomeMode.Walk,"hearth_unavailable");
        Expect(Plan(s with {Pos=inn.Pos}),HomeMode.Walk,"at_inn");
        Expect(HomeChoice.Choose(s with {Bag=null},false,inn,null,7),HomeMode.Defer,"wrong_bind");
        Expect(HomeChoice.Choose(s with {Bag=bag with {Bind="Mulgore"}},false,
            inn with {Name="Mulgore"},60,7),HomeMode.Walk,"unknown_inn");
        Proof(s,inn,bag);
    }

    private static void Proof(Snapshot s,HomeInn inn,Supplies bag)
    {
        var local=bag with {Area=inn.Name};
        var start=s with {Pos=inn.Pos,Bag=local with {Bind="Other",BindPrompt=true}};
        var bound=start with {Seq=8,Time=3.1,Bag=local,
            Last=new(7,new(Op.ConfirmHome,""),"ConfirmHome",3)};
        Check(HomeChoice.Bound(start,bound,inn),"binding did not register");
        Check(!HomeChoice.Bound(start,bound with {Last=null},inn),"unsolicited binding");
        Check(!HomeChoice.Bound(start,bound with {Seq=7},inn),"stale binding");
        Check(!HomeChoice.Bound(start,bound with {Bag=start.Bag},inn),"prompt only");
        Check(!HomeChoice.Bound(bound,bound with {Seq=9,Time=4},inn),"unchanged binding");
        Check(!HomeChoice.Bound(start,bound with {Pos=s.Pos},inn),"wrong location");

        var end=bound with {Time=13,Bag=local with {CanHearth=false},
            Last=new(7,new(Op.Hearth,""),"Hearth",3)};
        Check(HomeChoice.Arrived(s,end,inn),"arrival did not register");
        Check(!HomeChoice.Arrived(s,end with {Last=bound.Last},inn),"wrong command");
        Check(!HomeChoice.Arrived(s,end with {Last=end.Last! with {Seq=6}},inn),"wrong receipt");
        Check(!HomeChoice.Arrived(s,end with {Last=end.Last! with {Effect="dropped"}},inn),"dropped");
        Check(!HomeChoice.Arrived(s,end with {Time=12.99},inn),"cast unfinished");
        Check(!HomeChoice.Arrived(s,end with {Pos=s.Pos},inn),"cooldown only");
        Check(!HomeChoice.Arrived(s,end with {Map=0},inn),"wrong map");
        Check(!HomeChoice.Arrived(s,end with {Pos=inn.Pos with {Z=26}},inn),"wrong floor");
        Check(!HomeChoice.Arrived(s,end with {Bag=local},inn),"walk mistaken for hearth");
        Check(!HomeChoice.Arrived(s,end with {Seq=7},inn),"stale arrival");
        Check(!HomeChoice.Arrived(s,end with {Bag=end.Bag! with {Area="Forest"}},inn),"wrong area");
        Check(HomeChoice.Arrived(s with {Map=0,Pos=inn.Pos},end,inn),"same coordinates on different maps");
    }
}
