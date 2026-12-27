internal static class ServiceContinuityTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("Service continuity · "+reason);
    }

    private static Director Start(Snapshot s,int trade)
    {
        var d=new Director(s.Map,[],AreaIndex.Load(s.Map),new(),CombatExperience.Empty(),null){FieldQuests=true};
        var first=d.Step(s);
        var teacher=s.Camp!.Shops.Single(x=>x.Trade==trade);
        Check(first.Op==Op.Walk && d.Destination is {Job:Job.Study} study && study.Id==teacher.Id,
            $"approach {trade} got {first.Op} {first.Reason} {d.Destination}");
        return d;
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        Vendors.Preload();
        string path=Path.Combine(Paths.Root,"datasets","agent","field-20261219-202445.jsonl");
        int[] keys=[10030,10090,10100,10116,10122,11779,11780,11785,12100,12195,12220];
        var frames=FieldReview.Lines(path).Where(l=>keys.Any(k=>l.Contains("\"Seq\":"+k+",")))
            .Select(FieldRow.Read).Where(r=>keys.Contains((int)r.Frame.Seq)).Take(keys.Length)
            .ToDictionary(r=>(int)r.Frame.Seq,r=>r.Frame with {Last=null});
        var before=frames[11779];
        var arrival=frames[11780];
        var teacher=arrival.Camp!.Shops.Single();
        Check(before.Camp!.Shops.Length==4 && teacher is {Trade:356,Reach:true},"recording");
        Check(SpinWait.SpinUntil(()=>Vendors.Instructors(before,before.Pos)!=null,10000),"catalog");
        Manual(frames);
        Combat(frames);
        Cooking(frames);
        var d=Start(before,teacher.Trade);
        var brake=d.Step(arrival);
        var visit=d.Step(frames[11785]);
        Console.WriteLine($"Fishing 11780 {brake.Op} {brake.Reason} then {visit.Op} {visit.Reason}");
        Check(brake.Op==Op.Halt && visit.Op==Op.VisitTrainer && visit.Id==teacher.Id &&
            FieldSafety.Allowed(frames[11785],visit),"turned away from teacher");
        var still=frames[11785];
        var dropped=new Receipt(still.Seq,visit,"stale",still.Time);
        var other=teacher with {Id=teacher.Id+1};
        var swapped=still with {Seq=still.Seq+1,Time=still.Time+.1,Last=dropped,Camp=still.Camp! with {Shops=[other]}};
        Check(d.Step(swapped).Op==Op.Wait,"switched to a different NPC on dropped interaction");
        var retry=d.Step(still with {Seq=swapped.Seq+1,Time=swapped.Time+.1});
        Check(retry.Op==Op.VisitTrainer && retry.Id==teacher.Id,"lost provider on stale approach");
        var gone=swapped with {Seq=swapped.Seq+2,Time=swapped.Time+.2,Last=null};
        Check(d.Step(gone).Op==Op.Wait,"did not recheck disappearance");
        var timeout=d.Step(gone with {Seq=gone.Seq+1,Time=gone.Time+3});
        Check(timeout.Op==Op.Wait && d.Destination?.Job!=Job.Study,"missing provider retained indefinitely");
    }

    private static void Manual(Dictionary<int,Snapshot> frames)
    {
        // No visit receipt. The owner opened the window and spent the coins.
        var d=Start(frames[11779],356);
        foreach(int key in new[]{12100,12195})
        {
            var s=frames[key];
            Check(s.Ui.Pane==Pane.Trainer && d.Step(s).Op is Op.Halt or Op.Wait,"touched an unowned window");
        }
        var closed=frames[12220];
        Check(closed.Camp!.Skills!.Contains(356) && closed.Ui.Pane==Pane.None,"manual learning not observed");
        var next=d.Step(closed);
        Check(next.Op is not (Op.Stop or Op.VisitTrainer or Op.Learn) && d.Destination?.Job!=Job.Study,
            $"retried after manual learning {next.Op} {next.Reason}");
        Console.WriteLine($"Manual fishing skill confirmed, next {next.Op}");
    }

    private static void Combat(Dictionary<int,Snapshot> frames)
    {
        var d=Start(frames[11779],356);
        var s=frames[11780];
        var enemy=new Actor(101,2958,s.Pos with {X=s.Pos.X+3},5,Attacker:true,Hostile:true,Melee:true,Health:95);
        var attack=s with {Units=[enemy],Combat=true,Moving=false,Target=0};
        var action=d.Step(attack);
        Check(action.Op==Op.Focus && action.Id==enemy.Id && FieldSafety.Allowed(attack,action),
            $"trainer preempted defense {action.Op} {action.Reason}");
        Console.WriteLine("Attack during approach preempted service");
    }

    private static void Cooking(Dictionary<int,Snapshot> frames)
    {
        // The historical record predates menu versions. Check that those raw
        // frames do not authorize a purchase. Simulate only a single observed
        // opening for the replay below, keeping all recorded NPCs and prices.
        const int trade=185;
        var raw=frames[10116];
        var observed=raw.Camp!.Shops.Single(x=>x.Trade==trade);
        var version=new TrainerMenu(observed.Id,observed.Entry,10100);
        Check(!FieldSafety.Allowed(raw,new(Op.Learn,"legacy",Id:observed.Id,Training:raw.Camp.Lessons.Single())),
            "unversioned history authorized a purchase");
        Snapshot OnlyTeacher(int seq)
        {
            var s=frames[seq];
            var camp=s.Camp!;
            return s with {Camp=camp with {Shops=camp.Shops.Where(x=>x.Trade==trade).ToArray(),
                Menu=s.Ui.Pane==Pane.Trainer?version:null,
                Professions=new([new(trade,camp.Skills?.Contains(trade))]),
                Lessons=camp.Lessons.Select(l=>l with {Menu=version}).ToArray()}};
        }
        var start=frames[10030] with {Sources=[],Radar=null};
        var d=Start(start,trade);
        var arrival=OnlyTeacher(10090) with {Sources=[],Radar=null};
        var teacher=arrival.Camp!.Shops.Single();
        var visit=d.Step(arrival);
        Check(visit.Op==Op.VisitTrainer && visit.Id==teacher.Id && FieldSafety.Allowed(arrival,visit),
            $"cooking trainer skipped {visit.Op} {visit.Reason}");
        var dialog=OnlyTeacher(10100) with {Last=new(arrival.Seq,visit,"VisitTrainer",arrival.Time)};
        Check(d.Step(dialog).Op==Op.Wait,"unstable lesson list");
        var offer=OnlyTeacher(10116);
        var learn=d.Step(offer);
        Check(learn.Op==Op.Learn && learn.Id==teacher.Id && learn.Training==offer.Camp!.Lessons.Single() &&
            FieldSafety.Allowed(offer,learn),$"cooking course {learn.Op} {learn.Reason}");
        var pending=offer with {Seq=offer.Seq+1,Time=offer.Time+.05,Last=new(offer.Seq,learn,"Learn",offer.Time)};
        Check(d.Step(pending).Op==Op.Wait,"unconfirmed training repeated");
        var done=OnlyTeacher(10122);
        Check(done.Camp!.Skills!.Contains(trade) && d.Step(done).Op==Op.Wait,"cooking effect not confirmed");
        var leave=d.Step(done with {Seq=done.Seq+1,Time=done.Time+1});
        Check(leave.Op==Op.LeaveService && leave.Id==teacher.Id,"teacher not released");
        Console.WriteLine($"Cooking {visit.Op} -> {learn.Op} -> skill {trade} -> {leave.Op}");
    }
}
