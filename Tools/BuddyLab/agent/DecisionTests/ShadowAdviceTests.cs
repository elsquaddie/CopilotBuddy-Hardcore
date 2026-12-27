internal static class ShadowAdviceTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("Shadow advice: "+reason);
    }

    internal static void Run()
    {
        var wrath=new Ability(5176,5177,9,1700,30,RequiredForm:0);
        var heal=new Ability(5185,5185,17,1500,40,RequiredForm:0);
        var life=new Vital(150,150,[wrath,heal],false,false,false,0,false,MaxHealth:160);
        var foe=new Actor(4,11,new(10,0,0),6,Hostile:true,Health:60);
        var incomplete=new Snapshot(1,1,new(),Stage.Unknown,Stage.Unknown,[foe],new(),Level:6,
            Vitals:life,Target:foe.Id,Work:[],Form:0);
        Check(ShadowAdvice.Evaluate(incomplete)==new ShadowAdvice("hold",0,"entry_gate"),
            "missing journal forbids an opening");
        var start=incomplete with {Journal=[]};
        var opening=ShadowAdvice.Evaluate(start);
        Check(opening==new ShadowAdvice("cast",5177,"forecast"),"known rank before combat");
        Check(ShadowAdvice.Evaluate(start with {Vitals=life with {Mana=70},Mana=47}).Kind=="hold","resource veto");
        Check(ShadowAdvice.Evaluate(start with {Units=[foe with {Health=640}]})==new ShadowAdvice("hold",0,"forecast"),
            "forecast veto");
        Check(ShadowAdvice.Evaluate(start with {Units=[foe with {Hostile=false}]})==opening,
            "visible unclaimed neutral quest target");
        Check(ShadowAdvice.Evaluate(start with {Units=[foe with {Hostile=false,Free=false}]}).Kind=="skip",
            "do not infer attackability from selection");
        var fight=start with {Combat=true,Units=[foe with {Attacker=true}],Seq=2,Time=1.1};
        Check(ShadowAdvice.Evaluate(fight) is {Kind:"cast",Spell:5177},"defense");
        Check(ShadowAdvice.Evaluate(fight with {Hp=45}) is {Kind:"heal",Spell:5185},"direct healing");
        var pair=fight with {Units=[fight.Units[0],fight.Units[0] with {Id=7}],Hp=72};
        Check(ShadowAdvice.Evaluate(pair).Kind=="heal" && ShadowAdvice.Evaluate(fight with {Hp=72}).Kind=="cast",
            "group pressure does not leak between samples");
        Check(ShadowAdvice.Evaluate(start with {Last=new(1,new(Op.Cast,"private",Id:99,Spell:99),"cast",1)})==opening,
            "ignore execution history");
        foreach(var form in new int?[]{1,null})
        {
            var blocked=start with {Form=form};
            Check(BattleForecast.Estimate(blocked,foe,CombatExperience.Empty()).Refusal(blocked)==PullAdmission.Missing &&
                ShadowAdvice.Evaluate(blocked)==new ShadowAdvice("hold",0,"forecast"),
                "unknown or unsupported form vetoes the forecast before choosing a spell");
        }
        foreach(var bad in new[]{start with {Work=null},start with {Vitals=null},start with {Target=0},
            start with {Units=[foe,foe]},start with {Units=[foe with {Sight=false}]},
            start with {Casting=true},start with {Moving=true},
            start with {Vitals=life with {Skills=[wrath,wrath]}},start with {Vitals=life with {Stunned=true}},
            fight with {Vitals=life with {Silenced=true}},fight with {Vitals=life with {Gcd=true}},
            fight with {Vitals=life with {Skills=[wrath with {CooldownAt=1,CooldownMs=900},heal]}},
            fight with {Target=0},fight with {Units=[]},fight with {Dead=true},fight with {Time=double.NaN}})
            Check(ShadowAdvice.Evaluate(bad) is {Kind:"skip",Spell:0},"unavailable context");
        var memory=CombatExperience.Empty();
        memory.Observe(start);
        memory.Observe(fight);
        var end=start with {Seq=3,Time=3,Units=[foe with {Dead=true,OwnLoot=true,Health=0}],Hp=1};
        Check(memory.Observe(end) is {Won:true,Dangerous:true,CostReliable:false},"gap preserves danger only");
        var later=start with {Seq=4,Time=4};
        Check(memory.Predict(Encounter.Start(later,foe)) is {Danger:>0,Similar:0} &&
            ShadowAdvice.Evaluate(later,memory)==opening,"a gap does not establish a measured kill price");
        var confirmed=CombatExperience.Empty();
        confirmed.Observe(start with {CombatTotals=new()});
        confirmed.Observe(fight with {CombatTotals=new()});
        Check(confirmed.Observe(end with {Time=2.5,CombatTotals=new(Damage:158,DamageEvents:1)}) is
            {Won:true,Dangerous:true,CostReliable:true},"damage counter confirms prior loss");
        Check(ShadowAdvice.Evaluate(later,confirmed)==new ShadowAdvice("hold",0,"forecast_memory"),
            "previous costly fight changes the next forecast");
        Check(ShadowAdvice.Evaluate(start)==opening,"read-only default has no memory");
    }
}
