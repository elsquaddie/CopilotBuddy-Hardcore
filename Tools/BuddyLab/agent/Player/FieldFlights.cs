internal sealed partial class FieldTravelPlan
{
    private sealed record FlightAttempt(FlightView Station,Point? Target,float? Walking,Op? Action,long Seq,double Until,
        int Contacts=0);
    private FlightAttempt? flight;
    private readonly Dictionary<int,double> examined=[];
    private readonly HashSet<(int,int)> requested=[];
    private bool airborne;
    internal int ConfirmedFlights {get;private set;}
    internal int ConfirmedBoards {get;private set;}

    internal void ReleaseBoard(Snapshot s)
    {
        if(flight!=null) examined[flight.Station.Node]=s.Time+30;
        flight=null;
        // Keep requested legs. A missing acknowledgement is not a refund.
    }

    private ActionPlan? VisitMaster(Snapshot s,float? remaining,Point? target)
    {
        if(s.Travel?.Taxi is not {Open:false,Reach:true,Flying:false} station || !s.Calm ||
            s.Ui.Pane!=Pane.None || s.Casting || s.Hp<85 || flight!=null ||
            examined.GetValueOrDefault(station.Node)>s.Time) return null;
        flight=new(station,target,remaining,null,s.Seq,s.Time+4);
        return Prepare(s,flight,station);
    }

    // Commit before braking. The next tick may no longer have a Walk goal.
    private ActionPlan? Prepare(Snapshot s,FlightAttempt attempt,FlightView? station)
    {
        if(!s.Calm || s.Casting || s.Hp<85 || s.Guarding || s.Returning || s.Ui.Pane!=Pane.None ||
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
        flight=attempt with {Action=Op.OpenFlight,Seq=s.Seq,Until=s.Time+3,Contacts=attempt.Contacts+1};
        return new(Op.OpenFlight,"проверить точку полётов и доступные рейсы",Id:station.Master,Node:station.Node);
    }

    private FlightOption? SelectFlight(Snapshot s,FlightView station,FlightAttempt attempt)
    {
        if(attempt.Target is not { } target || attempt.Walking is not >0 || !s.Calm) return null;
        // Compare against a direct ground mount at maximum normal speed.
        // Cap the unknown last leg and allow boarding, landing and re-planning.
        double budget=attempt.Walking.Value/14;
        return station.Links.Where(l=>station.Affordable(s,l) && !requested.Contains((station.Node,l.Node)))
            .Select(l=>(leg:l,tail:l.Destination.Distance(target)))
            .Where(x=>x.tail<=250 && x.leg.Seconds>0 && x.leg.Seconds+x.tail/7+20<budget)
            .OrderBy(x=>x.leg.Seconds+x.tail/7).ThenBy(x=>x.leg.Fare)
            .Select(x=>x.leg).FirstOrDefault();
    }

    // No planner motion or further payment while the server controls the ride.
    internal ActionPlan? HandleTaxi(Snapshot s)
    {
        var station=s.Travel?.Taxi;
        if(station?.Flying==true)
        {
            if(!airborne && flight?.Action==Op.TakeFlight) ConfirmedFlights++;
            airborne=true;
            flight=null;
            pending=null;
            return new(Op.Wait,"перелёт подтверждён, жду посадки");
        }
        if(airborne) {airborne=false;return new(Op.Wait,"посадка, обновить маршрут");}
        if(flight is not { } attempt)
            return station?.Open==true?new(Op.Wait,"открыта ручная карта полётов"):null;
        if(attempt.Action==null) return Prepare(s,attempt,station);
        if(s.Last is { } last && last.Seq==attempt.Seq && last.Command.Op==attempt.Action && !last.Issued)
        {
            if(attempt.Action==Op.OpenFlight)
            {
                flight=null;
                return station?.Open==true?new(Op.Wait,"открыта ручная карта полётов"):null;
            }
        }
        if(station is not {Open:true})
        {
            // First interaction can unlock the point without a board. Only
            // repeat the free contact, never the paid flight request.
            if(attempt.Action==Op.OpenFlight && !TravelState.Danger(s) && s.Time>=attempt.Until)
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
            if(TravelState.Danger(s) || attempt.Action==Op.CloseFlight || s.Time>=attempt.Until)
            {
                flight=null;
                return null;
            }
            return new(Op.Wait,"жду карту полётов или начало перелёта");
        }
        if(station.Master!=attempt.Station.Master || station.Node!=attempt.Station.Node)
            return new(Op.Stop,"сменился распорядитель полётов");
        if(attempt.Action==Op.CloseFlight)
            return s.Time>=attempt.Until?new(Op.Stop,"карта полётов не закрылась"):new(Op.Wait,"закрытие карты");
        if(attempt.Action==Op.OpenFlight && !TravelState.Danger(s) && s.Time<attempt.Until)
        {
            if(!station.CurrentVerified) return new(Op.Wait,"проверяю текущую точку на карте полётов");
            examined[station.Node]=s.Time+120;
            ConfirmedBoards++;
            if(SelectFlight(s,station,attempt) is { } choice)
            {
                requested.Add((station.Node,choice.Node));
                flight=attempt with {Action=Op.TakeFlight,Seq=s.Seq,Until=s.Time+4};
                return new(Op.TakeFlight,"прямой рейс к цели",Id:station.Master,Node:choice.Node,Item:choice.Fare);
            }
        }
        if(attempt.Action==Op.TakeFlight && !TravelState.Danger(s) && s.Time<attempt.Until)
            return new(Op.Wait,"проверяю посадку на рейс");
        if(attempt.Action==Op.OpenFlight && !station.CurrentVerified) examined[station.Node]=s.Time+30;
        flight=attempt with {Action=Op.CloseFlight,Seq=s.Seq,Until=s.Time+1};
        return new(Op.CloseFlight,"закрыть карту полётов",Id:station.Master);
    }
}
