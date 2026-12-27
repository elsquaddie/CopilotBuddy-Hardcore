using System.Globalization;

// These are observations of an older player. Consequences of new orders are
// measured separately by MemoryTrial. Never print an archive's actor IDs.
internal static class MemoryReplay
{
    internal static void Require(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException(why);
    }

    internal static int Count(Snapshot s,int quest,int item)=>
        s.Work!.Single(w=>w.Quest==quest && w.Item==item).Current;

    private static Dictionary<long,FieldRow> Read(string date,long begin,long end)
    {
        var path=Path.Combine(Paths.Root,"datasets","agent",$"field-{date}.jsonl");
        Dictionary<long,FieldRow> rows=[];
        string? session=null;
        foreach(string line in FieldReview.Lines(path))
        {
            if(rows.Count==0 && !line.Contains($"\"frame\":{{\"Seq\":{begin},")) continue;
            var row=FieldRow.Read(line);
            session??=row.Session;
            Require(row.Session==session && row.Mode=="f31" && row.Frame.Map==1,"Changed archive window");
            rows.Add(row.Frame.Seq,row);
            if(row.Frame.Seq==end) break;
        }
        var frames=rows.Values.Select(r=>r.Frame).ToArray();
        Require(frames.Length>1 && frames[0].Seq==begin && frames[^1].Seq==end &&
            frames.Zip(frames.Skip(1)).All(p=>p.First.Seq<p.Second.Seq && p.First.Time<p.Second.Time),
            "Incomplete or unordered archive window");
        Console.WriteLine($"archive={date} seq={begin}..{end} frames={rows.Count} gaps={end-begin+1-rows.Count} " +
            $"seconds={frames[^1].Time-frames[0].Time:F3}");
        return rows;
    }

    private static ulong Issued(FieldRow row,Op op)
    {
        Require(row.SameCommand && row.Frame.Last is {Issued:true} r && r.Command.Op==op,
            $"Missing issued {op} at {row.Frame.Seq}");
        return row.Frame.Last!.Command.Id;
    }

    private static Actor Own(Snapshot frame,ulong id)=>
        frame.Units.Single(u=>u.Id==id && u.Dead && u.OwnLoot);

    private static void Received(FieldRow open,FieldRow result,ulong id)
    {
        var a=open.Frame;
        var b=result.Frame;
        Require(Issued(open,Op.Interact)==id && Own(a,id).Reach && b.BagUnits>a.BagUnits && a.BagUnits>=0 &&
            !b.Units.Any(u=>u.Id==id && u.OwnLoot) && result.Reply!.Action.Episode!.Contains($"/{id}/") &&
            result.Reply.Action.Episode.Contains("loot_received"),$"Missing gain at {b.Seq}");
        Console.WriteLine($"open={a.Seq} confirmed={b.Seq} entry={Own(a,id).Entry} bags={a.BagUnits}->{b.BagUnits} dt={b.Time-a.Time:F3}");
    }

    private static void BothBodies()
    {
        var rows=Read("20261221-155045",1748,2190);
        var first=rows[1748].Frame.Units.Single(u=>u.OwnLoot).Id;
        var note=rows[1770].Reply!.Action.Episode!;
        var other=Issued(rows[1808],Op.Cast);
        Require(note.Contains($"/{first}/") && note.Contains("corridor") && other!=first &&
            Own(rows[2068].Frame,first).Id!=Own(rows[2068].Frame,other).Id,"Missing simultaneous obligations");
        Received(rows[2100],rows[2112],other);
        Received(rows[2177],rows[2190],first);
        Console.WriteLine("R01 corridor=1770 owned=2 confirmed=2 unknown=0 first_return=1/1");
    }

    private static void SideWork()
    {
        var rows=Read("20261221-155045",4424,6732);
        var pick=rows[4424].Reply!;
        var side=Issued(rows[4435],Op.Cast);
        Require(pick.Agenda!.Quest==761 && pick.Action.Quest==756 && pick.Action.Id==side &&
            pick.Action.Episode!.Contains("begin ") && rows[4424].Effect=="target","Missing side-work commitment");
        Received(rows[4828],rows[4837],side);
        Require(Count(rows[4828].Frame,756,4801)==0 && Count(rows[4834].Frame,756,4801)==1 &&
            Count(rows[4837].Frame,756,4801)==1,"Missing side-work credit");
        var search=rows[4950];
        Require(search.Reply is {Action.Op:Op.Walk,Action.Quest:761,Agenda.Quest:761} &&
            rows.Values.All(r=>Count(r.Frame,761,4769)==6),"Search confused with progress on parent");
        Console.WriteLine($"R01 side=756/4801 0->1@4834 confirmed=1/1 unknown=0 search=761@4950 " +
            $"resumed=1/1 progressed=0/1 through=6732 work=6/8 diversion={search.Frame.Time-rows[4424].Frame.Time:F3}s " +
            $"after_search={rows[6732].Frame.Time-search.Frame.Time:F3}s");
    }

    private static void OldCorridor()
    {
        var rows=Read("20261221-140231",16723,17457);
        var start=rows[16723].Frame;
        var open=rows[17170].Frame;
        var end=rows[17457].Frame;
        ulong body=start.Units.Single(u=>u.OwnLoot).Id;
        ulong guard=Issued(rows[16723],Op.Cast);
        Require(start.Units.Any(u=>u.Id==guard && !u.Dead) && rows[16723].Reply!.Action.Reason.Contains("путь к добыче") &&
            Issued(rows[17170],Op.Interact)==guard && Own(open,guard).Reach &&
            Issued(rows[17457],Op.Cast)!=guard && rows[17457].Reply!.Action.ExperiencePull,"Missing clearance and diversion");
        var distances=new[]{start,open,end}.Select(s=>s.Pos.Flat(Own(s,body).Pos)).ToArray();
        Require(rows.Values.All(r=>r.Frame.BagUnits==null && r.Frame.Camp!.Coins==start.Camp!.Coins &&
            r.Frame.Slots==start.Slots && Count(r.Frame,748,4759)==3 &&
            !(r.Frame.Last?.Command is {Op:Op.Interact or Op.TakeLoot} action && action.Id==body)),
            "Unexpected loot or progress evidence");
        Require(distances[2]>distances[1]+20 && !rows[17176].Frame.Units.Any(u=>u.Id==guard && u.OwnLoot),
            "Missing loss of contact");
        Console.WriteLine($"old seq=16723/17170/17457 original_yd={string.Join('/',distances.Select(x=>x.ToString("F1")))} " +
            "owned=2 confirmed=0 opened_attempts=1 unknown=2 original_return=0/1 missing_bag_units=true");
    }

    internal static void Run()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        Pilot.UseLocalIndex();
        BothBodies();
        SideWork();
        OldCorridor();
        MemoryTrial.Run();
    }
}
