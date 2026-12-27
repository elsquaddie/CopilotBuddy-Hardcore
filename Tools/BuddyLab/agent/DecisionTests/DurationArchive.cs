using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Offline input is exactly the two M00 manifests. No directory discovery,
// decisions feed, character profile or current installation at extraction time.
internal static partial class DurationArchive
{
    private sealed record Fixture(string file,long bytes,string sha);
    private static string Report(string stage,string file)=>
        Path.Combine(Paths.Root,"reports","modernization",stage,file);
    private static string Archive(string file)=>DurationBench.Evidence("Archive-"+file);

    internal static void Run()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        Pilot.UseLocalIndex();
        var files=Manifest();
        var groups=File.ReadAllLines(Archive("groups.csv"));
        Check(groups.Length==files.Length+1 && groups[0]=="Session,ActorGroup,FixtureBytes","owner inventory");
        ArchiveChecks(files.Select(f=>Source(f)).ToArray());
        var sessions=new List<string>{Capture.Columns};
        var rows=new List<DurationRow>();
        var sessionsSeen=new HashSet<string>(StringComparer.Ordinal);
        var versions=new Dictionary<(Guid,Guid),string>();
        var lives=new HashSet<(double Time,long Seq,double Issued,ulong Target)>();
        DateTimeOffset? previous=null;
        for(int i=0;i<files.Length;i++)
        {
            var file=files[i];
            string name=$"s{i+1:D3}";
            var owner=groups[i+1].Split(',');
            Check(owner.Length==3 && owner[0]==name && owner[2]==file.bytes.ToString(CultureInfo.InvariantCulture)
                && owner[1] is "unknown" or "a001" or "a002" or "a003" or "a004",name+" owner key");
            var run=new Capture(name,owner[1],versions,lives);
            string path=Source(file);
            foreach(string line in Verified(file,path)) run.Add(line);
            var end=path+".ended";
            bool ended=File.Exists(end);
            if(ended) Check(run.Identities.Contains(File.ReadAllText(end).Trim()),name+" end marker");
            run.Close(ended?"end-marker":"unmarked-eof");
            Check(previous is null || run.FirstUtc>previous,name+" time order");
            previous=run.LastUtc;
            Check(run.Identities.All(sessionsSeen.Add),name+" shared session across recordings");
            sessions.Add(run.Summary(ended));
            rows.AddRange(run.Rows);
            if((i+1)%10==0) Console.WriteLine($"validated {i+1}/{files.Length} recordings");
        }
        Check(rows.Count>0 && rows.Select(r=>r.Episode).Distinct().Count()==rows.Count &&
            rows.Select(r=>(r.Session,r.Seq)).Distinct().Count()==rows.Count,"duplicate opening");
        Check(rows.All(r=>r.Result.End=="kill" ?
            r.Result is {Interrupted:false,Seconds:>0} && r.Result.Observed==r.Result.Seconds :
            r.Result.Interrupted && r.Result.Seconds==null && r.Result.Observed>=0),"invalid outcome");
        File.WriteAllLines(Archive("episodes.jsonl"),rows.Select(r=>JsonSerializer.Serialize(r)));
        File.WriteAllLines(Archive("sessions.csv"),sessions);
        Console.WriteLine($"{DurationFeatures.Schema} archive files={files.Length} sessions={sessionsSeen.Count} "+
            $"versions={versions.Count} episodes={rows.Count} labeled={rows.Count(r=>r.Result.End=="kill")} "+
            $"no-duplicate-lives={lives.Count==rows.Count}");
    }

    private static string Source(Fixture f)=>Path.Combine(Paths.Root,"datasets","agent",f.file);

    private static Fixture[] Manifest()
    {
        var files=new[]{"Fixtures","Extra"}
            .SelectMany(name=>JsonSerializer.Deserialize<Fixture[]>(File.ReadAllText(Report("M00",name+".json")))!)
            .OrderBy(f=>f.file,StringComparer.Ordinal).ToArray();
        Check(files.Length==45 && files.Select(f=>f.file).Distinct().Count()==files.Length &&
            files.Select(f=>f.sha).Distinct().Count()==files.Length &&
            files.All(f=>DateTime.TryParseExact(f.file,"'field-'yyyyMMdd-HHmmss'.jsonl'",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out _)),"changed or duplicate M00 inventory");
        return files;
    }

    // Check exact bytes during the single streaming pass. M00 has only complete
    // lines, so an uncommitted tail or an edited input invalidates the export.
    private static IEnumerable<string> Verified(Fixture f,string path)
    {
        using var stream=File.OpenRead(path);
        Check(stream.Length==f.bytes,"fixture length");
        stream.Position=stream.Length-1;
        Check(stream.ReadByte()==10,"uncommitted tail");
        stream.Position=0;
        using var hash=SHA256.Create();
        using var hashed=new CryptoStream(stream,hash,CryptoStreamMode.Read);
        using var reader=new StreamReader(hashed,new UTF8Encoding(false,true),true,65536);
        while(reader.ReadLine() is {} line) yield return line;
        Check(string.Equals(Convert.ToHexString(hash.Hash!),f.sha,StringComparison.OrdinalIgnoreCase),
            "fixture differs from M00");
    }
}
