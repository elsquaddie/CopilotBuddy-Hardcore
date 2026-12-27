internal static class HealingTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("Healing: "+why);
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        RegrowthTests.Run();
        var path=Path.Combine(Paths.Root,"datasets","agent","field-20261220-062542.jsonl");
        var rows=FieldReview.Lines(path).Where(l=>l.Contains("\"Seq\":6") || l.Contains("\"Seq\":7"))
            .Select(FieldRow.Read).Where(r=>r.Frame.Seq is >=6829 and <=7311)
            .ToDictionary(r=>r.Frame.Seq);
        var frames=rows.ToDictionary(x=>x.Key,x=>x.Value.Frame);
        var start=frames[6830];
        Check(start.Last is {Issued:true,Command.Op:Op.Heal},"recorded dispatch");
        var plan=start.Last!.Command;
        var next=frames[6831];
        var walk=frames[6832].Last!.Command;
        Check(next is {Casting:false,Vitals.Gcd:true} && walk.Op==Op.Escape &&
            frames[6834] is {Moving:true,Casting:true},"expected delayed cast in source");

        // The bridge logs the new live frame with the receipt for the previous one.
        int conflicts=0;
        foreach(var frame in frames.Values.Where(f=>f.Last is {Issued:true,Command.Op:Op.Heal,Command.Spell:5185}))
        {
            long seq=frame.Seq;
            Check(frames[seq+2].Last is {Issued:true,Command.Op:Op.Escape},"original escape "+seq);
            var director=new Director(false,rite:true,autonomous:true){FieldQuests=true};
            // The historical input includes an already issued heal. Preserve the
            // archived answer, verified against Last, even if today's planner differs.
            var row=rows[seq];
            Check(row.SameCommand && row.Reply?.Seq==seq-1,"archived heal has no matched proposal "+seq);
            var input=frames[row.Reply!.Seq];
            director.Step(input);
            var submitted=director.Prepared(input,row.Reply.Action);
            Check(CommandMatch.Same(submitted with {Identity=null},row.Reply.Action),"changed recorded heal");
            director.Step(frame with {Last=frame.Last! with {Command=submitted}});
            var after=director.Step(frames[seq+1]);
            Check(after.Op==Op.Wait,"GCD before cast caused "+after.Op+" on "+(seq+1));
            if(seq==start.Seq)
            {
                Check(director.Step(frames[6833] with {Last=null}).Op==Op.Wait,"running heal");
                Check(director.Step(next with {Seq=6845,Time=next.Time+2}).Op!=Op.Wait,"permanent hold");
            }
            conflicts++;
        }
        Check(conflicts==11,"incomplete replay");
        Check(start.Vitals!.Hot && !ExecutionLane.Current(start,next,new(start.Seq,plan with {Spell=774},1)),
            "recorded active rejuvenation must not be overwritten");

        foreach(int rank in new[]{5185,5186,774})
        {
            var life=start.Vitals!;
            var book=life.Skills.Select(k=>k.Base==5185 && rank==5186?k with {Rank=rank,CastMs=2000}:k).ToArray();
            // The instant-cast variant needs an unprotected target. The two
            // stationary variants keep the actual HoT from the recording.
            var s=start with {Last=null,Vitals=life with {Skills=book,Hot=rank!=774 && life.Hot}};
            var issued=s with {Time=s.Time+.04,Seq=s.Seq+1};
            var pending=issued with {Time=s.Time+.12,Seq=s.Seq+2,Vitals=issued.Vitals! with {Gcd=true}};
            foreach(bool send in new[]{true,false})
            {
                using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
                var receipt=lane.Run(s,issued,new(s.Seq,plan with {Spell=rank},1),40,!send,_=>"heal");
                Check(receipt.Issued==send,"dispatch "+rank+" "+receipt.Effect);
                var move=new Answer(issued.Seq,walk,1);
                var guarded=lane.Run(issued,pending,move,80,false,_=>"walk");
                Check(guarded.Issued==(!send || rank==774),"premature move "+rank+" "+guarded.Effect);
                var later=pending with {Time=s.Time+.8,Seq=pending.Seq+1};
                Check(lane.Run(later,later with {Seq=later.Seq+1,Time=later.Time+.05},
                    new(later.Seq,walk,1),50,false,_=>"walk").Issued,"expired cast startup "+rank);
                Check(lane.Run(issued,pending,move,80,false,_=>"walk",cancelled:()=>true).Effect=="stopped","manual stop");
                var retry=later with {Seq=later.Seq+2,Time=later.Time+1};
                Check(lane.Run(retry,retry with {Seq=retry.Seq+1,Time=retry.Time+.05},
                    new(retry.Seq,walk,1),50,false,_=>throw new Exception("late movement")).Effect=="stopped","latched stop");
            }
        }
        Console.WriteLine($"Healing {conflicts} recorded conflicts, ranks, instant, stale, Stop and expiry passed");
    }
}
