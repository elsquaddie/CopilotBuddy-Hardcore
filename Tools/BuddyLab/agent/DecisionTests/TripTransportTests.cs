using System.Diagnostics;
using System.Globalization;

internal static class TripTransportTests
{
    private static readonly Point Start=new(100,50,10), End=new(3300,50,10);
    private static readonly FlightOption Leg=new(19,End,350,100,300);
    private static readonly FlightView Master=new(61,12,Start,true,false,false,[]);
    private static readonly ActionPlan Walk=new(Op.Walk,"travel",Point:Start with {X=110});

    private static Snapshot Frame(int coins=10300,int reserve=10000)=>new(1,1,Start,Stage.Active,Stage.Absent,[],new(),
        Level:25,Form:0,Journal:[],Work:[],Vitals:new(815,900,[new(5185,5188,165,3000,40)],false,false,false,0,false),
        Travel:new(true,true,false,false,false,18990,60,1500,783,72,Taxi:Master),
        Camp:new([],[],coins,[]),Local:new(0,coins,reserve,[Master.Node,Leg.Node],[],[]));

    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("M06-03: "+reason);
    }

    private static Snapshot Board(FieldTravelPlan plan,Snapshot s,params FlightOption[] links)
    {
        var open=plan.Choose(s,Walk,3200,End);
        Check(open.Op==Op.OpenFlight && TravelState.Allowed(s,open),"open observed station");
        return s with {Seq=2,Time=1.5,Last=new(1,open,"OpenFlight",1.1),
            Travel=s.Travel! with {Taxi=Master with {Open=true,CurrentVerified=true,Links=links}}};
    }

    private static void Admission()
    {
        int errors=0;
        foreach(var (label,coins,reserve,known,buy) in new[]{
            ("exact",10300,10000,true,true),("short",10299,10000,true,false),
            ("unknown",10300,10000,false,false),("both",10299,10000,false,false),
            ("fare-short",299,10000,true,false),("unknown-poor",299,10000,false,false),
            ("services",12299,12000,true,false),("services-exact",12300,12000,true,true)})
        {
            var plan=new FieldTravelPlan(true);
            var s=Board(plan,Frame(coins,reserve),known?[Leg]:[]);
            var a=plan.HandleTaxi(s);
            bool allowed=TravelState.Allowed(s,new(Op.TakeFlight,"flight",Id:Master.Master,Node:Leg.Node,Item:Leg.Fare));
            Console.WriteLine($"M06-03 {label} copper={coins} reserve={reserve} reachable={known} selected={a?.Op} allowed={allowed} reason={plan.TransferReason}");
            if(a?.Op!=(buy?Op.TakeFlight:Op.CloseFlight) || allowed!=buy) errors++;
            string why=!known?"node_unknown":coins<Leg.Fare?"fare_unaffordable":buy?"flight_faster":"reserve";
            Check(plan.TransferReason==why,label+" first refusal "+plan.TransferReason);
        }
        Check(errors==0,$"{errors} invalid fares or reserves");
    }

    private static void Delayed()
    {
        var plan=new FieldTravelPlan();
        var start=Frame();
        var board=Board(plan,start,Leg);
        var buy=plan.HandleTaxi(board)!;
        Check(buy.Op==Op.TakeFlight,"verified flight");
        var silent=start with {Seq=3,Time=7,Last=null};
        var late=plan.HandleTaxi(silent);
        var inAir=silent with {Seq=4,Time=8,Last=new(board.Seq,buy,"TakeFlight",1.6),
            Camp=start.Camp! with {Coins=10000},Travel=start.Travel! with {Grounded=false,Taxi=Master with {Flying=true}}};
        var air=plan.HandleTaxi(inAir);
        Console.WriteLine($"M06-03 delayed wait={late?.Op.ToString()??"none"} airborne={air?.Op} boarding={plan.ConfirmedFlights}");
        Check(late?.Op==Op.Wait && air?.Op==Op.Wait && plan.ConfirmedFlights==1,"late flight lost after closed board");
        Check(plan.ConfirmedDebits==1 && plan.ConfirmedArrivals==0,"takeoff is not arrival");
        var at=inAir with {Seq=5,Time=108,Last=null,Pos=End,Travel=start.Travel! with {Taxi=null}};
        foreach(var wrong in new[]{at with {Map=2},at with {Pos=Start},at with {Travel=null},
            at with {Travel=at.Travel! with {Grounded=false}},at with {Pos=End with {Z=End.Z+14}}})
            Check(plan.HandleTaxi(wrong)?.Op==Op.Wait && plan.ConfirmedArrivals==0,"false landing");
        Check(plan.HandleTaxi(at with {Seq=6,Time=109})?.Op==Op.Wait && plan.ConfirmedArrivals==1,"confirmed landing");
        Check(plan.HandleTaxi(at with {Seq=7,Time=110})==null && plan.ConfirmedArrivals==1 && plan.ConfirmedDebits==1,
            "duplicate arrival or debit");
    }

    private static void Invalidation()
    {
        var start=Frame();
        foreach(var condition in new[]{"manual","target","stop","combat","map","channel","loot","price","duplicate","unreachable"})
        {
            var plan=new FieldTravelPlan(true);
            var s=Board(plan,start,Leg);
            var desk=s.Travel!.Taxi!;
            switch(condition)
            {
                case "stop": Check(plan.Choose(s,new(Op.Stop,"cancel"),0).Op==Op.Stop,"stop precedence");break;
                case "combat": s=s with {Combat=true};break;
                case "map": s=s with {Map=2};break;
                case "channel": s=s with {LinkRecovering=true};break;
                case "loot": s=s with {Units=[new(5,2,s.Pos,Dead:true,OwnLoot:true)]};break;
                case "price": s=s with {Travel=s.Travel with {Taxi=desk with {Links=[Leg with {Fare=351}]}}};break;
                case "duplicate": s=s with {Travel=s.Travel with {Taxi=desk with {Links=[Leg,Leg]}}};break;
                case "unreachable": s=s with {Travel=s.Travel with {Taxi=desk with {Reach=false}}};break;
            }
            Check(plan.HandleTaxi(s,condition=="target"?Start:End,condition=="manual")?.Op!=Op.TakeFlight,
                "purchased after "+condition);
        }
        var untouched=new FieldTravelPlan(true);
        Check(untouched.Choose(start,Walk,3200,End,manual:true).Op!=Op.OpenFlight,"manual route replaced");
        var dropped=new FieldTravelPlan(true);
        var board=Board(dropped,start,Leg);
        var buy=dropped.HandleTaxi(board)!;
        var stale=board with {Seq=3,Time=1.9,Last=new(2,buy,"stale",1.7)};
        Check(dropped.HandleTaxi(stale)?.Op==Op.CloseFlight && dropped.TransferReason=="flight_not_issued" &&
            dropped.ConfirmedDebits==0 && dropped.ConfirmedFlights==0,"dropped payment counted");
        var lockPlan=new FieldTravelPlan(true);
        board=Board(lockPlan,start,Leg);
        Check(lockPlan.HandleTaxi(board)?.Op==Op.TakeFlight,"first purchase");
        var unknown=start with {Seq=3,Time=150};
        Check(lockPlan.HandleTaxi(unknown)==null && lockPlan.Choose(unknown,Walk,3200,End).Op!=Op.OpenFlight &&
            lockPlan.TransferReason=="flight_unconfirmed","unacknowledged payment retried");
        Console.WriteLine("M06-03 invalidation manual/target/stop/combat/map/channel/loot/price/duplicate/reach, dropped and silent payment passed");
    }

    private static void MissingProof()
    {
        var s=Frame();
        foreach(string fault in new[]{"receipt","debit","map","relay"})
        {
            var plan=new FieldTravelPlan(true);
            var board=Board(plan,s,Leg);
            var buy=plan.HandleTaxi(board)!;
            var observed=board with {Seq=3,Time=6,Last=new(2,fault=="receipt"?buy with {Node=42}:buy,"TakeFlight",1.6),
                Travel=s.Travel! with {Grounded=false,Taxi=Master with {Flying=true}},
                Camp=s.Camp! with {Coins=fault=="debit"?9999:10000}};
            Check(plan.HandleTaxi(observed)?.Op==Op.Wait,"unexpected in-flight action");
            var ground=s with {Seq=4,Time=106,Pos=End,Map=fault=="map"?0:s.Map,Camp=observed.Camp,
                Travel=s.Travel with {Taxi=null}};
            if(fault=="relay")
            {
                var blind=ground with {Travel=null};
                Check(plan.HandleTaxi(blind)?.Op==Op.Wait &&
                    plan.HandleTaxi(blind with {Seq=5,Time=119})?.Op==Op.Wait && plan.ConfirmedArrivals==0,
                    "missing transport mistaken for landing");
                Check(plan.HandleTaxi(ground with {Seq=6,Time=120})?.Op==Op.Wait && plan.ConfirmedArrivals==1,
                    "fresh ground proof after relay gap");
                continue;
            }
            Check(plan.HandleTaxi(ground)?.Op==Op.Wait &&
                plan.HandleTaxi(ground with {Seq=5,Time=115})?.Op==Op.Wait && plan.ConfirmedArrivals==0 &&
                plan.TransferReason=="arrival_unconfirmed","false arrival after "+fault);
        }
        Console.WriteLine("M06-03 foreign receipt, wrong debit or map rejected, telemetry gap recovered");
    }

    private static void Dispatch()
    {
        var plan=new FieldTravelPlan(true);
        var board=Board(plan,Frame(),Leg);
        var buy=plan.HandleTaxi(board)!;
        int calls=0;
        using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"),"test");
        Receipt Send(Snapshot observed,Snapshot? fresh=null)
        {
            var live=(fresh??observed) with {Seq=observed.Seq+1,Time=observed.Time+.05};
            // Bridge.Agent evaluates FieldSafety against the live frame and
            // passes the resulting invalid flag to ExecutionLane.
            return lane.Run(observed,live,new(observed.Seq,buy,0,Run:"test"),50,!FieldSafety.Allowed(live,buy),
                a=>{calls++;return a.Op.ToString();});
        }
        var changed=board with {Local=board.Local! with {Reserve=10001}};
        Check(!Send(board,changed).Issued && calls==0,"reserve increased before dispatch");
        var s=board with {Seq=4,Time=2};
        Check(Send(s).Issued && calls==1,"no payment dispatched");
        var retry=s with {Seq=6,Time=150};
        var blocked=Send(retry);
        Check(!blocked.Issued && blocked.Effect=="pending-readback" && calls==1,"executor charged twice");
        lane.Cancel();
        Check(!Send(retry with {Seq=8,Time=190}).Issued && calls==1,"payment after manual stop");
        Console.WriteLine($"M06-03 executor sends={calls} retry={blocked.Effect} after_stop=0");
    }

    private static void ReturnProof()
    {
        var inn=new HomeInn("Hillside",1,End);
        var s=Frame() with {Travel=Frame().Travel! with {Taxi=null},Bag=new(true,inn.Name,0,false,null,0)};
        var plan=new FieldTravelPlan(true);
        ActionPlan Choose(FieldTravelPlan p,Snapshot frame,bool? pending=false)=>p.Choose(frame,Walk,3200,End,inn:inn,localWork:pending);
        Check(Choose(new(),s).Op!=Op.Hearth,"changed default profile");
        Check(Choose(plan,s,null).Op!=Op.Hearth && Choose(new(true),s,true).Op!=Op.Hearth,"unchecked local departure");
        plan=new(true);
        var cast=Choose(plan,s);
        Check(cast.Op==Op.Hearth && cast.Point==inn.Pos && FieldSafety.Allowed(s,cast),"hearth dispatch");
        var busy=s with {Seq=2,Time=1.5,Casting=true,Last=new(s.Seq,cast,"Hearth",1.25)};
        Check(plan.HandleTaxi(busy)?.Op==Op.Wait && plan.ConfirmedReturns==0,"receipt was treated as arrival");
        var at=s with {Seq=3,Time=11.25,Pos=inn.Pos,Bag=s.Bag! with {Area=inn.Name,CanHearth=false}};
        foreach(var wrong in new[]{at with {Time=11},at with {Map=0},at with {Bag=at.Bag! with {CanHearth=true}},
            at with {Travel=null},at with {Casting=true},at with {Pos=Start},
            at with {Travel=at.Travel! with {Taxi=Master with {Flying=true}}}})
        {
            var isolated=new FieldTravelPlan(true);
            Check(Choose(isolated,s)==cast && isolated.HandleTaxi(busy)?.Op==Op.Wait &&
                isolated.HandleTaxi(wrong)?.Op==Op.Wait && isolated.ConfirmedReturns==0,"false hearth arrival");
        }
        Check(plan.HandleTaxi(at with {Seq=4,Time=12})?.Op==Op.Wait && plan.ConfirmedReturns==1,"delayed hearth receipt");
        Check(plan.HandleTaxi(at with {Seq=5,Time=12.5})==null && plan.ConfirmedReturns==1,"repeated hearth proof");
        Console.WriteLine("M06-03 hearth receipt, elapsed channel, map, inn, area, cooldown and transport verified");
    }

    private static void Prices()
    {
        var s=Frame();
        TripPath Land(double yards)=>new(yards,0,0,0,true);
        TripQuote Ground(double yards)=>TripTransport.Best(s,End,Land(yards),groundOnly:true)!;
        var walk=Ground(10);
        var form=Ground(50);
        var mount=Ground(3200);
        Check(walk.Mode==TripMode.Walk && Math.Abs(walk.Seconds-10d/7)<1e-6,"walk cost");
        Check(form.Mode==TripMode.Form && Math.Abs(form.Seconds-50d/9.8-.5)<1e-6,"shift cost");
        Check(mount.Mode==TripMode.Mount && Math.Abs(mount.Seconds-3200d/11.2-2.15)<1e-6,"mount cost");
        var mixed=TripTransport.Best(s,End,new(70,14,35,4,true));
        Check(mixed?.Mode==TripMode.Walk && Math.Abs(mixed.Seconds-10-35/4.72)<1e-6,"mixed terrain");
        foreach(var p in new TripPath?[]{null,Land(10) with {Pass=false},Land(double.NaN),Land(-1),Land(10) with {WaterYards=11}})
            Check(TripTransport.Best(s,End,p)==null,"rejected leg priced");

        var stop=End with {X=End.X-20};
        var inn=new HomeInn("Hillside",s.Map,End with {X=End.X+30});
        var board=Board(new(),s,Leg with {Destination=stop});
        var desk=board.Travel!.Taxi! with {Reach=false,Position=Start with {X=Start.X+25}};
        board=board with {Travel=board.Travel with {Taxi=desk},Bag=new(true,inn.Name,0,false,null,0)};
        TripPath? Routes(Point a,Point b)=>(a,b) switch
        {
            _ when a==Start && b==desk.Position=>Land(70),
            _ when a==stop && b==End=>Land(140),
            _ when a==inn.Pos && b==End=>Land(35),
            _=>null
        };
        var flight=TripTransport.Best(board,End,Land(3200),Routes);
        var hearth=TripTransport.Best(board,End,Land(3200),Routes,inn,false);
        Check(flight is {Mode:TripMode.Flight,Seconds:135,Copper:300},"approach, wait, fare and onward");
        Check(hearth is {Mode:TripMode.Hearth,Seconds:15,Copper:0},"binding, channel and onward");
        Check(TripTransport.Best(board,End,Land(3200),Routes,inn,false,groundOnly:true)==mount,"reused transport");
        var alternative=Leg with {Node=27,Fare=50,Seconds=115};
        var competition=board with {Travel=board.Travel with {Taxi=desk with {Links=[Leg,alternative]}}};
        Check(TripTransport.Best(competition,End,Land(3200),Routes)?.Leg==Leg,"flight time");
        alternative=alternative with {Seconds=110};
        competition=board with {Travel=board.Travel with {Taxi=desk with {Links=[Leg,alternative]}}};
        Check(TripTransport.Best(competition,End,Land(3200),Routes)?.Leg==alternative,"cheaper connection");
        Check(TripTransport.Compare(board,End,Land(3200),Routes,reserve:10001).Flight=="reserve","explicit reserve");
        Check(TripTransport.Compare(board,End,Land(3200)).Flight=="approach_unknown","unknown approach");
        Check(TripTransport.Compare(board,End,Land(3200),(a,b)=>a==stop?null:Routes(a,b)).Flight=="onward_unavailable",
            "unsafe last leg");
        Check(TripTransport.Compare(board,End,Land(3200),Routes,inn).Hearth=="local_unchecked","local sweep absent");
        Check(TripTransport.Compare(board,End,Land(3200),Routes,inn,true).Hearth=="local_work","local work");
        Check(TripTransport.Compare(board,End,Land(3200),Routes,inn with {Name="Other"},false).Hearth=="wrong_bind","wrong inn");
        Check(TripTransport.Compare(board with {Bag=board.Bag! with {CanHearth=false}},End,Land(3200),Routes,inn,false)
            .Hearth=="hearth_unavailable","cooldown");
        Console.WriteLine($"M06-03 prices seconds walk10={walk.Seconds:F3} form50={form.Seconds:F3} mount3200={mount.Seconds:F3} flight={flight!.Seconds:F3} hearth={hearth!.Seconds:F3}");
    }

    // Closed-loop flat corridor. A payment, channel or movement takes effect
    // only after FieldSafety accepts the actual command. No random events.
    private sealed record Scene(string Name,int Yards,double Seconds,double Delay,TripMode Expected,
        bool ControlFlies=false,bool Known=true,int Coins=10300,bool Home=false,int Fare=300);

    private static double Traverse(Scene scene,bool useTrips)
    {
        const double dt=.5;
        var target=Start with {X=Start.X+scene.Yards};
        var leg=Leg with {Destination=target,Seconds=scene.Seconds,Fare=scene.Fare};
        var inn=scene.Home?new HomeInn("Hillside",1,target):null;
        var initial=Frame(scene.Coins);
        var travel=initial.Travel! with {MountSpell=0,FormSpell=0};
        var plan=new FieldTravelPlan(useTrips);
        var times=new List<double>();
        var here=Start;
        double walked=0,flown=0;
        int copper=scene.Coins,charges=0,casts=0,minHp=initial.Hp;
        bool open=false,returned=false;
        double depart=double.PositiveInfinity,home=double.PositiveInfinity;
        Receipt? receipt=null,delayed=null;
        for(int tick=0;tick<=1200;tick++)
        {
            double now=1+tick*dt;
            if(delayed!=null && now>=depart)
            {
                receipt=delayed;
                delayed=null;
                copper-=leg.Fare;
                charges++;
            }
            if(now>=depart)
            {
                flown=scene.Yards*Math.Min(1,(now-depart)/leg.Seconds);
                here=Start.Toward(target,(float)flown);
            }
            bool flying=now>=depart && now<depart+leg.Seconds;
            if(now>=home){here=target;returned=true;}
            FlightView? desk=here!=Start?null:Master with
                {Open=open,CurrentVerified=open,Links=open && scene.Known?[leg]:[]};
            if(flying) desk=new(0,0,here,false,false,true,[]);
            var s=initial with {Seq=tick+1,Time=now,Pos=here,Last=receipt,Travel=travel with {Grounded=!flying,Taxi=desk},
                Camp=initial.Camp! with {Coins=copper},Local=initial.Local! with {Coins=copper},
                Casting=double.IsFinite(home) && !returned,
                Bag=inn==null?null:new(!returned,inn.Name,0,false,null,0,Area:returned?inn.Name:"")};
            receipt=null;
            minHp=Math.Min(minHp,s.Hp);
            float left=here.Distance(target);
            var step=Walk with {Point=here.Toward(target,3.5f)};
            var timer=Stopwatch.GetTimestamp();
            var command=plan.HandleTaxi(s,target,false) ??
                (left==0?null:plan.Choose(s,step,left,target,inn:inn,localWork:false));
            times.Add(Stopwatch.GetElapsedTime(timer).TotalMicroseconds);
            if(left==0 && !flying)
            {
                Check(command==null || command.Op==Op.Wait,"new action at arrival");
                Check(charges==plan.ConfirmedDebits && charges==plan.ConfirmedArrivals && casts==plan.ConfirmedReturns,
                    "unproven arrival "+scene.Name);
                Check(charges+casts<=1 && copper>=10000 && copper==scene.Coins-charges*leg.Fare,"duplicate transfer");
                bool expectedHome=useTrips && scene.Expected==TripMode.Hearth;
                bool expectedFlight=useTrips?scene.Expected==TripMode.Flight:scene.ControlFlies;
                Check(charges==(expectedFlight?1:0) && casts==(expectedHome?1:0) &&
                    walked+flown+(returned?scene.Yards:0)==scene.Yards,"missing or unexpected transport "+scene.Name);
                times.Sort();
                double P(double f)=>times[(int)Math.Ceiling(times.Count*f)-1];
                Console.WriteLine($"scene={scene.Name} policy={(useTrips?"M06":"control")} seconds={now-1:F1} walk_yd={walked:F1} air_yd={flown:F1} hearth={casts} payments={charges} spent={scene.Coins-copper} Work=0 Reward=0 empty_returns=0 minHP={minHp} n={times.Count} p95_us={P(.95):F2} p99_us={P(.99):F2}");
                return now-1;
            }
            Check(command!=null && FieldSafety.Allowed(s,command),"denied "+command?.Op);
            switch(command!.Op)
            {
                case Op.OpenFlight:
                    open=true;
                    receipt=new(s.Seq,command,"OpenFlight",now);
                    break;
                case Op.CloseFlight:
                    open=false;
                    break;
                case Op.TakeFlight:
                    Check(delayed==null && charges==0 && command.Item==leg.Fare && command.Node==leg.Node,"second debit");
                    open=false;
                    depart=now+scene.Delay;
                    delayed=new(s.Seq,command,"TakeFlight",now);
                    break;
                case Op.Hearth:
                    Check(casts++==0 && command.Point==target,"duplicate or wrong bind");
                    home=now+10;
                    receipt=new(s.Seq,command,"Hearth",now);
                    break;
                case Op.Walk:
                    Check(!flying && delayed==null && !s.Casting,"movement during transfer");
                    walked+=here.Distance(command.Point!.Value);
                    here=command.Point.Value;
                    break;
                case Op.Wait: break;
                default: throw new InvalidDataException("unexpected transport "+command.Op);
            }
        }
        throw new InvalidDataException("transport timeout "+scene.Name);
    }

    private static void Controls()
    {
        Scene[] cases=[new("late",3200,100,7,TripMode.Flight,ControlFlies:true),
            new("near",1260,85,3,TripMode.Flight),new("delay-300",1260,168,14,TripMode.Walk),
            new("delay-loss",1260,168,14,TripMode.Flight,Fare:100),
            new("unknown",1260,85,3,TripMode.Walk,Known:false),new("short",1260,85,3,TripMode.Walk,Coins:10299),
            new("bound",1260,85,3,TripMode.Hearth,Home:true)];
        foreach(var scene in cases)
        {
            var old=Traverse(scene,false);
            var current=Traverse(scene,true);
            Check(scene.Name switch
            {
                "near" or "bound"=>current<old,
                "delay-loss"=>current>old,
                _=>current==old
            },"unexpected time comparison "+scene.Name);
        }
    }

    internal static void Run()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        Pilot.UseLocalIndex();
        Admission();
        Prices();
        Delayed();
        Invalidation();
        MissingProof();
        Dispatch();
        ReturnProof();
        Controls();
    }
}
