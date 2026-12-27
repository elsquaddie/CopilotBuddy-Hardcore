using System.Text.Json;

internal static partial class PredictionAudit
{
    // Runtime fallback and the between-session rollback are different paths.
    // Only this fresh, private copy is ever corrupted, reviewed or moved.
    private static void Rollback(Snapshot frame,DomainModels active)
    {
        var sandbox=Directory.CreateTempSubdirectory("BuddyLab-M08-");
        try
        {
            var legacy=Path.Combine(sandbox.FullName,"shared.json");
            Require(DomainModels.Load(legacy)==null,"Absent model did not disable policy");
            Time("load.absent",()=>DomainModels.Load(legacy));
            File.Copy(ActionNetwork.Location,legacy);
            var shared=DomainModels.Load(legacy,true)??throw new InvalidDataException("Missing shared model");
            string dir=legacy+".domains",source=ActionNetwork.Location+".domains";
            Directory.CreateDirectory(dir);
            string StageRevision(string pointer)
            {
                var file=Path.Combine(source,pointer);
                string revision=File.ReadAllText(file);
                DomainModels.Read(source,revision);
                File.Copy(Path.Combine(source,revision+".json"),Path.Combine(dir,revision+".json"));
                File.Copy(file,Path.Combine(dir,pointer));
                return revision;
            }
            string revision=StageRevision("active.sha256");
            string prior=StageRevision("previous.sha256");
            var previous=DomainModels.Read(dir,prior);
            Require(revision!=prior && previous.Recovery.Tag!=active.Recovery.Tag &&
                SameBundle(active,DomainModels.Load(legacy,true)),"No distinct prior recovery policy");
            Time("load.active",()=>DomainModels.Load(legacy,true));
            ReviewCopy(frame,legacy,previous);
            File.WriteAllText(Path.Combine(dir,prior+".json"),"{}");
            Require(SameBundle(shared,DomainModels.Load(legacy)),"Damaged revision did not restore shared weights");
            bool rejected=false;
            try {DomainModels.Load(legacy,true);}
            catch(InvalidDataException) {rejected=true;}
            Require(rejected,"Strict loader accepted a changed bundle");
            File.WriteAllText(legacy,"{}");
            Require(DomainModels.Load(legacy)==null && SameBundle(active,DomainModels.Load(strict:true)),
                "Damaged models left policy enabled or affected original");
            Console.WriteLine($"M08 recovery rollback={active.Recovery.Tag}->{previous.Recovery.Tag} " +
                $"corrupt=shared/{shared.Field.Tag} strict=rejected both_corrupt=off absent=off original=unchanged");
        }
        finally {sandbox.Delete(true);}
    }

    private static bool SameBundle(DomainModels expected,DomainModels? actual)=>
        JsonSerializer.SerializeToUtf8Bytes(expected).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(actual));

    private static void ReviewCopy(Snapshot frame,string legacy,DomainModels previous)
    {
        // Six artificial positive groups force exercise of the existing review
        // threshold. They carry no information about actual model quality.
        var x=DecisionContext.Recovery(RecoveryFeatures.Of(frame,Quest),RecoveryOption.Reassess).X;
        var examples=Enumerable.Range(2,6).SelectMany(day=>Enumerable.Repeat(
            new Example($"field-1970010{day}-120000",false,"recovery",x,1),5)).ToArray();
        File.SetLastWriteTimeUtc(Path.Combine(legacy+".domains","active.sha256"),DateTime.UnixEpoch);
        Require(ModelReview.Check(legacy,examples[..25])==ReviewStatus.Waiting &&
            ModelReview.Check(legacy,examples)==ReviewStatus.RolledBack &&
            SameBundle(previous,DomainModels.Load(legacy,true)) &&
            ModelReview.Check(legacy,examples)==ReviewStatus.Untracked,"Review rollback or repeated rollback");
        var expected=previous.Recovery.Score(x);
        Require(DomainModels.Load(legacy,true)?.Recovery.Score(x)==expected,"Restored model score changed");
    }
}
