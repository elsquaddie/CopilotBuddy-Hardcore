// All time estimates use seconds. Travel after a fight includes the walk
// to the predicted body, plus any extra yards needed to rejoin the main job.
internal readonly record struct EncounterCost(double Fighting,double Recovery,double Setup,
    double ApproachYards,double PickupYards,double ExtraReturnYards)
{
    private const double WalkSpeed=7,Interaction=2;

    internal double Seconds=>Fighting+Recovery+Setup+ApproachYards/WalkSpeed+
        LootSeconds(PickupYards,ExtraReturnYards);

    internal static double LootSeconds(double approachYards,double extraReturnYards=0)=>
        Interaction+(approachYards+extraReturnYards)/WalkSpeed;

    internal static double RecoverySeconds(Snapshot s,Forecast f)=>
        Math.Max(f.DamagePct*.12,15.0*f.Mana/s.Vitals!.Max);

    internal static double Yards(Point from,Point to,Terrain? floor)
    {
        double direct=from.Distance(to);
        if(floor==null || from==to) return direct;
        try {return Math.Max(direct,floor.Route(from,to,false).Yards);}
        catch(InvalidDataException){return double.PositiveInfinity;}
    }

    internal static double ExtraReturn(Point from,Point body,Point? resume,Terrain? floor)=>
        RoutedReturn(from,body,resume,(a,b)=>Yards(a,b,floor));

    // Both routes are directed. A failed reference route must never turn an
    // unverified diversion into a zero-cost return through Infinity-Infinity.
    internal static double RoutedReturn(Point from,Point body,Point? resume,Func<Point,Point,double> yards)
    {
        if(resume is not Point goal) return 0;
        double direct=yards(from,goal);
        if(!double.IsFinite(direct)) return double.PositiveInfinity;
        return Math.Max(0,yards(body,goal)-direct);
    }
}

// Distances alone may be reused. A fresh snapshot always determines target
// eligibility, patrol safety, credit, and the point to which we would return.
internal sealed class EncounterRoutes
{
    private readonly Dictionary<(Point,Point),double> lengths=[];
    private Terrain? floor;
    private double refreshed;
    internal int Queries {get;private set;}

    internal void Begin(Terrain? terrain,double time)
    {
        Queries=0;
        if(floor==terrain && time>=refreshed && time<refreshed+1 && lengths.Count<=32) return;
        lengths.Clear();
        floor=terrain;
        refreshed=time;
    }

    internal double Yards(Point from,Point to)
    {
        if(lengths.TryGetValue((from,to),out double cost)) return cost;
        if(floor!=null && from!=to) Queries++;
        return lengths[(from,to)]=EncounterCost.Yards(from,to,floor);
    }
}
