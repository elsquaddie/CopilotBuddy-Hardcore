using System.Text.Json;

// Server data is only a capability bound in TrialWorld, not evidence that
// a monster chose to cast, a timer fired or the player suffered an effect.
internal sealed record ThreatAbility(int Spell,double Range,double Hold,bool Ranged,double MinRange,
    double Cast,double Delay,double Repeat,double Speed,double MaxDelay,double MaxRepeat,bool Stun)
{
    internal bool Valid=>Spell>0 && Range>MinRange && MinRange>=0 && Cast>=0 && Speed>=0 &&
        Hold>=0 && (Hold>0 || Ranged) && (!Stun || Hold>0) &&
        Delay>=0 && MaxDelay>=Delay && Repeat>=0 && MaxRepeat>=Repeat;
}

internal static class ThreatBook
{
    private sealed record Catalog(int Version,Dictionary<int,ThreatAbility[]> Entries);
    private static readonly Lazy<Dictionary<int,ThreatAbility[]>> index=new(Read);
    internal static ThreatAbility[] For(int entry)=>index.Value.GetValueOrDefault(entry)??[];

    private static Dictionary<int,ThreatAbility[]> Read()
    {
        var path=Path.Combine(AreaIndex.Folder,"local-threats.json");
        if(!File.Exists(path))
            throw new InvalidDataException("Build local threats with server/f21_threats.py --write in BuddyLab WSL");
        using var stream=File.OpenRead(path);
        if(JsonSerializer.Deserialize<Catalog>(stream) is not {Version:1,Entries:{Count:>0} rows} ||
            rows.Any(p=>p.Key<=0 || p.Value is not {Length:>0} || p.Value.Any(s=>s is not {Valid:true})))
            throw new InvalidDataException("Invalid local threat index");
        return rows;
    }
}
