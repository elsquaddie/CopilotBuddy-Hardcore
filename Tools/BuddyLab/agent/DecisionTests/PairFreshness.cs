internal static partial class AutoPairs
{
    private static void ReservedResponse()
    {
        var (world,d)=Scene(2,2026,108,339);
        var start=world.Observe(1);
        var initial=start with {Vitals=start.Vitals! with {Skills=[..start.Vitals.Skills,new(774,774,10,0,40)]}};
        var opening=d.Step(initial);
        var forecast=opening.Forecast;
        Require(forecast?.Plan is {BankMobile:true,RootRank:339,Reserve:50} &&
            forecast.Mana+forecast.Reserve<=initial.Vitals.Mana && FieldSafety.Allowed(initial,opening),
            "learning a heal lost a viable control window or spent the reserve");
        var fight=initial with {Seq=2,Time=1.9,Combat=true,Units=initial.Units.Select(u=>u.Hostile?
            u with {Attacker=true}:u).ToArray()};
        var druid=new Druid();
        druid.Sent(initial,new(1,opening,"cast",initial.Time));
        var target=druid.Threat(fight);
        var planned=druid.FirstResponse(fight,target);
        var split=druid.SplitPair(fight,target);
        var hurt=fight with {Seq=3,Time=2,Hp=80};
        var response=druid.FirstResponse(hurt,druid.Threat(hurt));
        Console.WriteLine($"banked mana={forecast!.Mana} reserve={forecast.Reserve} root={split?.Spell} "+
            $"firstHeal={planned?.Op==Op.Heal} unexpectedLoss={response?.Op}/{response?.Spell}");
        Require(planned==null && split is {Op:Op.Cast,Spell:339} && FieldSafety.Allowed(fight,split) &&
            response is {Op:Op.Heal,Spell:774} && FieldSafety.Allowed(hurt,response),
            "reserve should cover a sudden loss before the next shot");
    }

    internal static void SupportBudget()
    {
        Pilot.UseLocalIndex();
        ReservedResponse();
        // No field connection. Exercise the ordinary constructor, including
        // an accidental opt-in without the simulator's offline marker.
        var ordinary=new Director(false,autonomous:true){EnablePairs=true};
        Require(!ordinary.EnablePairs,"field constructor exposed voluntary pairs");
        Console.WriteLine("ordinary director pair opt-in ignored");
        int failures=0;
        foreach(bool mobile in new[]{false,true})
        {
            var (world,d)=Scene(2,2026,mobile?76:108,339);
            var s=world.Observe(1);
            if(mobile) s=s with {Vitals=s.Vitals! with {Skills=[..s.Vitals.Skills,new(774,774,10,0,40)]}};
            var a=d.Step(s);
            Require(a.Forecast?.Plan!=null && (mobile || a.Forecast.Plan.RootRank==339) &&
                FieldSafety.Allowed(s,a),"missing support plan "+a.Reason);
            var f=s with {Time=s.Time+.05,Seq=s.Seq+1};
            var v=f.Vitals!;
            int family=mobile?774:5185;
            var heal=v.Skills.Single(k=>k.Base==family);
            int legal=AutoTargets.Calls(s,f,a);
            Require(legal==1,"support snapshot denied");
            foreach(var (why,k) in new (string,Ability)[]{
                ("cooldown",heal with {CooldownAt=f.Time,CooldownMs=30000}),
                ("rank",heal with {Rank=mobile?1058:5186}),
                ("form",heal with {RequiredForm=768}),
                ("unavailable",heal with {Ready=false}),
                ("cast-time",heal with {CastMs=heal.CastMs+100}),
                ("cost",heal with {Cost=heal.Cost+1})})
            {
                var changed=f with {Vitals=v with {Skills=v.Skills.Select(x=>x.Base==family?k:x).ToArray()}};
                int calls=AutoTargets.Calls(s,changed,a);
                bool allowed=FieldSafety.Allowed(changed,a);
                Console.WriteLine($"support={family} change={why} control={legal} allowed={allowed} issued={calls}");
                if(calls!=0 || allowed) failures++;
            }
        }
        if(failures>0) throw new InvalidDataException($"Changed support accepted in {failures} cases");
    }
}
