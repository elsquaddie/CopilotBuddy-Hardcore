using System.Text.Json;

internal static class AdvisorCasesTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("Advisor cases: "+reason);
    }

    public static void Run()
    {
        var cases=AdvisorCases.Load();
        Check(JsonSerializer.Serialize(cases)==JsonSerializer.Serialize(AdvisorCases.Load()),"reproducible input");
        Check(cases.Select(c=>c.Id).Distinct().Count()==cases.Length,"unique case IDs");
        Check(cases.Select(c=>c.Seed).Distinct().Count()==cases.Length,"independent world seeds");
        Check(cases.All(c=>c.Split is "train" or "test"),"unknown split");
        Check(cases.Count(c=>c.Split=="train") is >=300 and <=500,"training size");
        Check(cases.Count(c=>c.Split=="test") is >=150 and <=250,"holdout size");
        var groups=cases.GroupBy(c=>c.Group).ToArray();
        foreach(string split in new[]{"train","test"})
            Check(groups.Count(g=>g.All(c=>c.Split==split))>=3,"independent areas in "+split);
        var anchors=new List<Point>();
        foreach(var group in groups)
        {
            Check(group.Select(c=>c.Split).Distinct().Count()==1,"area shared by train and test");
            var start=group.Select(c=>c.Spec.Start).Distinct().Single()!.Value;
            Check(anchors.All(p=>p.Flat(start)>250),"overlapping starts");
            anchors.Add(start);
            Check(group.Select(c=>c.Spec.Level).Distinct().Count()>=3,"level diversity");
            Check(group.Select(c=>c.Spec.InitialMana).Distinct().Count()>=3,"mana diversity");
            var fights=group.Select(c=>c.Spec.Encounter!).ToArray();
            Check(fights.Any(f=>f.InitialHp<60) && fights.Any(f=>f.InitialHp>=80),"defensive and healthy starts");
            Check(fights.Any(f=>f.Enemies.Length==1 && Distance(f.Enemies[0])<4.5 && f.InitialHp>=70),"melee maneuver");
            Check(fights.Any(f=>f.Enemies.Length==2 && f.Enemies[0].Health<f.Enemies[1].Health) &&
                fights.Any(f=>f.Enemies.Length==2 && f.Enemies[1].Health<f.Enemies[0].Health),"both target orders");
            Check(fights.Any(f=>f.Enemies.Any(e=>Distance(e)>18)),"ranged opening");
        }
        foreach(var item in cases) CheckEncounter(item.Spec);
    }

    private static float Distance(AttackerSpec e)=>MathF.Sqrt(e.X*e.X+e.Y*e.Y);

    private static void CheckEncounter(TrialSpec s)
    {
        Check(s.Map==1 && Pilot.Supported(s.Map,s.Zone) && Pilot.Inside(s.Map,s.Start!.Value),"map");
        Check(s.Quests.Length==0 && s.Delivery.Length==0 && !s.Attack && !s.Patrol && s.Tour==null,"isolated fight");
        Check(s.InitialMana is >45 and <=100 && s.Skills.Any(a=>a.Base==5176) && s.Skills.Any(a=>a.Base==8921),"spell book");
        var fight=s.Encounter!;
        Check(fight.MinKills==fight.Enemies.Length && fight.MinKills is 1 or 2,"all attackers required");
        foreach(var enemy in fight.Enemies)
            Check(!enemy.OnRetreat && !enemy.Ambient && enemy.Health>0 && Distance(enemy) is >=3 and <=23,"single wave");
    }
}
