internal static class ShadowReplayTests
{
    private static void Require(bool ok,string code)
    {
        if(!ok) throw new InvalidDataException("F2 "+code);
    }

    private static void Dispatch(FieldRow source,FieldRow next)
    {
        FieldRow Delivered(ActionPlan cast)=>next with {SameCommand=true,Effect="cast",Reply=next.Reply! with {Action=cast},
            Frame=source.Frame with {Seq=2,Time=1.1,Last=new(1,cast,"cast",1.11)}};
        var bare=new ActionPlan(Op.Cast,"private",Id:4,Spell:5177);
        var forecast=BattleForecast.Estimate(source.Frame,source.Frame.Units.Single(),CombatExperience.Empty())
            with {Exit=[new(-8,0,0),new(-16,0,0),new(-24,0,0)]};
        var delivered=Delivered(bare with {Quest=748,Forecast=forecast});
        Require(FieldReplay.Gate(source,Delivered(bare),0)=="stale" &&
            FieldReplay.Gate(source,delivered,0)=="ready","opening needs a purpose, forecast and exit");
        var sample=new ShadowReplay();
        sample.Add(source);
        sample.Add(delivered);
        Require(sample.Dispatches.Single().Comparison=="same","earlier advice matched receipt");
        foreach(var bad in new[]{Delivered(bare),delivered with {Age=251},delivered with {SameCommand=false},
            delivered with {Reply=delivered.Reply! with {Seq=2}}})
        {
            var audit=new ShadowReplay();
            audit.Add(source);audit.Add(bad);
            Require(audit.Dispatches.Count==0,"unrelated or expired receipt");
        }
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        var life=new Vital(150,150,[new(5176,5177,9,1700,30),new(5185,5185,17,1500,40)],
            false,false,false,0,false,MaxHealth:160);
        var foe=new Actor(4,11,new(10,0,0),6,Hostile:true,Health:60);
        var s=new Snapshot(1,1,new(),Stage.Unknown,Stage.Unknown,[foe],new(),Level:6,
            Vitals:life,Target:foe.Id,Work:[new(748,0,0,1,[foe.Entry],[],[foe.Pos],true)],
            Journal:[new(748,Stage.Active)],Form:0);
        var a=new FieldRow("hidden","observe",s,null,null,0,"",true,true,true,true,false,0,false);
        var image=new Vision(22,30,15,0,0,0,0,0,0,false);
        var next=s with {Seq=2,Time=1.1,Casting=true,Vitals=life with {CastingId=5177}};
        var b=a with {Frame=next,Reply=new(1,new(Op.Wait,"private"),12,image),Age=110};
        Dispatch(a,b);
        Require(ShadowReplay.Link(a,b),"valid source");
        Require(ShadowReplay.Image(a,b)=="fresh","fresh image");
        Require(ShadowReplay.Image(a,b with {Age=236})=="stale","combined age");
        Require(ShadowReplay.Image(a,b with {Age=50})=="clock","inconsistent timing");
        Require(ShadowReplay.Image(a,b with {Reply=b.Reply! with {Seq=9}})=="unlinked","wrong source");
        foreach(var invalid in new[]{b with {Session="other"},b with {Mode="auto"},
            b with {Frame=next with {Seq=3}},b with {Frame=next with {Time=1.251}},
            b with {Frame=next with {Time=1}},b with {Frame=next with {Map=0}}})
            Require(!ShadowReplay.Link(a,invalid),"boundary");
        var log=new ShadowReplay();
        log.Add(a);log.Add(b);
        Require(log.Events.Count==1 && log.Events[0].Comparison=="same","onset");
        log.Add(b with {Frame=next with {Seq=3,Time=1.2}});
        Require(log.Events.Count==1,"no repeated cast");
        log.Add(a with {Frame=s with {Seq=5,Time=1.3,Dead=true}});
        Require(log.Events[0].Outcome=="gap","death beyond gap");
        Require(!System.Text.Json.JsonSerializer.Serialize(log.Summary()).Contains("private"),"no raw fields");
        var denied=new ShadowReplay();
        denied.Add(a with {Frame=s with {Mana=45,Vitals=life with {Mana=68}}});
        denied.Add(b);
        Require(denied.Events.Single().Comparison=="different","mana before action");
        denied.Add(a with {Frame=s with {Seq=3,Time=1.2,Units=[foe with {Dead=true,OwnLoot=true}]}});
        Require(denied.Events.Single().Outcome=="loot","observed target outcome");
        var changed=new ShadowReplay();
        changed.Add(a);changed.Add(b with {Frame=next with {Target=9}});
        Require(changed.Events.Count==0,"different target");
    }
}
