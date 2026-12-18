internal static class TacticTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("E3: "+reason);
    }

    public static void Run()
    {
        var pos=new Point(-2310,-527,-8);
        var mob=new Actor(7,3459,pos with {X=pos.X+10},14,Attacker:true,Hostile:true,Hp:80,Health:180);
        var life=new Vital(310,355,[new(5176,5178,22,2000,30),new(8921,8924,42,0,30),
            new(5185,5187,56,2500,40)],false,false,false,0,false,MaxHealth:400);
        var frame=new Snapshot(12,1.2,pos,Stage.Absent,Stage.Absent,[mob],new(),Level:15,Hp:95,Mana:87,
            Combat:true,Vitals:life,Target:mob.Id,Work:[]);
        var rule=new ActionPlan(Op.Cast,"правила",Id:mob.Id,Spell:8924);
        var window=TacticWindow.Open(frame,rule)??throw new Exception("Expected choice");
        Check(window.Other.Spell==5178 && window.Other.Id==mob.Id,"book rank and same target");
        foreach(var rejected in new[]{frame with {Combat=false},frame with {Target=0},frame with {Hp=54},
            frame with {Blocked=true},frame with {Moving=true},frame with {Casting=true},
            frame with {Vitals=life with {Mana=60}},frame with {Vitals=life with {Silenced=true}},
            frame with {Units=[mob with {Sight=false}]},frame with {Units=[mob with {Elite=true}]},
            frame with {Units=[mob with {Attacker=false}]},frame with {Units=[mob,mob with {Id=9}]},
            frame with {Units=[mob,mob with {Id=9,Attacker=false}]}})
            Check(TacticWindow.Open(rejected,rule)==null,"untrusted or unsafe state");
        foreach(var op in new[]{Op.Heal,Op.Escape,Op.Stomp,Op.Wait,Op.Focus})
            Check(TacticWindow.Open(frame,rule with {Op=op})==null,"priority");
        Check(TacticWindow.Open(frame,rule with {Spell=5178})==null,"no reversal");
        var veto=new CampaignVeto();
        var forecast=new Forecast(22,68,120,40,.2,0,1,mob.Health);
        var spawn=new Spawn(mob.Entry,mob.Pos,13,15,5,false,false,270);
        veto.Rejected(spawn,mob,forecast,life.Max);
        Check(veto.Blocked(spawn,[]) && veto.Blocked(spawn,[mob]),"remember full-resource refusal outside sight");
        var easier=spawn with {Pos=pos with {X=pos.X+35}};
        Check(!veto.Blocked(easier,[]),"other spawns remain available");
        Check(!veto.Blocked(spawn,[mob with {Id=14}]),"new occupant");
        veto.Rejected(spawn,mob,forecast with {DamagePct=40},life.Max);
        Check(!veto.Blocked(spawn,[mob]),"temporary low HP is recoverable");
        veto.Rejected(easier,mob,forecast with {DamagePct=42,Risk=.8},life.Max);
        Check(veto.Blocked(easier,[]),"independent risk refusal");
        veto.Progress();
        Check(!veto.Blocked(easier,[]),"refresh after confirmed progress");
        var state=window.State;
        TacticExample[] samples=Enumerable.Range(1,5).Select(seed=>new TacticExample(seed,state,1,0,true)).ToArray();
        var model=new TacticModel(samples);
        Check(model.Decide(state)=="switch","supported");
        Check(model.Decide(state with {Entry=5})=="unknown","unseen opponent");
        Check(new TacticModel(samples[..2]).Decide(state)=="support","small sample");
        Check(new TacticModel(samples.Select(x=>x with {Gain=.4})).Decide(state)=="weak","low margin");
        Check(new TacticModel(samples.Select(x=>x with {Safe=false})).Decide(state)=="risk","incomplete effect");
        Check(new TacticModel(samples.Select(x=>x with {HealthDelta= -1})).Decide(state)=="risk","loss of HP");
        Check(model.Decide(state with {Mana=30})=="support","distant state");
        var first=frame with {Seq=1};
        using var missing=new TacticSession(TacticArm.Model);
        Check(missing.Select(first,rule,false)==rule,"lost model");
        using var off=new TacticSession(TacticArm.Model,model);
        off.Stop(1);
        Check(off.Select(first,rule,false)==rule,"operator veto");
        using var lost=new TacticSession(TacticArm.Model,model);
        lost.Disconnect();
        Check(lost.Select(first,rule,false)==rule,"no cached approval");
        using var active=new TacticSession(TacticArm.Model,model);
        Check(active.Select(first,rule,false)==window.Other,"switch applies");
        Check(active.Select(first with {Seq=2},rule,false)==rule,"one per combat");
        using var stale=new TacticSession(TacticArm.Model,model);
        Check(stale.Select(frame,rule,false)==rule,"missing frames");
        using var retreat=new TacticSession(TacticArm.Model,model);
        Check(retreat.Select(first,rule,true)==rule,"no influence during retreat");
        var readback=first with {Seq=2,Time=1.3,Casting=true,Vitals=life with {CastingId=5178},
            Last=new(1,window.Other,"cast",first.Time)};
        foreach(var arm in new[]{TacticArm.Off,TacticArm.Loss})
        {
            using var session=new TacticSession(arm,model);
            session.Observe(first,0);
            Check(session.Select(first,rule,false)==window.Other,"fault test requires an active model");
            session.Observe(readback,0);
            var wait=new ActionPlan(Op.Wait,"ожидание");
            Check(session.Select(readback,wait,false)==wait && session.DisabledAt==2,"disable on the next frame");
            Check(session.Failure==(arm==TacticArm.Off?"operator":"missing"),"independent fault source");
            var calm=first with {Seq=3,Time=1.4,Combat=false,Units=[]};
            session.Observe(calm,20);
            session.Select(calm,wait,false);
            var again=first with {Seq=4,Time=1.5};
            session.Observe(again,20);
            Check(session.Select(again,rule,false)==rule,"disabled across fights");
        }
        Console.WriteLine("Tactic checks passed");
    }
}
