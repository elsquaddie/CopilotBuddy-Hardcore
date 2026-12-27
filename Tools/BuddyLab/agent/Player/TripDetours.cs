// One decision-thread owner, one background Pathfinder, no command authority.
// Discard the whole comparison when its baseline or any of its inputs changes.
internal sealed class TripDetours
{
    private sealed record Survey(Snapshot Frame,long Revision,AtlasStop Main,AtlasStop[] Stops)
    {
        internal bool Current(Snapshot s)=>
            Frame.Map==s.Map && Frame.Seq<=s.Seq && Frame.Time<=s.Time &&
            Frame.Pos==s.Pos && Frame.Slots==s.Slots &&
            Travel.MaySwim(Frame)==Travel.MaySwim(s) &&
            TripTerrain.Barriers(Frame).AsSpan().SequenceEqual(TripTerrain.Barriers(s)) &&
            TripTerrain.Patrols(Frame).AsSpan().SequenceEqual(TripTerrain.Patrols(s));
    }

    internal readonly record struct Delta(double Approach,double Extra,double Cost);
    private readonly Pathfinder paths=new();
    private Survey? survey;
    private Task<Dictionary<Point,Delta>>? work;
    private CancellationTokenSource? cancellation;
    internal Task? Pending=>work;
    internal bool Current(Snapshot s)=>survey?.Current(s)==true;

    internal void Reset()
    {
        survey=null;
        cancellation?.Cancel();
    }

    internal Dictionary<Point,Delta>? Read(Snapshot s,long revision,AtlasStop main,AtlasStop[] stops)
    {
        if(survey!=null && survey.Revision==revision && survey.Main==main &&
            survey.Stops.AsSpan().SequenceEqual(stops) && survey.Current(s) && work?.IsFaulted!=true)
            return work is {IsCompletedSuccessfully:true} ready ? ready.Result : null;
        Reset();
        if(work is {IsCompleted:false}) return null;
        _=work?.Exception;
        cancellation?.Dispose();
        cancellation=new();
        var token=cancellation.Token;
        // A newly observed forecast must not change the inputs of the worker
        // that is still pricing the previous snapshot.
        var frame=s with {Units=[..s.Units],ForecastPositions=s.ForecastPositions?.ToDictionary(),
            Motion=s.Motion is {} motion?motion with {Obstacles=[..motion.Obstacles]}:null};
        var request=survey=new(frame,revision,main,stops);
        work=Task.Run(()=>Compare(request,token),token);
        return null;
    }

    private Dictionary<Point,Delta> Compare(Survey query,CancellationToken token)
    {
        var frame=query.Frame;
        TripPath? Measure(Point from,Point to)
        {
            token.ThrowIfCancellationRequested();
            return TripTerrain.Measure(paths,frame,from,to);
        }
        Dictionary<Point,Delta> result=[];
        if(Measure(frame.Pos,query.Main.At) is not {Pass:true} direct) return result;
        foreach(var stop in query.Stops)
        {
            if(result.ContainsKey(stop.At) || Measure(frame.Pos,stop.At) is not {Pass:true} first ||
                Measure(stop.At,query.Main.At) is not {Pass:true} next) continue;
            result[stop.At]=new(first.Yards,Math.Max(0,first.Yards+next.Yards-direct.Yards),
                Math.Max(0,Cost(first)+Cost(next)-Cost(direct)));
        }
        return result;
    }

    // Convert seconds and the slope penalty used by WalkingCost to equivalent
    // running yards. SideTask.ExtraYards still reports physical distance.
    internal static double Cost(TripPath p)=>p.Yards+.65*p.Rise+(7/4.72-1)*p.WaterYards+7*p.Exposure;
}
