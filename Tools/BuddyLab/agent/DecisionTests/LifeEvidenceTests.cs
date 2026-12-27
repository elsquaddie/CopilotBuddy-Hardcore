internal static class LifeEvidenceTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException(reason);
    }
    internal static void Run()
    {
        var living=new Actor(33,20,Pilot.Origin,5,Health:125);
        var corpse=living with {Dead=true,OwnLoot=true,Reach=true,Health=0};
        var s=new Snapshot(1,1,Pilot.Origin,Stage.Active,Stage.Absent,[living],new(),Level:6,
            Journal:[new(22,Stage.Active)],Camp:new([],[],3,[])){ItemCounts=[]};
        var episodes=new FieldEpisodes();
        episodes.Observe(s,22);
        episodes.Begin(s,22,living,22,"quest");
        var shot=episodes.Describe(s,new(Op.Cast,"shot",Id:living.Id,Spell:5176));
        Check(shot.Identity is {Primary:22,Life:>0,Episode:>0},"attack must have an object life");
        int? life=shot.Identity!.Life;
        var incoming=s with {Seq=2,Time=1.2,Combat=true,Units=[living with {Attacker=true}],
            Last=new(1,shot,"cast",1.1)};
        episodes.Observe(incoming,22);
        var engage=episodes.Describe(incoming,new(Op.Melee,"hit",Id:living.Id));
        Check(engage.Identity?.Life==life && engage.LifeEvents?.Any(x=>x.State=="contact" &&
            x.Contact && !x.Dead && !x.Right && x.Attempt=="1")==true,"contact evidence");
        var dead=s with {Seq=3,Time=2.6,Units=[corpse],Last=new(2,engage,"melee",1.3)};
        episodes.Observe(dead,22);
        var open=episodes.Describe(dead,new(Op.Interact,"open",Id:living.Id));
        Check(open.Identity?.Life==life && open.LifeEvents?.Single(x=>x.State=="right") is
            {Contact:true,Dead:true,Right:true},"unlinked right");
        var opened=dead with {Seq=4,Time=2.9,Ui=new(Pane.Loot,LootId:corpse.Id),
            Last=new(3,open,"interact",2.7)};
        episodes.Observe(opened,22);
        var take=episodes.Describe(opened,new(Op.TakeLoot,"take",Id:corpse.Id));
        var partial=opened with {Seq=5,Time=3.2,ItemCounts=new(){{159,1}},Last=new(4,take,"loot",3)};
        episodes.Observe(partial,22);
        Check(episodes.Find(corpse.Id) is {Closed:false,State:"loot_partial"},"partial must remain pending");
        var closed=partial with {Seq=6,Time=6.65,Last=null,Ui=new(),Units=[corpse with {OwnLoot=false,Exhausted=true}]};
        episodes.Observe(closed,22);
        Check(episodes.Find(corpse.Id) is {Closed:true,State:"loot_received"},"late partial closure");
        var continuing=new FieldEpisodes();
        continuing.Observe(dead with {Last=null},22);
        var begin=continuing.Describe(dead,new(Op.Interact,"open",Id:corpse.Id));
        var coins=opened with {Camp=s.Camp! with {Coins=8},Last=new(3,begin,"interact",2.7)};
        continuing.Observe(coins,22);
        var finish=continuing.Describe(coins,new(Op.TakeLoot,"take",Id:corpse.Id));
        continuing.Observe(closed with {Camp=coins.Camp,Time=3.3,Last=new(4,finish,"loot",3)},22);
        Check(continuing.Find(corpse.Id) is {Closed:true,State:"loot_received",Attempts:2},
            "same-life continuation mistaken for competing owner");
        var spawn=s with {Seq=7,Time=7,Combat=true,HitBy=living.Id,MobHitAt=6.5};
        episodes.Observe(spawn,22);
        var next=episodes.Describe(spawn,new(Op.Cast,"attack",Id:living.Id));
        Check(next.Identity?.Life>life,"respawn kept previous life");
        var unproven=dead with {Seq=8,Time=7.3,Last=null};
        episodes.Observe(unproven,22);
        var noContact=episodes.Describe(unproven,new(Op.Interact,"check",Id:living.Id));
        Check(noContact.LifeEvents?.Single(x=>x.State=="right") is {Contact:false,Dead:true,Right:true},
            "a visible right cannot prove contact");
        var director=new Director(false,offline:true);
        var defended=director.Defend(incoming with {Last=null,Window=FieldWindow.TelemetryReady});
        var held=director.Prepared(incoming,new(Op.Wait,"guard replacement"));
        Check(defended.LifeEvents?.Single(x=>x.State=="contact").Contact==true &&
            held.LifeEvents?.Single(x=>x.State=="contact").Life==defended.LifeEvents[0].Life,
            "defense contact lost after replacing a plan");
        var end=director.Step(dead with {Last=null});
        Check(end.LifeEvents?.Single(x=>x.State=="right") is {Contact:true,Dead:true,Right:true},
            "defense contact detached from death");
        Console.WriteLine($"life {life} attempt -> contact -> death -> own -> partial -> received in 3.65s; " +
            $"life {next.Identity!.Life} same object reappeared, no fabricated contact");
    }
}
