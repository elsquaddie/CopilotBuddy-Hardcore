using System.Text.Json;

internal static class LocalizedLessonTests
{
    public static void Run(string file)
    {
        var frames=JsonSerializer.Deserialize<Snapshot[]>(File.ReadAllText(file))!;
        Snapshot At(int n)=>frames.Single(f=>f.Seq==n);
        var before=At(924);
        var after=At(939);
        var first=before.Camp!.Lessons.Single(l=>l.Index==2);
        var owner=first.Menu!.Owner;
        var lesson=new ActionPlan(Op.Learn,"training",Id:owner,Training:first);
        if(!after.Camp!.Professions!.Book!.Contains(339) || before.Camp.Professions!.Book!.Contains(339) ||
            InventoryEvidence.Token("Entangling Roots","Rank 1")!=1066964120 ||
            InventoryEvidence.Token("Гнев деревьев","Уровень 1")!=first.Token ||
            ServiceEvidence.Confirmed(before,after,lesson)) throw new Exception("lost original discrepancy");
        var known=after.Camp.KnownLessonTokens!.Select(t=>t==1066964120?first.Token:t).ToArray();
        var translated=after with {Camp=after.Camp with {KnownLessonTokens=known}};
        var camp=new Camp();
        var visit=new ActionPlan(Op.VisitTrainer,"visit",Id:owner);
        camp.Dispatched(before,new(before.Seq-2,visit,"VisitTrainer",before.Time-1.5));
        camp.Continue(before with {Time=before.Time-.75});
        var proposal=camp.Continue(before);
        if(proposal.Op!=Op.Learn || proposal.Training!=first) throw new Exception("first "+proposal.Reason);
        camp.Dispatched(before,new(before.Seq,proposal,"Learn",before.Time));
        if(camp.Continue(At(929)).Op!=Op.Wait || ServiceEvidence.Confirmed(before,At(929),lesson))
            throw new Exception("coins alone");
        var ack=camp.Continue(translated);
        if(!ServiceEvidence.Confirmed(before,translated,lesson) || ack.Op!=Op.Wait) throw new Exception("no confirmation");
        var next=camp.Continue(translated with {Seq=950,Time=after.Time+.4});
        if(next.Op!=Op.Learn || next.Training?.Index!=87 || next.Training.Token==first.Token ||
            next.Training.Token!=InventoryEvidence.Token("Целительное прикосновение","Уровень 2"))
            throw new Exception("second "+next.Reason);
        Console.WriteLine($"PASS 924/939: SDK mismatch, translated book confirms 339, new row {next.Training.Index} {next.Training.Name} cost={next.Training.Price}");
    }
}
