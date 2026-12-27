using System.Text.Json;

// Raw archive cross-check independent from the JS report. Never infers a purchase
// from a selected objective or the next answer. Checks every committed frame.
internal static class ReceiptAudit
{
    private sealed record Row(string session,Snapshot frame,Answer? answer,string? effect,string mode);
    private sealed record Source(string File,int Frames,int Work,int Planned,int Sent,int Paid);
    private static readonly Source[] Sources=[
        new("field-20261220-062542.jsonl",6979,3,3,2,2),
        new("field-20261220-213348.jsonl",27875,0,2,2,2),
        new("field-20261221-151614.jsonl",46657,8,8,2,2),
        new("field-20261221-155045.jsonl",10798,4,0,0,0)
    ];
    internal static void Run()
    {
        var failures=new List<string>();
        foreach(var source in Sources) Review(source,failures);
        if(failures.Count>0) throw new InvalidDataException("raw/JS disagreement "+string.Join(" ",failures));
        Console.WriteLine("archives agree on planned / dispatched / paid and Work");
    }
    private static void Review(Source source,List<string> errors)
    {
        string path=Path.Combine(Paths.Root,"datasets","agent",source.File);
        var inputs=new HashSet<long>();
        var recent=new Queue<long>();
        var credit=new List<string>();
        (Snapshot before,Answer request)? open=null;
        int sessions=0,frames=0,total=0,planned=0,sent=0,paid=0,work=0,missing=0,hp=0,zero=0;
        Row? previous=null;
        Console.WriteLine(source.File);
        foreach(string line in FieldReview.Lines(path))
        {
            var row=JsonSerializer.Deserialize<Row>(line)!;
            var now=row.frame;
            total++;
            if(row.mode=="f31") frames++;
            if(previous?.session!=row.session || previous.frame.Seq>=now.Seq)
            {
                inputs.Clear();
                recent.Clear();
                previous=null;
                open=null;
                sessions++;
            }
            if(previous?.frame is {} old)
            {
                foreach(var d in ProgressDelta.Between(old,now))
                {
                    if(d.Kind!="work" || d.Units<=0) continue;
                    work+=(int)d.Units;
                    credit.Add($"{now.Seq}/q{d.Quest}/i{d.Item}/{d.From}->{d.To}");
                }
                int difference=CombatEvidence.HealthDelta(old,now);
                if((old.Combat || now.Combat) && old.Map==now.Map && now.Time-old.Time<1 && difference!=0)
                {
                    hp++;
                    if(difference<0 ? now.CombatTotals?.DamageEvents==old.CombatTotals?.DamageEvents :
                        now.CombatTotals?.HealEvents==old.CombatTotals?.HealEvents) zero++;
                }
            }
            if(open is {} pending && pending.request.Action.Pack is {} pack &&
                now.Time>pending.before.Time && now.Time-pending.before.Time<=6 &&
                pending.before.Camp?.Coins-now.Camp?.Coins==pack.Price &&
                now.Bag?.Water-pending.before.Bag?.Water==pack.Quantity &&
                (now.ItemCounts==null && pending.before.ItemCounts==null ||
                    now.ItemUnits(pack.Item)-pending.before.ItemUnits(pack.Item)==pack.Quantity))
            {
                Console.WriteLine($"  buy {pending.request.Seq} -> dispatch {pending.before.Seq} -> paid {now.Seq} " +
                    $"coins {pending.before.Camp!.Coins}->{now.Camp!.Coins} water {pending.before.Bag!.Water}->{now.Bag!.Water} " +
                    $"item {pack.Item} evidence={(now.ItemCounts==null?"aggregate-only":"item")}");
                paid++;
                open=null;
            }
            if(row.answer is {Action.Op:Op.StockWater} reply)
            {
                planned++;
                if(!inputs.Remove(reply.Seq)) missing++;
                if(row.effect=="StockWater" && reply.Action.Pack?.Item==reply.Action.Item &&
                    CommandMatch.Matches(row.session,now,reply,row.effect))
                {
                    if(open!=null) errors.Add("overlapping payments");
                    open=(now,reply);
                    sent++;
                }
            }
            recent.Enqueue(now.Seq);
            inputs.Add(now.Seq);
            if(recent.Count>256) inputs.Remove(recent.Dequeue());
            previous=row;
        }
        Console.WriteLine($"  work {string.Join(" ",credit)}");
        Console.WriteLine($"  sessions={sessions} frames={total} f31={frames} work={work} water={planned}/{sent}/{paid} " +
            $"missingInputs={missing} hpChanges={hp} withoutCounters={zero}");
        if((frames,work,planned,sent,paid)!=(source.Frames,source.Work,source.Planned,source.Sent,source.Paid))
            errors.Add(source.File);
    }
}
