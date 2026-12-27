using System.Security.Cryptography;
using System.Text.Json;

internal sealed partial class DurationBench
{
    private static readonly JsonSerializerOptions Strict=new()
    {
        RespectRequiredConstructorParameters=true,RespectNullableAnnotations=true,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static string TrainingId(DurationRow[] train,DurationRow[] tune)=>
        Digest(JsonSerializer.SerializeToUtf8Bytes(new {train,tune}));
    internal static string Folder()
    {
        var root=new DirectoryInfo(Paths.Root);
        var dir=new DirectoryInfo(Path.Combine(root.FullName,"reports","modernization","M08"));
        if(root is not {Name:"BuddyLab",Parent.Name:"ModernLab"} || !dir.Exists ||
            !File.Exists(Path.Combine(dir.Parent!.FullName,"CASES.csv")) || File.Exists(Path.Combine(root.FullName,"BuddyLab.cmd")))
            throw new InvalidOperationException("M08 requires the isolated ModernLab");
        if(Environment.GetEnvironmentVariable("BUDDYLAB_M08_REVIEW") is {Length:>0} run)
        {
            if(run.Length>54 || !run.All(c=>char.IsAsciiLetterOrDigit(c) || c=='-'))
                throw new InvalidOperationException("invalid local review name");
            dir=new DirectoryInfo(Path.Combine(dir.FullName,"repeat-"+run));
            if(!dir.Exists) throw new InvalidOperationException("missing review folder");
        }
        for(var p=dir;p!=null;p=p.Parent)
            if(p.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidOperationException("linked lab");
        return dir.FullName;
    }
    internal static string Evidence(string name)
    {
        if(Path.GetFileName(name)!=name) throw new ArgumentException("expected a report name");
        var path=Path.Combine(Folder(),name);
        if(File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("linked report");
        return path;
    }
    private static bool Valid(DurationArtifact spec,string expected)
    {
        if(spec.Schema!=DurationFeatures.Schema || spec.Revision!=expected || spec.Population!="trial" ||
            !Known(spec.ActorGroup) || !Known(spec.Version) || !spec.Features.SequenceEqual(DurationFeatures.Names) ||
            spec.Sessions is <50 or >100000 || spec.Training.Length!=64 || !spec.Training.All(Uri.IsHexDigit) ||
            !spec.Fit.Valid() || spec.Support.Length is 0 or >500) return false;
        return spec.Support.Select(g=>g.Key).Distinct().Count()==spec.Support.Length &&
            spec.Support.All(g=>Known(g.Key) && g.Count is >0 and <=100000 && g.UpperQuartile is >0 and <600) &&
            spec.Support.Sum(g=>g.Count)==spec.Sessions;
    }
    private static DurationBench Restore(byte[] bytes,string digest,string revision)
    {
        try
        {
            if(bytes.Length is >0 and <=524288 && Digest(bytes)==digest &&
                JsonSerializer.Deserialize<DurationArtifact>(bytes,Strict) is {} spec && Valid(spec,revision))
                return new(spec);
        }
        catch(Exception ex) when(ex is JsonException or ArgumentException or NullReferenceException or OverflowException) { }
        return new();
    }
    private static string FileName(string revision)=>"Trial-"+revision+".json";
    internal static DurationBench LoadTrial()=>LoadTrial(false);
    internal static DurationBench LoadTrial(bool previous)
    {
        try
        {
            string revision=previous?Previous:Revision;
            string path=Evidence(FileName(revision));
            string sum=Evidence(FileName(revision)+".sha256");
            if(new FileInfo(path) is {Exists:true,Length:>0 and <=524288} &&
                new FileInfo(sum) is {Exists:true,Length:>=64 and <=66})
                return Restore(File.ReadAllBytes(path),File.ReadAllText(sum).Trim(),revision);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        return new();
    }

    internal static void Save(DurationBench bench,DurationRow[] training)
    {
        var current=bench.model??throw new InvalidDataException("insufficient trial sessions");
        var previous=current with {Revision=Previous,Fit=DurationRidge.Fit(training.Where(Trainable).ToArray(),1)};
        foreach(var spec in new[]{previous,current})
        {
            var bytes=JsonSerializer.SerializeToUtf8Bytes(spec);
            if(Restore(bytes,Digest(bytes),spec.Revision).model==null) throw new InvalidDataException("round trip");
            File.WriteAllBytes(Evidence(FileName(spec.Revision)),bytes);
            File.WriteAllText(Evidence(FileName(spec.Revision)+".sha256"),Digest(bytes));
            Console.WriteLine($"M08 model={spec.Revision} bytes={bytes.Length} training={spec.Sessions} " +
                $"contexts={spec.Support.Length} lambda={spec.Fit.Lambda} sha256={Digest(bytes)}");
        }
        foreach(var s in bench.tuning)
            Console.WriteLine($"tune lambda={s.Lambda} n={s.N} mae={s.Mae:F5} p95_under={s.P95:F5}");
    }
}
