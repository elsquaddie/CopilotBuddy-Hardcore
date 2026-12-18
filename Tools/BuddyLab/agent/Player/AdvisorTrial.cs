using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static class AdvisorTrial
{
    private static string Hash(string path)
    {
        using var file=File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    public static int Run(string[] args)
    {
        if(args is not ["catalog" or "replay",var tag] ||
            !Regex.IsMatch(tag,@"\A[a-z0-9][a-z0-9_-]{0,63}\z"))
            throw new ArgumentException("advisor catalog|replay TAG");
        bool replay=args[0]=="replay";
        var dir=Path.Combine(Paths.Root,"datasets","e2",tag);
        string FileAt(string name)=>Path.Combine(dir,name);
        StreamWriter Create(string name)=>new(new FileStream(FileAt(name),FileMode.CreateNew,FileAccess.Write));
        if(!replay && Directory.Exists(dir)) throw new IOException("Use a fresh tag");
        Directory.CreateDirectory(dir);
        if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0) throw new IOException("Linked run");
        var timer=Stopwatch.StartNew();
        // Bind the recommendations before opening any test outcome. Never parse them as actions.
        string? plan=replay?Hash(FileAt("plans.jsonl")):null;
        var cases=AdvisorCases.Load();
        var map=AreaIndex.Load(1);
        var terrain=new Pathfinder();
        string[]? frozen=replay?File.ReadAllLines(FileAt("catalog.jsonl")):null;
        if(replay && frozen!.Length!=cases.Length) throw new InvalidDataException("Incomplete catalog");
        string output=replay?"results.jsonl":"train.jsonl";
        int attempts=0;
        using(var catalog=replay?null:Create("catalog.jsonl"))
        using(var results=Create(output))
        {
            for(int i=0;i<cases.Length;i++)
            {
                var item=cases[i];
                var basis=new AdvisorReplay(item,map,terrain);
                if(replay && basis.Catalog!=frozen![i]) throw new InvalidDataException("Changed case "+item.Id);
                catalog?.WriteLine(basis.Catalog);
                if(item.Split!=(replay?"test":"train")) continue;
                foreach(string action in basis.Actions.OrderByDescending(a=>a==basis.Control))
                {
                    var run=action==basis.Control?basis:new AdvisorReplay(item,map,terrain);
                    if(basis.Catalog!=run.Catalog) throw new InvalidDataException("Mismatched branch "+item.Id);
                    results.WriteLine(run.Play(action));
                    attempts++;
                }
                if((i+1)%60==0) Console.WriteLine($"{args[0]} {i+1}/{cases.Length}, attempts {attempts}");
            }
        }
        var summary=new {catalog=Hash(FileAt("catalog.jsonl")),train=Hash(FileAt("train.jsonl")),
            plan,results=replay?Hash(FileAt(output)):null,attempts,seconds=timer.Elapsed.TotalSeconds};
        using var seal=Create(args[0]+".json");
        seal.WriteLine(JsonSerializer.Serialize(summary));
        Console.WriteLine(JsonSerializer.Serialize(summary));
        return 0;
    }
}
