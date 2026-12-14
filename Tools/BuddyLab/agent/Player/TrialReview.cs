using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class Expedition
{
    private sealed record RetryCase(string Name,int Seed);
    private static string Family(string text)=>Regex.Replace(text,@"-?\d+(?:[.,]\d+)?","#");
    private static void Review(string folder,Result[] results,Options options)
    {
        var issues=results.Where(r=>!r.Passed || r.MinHp<35)
            .GroupBy(r=>new {type=r.Passed?"low-health":r.Outcome,
                reason=r.Passed?"health below 35%":Family(r.Last)})
            .OrderByDescending(group=>group.Count()).Select(group=>new
            {
                group.Key.type,group.Key.reason,count=group.Count(),
                scenarios=group.GroupBy(r=>r.Scenario).Select(g=>new {scenario=g.Key,count=g.Count()}),
                examples=group.OrderBy(r=>r.MinHp).ThenBy(r=>r.Seed).Take(5)
                    .Select(r=>new {r.Scenario,r.Seed,r.Last,r.MinHp,r.Replans,r.Seconds,trace=$"{r.Seed}.trace.txt"})
            }).ToArray();
        var totals=results.GroupBy(r=>r.Scenario).Select(g=>new
        {
            name=g.Key,runs=g.Count(),passed=g.Count(r=>r.Passed),deaths=g.Count(r=>r.MinHp<=0),
            minHp=g.Min(r=>r.MinHp),yards=g.Sum(r=>(long)r.Distance),replans=g.Sum(r=>(long)r.Replans),
            secondsP95=g.OrderBy(r=>r.Seconds).ElementAt((int)Math.Ceiling(g.Count()*.95)-1).Seconds,
            visits=g.Sum(r=>r.Journey?.Visited??0),containers=g.Sum(r=>r.Journey?.Confirmed??0),
            additionalAggro=g.Sum(r=>r.Combat?.Extra??0),kites=g.Count(r=>r.Combat?.Kited==true)
        });
        File.WriteAllText(Path.Combine(folder,"review.json"),JsonSerializer.Serialize(
            new {mode="simulation",options,issues,totals},new JsonSerializerOptions{WriteIndented=true}));
    }

    public static int Recheck(string path)
    {
        var file=new FileInfo(path);
        if(!file.Exists || file.Name!="summary.json" || file.Length is <=0 or >64_000_000)
            throw new InvalidDataException("Expected an expedition summary.json");
        using var doc=JsonDocument.Parse(File.ReadAllBytes(file.FullName));
        var prior=doc.RootElement.GetProperty("summary");
        if(prior.GetProperty("mode").GetString()!="simulation") throw new InvalidDataException("Not a simulation");
        var settings=prior.GetProperty("config");
        var retry=doc.RootElement.GetProperty("results").EnumerateArray()
            .Where(r=>!r.GetProperty("Passed").GetBoolean() || r.GetProperty("MinHp").GetInt32()<35)
            .Select(r=>new RetryCase(r.GetProperty("Scenario").GetString()!,r.GetProperty("Seed").GetInt32())).ToArray();
        if(retry.Length==0){Console.WriteLine("No failed or low-health examples in this run.");return 0;}
        if(retry.Length>10000 || retry.Select(r=>r.Seed).Distinct().Count()!=retry.Length ||
            retry.Any(r=>r.Seed<0 || !Regex.IsMatch(r.Name,"^[A-Za-z0-9_-]{1,64}$")))
            throw new InvalidDataException("Invalid scenario or seed in batch");
        var options=Options.Parse(["--scenario",string.Join(',',retry.Select(r=>r.Name).Distinct()),
            "--runs",retry.Length.ToString(),"--seconds",settings.GetProperty("Seconds").GetInt32().ToString(),
            "--hz",settings.GetProperty("Hz").GetInt32().ToString(),"--workers",settings.GetProperty("Workers").GetInt32().ToString(),
            "--intent",settings.TryGetProperty("Intent",out var mode) && mode.GetBoolean()?"1":"0",
            "--district",settings.TryGetProperty("District",out var d) && d.GetBoolean()?"1":"0",
            "--economy",settings.TryGetProperty("Economy",out var e) && e.GetBoolean()?"1":"0",
            "--growth",settings.TryGetProperty("Growth",out var g) && g.GetBoolean()?"1":"0"]);
        return RunBatch(options,retry);
    }
}
