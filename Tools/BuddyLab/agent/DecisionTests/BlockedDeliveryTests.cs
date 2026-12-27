using System.Text.Json;

internal static class BlockedDeliveryTests
{
    public static void Run(string path)
    {
        Pilot.UseLocalIndex();
        var frames=JsonSerializer.Deserialize<Snapshot[]>(File.ReadAllText(path))!;
        var field=frames.Single(f=>f.Seq==4843);
        var target=new Point(-1508.91f,367.215f,62.8244f);
        var leg=new Goal(Job.HandIn,772,target,0,"delivery",3);
        var back=new ActionPlan(Op.Walk,"recorded",772,Point:new(-2148.9585f,40.44696f,30.241127f));
        var prey=field.Units.Single(u=>u.Entry==2958 && u.Blocker && u.Sight);
        var idle=field with {Moving=false,Motion=null,Last=null,Seq=field.Seq+1,Time=field.Time+.25};
        var d=AutoSafetyReplayTests.Player(field);
        d.Agenda.Commit(field,772,"delivery");
        var budget=d.episodes.Budget;
        budget.Select(field with {Time=field.Time-120},772);
        var account=budget.Current!;
        account.Tick(field.Time,Effort.Travel);
        account.Review("resume-primary","work-reward-or-route-review",null);
        if(budget.MayDivert(field,772)) throw new Exception("fresh budget");
        var a=d.OpenPassage(field,leg,back,[target]);
        var b=d.OpenRoad(idle,leg,back,null,prey.Id);
        Console.WriteLine($"4843 enemy={prey.Entry} n={field.Neighbors(prey)} age={account.SinceResult} result={a?.Op}/{b?.Op} {b?.Reason}");
        if(a?.Op!=Op.Halt || b is not {Op:Op.Cast} || b.Id!=prey.Id || !FieldSafety.Allowed(idle,b))
            throw new Exception("lost road contact on a long delivery");
        if(d.OpenPassage(field with {Units=[prey,prey with {Id=prey.Id+1}]},leg,back,[target])!=null ||
            d.OpenPassage(field with {Parking=true},leg,back,[target])!=null ||
            d.OpenPassage(field,leg with {Quest=756},back,[target])!=null ||
            d.OpenPassage(field,leg with {Target=field.Pos with {Y=field.Pos.Y-90}},back,[field.Pos with {Y=field.Pos.Y-90}])!=null)
            throw new Exception("unrelated or unsafe blocker");
        var extra=JsonSerializer.Deserialize<Snapshot[]>(File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!,"PassesB.json")))!;
        foreach(var n in new[]{16627,16634,17850,18182})
        {
            var other=extra.First(s=>s.Seq==n);
            var bot=AutoSafetyReplayTests.Player(other);
            bot.Agenda.Commit(other,772,"delivery");
            bot.episodes.Budget.Select(other with {Time=other.Time-220},772);
            bot.episodes.Budget.Current!.Tick(other.Time,Effort.Travel);
            var legStep=back with {Point=other.Pos.Toward(target,3)};
            var order=bot.OpenPassage(other,leg,legStep,[target]);
            var stop=other with {Seq=other.Seq+1,Time=other.Time+.22,Moving=false,Motion=null,Last=null};
            var shot=bot.OpenPassage(stop,leg,legStep,[target]);
            Console.WriteLine($"{n} {order?.Op}/{shot?.Op} {shot?.Reason} allowed={shot!=null && FieldSafety.Allowed(stop,shot)}");
            if(n==16627 && (order?.Op!=Op.Halt || shot?.Op!=Op.Cast || !FieldSafety.Allowed(stop,shot)))
                throw new Exception("second road obstruction not cleared");
        }
        account.Begin();
        if(d.OpenPassage(field,leg,back,[target])!=null || budget.MayDivert(field,772))
            throw new Exception("repeating detour or budget reset");
        Console.WriteLine("PASS preserved side budget, one clear only, no unrelated contact");
    }
}
