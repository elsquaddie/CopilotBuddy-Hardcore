using System.Text.Json;
using System.Text.Json.Nodes;

internal static partial class DurationArchive
{
    private static void Check(bool ok,string label)
    {
        if(!ok) throw new InvalidDataException("M08 archive: "+label);
    }

    // Pin two independently measured starts, before and after the schema change.
    // Change only observations after choice. Do not reuse a previous feature object.
    private static DurationRow[] Replay(string session,IEnumerable<string> lines)
    {
        var run=new Capture(session,"a001",[],[]);
        foreach(var line in lines) run.Add(line);
        run.Close("unmarked-eof");
        return run.Rows.ToArray();
    }

    private static void ArchiveChecks(string[] files)
    {
        Audit(files[10],"s011",1698,1699,2178,15.4132964);
        Audit(files[44],"s045",1420,1421,1746,10.4895915);
    }

    private static void Audit(string file,string session,int decision,int issued,int body,double duration)
    {
        IEnumerable<string> Window(string variant)
        {
            bool initial=true;
            foreach(var line in FieldReview.Lines(file))
            {
                if(variant=="other-stream" && initial)
                {
                    initial=false;
                    var header=JsonNode.Parse(line)!;
                    header["session"]="other";
                    yield return header.ToJsonString();
                    continue;
                }
                if(line.Contains($"\"frame\":{{\"Seq\":{issued},",StringComparison.Ordinal))
                {
                    if(variant=="stale")
                    {
                        var rejected=JsonNode.Parse(line)!;
                        rejected["effect"]="stale";
                        yield return rejected.ToJsonString();
                        yield break;
                    }
                    if(variant=="change")
                    {
                        var node=JsonNode.Parse(line)!;
                        node["frame"]!["Hp"]=38;
                        node["frame"]!["Mana"]=15;
                        yield return node.ToJsonString();
                    }
                    else yield return line;
                    if(variant=="cut") yield break;
                    if(variant=="copy") yield return line;
                    continue;
                }
                if(!line.Contains($"\"frame\":{{\"Seq\":{body},",StringComparison.Ordinal))
                {
                    yield return line;
                    continue;
                }
                if(variant=="change")
                {
                    var node=JsonNode.Parse(line)!;
                    var f=node["frame"]!;
                    f["Dead"]=true;
                    f["Hp"]=0;
                    f["Mana"]=0;
                    f["Units"]=new JsonArray();
                    yield return node.ToJsonString();
                }
                else yield return line;
                yield break;
            }
        }
        var rows=Replay(session,Window("base"));
        Check(rows.Length==1,$"{session} first observed life, got {rows.Length}");
        var first=rows[0];
        Check(first.Seq==decision && first.IssuedSeq==issued && first.Time<first.IssuedTime &&
            first.Result is {End:"kill",Seconds:double seconds,Interrupted:false} &&
            Math.Abs(seconds-duration)<.000001,session+" confirmed timing");
        var changed=Replay(session,Window("change")).Single();
        var cut=Replay(session,Window("cut")).Single();
        var copy=Replay(session,Window("copy")).Single();
        var switched=Replay(session,Window("other-stream")).Single();
        Check(first.ActorGroup=="a001" && switched.ActorGroup=="unknown" &&
            Replay(session,Window("stale")).Length==0,session+" owner boundary or rejected cast");
        Check(changed.Result is {End:"death",Seconds:null,MinHp:0,Interrupted:true} &&
            cut.Result is {End:"cut",Seconds:null,Interrupted:true} && cut.Result.Observed==0 &&
            copy.Result==first.Result,session+" changed end, cut, duplicate");
        foreach(var row in new[]{changed,cut,copy,switched})
            Check(JsonSerializer.Serialize(row.Input)==JsonSerializer.Serialize(first.Input) &&
                DurationFeatures.Vector(first.Input).SequenceEqual(DurationFeatures.Vector(row.Input)),
                session+" outcome leakage");
        Console.WriteLine($"M08-01 {session} {decision}->{issued}->{body} time={duration:F7} input/vector equal: death, cut, copy, other stream; stale rejected");
    }
}
