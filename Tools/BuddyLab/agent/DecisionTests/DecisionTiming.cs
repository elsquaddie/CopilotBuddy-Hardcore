// Decision latency is wall time. A simulated response is measured separately
// on the world clock and requires an effect, never just a proposed action.
internal sealed class DecisionTiming
{
    private readonly List<double> ticks=[],delays=[];
    private readonly HashSet<ulong> known=[];
    private readonly Dictionary<ulong,double> waiting=[];
    private int stale,commands;
    private int prior,unanswered;
    internal void StartScene()
    {
        prior+=known.Count;
        unanswered+=waiting.Count;
        known.Clear();
        waiting.Clear();
    }
    internal ActionPlan Decide(Director d,Snapshot s)=>Decide(d.Step,s);

    internal ActionPlan Decide(Func<Snapshot,ActionPlan> decide,Snapshot s)
    {
        foreach(var u in s.Units)
            if(u.Attacker && !u.Dead && known.Add(u.Id)) waiting[u.Id]=s.Time;
        var then=System.Diagnostics.Stopwatch.GetTimestamp();
        var a=decide(s);
        ticks.Add(System.Diagnostics.Stopwatch.GetElapsedTime(then).TotalMilliseconds);
        return a;
    }

    internal void Applied(Snapshot s,ActionPlan a,string effect)
    {
        if(a.Op is not (Op.Stop or Op.Wait or Op.Done)) commands++;
        if(effect=="stale") stale++;
        if(waiting.Count==0 || !(effect is "heal" or "melee" or "cast" or "stomp" ||
            effect=="walk" && a.Op is Op.Escape or Op.Kite)) return;
        foreach(var at in waiting.Values) delays.Add((s.Time-at)*1000);
        waiting.Clear();
    }

    internal static double Percentile(IReadOnlyList<double> sorted,double fraction)=>
        sorted.Count==0?double.NaN:sorted[(int)Math.Ceiling(sorted.Count*fraction)-1];

    internal string Report()
    {
        static string Values(List<double> samples)
        {
            samples.Sort();
            return samples.Count==0?"n/a":FormattableString.Invariant(
                $"{Percentile(samples,.5):F3}/{Percentile(samples,.95):F3}/{Percentile(samples,.99):F3}");
        }
        return $"ticks={ticks.Count} decisionMs={Values(ticks)} risks={prior+known.Count} responseMs={Values(delays)} "+
            $"noResponse={unanswered+waiting.Count} stale={stale}/{commands}";
    }
}
