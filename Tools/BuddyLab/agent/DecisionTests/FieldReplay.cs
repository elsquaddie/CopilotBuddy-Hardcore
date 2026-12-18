using System.Text.Json;
using System.Security.Cryptography;

internal sealed class FieldReplay
{
    private readonly FieldBook book=new();
    private readonly EffectLedger ledger=new();
    private readonly Dictionary<string,int> evidence=[];
    private int overAge,overAgeIssued,untimedViews,oldViews,noReceipt,staleCompared,staleAgreed;
    private void Resolve(IEnumerable<Resolution> outcomes)
    {
        foreach(var item in outcomes)
            evidence[item.Evidence]=evidence.GetValueOrDefault(item.Evidence)+1;
    }

    private readonly FieldForecast forecasts=new();
    private readonly Dictionary<string,int> gates=[],actions=[];
    private readonly List<double> age=[],read=[],compute=[],view=[],ack=[],gaps=[];
    private FieldRow? previous;
    private int frames,answers,holes,dead,combat,withBook,withBattle,withForm,withSignals,timedSkills,
        receipts,issued,observedStale,unexpected,staleIssued,dropped,plus100,retained,skippedSources;
    public int Ready {get;private set;}
    public int Removed {get;private set;}
    public int Lost {get;private set;}
    public int Delayed {get;private set;}

    internal static string Gate(FieldRow? source,FieldRow row,double delay)
    {
        var reply=row.Reply!;
        if(source==null || source.Frame.Seq!=reply.Seq) return "missingSource";
        if(source.Session!=row.Session || source.Mode!=row.Mode) return "boundary";
        var s=source.Frame;
        var f=row.Frame;
        if(row.Age is not { } ms || ms+.001<(f.Time-s.Time)*1000) return "clock";
        if(!source.State || !row.State || reply.Action.Op is Op.Cast or Op.Heal or Op.Stomp &&
            (!source.Book || !row.Book)) return "incomplete";
        bool valid=ExecutionLane.Current(s,f,reply);
        return ExecutionLane.Check(f,reply.Action,s.Time+(ms+delay)/1000,ms+delay,valid,false);
    }

    internal static bool Linked(FieldRow row)=>row.Reply is { } a && row.Frame.Last is { } r &&
        row.SameCommand && r.Seq==a.Seq && r.Effect==row.Effect && r.At>=row.Frame.Time && double.IsFinite(r.At);

    // Observe the source once. Never feed the later inspection or its receipt
    // into the forecast, including at the last line or after a dropped row.
    private void Observe(FieldRow source,Answer? answer)
    {
        var snapshot=source.Frame with {Last=null};
        if(!source.Battle) snapshot=snapshot with {Vitals=null};
        forecasts.Observe(snapshot,answer?.Action);
    }

    internal void Add(FieldRow row)
    {
        var f=row.Frame;
        frames++;
        Resolve(ledger.Observe(f));
        read.Add(row.ReadMs);
        if(f.Dead) dead++;
        if(f.Combat) combat++;
        if(row.Book) withBook++;
        if(row.Battle) withBattle++;
        if(row.HasForm) withForm++;
        if(row.HasSignals) withSignals++;
        timedSkills+=row.TimedSkills;
        bool matches=false;
        if(previous is { } prior)
        {
            if(prior.Session!=row.Session || prior.Frame.Seq>=f.Seq || prior.Frame.Time>f.Time)
                throw new InvalidDataException("Broken archive chronology");
            if(prior.Frame.Seq+1!=f.Seq) holes++;
            gaps.Add((f.Time-prior.Frame.Time)*1000);
            matches=prior.Frame.Seq==row.Reply?.Seq && prior.Mode==row.Mode;
            Observe(prior,matches?row.Reply:null);
        }
        if(frames%5==0) Removed++;
        if(row.Reply is { } reply)
        {
            answers++;
            var op=reply.Action.Op.ToString();
            actions[op]=actions.GetValueOrDefault(op)+1;
            compute.Add(reply.ComputeMs);
            if(reply.View is {AgeMs:>=0} camera && double.IsFinite(camera.AgeMs))
            {
                view.Add(camera.AgeMs);
                if(camera.AgeMs>250) oldViews++;
            }
            else untimedViews++;
            if(row.Age is { } ms) {age.Add(ms);if(ms>250) overAge++;}
            string gate=Gate(previous,row,0);
            gates[gate]=gates.GetValueOrDefault(gate)+1;
            if(gate=="ready") Ready++;
            if(matches)
            {
                bool linked=Linked(row);
                book.Compare(previous!,row,linked,gate);
                if(!linked) noReceipt++;
                if(linked)
                {
                    receipts++;
                    var r=f.Last!;
                    ack.Add((r.At-previous!.Frame.Time)*1000);
                    if(r.Issued)
                    {
                        issued++;
                        if(row.Age>250) overAgeIssued++;
                        ledger.Start(r,f);
                    }
                    if(gate is "ready" or "stale")
                    {
                        staleCompared++;
                        if((gate=="stale")==(r.Effect=="stale")) staleAgreed++;
                    }
                    if(r.Effect=="stale") observedStale++;
                    if(gate=="ready" && r.Effect=="stale") unexpected++;
                    if(r.Issued && gate=="stale") staleIssued++;
                }
            }
            if(Gate(previous,row,100)=="ready") plus100++;
            if(Gate(previous,row,300)=="ready") Delayed++;
            if(frames%5==0) dropped++;
            else
            {
                var kept=(frames-1)%5==0?null:previous;
                var filtered=Gate(kept,row,0);
                if(matches && kept==null)
                {
                    skippedSources++;
                    if(filtered!="missingSource") throw new InvalidDataException("Used a dropped observation");
                    if(gate=="ready") Lost++;
                }
                if(filtered=="ready") retained++;
            }
        }
        previous=row;
    }

    private static object Times(List<double> values)
    {
        values.Sort();
        double? Q(double p)=>values.Count==0?null:Math.Round(values[(int)Math.Ceiling(values.Count*p)-1],3);
        return new {n=values.Count,p50=Q(.5),p95=Q(.95),max=Q(1)};
    }

    private object Finish(string hash)
    {
        if(previous==null || answers!=gates.Values.Sum() || Delayed!=0 || retained>Ready)
            throw new InvalidDataException("Invalid replay totals");
        Observe(previous,null);
        Resolve(ledger.End("unknown"));
        return new {hash,frames,answers,holes,dead,combat,withBook,withBattle,withForm,withSignals,timedSkills,
            actions,gates,receipts,noReceipt,issued,evidence,observedStale,unexpected,staleIssued,
            overAge,overAgeIssued,untimedViews,oldViews,staleCompared,staleAgreed,
            ms=new {age=Times(age),read=Times(read),compute=Times(compute),view=Times(view),ack=Times(ack),gaps=Times(gaps)},
            stress=new {Ready,plus100,plus300=Delayed,Removed,dropped,skippedSources,Lost,retained},
            capabilities=book.Summary(),forecast=forecasts.Summary()};
    }

    internal static void Run(string[] paths)
    {
        var summaries=new List<object>();
        Archives(paths,()=>
        {
            var audit=new FieldReplay();
            return (audit.Add,hash=>summaries.Add(audit.Finish(hash)));
        });
        Console.WriteLine(JsonSerializer.Serialize(summaries));
    }

    internal static void Archives(string[] paths,Func<(Action<FieldRow> Add,Action<string> Done)> create)
    {
        if(paths.Length==0) throw new ArgumentException("Expected field archives");
        var seen=new HashSet<string>();
        foreach(var path in paths.Select(Path.GetFullPath).Order(StringComparer.OrdinalIgnoreCase))
        {
            using var stream=File.OpenRead(path);
            string hash=Convert.ToHexStringLower(SHA256.HashData(stream));
            if(!seen.Add(hash)) throw new InvalidDataException("Duplicate archive");
            stream.Position=0;
            using var reader=new StreamReader(stream);
            var audit=create();
            while(reader.ReadLine() is { } line) audit.Add(FieldRow.Read(line));
            audit.Done(hash);
        }
    }
}
