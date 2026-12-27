internal sealed partial class FieldTravelPlan
{
    private sealed record FlightAttempt(FlightView Station,int Map,Point? Target,float? Walking,Op? Action,long Seq,double Until,
        TripMetric? Metric,int Reserve,HomeInn? Inn,bool? LocalWork,int Contacts=0,bool Opened=false);
    private FlightAttempt? flight;
    private readonly Dictionary<int,double> examined=[];
    private bool airborne;
    internal int ConfirmedFlights {get;private set;}
    internal int ConfirmedBoards {get;private set;}

    internal void ReleaseBoard(Snapshot s)
    {
        if(ticket?.Seq==s.Seq && flight?.Action==Op.TakeFlight) ticket=null;
        if(flight!=null) examined[flight.Station.Node]=s.Time+30;
        flight=null;
    }

    private ActionPlan? VisitMaster(Snapshot s,float? remaining,Point? target,TripMetric? metric,int reserve,
        HomeInn? inn,bool? localWork)
    {
        if(s.Travel?.Taxi is not {Open:false,Reach:true,Flying:false} station || !s.Calm ||
            s.Ui.Pane!=Pane.None || s.Casting || s.Hp<85 || flight!=null || ticket!=null || returning!=null ||
            s.Parking || s.LocalLoot || s.LinkRecovering || station.Master==0 || station.Node<=0 ||
            examined.GetValueOrDefault(station.Node)>s.Time) return null;
        flight=new(station,s.Map,target,remaining,null,s.Seq,s.Time+4,metric,reserve,inn,localWork);
        return Prepare(s,flight,station);
    }

    // Commit before braking. The next tick may no longer have a Walk goal.
    private ActionPlan? Prepare(Snapshot s,FlightAttempt attempt,FlightView? station)
    {
        if(!s.Calm || s.Casting || s.Hp<85 || s.Guarding || s.Returning || s.Ui.Pane!=Pane.None ||
            s.Parking || s.LocalLoot || s.LinkRecovering ||
            s.Time>=attempt.Until || station!=null && (station.Open || station.Master!=attempt.Station.Master ||
                station.Node!=attempt.Station.Node))
        {
            flight=null;
            if(s.Time>=attempt.Until) examined[attempt.Station.Node]=s.Time+30;
            return station?.Open==true?new(Op.Wait,"открыта ручная карта полётов"):null;
        }
        if(s.Moving) return new(Op.Halt,"остановиться у распорядителя полётов");
        if(station?.Reach!=true) return new(Op.Wait,"уточняю доступ к распорядителю полётов");
        var t=s.Travel!;
        if(Confirm(s,t) is {} wait) return wait;
        if(t.Active) return Request(s,Op.Dismount,0,"спешиться перед разговором",.8);
        if(t.Summoning) return new(Op.Wait,"жду завершения вызова транспорта");
        flight=attempt with {Action=Op.OpenFlight,Seq=s.Seq,Until=s.Time+3,Contacts=attempt.Contacts+1,Opened=false};
        return new(Op.OpenFlight,"проверить точку полётов и доступные рейсы",Id:station.Master,Node:station.Node);
    }

    private FlightOption? SelectFlight(Snapshot s,FlightView station,FlightAttempt attempt)
    {
        if(attempt.Target is not { } target || !s.Calm || ticket!=null || !station.Reach) return null;
        if(expeditions)
        {
            var path=attempt.Metric==null?Direct(s,attempt.Walking):attempt.Metric(s.Pos,target);
            var options=TripTransport.Compare(s,target,path,attempt.Metric,attempt.Inn,attempt.LocalWork,attempt.Reserve);
            TransferReason=options.Flight;
            return options.Best?.Leg;
        }
        if(attempt.Walking is not >0 || !float.IsFinite(attempt.Walking.Value)) return null;
        // Existing profile keeps its conservative admission envelope.
        // Compare against a direct ground mount at maximum normal speed.
        // Cap the unknown last leg and allow boarding, landing and re-planning.
        double budget=attempt.Walking.Value/14;
        return station.Links.Where(l=>station.Refusal(s,l,attempt.Reserve)==null)
            .Select(l=>(leg:l,tail:l.Destination.Distance(target)))
            .Where(x=>x.tail<=250 && x.leg.Seconds>0 && x.leg.Seconds+x.tail/7+20<budget)
            .OrderBy(x=>x.leg.Seconds+x.tail/7).ThenBy(x=>x.leg.Fare)
            .Select(x=>x.leg).FirstOrDefault();
    }

    // No planner motion or further payment while the server controls the ride.
    internal ActionPlan? HandleTaxi(Snapshot s)=>HandleTaxi(s,flight?.Target,false);

    internal ActionPlan? HandleTaxi(Snapshot s,Point? target,bool manual)
    {
        var station=s.Travel?.Taxi;
        if(ObserveTicket(s) is { } wait) return wait;
        if(station?.Flying==true)
        {
            airborne=true;
            flight=null;
            pending=null;
            return new(Op.Wait,"в полёте, жду посадки");
        }
        if(ObserveHearth(s) is { } home) return home;
        if(airborne && !TravelState.Danger(s)) {airborne=false;return new(Op.Wait,"проверить маршрут после полёта");}
        if(flight is not { } attempt)
            return station?.Open==true?new(Op.Wait,"открыта ручная карта полётов"):null;
        bool cancel=manual || target!=attempt.Target || s.Map!=attempt.Map || !s.Calm || s.Guarding || s.Returning ||
            s.Parking || s.LinkRecovering || s.LocalLoot;
        if(attempt.Action==null)
        {
            if(!cancel) return Prepare(s,attempt,station);
            flight=null;
            return null;
        }
        if(attempt.Action==Op.OpenFlight && s.Last is {Command.Op:Op.OpenFlight} last && last.Seq==attempt.Seq &&
            last.Command.Id==attempt.Station.Master && last.Command.Node==attempt.Station.Node && s.Seq>attempt.Seq &&
            last.At>=attempt.Until-3 && last.At<=s.Time)
        {
            if(!last.Issued)
            {
                flight=null;
                return station?.Open==true?new(Op.Wait,"открыта ручная карта полётов"):null;
            }
            flight=attempt=attempt with {Opened=true};
        }
        return station is {Open:true}?Board(s,station,attempt,cancel):AwaitBoard(s,station,attempt,cancel);
    }

    private ActionPlan? AwaitBoard(Snapshot s,FlightView? station,FlightAttempt attempt,bool cancel)
    {
        // First interaction can unlock the point without a board. Only
        // repeat the free contact, never the paid flight request.
        if(attempt.Action==Op.OpenFlight && !cancel && s.Time>=attempt.Until)
        {
            if(attempt.Contacts<2 && station is {Reach:true} && station.Node==attempt.Station.Node &&
                station.Master==attempt.Station.Master && s.Time-attempt.Until<=1)
            {
                flight=attempt with {Action=null,Until=s.Time+2};
                return Prepare(s,flight,station);
            }
            examined[attempt.Station.Node]=s.Time+30;
            flight=null;
            return new(Op.Wait,"точка полётов не подтверждена, проверю позднее");
        }
        if(cancel || attempt.Action==Op.CloseFlight || s.Time>=attempt.Until)
        {
            flight=null;
            return null;
        }
        return new(Op.Wait,"жду карту полётов или начало перелёта");
    }

    private ActionPlan Board(Snapshot s,FlightView station,FlightAttempt attempt,bool cancel)
    {
        if(station.Master!=attempt.Station.Master || station.Node!=attempt.Station.Node)
            return new(Op.Stop,"сменился распорядитель полётов");
        if(attempt.Action==Op.CloseFlight)
            return s.Time>=attempt.Until?new(Op.Stop,"карта полётов не закрылась"):new(Op.Wait,"закрытие карты");
        if(attempt.Action==Op.OpenFlight && !attempt.Opened)
        {
            if(cancel || s.Time>=attempt.Until) flight=null;
            return new(Op.Wait,"жду подтверждения открытия карты");
        }
        if(attempt.Action==Op.OpenFlight && !cancel && s.Time<attempt.Until)
        {
            if(!station.CurrentVerified) return new(Op.Wait,"проверяю текущую точку на карте полётов");
            examined[station.Node]=s.Time+120;
            ConfirmedBoards++;
            if(SelectFlight(s,station,attempt) is { } choice)
            {
                var buy=new ActionPlan(Op.TakeFlight,"прямой рейс к цели",Id:station.Master,Node:choice.Node,Item:choice.Fare);
                if(station.Allowed(s,buy))
                {
                    ticket=new(s,choice,buy);
                    flight=attempt with {Action=Op.TakeFlight,Seq=s.Seq,Until=s.Time+4};
                    return buy;
                }
                TransferReason="conditions_changed";
            }
        }
        if(attempt.Action==Op.TakeFlight && !TravelState.Danger(s) && s.Time<attempt.Until)
            return new(Op.Wait,"проверяю посадку на рейс");
        if(attempt.Action==Op.OpenFlight && !station.CurrentVerified) examined[station.Node]=s.Time+30;
        flight=attempt with {Action=Op.CloseFlight,Seq=s.Seq,Until=s.Time+1};
        return new(Op.CloseFlight,"закрыть карту полётов",Id:station.Master);
    }
}
