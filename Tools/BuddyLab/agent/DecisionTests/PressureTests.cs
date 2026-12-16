internal static class PressureTests
{
    private static void Require(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("F1.1 "+reason);
    }

    private static void CastTiming()
    {
        var map=AreaIndex.Load(1);
        var areas=CampaignAreas.Load(1,map);
        var spec=new TrialSpec("timing",1,areas.Zone(6),6,153,165,[],[],[new(5185,5185,17,1500,40)],
            30,8,Start:areas.Start(6),Encounter:new([new(100,24,0)],0,InitialHp:45));
        var paths=new Pathfinder();
        foreach(bool interrupted in new[]{false,true})
        {
            var data=new TrialData(spec with {Encounter=spec.Encounter! with {InterruptHeal=interrupted}},new([],[],[],[]),[],map);
            var world=new TrialWorld(data,13,paths);
            world.Advance(.1,.1);
            var begin=world.Observe(1);
            Require(world.Apply(begin,new(Op.Heal,"test",Spell:5185))=="heal","dispatch");
            for(int i=2;i<=15;i++) world.Advance(i*.1,.1);
            Require(world.Observe(15).Vitals!.Mana==165,"no charge during cast");
            world.Advance(1.6,.1);
            var end=world.Observe(16);
            Require(end.Vitals!.Mana==(interrupted?165:148) && (end.Hp>begin.Hp)!=interrupted,"charge with effect");
        }
    }

    public static void Run()
    {
        var book=new Ability[]{new(5185,5185,17,1500,40),new(5176,5177,9,1700,30),new(774,774,18,0,40)};
        var v=new Vital(109,165,book,false,false,false,0,false,MaxHealth:153);
        var caster=new Snapshot(1,1,Pilot.Origin,Stage.Absent,Stage.Absent,[],new(),
            Hp:45,Mana:66,Level:6,Combat:true,Vitals:v,Journal:[],Work:[]);
        var heal=new ActionPlan(Op.Heal,"test",Spell:5185);
        var reply=new Answer(1,heal,1);
        int sent=0;
        using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
        Receipt Check(Vital life,double age=60)=>lane.Run(caster,caster with {Seq=2,Time=1.06,Vitals=life},
            reply,age,false,_=>{sent++;return "heal";});
        Require(Check(v with {Stunned=true}).Effect=="busy" && sent==0,"stun before heal");
        Require(Check(v with {Silenced=true}).Effect=="busy" && sent==0,"silence before heal");
        Require(Check(v with {Gcd=true}).Effect=="cooldown" && sent==0,"gcd before heal");
        Require(Check(v with {Stunned=true},251).Effect=="stale" && sent==0,"clock priority");
        Require(Check(v).Issued && sent==1,"fresh opportunity");
        var foe=new Actor(3,10,Pilot.Origin with {X=Pilot.Origin.X+5},Level:6,Attacker:true,Hostile:true,Health:65);
        var other=foe with {Id=4};
        var pair=caster with {Vitals=v with {Mana=55},Hp=90,Mana=33,Units=[foe,other]};
        var druid=new Druid();
        druid.Threat(pair);
        Require(druid.Fight(pair,foe,true).Op!=Op.Cast,"do not spend group healing reserve");
        var rich=pair with {Vitals=v,Mana=66};
        Require(druid.Fight(rich,foe,true).Op==Op.Cast,"affordable response");
        var solo=pair with {Units=[foe]};
        druid.Threat(solo);
        Require(druid.Fight(solo,foe,true).Op==Op.Cast,"clear reserve on separation");
        var pinned=pair with {Vitals=v with {Rooted=true,Mana=10},Hp=77,Mana=6};
        var stuck=new Druid();
        var focus=stuck.Threat(pinned);
        Require(stuck.Disengage(pinned,focus,false)?.Op==Op.Cast,"no exit or affordable heal");
        CastTiming();
        var rolls=new Random(773);
        for(int i=0;i<100;i++)
        {
            Require(CampaignStats.Heal(6,5185,rolls) is >=40 and <=54,"capped first rank");
            Require(CampaignStats.Heal(14,5187,rolls) is >=195 and <=243,"third rank");
        }
        var regen=new TrialRecovery();
        regen.Apply(774,1);
        Require(regen.Ticks(3.99)==0 && regen.Ticks(4)==8 && regen.Ticks(4)==0,"periodic tick exactly once");
        Require(regen.Ticks(16)==32 && !regen.Active,"five ticks over 15 seconds");
        regen.Apply(774,17);
        regen.Apply(1058,18);
        Require(regen.Ticks(20)==0 && regen.Ticks(21)==14,"refresh replaces schedule");
        regen.Spent(1);
        Require(regen.Mana(6,6,.1)==0 && regen.Mana(6,6.1,.1) is >.87 and <.89,"five second rule");
        Console.WriteLine("F1.1 pressure checks passed");
    }
}
