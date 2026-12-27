using System.Text.Json;

internal static class JudgePullTests
{
    // Level-six spell costs from field-20261219-215641 at observation 13561.
    // Positions and linked cohorts below are synthetic policy probes.
    internal static void Run()
    {
        var primary=new JudgePull.Enemy(6,80,1001,false,24,0,0);
        var helper=new JudgePull.Enemy(6,80,1002,false,-25,0,0);
        var row=new JudgePull.Trial(JsonSerializer.SerializeToElement("solo"),6,153,153,165,165,0,
            [primary],[new(5176,5177,9,1700),new(5185,5185,15,1500)],24,"balance",true,true);
        var pair=row with {Enemies=[primary,helper]};
        var triple=row with {Enemies=[primary,helper,helper with {Entry=1003}]};
        var same=pair with {Enemies=[primary,helper with {Entry=primary.Entry,Hostile=false,Aggro=31.5f}]};
        // Exercise the old two-actor arithmetic in the lower-level synthetic judge only.
        // The normal careful hunt refuses even a well-resourced linked encounter.
        JudgePull.Trial BelowHunt(JudgePull.Trial t)=>t with {Level=Snapshot.SoloHuntStart-1,
            Enemies=t.Enemies.Select(e=>e with {Level=Snapshot.SoloHuntStart-1}).ToArray()};
        JudgePull.WithLinks([pair,triple,same],()=>
        {
            void Check(JudgePull.Trial input,bool allowed,string expected)
            {
                var result=JudgePull.Assess(input);
                if(result.Accept!=allowed || !result.Reason.StartsWith(expected,StringComparison.Ordinal))
                    throw new InvalidDataException($"Opening filter expected {expected}, got {result.Reason}");
            }
            Check(row,true,"cast");
            Check(row with {Role="feral"},true,"cast");
            Check(pair,false,"CanPullGroup|linked=1");
            Check(same,false,"CanPullGroup|linked=1");
            // A solo forecast has no two-target plan. M01 also rejects these below the threshold.
            Check(BelowHunt(row),true,"cast");
            Check(BelowHunt(pair),false,"forecast:слишком много соседей на время боя|linked=1");
            Check(BelowHunt(same),false,"forecast:слишком много соседей на время боя|linked=1");
            Check(BelowHunt(same with {Mark=false}),false,"CanPullGroup|linked=1");
            Check(same with {Mark=false},false,"CanPullGroup|linked=1");
            var patrol=pair with {Enemies=[primary,helper with {Aggro=17.5f}]};
            Check(patrol,false,"CanPullGroup|linked=1");
            Check(BelowHunt(patrol),false,"IntentPlanner.Targets");
            Check(pair with {Mark=false},false,"CanPullGroup");
            Check(triple,false,"CanPullGroup");
            Check(row with {Form=5},false,"form");
            Check(row with {Skills=[row.Skills[0] with {Ready=false},row.Skills[1]]},false,"cooldown");
            Check(row with {Skills=[row.Skills[0] with {CooldownMs=300},row.Skills[1]]},false,"cooldown");
            Check(row with {Enemies=[primary with {Sight=false}]},false,"sight");
            Check(row with {Enemies=[primary with {Elite=true}]},false,"TooStrong");
            Check(row with {Mana=100},false,"CanEngage");
            Check(row with {Skills=[..row.Skills,new(467,467,17,0)],Thorns=false},false,"MissingBuff");
            Check(row with {Enemies=[primary with {X=29.75f}]},false,"range");
            Check(row with {Enemies=[primary with {Hp=500}]},false,"forecast");
        });
        CheckWire(row,same);
        Console.WriteLine("JudgePull: checked solo, paired and triple targets, eligibility and JSONL round trip");
    }

    private static void CheckWire(JudgePull.Trial row,JudgePull.Trial linked)
    {
        var dir=Directory.CreateTempSubdirectory("BuddyLab-JudgeTest-");
        var input=Path.Combine(dir.FullName,"input.jsonl");
        var output=Path.Combine(dir.FullName,"output.jsonl");
        try
        {
            var numeric=linked with {Key=JsonSerializer.SerializeToElement(42),Mark=false};
            File.WriteAllLines(input,[JsonSerializer.Serialize(row),JsonSerializer.Serialize(numeric)]);
            JudgePull.Run(input,output);
            var scores=File.ReadAllLines(output).Select(r=>JsonSerializer.Deserialize<JudgePull.Result>(r)!).ToArray();
            if(scores.Length!=2 || scores[0].Key.GetString()!="solo" || !scores[0].Accept ||
                scores[1].Key.GetInt32()!=42 || scores[1].Accept) throw new InvalidDataException("Trial key or order changed");
        }
        finally
        {
            File.Delete(input);
            File.Delete(output);
            dir.Delete();
        }
    }
}
