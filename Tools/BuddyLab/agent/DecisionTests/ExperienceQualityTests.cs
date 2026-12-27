using System.Text.Json;

internal static class ExperienceQualityTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("Experience quality · "+why);
    }

    // The two level/rank-matched victories in the field history before this run.
    private static readonly Encounter Clean=new(1,3229,4,1,.796875,0,false,29.649,5176,19,44,
        81,1,12.106,false,false,true,-49,-19,2);
    private static readonly Encounter Stalled=Clean with
        {Distance=4.727,HealthLost=1455,ManaSpent=648,Floor=56,Seconds=580.51};

    private static void ReadInterruptedFight()
    {
        string file=Path.Combine(Paths.Root,"datasets","agent","field-20261219-114105.jsonl");
        if(!File.Exists(file)) return;
        var memory=CombatExperience.Empty();
        var fights=FieldReview.Lines(file).Select(FieldRow.Read).Where(r=>r.Mode=="f31")
            .Select(r=>memory.Observe(r.Frame)).OfType<Encounter>().Where(x=>x.Entry==3229).Take(2).ToArray();
        Check(fights is [{Won:true,TimingReliable:true,HealthLost:>0,CostReliable:false},
            {Won:true,TimingReliable:false,CostReliable:false,Seconds:>500}],
            "live attack failures distinguished from the earlier clean victory");
        Check(memory.Predict(Clean).Similar==0,"missing counters and stalled attacks cannot establish damage");
        Console.WriteLine($"Two recorded victories, {fights[0].Seconds:F1}s timed, {fights[1].Seconds:F1}s interrupted, " +
            $"damage quality {fights[0].CostEvidence}/{fights[1].CostEvidence}, neither used to estimate damage");
    }

    private static void Replay(CombatExperience memory)
    {
        string file=Path.Combine(Paths.Root,"datasets","agent","field-20261219-121457.jsonl");
        if(!File.Exists(file)) return;
        var rows=FieldReview.Lines(file).Where(l=>l.Contains("\"Seq\":5931,") || l.Contains("\"Seq\":8638,"))
            .Select(FieldRow.Read).Where(r=>r.Frame.Seq is 5931 or 8638 && r.Mode=="f31").Take(2).ToArray();
        Check(rows.Length==2,"both field denials are present");
        foreach(var row in rows)
        {
            var s=row.Frame with {Last=null};
            var prior=row.Reply!.Action;
            var enemy=s.Units.Single(u=>u.Id==prior.Id);
            var corrected=BattleForecast.Estimate(s,enemy,memory);
            Check(prior.Forecast is { } old && old.Mana+old.Reserve>s.Vitals!.Mana &&
                corrected.Similar==1 && corrected.Mana+corrected.Reserve==84 &&
                BattleForecast.Refuse(s,enemy,corrected)==null,"forecast at "+s.Seq);
            var d=new Director(false,offline:true,rite:true,autonomous:true,experience:memory){FieldQuests=true};
            d.Agenda.Commit(s,prior.Quest,"replay");
            var plan=d.Step(s);
            Console.WriteLine($"Frame {s.Seq}: {corrected.Mana}+{corrected.Reserve}, {plan.Op} {plan.Reason}");
            Check(plan.Op==Op.Cast && plan.Id==enemy.Id && plan.Forecast?.Fits(s,enemy)==true &&
                FieldSafety.Allowed(s,plan),"safe approach and verified exit at "+s.Seq);
        }
    }

    private static Encounter Episode(CombatExperience memory,bool stalled,bool fatal=false)
    {
        var at=new Point(50,50,50);
        var target=new Actor(123,547,at,Level:12,Hostile:true,Health:300);
        var s=new Snapshot(1,0,at,Stage.Absent,Stage.Absent,[target],new(),Level:12,
            Vitals:new(200,200,[new(5176,5176,10,1500,30)],false,false,false,0,false,MaxHealth:300)){CombatTotals=new()};
        static CombatTotals Totals(int i)=>new(Damage:30*(i/2),DamageEvents:i/2,
            SelfHealing:30*((i-1)/2),HealEvents:(i-1)/2);
        memory.Observe(s);
        for(int i=1;i<=120;i++)
        {
            bool rejected=stalled && i<90;
            var next=target with {Attacker=true,Health=rejected?300:300-i};
            memory.Observe(s with {Time=i,Seq=i+1,Units=[next],Combat=true,Hp=i%2==0?90:100,
                CombatTotals=Totals(i),Last=new(i,new(Op.Cast,"cast",Id:target.Id,Spell:5176),rejected?"held":"cast",i)});
        }
        return memory.Observe(s with {Time=121,Seq=122,Dead=fatal,Hp=fatal?0:90,
            CombatTotals=Totals(120),Units=[target with {Dead=!fatal,OwnLoot=!fatal}]})!;
    }

    private static void LastFight()
    {
        foreach(var (file,first,last) in new[]{("20261220-062542",6506,7312),("20261219-153435",12073,12850)})
        {
            var data=Path.Combine(Paths.Root,"datasets","agent","field-"+file+".jsonl");
            var rows=FieldReview.Lines(data).TakeLast(last-first+1).Select(FieldRow.Read).ToArray();
            var fatal=rows[^1].Frame;
            Check(rows[0].Frame.Seq==first && fatal.Seq==last && fatal.Dead && rows[^1].Effect=="dead","terminal frame");
            var memory=CombatExperience.Empty();
            foreach(var row in rows[..^1]) memory.Observe(row.Frame);
            var session=rows[^2].Session;
            string owner=new('a',64),temp=Path.GetTempFileName();
            try
            {
                void Publish(string effect)=>File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(
                    new {session,heroId=owner,pid=10,mode="f31",effect,frame=fatal}));
                Encounter? Close()=>memory.CloseSession(temp,session,owner,10,last-1);
                Publish("dead-last-known");
                Check(Close()==null,"old frame used as fresh evidence");
                Publish("dead");
                Check(memory.CloseSession(temp,new string('0',32),owner,10,last-1)==null &&
                    memory.CloseSession(temp,session,owner,11,last-1)==null &&
                    memory.CloseSession(temp,session,new string('b',64),10,last-1)==null &&
                    memory.CloseSession(temp,session,owner,10,last)==null,"foreign terminal row");
                Check(Close() is {Fatal:true,Won:false,Floor:0} && memory.Samples==1 && Close()==null,
                    "missing or repeated death "+file);
            }
            finally {File.Delete(temp);}
        }
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        LastFight();
        ReadInterruptedFight();
        string temp=Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(new[]{Clean,Stalled}));
            var memory=CombatExperience.Load(history:temp);
            Replay(memory);
            Check(memory.Predict(Clean).Similar==1,"legacy disrupted victory excluded");
            var fresh=CombatExperience.Empty();
            var victory=Episode(fresh,true);
            Check(victory.Won && fresh.Predict(victory).Similar==0,"blocked attacks cannot price victories");
            var fatal=Episode(fresh,true,true);
            Check(fatal.Fatal && fresh.Predict(fatal).Danger>0,"death still warns");
            var longFight=Episode(fresh,false);
            Check(fresh.Predict(longFight).Similar==1,"verified sustained attacks teach cost");
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(new[]{victory,fatal,longFight}));
            var restored=CombatExperience.Load(history:temp).Predict(longFight);
            Check(restored.Similar==1 && restored.Danger>0,"quality and danger survive persistence");
        }
        finally {File.Delete(temp);}
    }
}
