using System.Security.Cryptography;
using System.Text.Json;

internal sealed record PaceSample(int Seed,int Zone,int Entry,int Gap,double Seconds);

// Learn the time from the first defensive choice through the observed end of
// combat. Average within each start before aggregating across independent seeds.
internal sealed class CampaignPace(IEnumerable<PaceSample> samples)
{
    private readonly PaceSample[] data=samples.ToArray();
    private readonly Dictionary<(int,int,int),double?> cache=[];
    internal string Source {get;private init;}="";
    internal int Samples=>data.Length;

    internal double? Predict(int zone,int entry,int gap)
    {
        var key=(zone,entry,gap);
        if(cache.TryGetValue(key,out var estimate)) return estimate;
        var times=data.Where(p=>p.Zone!=zone && p.Entry!=entry && p.Gap==gap)
            .GroupBy(p=>p.Seed).Select(g=>g.Average(p=>p.Seconds)).Order().ToArray();
        if(times.Length>=3) estimate=(times[times.Length/2]+times[(times.Length-1)/2])/2;
        return cache[key]=estimate;
    }

    private sealed record Archive(string Tag,string TrainingSha256);

    internal static CampaignPace Load(CampaignAreas areas)
    {
        var file=Path.Combine(Paths.Root,"scenarios","strategy.json");
        var archive=JsonSerializer.Deserialize<Archive>(File.ReadAllBytes(file))??throw new InvalidDataException("Missing archive");
        if(!System.Text.RegularExpressions.Regex.IsMatch(archive.Tag,@"\A[a-z0-9][a-z0-9_-]{0,63}\z"))
            throw new InvalidDataException("Invalid calibration tag");
        var path=Path.Combine(Paths.Root,"builds","tactics",archive.Tag,"training.json");
        var bytes=File.ReadAllBytes(path);
        var hash=Convert.ToHexStringLower(SHA256.HashData(bytes));
        if(hash!=archive.TrainingSha256) throw new InvalidDataException("Changed calibration archive");
        var runs=JsonSerializer.Deserialize<TacticResult[]>(bytes)??throw new InvalidDataException("Missing results");
        var controls=runs.Where(r=>r.Arm==TacticArm.Rules).ToArray();
        if(controls.Length<3 || controls.DistinctBy(r=>r.Seed).Count()!=controls.Length ||
            controls.Any(r=>r.Outcome!="finish" || r.Unsafe!=0 || r.Choices.Any(c=>c.Changed)))
            throw new InvalidDataException("Expected distinct successful training controls");
        var data=controls.SelectMany(r=>r.Choices.Where(c=>c is {Received:true,Hit:true,Won:true,Extra:false} && c.End>c.Tick)
            .Select(c=>new PaceSample(r.Seed,areas.Region(c.State.Entry),c.State.Entry,
                c.State.Level-c.State.EnemyLevel,(c.End-c.Tick)*Campaign.Step))).ToArray();
        if(data.Length==0) throw new InvalidDataException("Missing observed combat durations");
        return new(data){Source=hash};
    }
}
