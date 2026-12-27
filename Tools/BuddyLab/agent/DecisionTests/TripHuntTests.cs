internal static partial class ExpeditionTests
{
    private static void Mixed(int variant,int seed,bool levelGate=false)
    {
        var f=Create(variant);
        var q=f.Quests[0];
        int entry=2956+variant,item=3000+variant;
        var spec=f.Data.Spec with {Quests=[q]};
        var mob=f.Paths.Map(f.Camp,f.Camp).Ground(f.Camp with {X=f.Camp.X+26});
        var index=new AreaIndex([new(entry,mob,9,9,0,false,false),new(-f.Objects[0],f.East,0,0,0,false,false)]);
        QuestPart drop=new(q,item,0,1,[entry],levelGate?[]:[f.Objects[0]],[mob,f.East]);
        var data=new TrialData(spec,new([new(entry,1,entry,1,6,2)],[new(1,9,72)],[new(entry,item,100)],[]),
            [drop,new(q,0,0,1,[entry],[],[mob],true)],index,placements:[f.Data.Contacts[0]],
            rewards:new Dictionary<int,int>{{q,120}});
        var world=new TrialWorld(data,seed,f.Paths,true){SyntheticMelee=true,Outdoors=true};
        world.StartWith(q);
        var start=world.Observe(0);
        var methods=TripMethods.Trial(data);
        var query=new TripInputs(start,[q],q,[],[],0,null,true,0);
        var source=start.Units.Single();
        var low=methods.Decompose(query with {Frame=start with {Mana=60}});
        var poor=low.Where(x=>x.Work).SelectMany(x=>x.Sites).ToArray();
        Console.WriteLine($"mixed mana=60 sites={string.Join(',',poor.Select(x=>x.Entry))}");
        Require((levelGate?poor.Length==0:poor.Length>0) && poor.All(p=>p.Entry<0),"priced unfit combat ahead of permitted gathering");
        var level=start with {Journal=[],Work=[],Units=[source with {Experience=true}]};
        var gate=query with {Quests=[],Primary=0,LevelGoal=level.Level+1,Frame=level};
        var leveling=methods.Decompose(gate);
        Require(leveling is [{Kind:TripKind.Level,Xp:>0}] && leveling[0].Sites[0].Actor==source.Id &&
            methods.Decompose(gate with {LevelGoal=level.Level}).Length==0 &&
            methods.Decompose(gate with {Frame=level with {Hp=85}}).Length==0 &&
            methods.Decompose(gate with {Frame=level with {Units=[source with {Elite=true,Experience=true}]}}).Length==0,
            "unsafe or missing single kill method");
        using var planner=new ExpeditionPlanner(methods);
        var rules=levelGate?new QuestEligibility([new(q,10,1)],1u<<10,1u<<5):f.Rules;
        var d=new Director(1,data.Contacts,index,new(),CombatExperience.Empty(),null,trialRules:rules)
            {FieldQuests=true,Expedition=planner};
        d.Agenda.Commit(start,q,"work");
        Require(SpinWait.SpinUntil(()=>{d.Warm(start);return d.Ground(start)!=null;},TimeSpan.FromSeconds(8)),"MMAP");
        int pickups=0,shots=0;
        bool selected=false;
        double time=0;
        for(int t=1;t<=650 && !world.Dead && !world.Won;t++)
        {
            time=.1*t;
            world.Advance(time,.1);
            var s=world.Observe(t);
            if(world.Won) break;
            var cmd=d.Step(s);
            if(planner.Calculation is {} thinking) Require(thinking.Wait(4000),"mixed deadline");
            if(!selected && planner.Active is {Leaf.Kind:TripKind.Hunt or TripKind.Level} leg)
            {
                var forecast=planner.Last?.Best??throw new InvalidDataException("hunt without a route");
                Show("joint",forecast);
                Require(leg.Site.Actor==source.Id && leg.Leaf.Service>0 && leg.Leaf.Xp>0 &&
                    (levelGate?d.Agenda.Leveling && d.Agenda.NextLevel==13 && leg.Leaf.Kind==TripKind.Level &&
                        forecast.Rewards==0 && forecast.Xp==leg.Leaf.Xp:
                        forecast.Rewards==1 && forecast.Xp==120+leg.Leaf.Xp),
                    "hunt accounting");
                selected=true;
            }
            var effect=world.Apply(s,cmd);
            if(effect=="cast" && cmd.Id==source.Id) shots++;
            if(effect=="loot" && cmd.Id==source.Id) pickups++;
            Require(effect!="gather","took the alternate object after predicting a hunt");
            if(cmd.Op==Op.Stop) break;
        }
        Console.WriteLine($"hunt gate={levelGate} entry={entry} source={selected} shots={shots} kills={world.Kills} bodies={pickups} "+
            $"work={world.Progress} items={world.Inventory!.Received} paid={world.Paid.Length} xp={world.Observe(700).Xp} "+
            $"t={time:F1} y={world.Distance:F1} minHp={world.MinHp} errors={world.BadCommands}");
        Require(world.Won && world.Kills==1 && selected && shots>0 && pickups==1 && world.Progress==2 &&
            world.Paid.Length==1 && world.Inventory.Received==1 && world.BadCommands==0 && !world.Dead &&
            world.Observe(701).Xp==120+CampaignExperience.KillXp(10,9),
            "no observed work through the hunt");
    }
}
