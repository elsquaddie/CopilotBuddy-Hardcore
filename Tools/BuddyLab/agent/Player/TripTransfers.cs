internal sealed partial class FieldTravelPlan
{
    // The board can close before *any* acknowledgement arrives. Retain the
    // transaction independently; silence is neither a rejection nor a refund.
    private sealed record Ticket(Snapshot Before,FlightOption Leg,ActionPlan Order)
    {
        public bool Issued,Debited,PaymentSeen,InAir,Expired;
        public long AirSeq;
        public double AirTime;
        public double? Landed;
        public long Seq=>Before.Seq;
        public double Time=>Before.Time;
        public bool Matches(Receipt r)=>r.Seq==Seq && CommandMatch.Same(Order,r.Command);
    }
    private Ticket? ticket;
    private sealed record ReturnCast(Snapshot Before,HomeInn Inn,Receipt? Sent=null);
    private ReturnCast? returning;
    internal int ConfirmedArrivals {get;private set;}
    internal int ConfirmedDebits {get;private set;}
    internal int ConfirmedReturns {get;private set;}
    internal string TransferReason {get;private set;}="";

    private ActionPlan? ObserveTicket(Snapshot s)
    {
        if(ticket is not {Expired:false} t) return null;
        if(s.Seq<=t.Seq || s.Time<t.Time) return new(Op.Wait,"жду новый снимок рейса");
        if(!t.Issued && s.Last is { } r && t.Matches(r) && r.At>=t.Time && r.At<=s.Time)
        {
            if(!r.Issued && !t.InAir && !t.Debited)
            {
                ticket=null;
                TransferReason="flight_not_issued";
                if(flight!=null) flight=flight with {Until=s.Time};
                return null;
            }
            t.Issued=r.Issued;
        }
        if(!t.PaymentSeen) t.PaymentSeen=ServiceEvidence.Confirmed(t.Before,s,t.Order);
        if(!t.Debited && t.Issued && t.PaymentSeen)
        {
            t.Debited=true;
            ConfirmedDebits++;
        }
        if(s.Travel?.Taxi?.Flying==true)
        {
            if(!t.InAir) ConfirmedFlights++;
            t.InAir=true;
            t.AirSeq=s.Seq;
            t.AirTime=s.Time;
            return null; // HandleTaxi owns the generic in-flight wait.
        }
        if(TravelState.Danger(s) || s.Dead) return null;
        if(t.InAir) return Landing(s,t);
        if(s.Travel?.Taxi?.Open==true) return null;
        if(s.Time-t.Time<15) return new(Op.Wait,"жду посадку без повторной оплаты");
        TransferReason="flight_unconfirmed";
        return null; // Return ground control, while keeping payment locked.
    }

    private ActionPlan Landing(Snapshot s,Ticket t)
    {
        airborne=false;
        bool ground=s.Travel is {Grounded:true,Active:false,Summoning:false,Swimming:false}
            && s.Travel.Taxi is not ({Flying:true} or {Open:true});
        if(!ground || s.Seq<=t.AirSeq || s.Time<=t.AirTime || s.LinkRecovering)
            return new(Op.Wait,"жду подтверждение приземления");
        t.Landed??=s.Time;
        if(s.Map==t.Before.Map && s.Pos.Distance(t.Leg.Destination)<=8 &&
            t.Issued && t.Debited && !s.Casting)
        {
            ticket=null;
            TransferReason="flight_arrived";
            ConfirmedArrivals++;
            return new(Op.Wait,"прибытие подтверждено, обновить маршрут");
        }
        if(s.Time-t.Landed<8) return new(Op.Wait,"сверяю место посадки и платёж");
        TransferReason="arrival_unconfirmed";
        // Never re-open a paid leg when the fare could not be reconciled.
        // A later walk to the same point cannot retroactively prove arrival.
        if(t.Debited) ticket=null;
        else t.Expired=true;
        return new(Op.Wait,"прибытие не подтверждено, проверить маршрут с текущего места");
    }

    private ActionPlan? ObserveHearth(Snapshot s)
    {
        if(returning is not { } cast) return null;
        if(s.Last is {Command.Op:Op.Hearth} r && r.Seq==cast.Before.Seq &&
            r.Command.Point==cast.Inn.Pos && r.Command.Item==6948 && r.At>=cast.Before.Time && r.At<=s.Time)
        {
            if(!r.Issued)
            {
                TransferReason="hearth_not_issued";
                returning=null;
                return null;
            }
            returning=cast=cast with {Sent=r};
        }
        if(s.Travel is {Grounded:true} && HomeChoice.Arrived(cast.Before,s with {Last=cast.Sent},cast.Inn))
        {
            TransferReason="hearth_arrived";
            returning=null;
            ConfirmedReturns++;
            return new(Op.Wait,"возврат подтверждён, обновить маршрут");
        }
        if(TravelState.Danger(s) || s.Dead) return null;
        if(s.Time-cast.Before.Time<17) return new(Op.Wait,"сверяю применение камня и место прибытия");
        TransferReason="hearth_unconfirmed";
        return null; // No second cast after an unknown outcome.
    }
}
