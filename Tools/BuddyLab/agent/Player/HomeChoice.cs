// An observed inn, not a zone label or a guessed zone centre.
internal sealed record HomeInn(string Name,int Map,Point Pos)
{
    public bool Known=>Map>=0 && float.IsFinite(Pos.X+Pos.Y+Pos.Z) &&
        !string.IsNullOrWhiteSpace(Name) && Name.Length>1 && !Pilot.ZoneLabel(Name);

    public bool Near(Snapshot s)=>s.Map==Map && s.Pos.Distance(Pos)<=5;
}

internal enum HomeMode { Defer, Walk, Hearth }
internal sealed record HomeDecision(HomeMode Mode,string Reason,double? WalkSeconds=null,double? HearthSeconds=null);

internal static class HomeChoice
{
    // D2 supplies null until the local sweep is complete. Routes are safe path
    // durations to the same destination from the hero and the inn respectively.
    public static HomeDecision Choose(Snapshot s,bool? localWork,HomeInn? inn,
        double? walkSeconds,double? onwardSeconds,double castSeconds=10)
    {
        if(Pending(s,localWork) is { } why) return new(HomeMode.Defer,why);

        double? walk=Duration(walkSeconds)?walkSeconds:null;
        if(Unavailable(s,inn,onwardSeconds,castSeconds) is { } reason)
            return new(walk==null?HomeMode.Defer:HomeMode.Walk,reason,walk);

        double? total=castSeconds+onwardSeconds;
        if(walk==null) return new(HomeMode.Hearth,"walk_unavailable",null,total);
        if(total<walk) return new(HomeMode.Hearth,"hearth_faster",walk,total);
        return new(HomeMode.Walk,total==walk?"equal_cost":"walk_faster",walk,total);
    }

    private static string? Pending(Snapshot s,bool? localWork)
    {
        if(!s.Calm) return "threat";
        if(s.Ui.Pane==Pane.Loot || s.LocalLoot) return "own_loot";
        if(s.Moving || s.Casting || s.Ui.Pane!=Pane.None ||
            s.Bag is {BindPrompt:true} or {Drinking:true} or {Eating:true}) return "busy";
        return localWork switch { null=>"local_unchecked", true=>"local_work", false=>null };
    }

    private static bool Duration(double? value)=>value is >=0 and <double.PositiveInfinity;

    private static string? Unavailable(Snapshot s,HomeInn? inn,double? onward,double cast)
    {
        if(inn is not {Known:true}) return "unknown_inn";
        if(s.Bag?.Bind!=inn.Name) return "wrong_bind";
        if(inn.Near(s)) return "at_inn";
        if(!s.Bag.CanHearth || s.Vitals is {Gcd:true} or {Stunned:true} or {Silenced:true})
            return "hearth_unavailable";
        if(cast<=0 || !double.IsFinite(cast)) return "cast_unavailable";
        return Duration(onward) && Duration(cast+onward)?null:"onward_unavailable";
    }

    private static bool Confirmed(Snapshot before,Snapshot after,HomeInn inn,Op op,double elapsed)=>
        after.Seq>before.Seq && after.Time>before.Time && double.IsFinite(after.Time) &&
        after.Last is {Issued:true} r && r.Command.Op==op && r.Seq==before.Seq &&
        r.At>=before.Time && r.At<=after.Time && after.Time-r.At+1e-6>=elapsed &&
        !after.Dead && inn.Known && inn.Near(after) &&
        after.Bag is {BindPrompt:false} bag && bag.Bind==inn.Name && bag.Area==inn.Name;

    public static bool Bound(Snapshot before,Snapshot after,HomeInn inn)=>
        inn.Near(before) && before.Bag is { } old && old.Bind!=inn.Name &&
        Confirmed(before,after,inn,Op.ConfirmHome,0);

    public static bool Arrived(Snapshot before,Snapshot after,HomeInn inn,double castSeconds=10)=>
        castSeconds>0 && double.IsFinite(castSeconds) && !inn.Near(before) &&
        !after.Casting && !HearthState.Moving(after) && (before.Travel==null || after.Travel!=null) && after.Travel is not
            ({Grounded:false} or {Active:true} or {Swimming:true} or {Summoning:true} or {Taxi.Flying:true} or {Taxi.Open:true}) &&
        before.Bag is {CanHearth:true} old && old.Bind==inn.Name && after.Bag is {CanHearth:false} &&
        Confirmed(before,after,inn,Op.Hearth,castSeconds);
}
