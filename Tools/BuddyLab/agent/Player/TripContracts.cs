// A missing measurement is unknown. Pass=false is a proven rejection.
// Distances are yards, Rise is cumulative ascent, Exposure adds seconds
// for an uncertain but admissible traversal. Never price a rejected leg.
internal readonly record struct TripPath(double Yards,double Rise,double WaterYards,double Exposure,bool Pass,string Reason="");
internal delegate TripPath? TripMetric(Point from,Point to);
internal static class TripUtility
{
    internal static double Cost(double seconds,int copper)=>2*seconds+.1*copper;
}
