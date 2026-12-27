internal static class TravelServiceTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("Travel service: "+reason);
    }

    private static void Contact(bool weapon)
    {
        var course=new LocalCourse(77,32,10,1000);
        int city=weapon?9:0;
        var origin=new LocalSite(1,1,9,9,city,0,0,0,weapon?0:27,weapon?[course]:[]);
        var other=origin with {Entry=2,X=2,Node=weapon?0:28};
        var npc=new LocalNpc(50,1,origin.Pos,true,origin.Node,[]);
        var frame=new LocalFrame(city,2100,1000,[],[],[npc]);
        var s=new Snapshot(1,1,origin.Pos,Stage.Unknown,Stage.Unknown,[],new(),Moving:true,Level:24,Zone:9,Local:frame);
        var plan=new LocalServicePlan([origin,other]);
        var travel=new Travel(true);
        Check(plan.Step(s,travel)?.Op==Op.Halt && plan.Pending,"lost service before contact");
        var second=npc with {Id=51,Entry=2,Pos=other.Pos,Node=other.Node};
        var near=s with {Seq=2,Time=1.2,Moving=false,Pos=other.Pos,Local=frame with {Npcs=[second]}};
        Check(plan.Step(near,travel)?.Op==Op.Wait && plan.Pending,"temporary missing teacher");
        var again=near with {Seq=3,Time=1.4,Local=frame with {Npcs=[second,npc]}};
        var ask=plan.Step(again,travel)!;
        Check(ask.Id==npc.Id && ask.Op==(weapon?Op.VisitMaster:Op.DiscoverFlight),"switched provider");
        var result=again with {Seq=4,Time=1.6,Last=new(3,ask,ask.Op.ToString(),1.45)};
        Check(plan.Step(result,travel)?.Op==Op.Wait && plan.ConfirmedFlights==0 && plan.ConfirmedSkills==0,
            "receipt does not prove service");
        if(weapon)
        {
            var menu=again with {Seq=5,Time=1.8,Local=SimulatedTrainer.Menu(
                frame with {Menu=npc.Id,Npcs=[npc with {Lessons=[course]}]},1)};
            var buy=plan.Step(menu,travel)!;
            Check(buy.Op==Op.StudySkill && buy.Id==npc.Id,"weapon purchase");
            var known=menu with {Seq=6,Time=2,Last=new(5,buy,"StudySkill",1.85),
                Local=menu.Local! with {Skills=[course.Skill],Coins=1100}};
            Check(plan.Step(known,travel)?.Op==Op.LeaveMaster && plan.ConfirmedSkills==1,"skill confirmation");
        }
        else
        {
            var known=again with {Seq=5,Time=2,Local=frame with {Nodes=[origin.Node,other.Node]}};
            Check(plan.Step(known,travel)==null && plan.ConfirmedFlights==1 && !plan.Pending,"known node confirmed");
        }
    }

    private static void Flights()
    {
        var pos=new Point(3456,784,11);
        var goal=pos with {X=pos.X+3300};
        var desk=new FlightView(42,61,pos,true,false,false,[]);
        var foot=new TravelState(true,true,false,false,false,0,0,0,0,0,Taxi:desk);
        var s=new Snapshot(1,1,pos,Stage.Active,Stage.Absent,[],new(),Moving:true,Level:25,Zone:331,
            Form:0,Travel:foot,Camp:new([],[],40000,[]));
        var plan=new FieldTravelPlan();
        Check(plan.Choose(s,new(Op.Walk,"go"),3500,goal).Op==Op.Halt,"stop first");
        var still=s with {Seq=2,Time=1.1,Moving=false};
        var open=plan.HandleTaxi(still)!;
        Check(open?.Op==Op.OpenFlight,"flight master retained after stop");
        var sent=still with {Seq=3,Time=1.2,Last=new(2,open!,"OpenFlight",1.15)};
        Check(plan.HandleTaxi(sent)?.Op==Op.Wait && plan.ConfirmedBoards==0,"invisible board");
        var retry=plan.HandleTaxi(sent with {Seq=4,Time=4.2,Last=null});
        Check(retry?.Op==Op.OpenFlight,"first visit discovery may require second contact");
        var board=still with {Seq=5,Time=4.4,Last=new(4,retry!,"OpenFlight",4.3),
            Travel=foot with {Taxi=desk with {Open=true,CurrentVerified=true,Links=[new(58,goal,330,100,330)]}}};
        var partial=board with {Travel=foot with {Taxi=board.Travel!.Taxi! with {CurrentVerified=false}}};
        Check(plan.HandleTaxi(partial)?.Op==Op.Wait && plan.ConfirmedBoards==0,"open window without current station");
        board=board with {Seq=6,Time=4.5,Last=null};
        var buy=plan.HandleTaxi(board)!;
        Check(buy.Op==Op.TakeFlight && plan.ConfirmedBoards==1 && plan.ConfirmedFlights==0,"verified board before payment");
        Check(!TravelState.Allowed(partial,buy),"unverified boarding");
        Check(plan.HandleTaxi(still with {Seq=7,Time=4.6,Last=new(6,buy,"TakeFlight",4.5)})?.Op==Op.Wait,
            "paid taxi unconfirmed");
        Check(plan.HandleTaxi(still with {Seq=8,Time=4.8,Travel=foot with {Taxi=desk with {Flying=true}}})?.Op==Op.Wait &&
            plan.ConfirmedFlights==1,"server flight flag");
        var threat=new FieldTravelPlan();
        threat.Choose(s,new(Op.Walk,"go"),3500,goal);
        Check(threat.HandleTaxi(still with {Combat=true})==null,"defense preempts boarding");
        Check(threat.HandleTaxi(still with {Seq=3,Time=2})==null,"do not resurrect old trip");
    }

    internal static void Run()
    {
        Contact(true);
        Contact(false);
        Flights();
        Console.WriteLine("Travel service contact, weapon lesson, flight discovery, fare and threat checks passed");
    }
}
