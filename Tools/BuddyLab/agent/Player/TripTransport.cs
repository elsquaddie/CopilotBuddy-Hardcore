// One quote is for one journey from the current observation. Only ground
// travel may be reused on later legs without another board / bag observation.
internal enum TripMode { Walk, Form, Mount, Flight, Hearth }
internal sealed record TripQuote(TripMode Mode,double Seconds,int Copper,string Reason,FlightOption? Leg=null)
{
    internal double Cost=>TripUtility.Cost(Seconds,Copper);
}
internal readonly record struct TripChoices(TripQuote? Best,string Flight,string Hearth);

internal static class TripTransport
{
    // Seconds in the offline model. Approach and onward paths are separate.
    internal const double Boarding=3,Landing=2;

    internal static TripQuote? Best(Snapshot s,Point target,TripPath? path,TripMetric? metric=null,
        HomeInn? inn=null,bool? localWork=null,int reserve=FlightView.ServiceFloor,bool groundOnly=false)=>
        groundOnly?Ground(s,path):Compare(s,target,path,metric,inn,localWork,reserve).Best;

    internal static TripChoices Compare(Snapshot s,Point target,TripPath? path,TripMetric? metric=null,
        HomeInn? inn=null,bool? localWork=null,int reserve=FlightView.ServiceFloor)
    {
        var best=Ground(s,path);
        if(s.Travel?.Taxi?.Flying==true || s.Returning || s.Guarding || s.Parking || s.LinkRecovering)
            return new(best,"busy","busy");
        if(!s.Calm || s.LocalLoot || localWork==true)
        {
            string why=!s.Calm?"threat":s.LocalLoot?"own_loot":"local_work";
            return new(best,why,why);
        }
        var home=Home(s,target,best,metric,inn,localWork);
        if(home.Mode==HomeMode.Hearth) best=new(TripMode.Hearth,home.HearthSeconds!.Value,0,home.Reason);
        var (ticket,rejection)=Flight(s,target,metric,reserve);
        if(ticket!=null && (best==null || ticket.Cost<best.Cost))
            return new(ticket,"flight_faster",home.Mode==HomeMode.Hearth?"flight_faster":home.Reason);
        return new(best,ticket==null?rejection:"other_cheaper",home.Reason);
    }

    private static HomeDecision Home(Snapshot s,Point target,TripQuote? ground,TripMetric? metric,
        HomeInn? inn,bool? localWork)
    {
        if(inn!=null && s.Map!=inn.Map) return new(HomeMode.Defer,"wrong_map");
        if(s.Travel is {Active:true} or {Summoning:true} or {Grounded:false} || HearthState.Moving(s))
            return new(HomeMode.Defer,"busy");
        double? onward=inn is {Known:true} && s.Bag is {CanHearth:true} bag && bag.Bind==inn.Name &&
            localWork==false ? Foot(inn.Pos,target,metric) : null;
        return HomeChoice.Choose(s,localWork,inn,ground?.Seconds,onward);
    }

    private static (TripQuote? quote,string reason) Flight(Snapshot s,Point target,TripMetric? metric,int reserve)
    {
        if(s.Travel?.Taxi is not {Open:true,CurrentVerified:true,Flying:false} desk)
            return (null,"station_unverified");
        if(desk.Links.Length==0) return (null,"node_unknown");
        double? approach=desk.Reach?0:Foot(s.Pos,desk.Position,metric);
        if(approach==null) return (null,"approach_unknown");
        TripQuote? best=null;
        string? first=null;
        foreach(var leg in desk.Links)
        {
            if(desk.Refusal(s,leg,reserve) is { } refusal) {first??=refusal;continue;}
            if(Foot(leg.Destination,target,metric) is not { } tail) {first??="onward_unavailable";continue;}
            double seconds=approach.Value+Boarding+leg.Seconds+Landing+tail;
            if(!double.IsFinite(seconds)) {first??="flight_unknown";continue;}
            var offer=new TripQuote(TripMode.Flight,seconds,leg.Fare,"flight_faster",leg);
            if(best==null || offer.Cost<best.Cost || offer.Cost==best.Cost && offer.Copper<best.Copper)
                best=offer;
        }
        return (best,first??"node_unknown");
    }

    // Never estimate a river crossing from straight-line proximity. At the
    // destination itself the onward leg is genuinely empty.
    private static double? Foot(Point from,Point to,TripMetric? metric)=>
        from==to?0:Walk(metric?.Invoke(from,to));

    private static double? Walk(TripPath? path)
    {
        if(path is not {Pass:true,Yards:>=0,Rise:>=0,WaterYards:>=0,Exposure:>=0} p ||
            p.WaterYards>p.Yards || !double.IsFinite(p.Yards+p.Rise+p.WaterYards+p.Exposure)) return null;
        return (p.Yards-p.WaterYards)/7+p.WaterYards/4.72+p.Rise/14+p.Exposure;
    }

    internal static TripQuote? Ground(Snapshot s,TripPath? path,bool shift=true,bool mount=true)
    {
        if(Walk(path) is not { } foot || path is not { } p) return null;
        var walk=new TripQuote(TripMode.Walk,foot,0,"walk");
        var t=s.Travel;
        if(t==null || t.Summoning || t.Taxi?.Flying==true || !t.Active && !t.Safe(s)) return walk;
        // Do not extrapolate a transport bonus through a change of terrain
        // without knowing where the transition occurs.
        if(t.Swimming?p.WaterYards!=p.Yards:p.WaterYards>0) return walk;
        double run=p.Yards/(t.Swimming?4.72:7);
        double overhead=p.Rise/14+p.Exposure;
        bool inForm=t.Form && t.ActiveForm==t.FormSpell && t.ShiftBonus>0;
        double form=inForm || !t.Active && shift && t.CanShift(s)
            ? overhead+run/(1+t.ShiftBonus/100d)+(inForm?0:.5):double.PositiveInfinity;
        bool ride=t.Outdoors && t.Grounded && !t.Swimming && t.Bonus is >0 and <=100 &&
            (t.Mounted || !t.Active && mount && t.MountSpell>0 && t.CastMs is >0 and <=10000);
        double mounted=ride?overhead+run/(1+t.Bonus/100d)+(t.Mounted?0:t.CastMs/1000d+.65):double.PositiveInfinity;
        if(foot-Math.Min(form,mounted)<(t.Active?0:.75)) return walk;
        return form<=mounted ? new(TripMode.Form,form,0,"form") : new(TripMode.Mount,mounted,0,"mount");
    }
}
