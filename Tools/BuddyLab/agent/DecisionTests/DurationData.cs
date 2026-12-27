using System.Globalization;
using System.Text.Json;

internal sealed partial class DurationBench
{
    private sealed record DataSet(string Population,string File,string Schema,string Checksum,long Bytes,
        DurationRow[] Train,DurationRow[] Tune,DurationRow[] Test);
    // Frozen byte streams of duration-solo-v1, including holdout. A training hash
    // cannot detect a training row relabelled as a new test episode.
    private const string TrialSha="925F430D87A3C940BD05CC8DD7125C4E21C7E543A8CCF4942D895D99960C48C5";
    private const string ArchiveSha="77211031B60866D68E041219382CCA8A43C7EB5D9B62F5293D93566DCEA3461E";
    private static int Number(string session,bool sim)
    {
        if(session.Length!=(sim?5:4) || session[0]!='s' ||
            !int.TryParse(session.AsSpan(1),NumberStyles.None,CultureInfo.InvariantCulture,out var n) ||
            n<1 || n>(sim?360:45)) throw new InvalidDataException("M08 unexpected session");
        return n;
    }
    private static DataSet Read(bool sim)
    {
        string population=sim?"trial":"archive";
        string name=sim?"Trial-episodes.jsonl":"Archive-episodes.jsonl";
        string file=Evidence(name);
        if(new FileInfo(file).Length is <=0 or >2097152) throw new InvalidDataException("M08 dataset size");
        return Parse(sim,population,name,File.ReadAllBytes(file));
    }
    private static DataSet Parse(bool sim,string population,string name,byte[] bytes)
    {
        string hash=Digest(bytes);
        if(hash!=(sim?TrialSha:ArchiveSha)) throw new InvalidDataException("M08 frozen dataset mismatch "+name);
        using var stream=new StreamReader(new MemoryStream(bytes,false));
        var parsed=new List<DurationRow>();
        while(stream.ReadLine() is {} line)
            parsed.Add(JsonSerializer.Deserialize<DurationRow>(line,Strict)??throw new InvalidDataException("empty episode"));
        var all=parsed.ToArray();
        var order=all.Select(x=>Number(x.Session,sim)).ToArray();
        if(all.Length==0 || all.Select(r=>r.Episode).Distinct().Count()!=all.Length ||
            all.DistinctBy(r=>(r.Session,r.Seq)).Count()!=all.Length || !order.SequenceEqual(order.Order()) ||
            sim && !order.SequenceEqual(Enumerable.Range(1,360)))
            throw new InvalidDataException("M08 duplicate, missing or out of order");
        foreach(var row in all)
        {
            var r=row.Result;
            if(row.Population!=population || row.Time<0 || row.IssuedTime<row.Time || r.Observed<0 ||
                !double.IsFinite(r.Observed) || (r.End=="kill"? !Label(row) || r.Seconds!=r.Observed :
                    !r.Interrupted || r.Seconds.HasValue))
                throw new InvalidDataException("M08 inconsistent label "+row.Episode);
        }
        int first=sim?240:27,second=sim?300:36;
        var train=all.Where(r=>Number(r.Session,sim)<=first).ToArray();
        var tune=all.Where(r=>Number(r.Session,sim)>first && Number(r.Session,sim)<=second).ToArray();
        var test=all.Where(r=>Number(r.Session,sim)>second).ToArray();
        return new(population,name,DurationFeatures.Schema,hash,bytes.Length,train,tune,test);
    }
    internal static DurationBench ForJourneys()
    {
        var trial=Read(true);
        var bench=LoadTrial();
        if(bench.model==null || bench.model.Training!=TrainingId(trial.Train,trial.Tune))
            throw new InvalidDataException("M08 journeys require matching trial model and dataset");
        foreach(var row in trial.Train.Take(8)) _=bench.Predict(row);
        return bench;
    }
    internal static void FitTrial()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        var data=Read(true);
        Console.WriteLine($"M08 train={data.Train.Length} tune={data.Tune.Length} held_out={data.Test.Length} " +
            $"schema={data.Schema} input={data.Checksum} bytes={data.Bytes}");
        var bench=Learn(data.Train,data.Tune);
        Save(bench,data.Train);
        var loaded=LoadTrial();
        if(loaded.model?.Training!=TrainingId(data.Train,data.Tune) ||
            !JsonSerializer.SerializeToUtf8Bytes(loaded.model).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(bench.model)))
            throw new InvalidDataException("M08 invalid saved candidate");
        Console.WriteLine("M08 candidate read back, new or modified field profiles=0");
    }
}
