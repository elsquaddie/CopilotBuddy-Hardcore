using System.Text.Json;
using System.Text.Json.Nodes;

internal static class ResumeTests
{
    private static readonly QuestPart A=new(41,70,1,8,[51],[],[Pilot.Origin]);
    private static Snapshot Frame(int seq)=>new(seq,seq,Pilot.Origin,Stage.Absent,Stage.Absent,[],new(),
        Level:8,Journal:[new(41,Stage.Active)],Work:[A],Completed:[],Sources:[],Resources:[]);
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException(why);
    }

    private static void Start(FileInfo file)
    {
        var first=QuestAgenda.Isolated(file);
        first.Commit(Frame(1),41,"work");
        first.Save(1);
        var next=QuestAgenda.Isolated(file);
        Check(next.Primary==0,"selected A before the first fresh journal");
        next.Observe(Frame(2) with {LinkRecovering=true});
        Check(next.Primary==0,"resumed A during link recovery");
        next.Observe(Frame(3) with {Work=[]});
        Check(next.Primary==0,"resumed A with missing Work");
        next.Observe(Frame(4) with {Combat=true});
        Check(next.Primary==0,"selected a quest instead of yielding to defense");
        next.Observe(Frame(5));
        Check(next.Primary==41,"lost A after a fresh journal");
        var switched=QuestAgenda.Isolated(file,"another-owner");
        switched.Observe(Frame(6));
        Check(switched.Primary==0,"owner mismatch");
        var newMap=QuestAgenda.Isolated(file);
        newMap.Observe(Frame(6) with {Map=0,Zone=12});
        Check(newMap.Primary==41,"valid journal objective lost on map change");
        var gone=QuestAgenda.Isolated(file);
        gone.Observe(Frame(6) with {Journal=[],Work=[]});
        Check(gone.Primary==0 && gone.Removed(41),"withdrawn A was reacquired");
        var ready=QuestAgenda.Isolated(file);
        ready.Observe(Frame(6) with {Journal=[new(41,Stage.Ready)],Work=[]});
        Check(ready is {Primary:41,Deliver:true},"completed A did not become a turn-in");
        var rewarded=QuestAgenda.Isolated(file);
        rewarded.Observe(Frame(6) with {Journal=[],Work=[],Completed=[41]});
        Check(rewarded.Primary==0 && !rewarded.Removed(41),"paid reward confused with withdrawal");
    }

    private static void Withdrawal(FileInfo file)
    {
        var progress=new StrategicProgress();
        progress.Observe(Frame(1),41);
        progress.Observe(Frame(82),41);
        progress.Observe(Frame(83) with {LinkRecovering=true,Journal=[],Work=[]},0);
        Check(!progress.MayDivert(Frame(83),0),"transport loss reset A budget");
        progress.Observe(Frame(84) with {Journal=[],Work=[]},0);
        progress.Observe(Frame(97) with {Journal=[],Work=[]},0);
        Check(progress.MayDivert(Frame(97),0),"abandoned A forbids all diversions indefinitely");
        var agenda=QuestAgenda.Isolated(file);
        var held=new StrategicProgress();
        agenda.Resume(Frame(1),held);
        agenda.Commit(Frame(1),41,"active");
        agenda.Reconcile(Frame(1),[]);
        held.Observe(Frame(1),41);
        held.Observe(Frame(80),41);
        var loss=Frame(81) with {LinkRecovering=true,Journal=[],Work=[]};
        agenda.Reconcile(loss,[]);
        held.Observe(loss,0);
        held.Observe(loss with {Seq=145,Time=145},0);
        Check(agenda.Primary==41 && !held.MayDivert(Frame(145),0),"technical pause reset budget");
        agenda.Reconcile(loss with {Seq=146,Time=146,LinkRecovering=false},[]);
        Check(agenda.Primary==0 && agenda.Removed(41) && held.MayDivert(Frame(146),0),
            "confirmed withdrawal did not release suspended budget");
    }

    private static void Budget(FileInfo file)
    {
        var agenda=QuestAgenda.Isolated(file,clock:_=>2000);
        var progress=new StrategicProgress();
        var first=Frame(100) with {Xp=40,NextXp=900};
        agenda.Resume(first,progress);
        agenda.Commit(first,41,"active");
        progress.Observe(first,41);
        var mob=new Actor(90123456789,52,Pilot.Origin,7,Health:45);
        var work=first with {Seq=101,Time=101,Units=[mob],Work=[A with {Current=2}],Xp=50};
        agenda.Observe(work);
        progress.Observe(work,41);
        var cast=new ActionPlan(Op.Cast,"side",42,mob.Id,Spell:5176){ExperiencePull=true};
        progress.Plan(work,cast);
        var fight=work with {Seq=102,Time=102,Combat=true,Last=new(101,cast,"cast",101.1),
            Units=[mob with {Attacker=true}]};
        progress.Observe(fight,41);
        var interrupted=fight with {Seq=103,Time=103,Last=null};
        progress.Observe(interrupted,41);
        progress.Plan(interrupted,cast);
        progress.Current!.Review("review","fresh-journal",123);
        var before=progress.Current.View();
        Check(before is {Credits:1,Starts:1,Diversion:2,Xp:10},"pre-interruption budget incorrect");
        agenda.Save(103,flush:true);
        var json=File.ReadAllText(file.FullName);
        foreach(var key in new[]{"90123456789","Command","Proposal","Route","Target","Body","Auto","Spell"})
            Check(!json.Contains(key,StringComparison.Ordinal),"persisted transient state "+key);
        var active=QuestAgenda.Isolated(file,clock:_=>2008);
        var fresh=new StrategicProgress();
        var now=work with {Seq=1,Time=1,Units=[],Last=null};
        active.Resume(now,fresh);
        fresh.Observe(now,active.Primary);
        Check(active.Primary==41 && !fresh.Continuing(mob.Id) && !fresh.Voluntary,"old fight survived restart");
        var after=fresh.Current!.View();
        Check(after.Age==before.Age && after.Age==after.Total && after.Diversion==before.Diversion &&
            after.RemainingStarts==before.RemainingStarts && after.Credits==before.Credits && after.Xp==before.Xp &&
            after.RemainingSeconds==before.RemainingSeconds && after.Revision==before.Revision,
            "cost or result changed across restart");
        Check(after.RetryAt==13,$"wrong retry after clock reset: {after.RetryAt}");
        var changed=QuestAgenda.Isolated(file,clock:_=>2008);
        var next=new StrategicProgress();
        var advanced=now with {Work=[A with {Current=3}]};
        changed.Resume(advanced,next);
        next.Observe(advanced,changed.Primary);
        Check(next.Current?.View() is {Credits:2,RemainingStarts:2,Diversion:2} newState &&
            newState.Revision>before.Revision,"fresh Work did not revise the allowance exactly once");
        Console.WriteLine($"Budget age {before.Age}->{after.Age} s, diversion {after.Diversion} s, " +
            $"starts {after.Starts}, Work {after.Credits}->2, XP {after.Xp}, retry {after.RetryAt-now.Time} s");
    }

    private static void Deadlines(FileInfo file)
    {
        var s=Frame(100);
        var agenda=QuestAgenda.Isolated(file,clock:_=>1000);
        var progress=new StrategicProgress();
        agenda.Resume(s,progress);
        agenda.Commit(s,41,"active");
        progress.Observe(s,41);
        progress.Observe(Frame(180),41);
        agenda.Schedule(Frame(180),new(41,"map veto",200,false,true,"live-90123456789",
            DeferralScope.Source,ReopenOn.Retry,Map:1));
        progress.Select(Frame(180),0);
        agenda.Save(180);
        Check(!File.ReadAllText(file.FullName).Contains("90123456789"),"route key survived");
        var held=QuestAgenda.Isolated(file,clock:_=>1008);
        var resumed=new StrategicProgress();
        var now=Frame(1);
        held.Resume(now,resumed);
        resumed.Observe(now,held.Primary);
        Check(held.NextReview(now) is {Until:13,Reason:"map veto"} && !resumed.MayDivert(now,0),
            "suspended budget or relative deadline lost");
        var expired=QuestAgenda.Isolated(file,clock:_=>1021);
        expired.Observe(now);
        Check(expired.NextReview(now)==null,"expired delay renewed by restarting the clock");
        var changed=QuestAgenda.Isolated(file,clock:_=>1008);
        changed.Observe(now with {Map=0,Zone=12});
        Check(changed.NextReview(now)==null,"map-specific veto crossed continents");
        var rollback=QuestAgenda.Isolated(file,clock:_=>950);
        rollback.Observe(now);
        Check(rollback.NextReview(now)?.Until==21,"wall clock rollback prolonged cooldown");
    }

    private static void Migration(FileInfo file)
    {
        foreach(int version in new[]{1,2})
        {
            var delay=new {Quest=42,Reason="old",Until=120,Ready=false};
            var old=JsonSerializer.Serialize(new {Version=version,Quest=41,Delays=new[]{delay},Phase=Stage.Active,Remaining=7});
            File.WriteAllText(file.FullName,old);
            var s=Frame(108) with {Journal=[new(41,Stage.Active),new(42,Stage.Active)]};
            var other=QuestAgenda.Isolated(file,"another-owner");
            other.Observe(s);
            Check(other.Primary==0,"unscoped legacy state escaped its owner file");
            var incoming=QuestAgenda.Isolated(file);
            Check(incoming.Primary==0,"legacy state activated at construction");
            incoming.Observe(s);
            Check(incoming.Primary==41 && incoming.NextRetry(s)==120,"legacy migration lost phase or delay");
            incoming.Save(s.Time);
            var state=JsonNode.Parse(File.ReadAllText(file.FullName))!;
            Check(state["Version"]!.GetValue<int>()==3 && state["Owner"]!.GetValue<string>()==
                Path.GetFileNameWithoutExtension(file.Name),"no owner on migrated state");
            var normalized=QuestAgenda.Isolated(file);
            normalized.Observe(s with {Seq=109,Time=109});
            Check(normalized.Primary==41 && normalized.NextRetry(s)==120,"migration renewed a delay");
        }
    }

    private static void Corruption(FileInfo file)
    {
        var agenda=QuestAgenda.Isolated(file);
        var progress=new StrategicProgress();
        var s=Frame(1);
        agenda.Resume(s,progress);
        agenda.Commit(s,41,"active");
        progress.Observe(s,41);
        agenda.Save(1);
        string json=File.ReadAllText(file.FullName);
        var invalid=JsonNode.Parse(json)!;
        invalid["Accounts"]![0]!["Starts"]=-1;
        foreach(string text in new[]{json[..(json.Length/2)],"null","[]",new string('!',131073),
            json.Replace("\"Version\":3","\"Version\":999"),json.Replace("\"Delays\":[]","\"Delays\":[null]"),
            invalid.ToJsonString()})
        {
            File.WriteAllText(file.FullName,text);
            var cold=QuestAgenda.Isolated(file);
            cold.Observe(Frame(2));
            Check(!cold.Checking && cold.Primary==0,"partial or corrupt state was applied");
            cold.Commit(Frame(2),41,"fresh selection");
            Check(cold.Primary==41,"bad file prevented fresh work");
        }
        Console.WriteLine("Rejected 7 corrupt or unsupported states, fresh planning remained available");
    }

    private static void Atomic(FileInfo file)
    {
        var agenda=QuestAgenda.Isolated(file);
        agenda.Commit(Frame(1),41,"active");
        agenda.Save(1);
        var old=File.ReadAllBytes(file.FullName);
        agenda.Defer(Frame(2),"review",45);
        // On Windows a reader denying delete prevents the atomic rename.
        using(var locked=File.Open(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read))
            agenda.Save(2,flush:true);
        Check(old.SequenceEqual(File.ReadAllBytes(file.FullName)) &&
            !file.Directory!.EnumerateFiles(file.Name+".*.tmp").Any(),"incomplete replacement destroyed prior checkpoint");
        agenda.Save(3,flush:true);
        var retried=QuestAgenda.Isolated(file);
        retried.Observe(Frame(4));
        Check(retried.NextReview(Frame(4)) is {Until:47,Reason:"review"},"dirty state lost on rename failure");
    }

    private static void FieldRestart(FileInfo file)
    {
        var index=AreaIndex.Load(1);
        var site=index.Sources(-2907).First(x=>!x.Optional && Pilot.Inside(1,x.Pos));
        var part=JsonSerializer.Deserialize<QuestPart[]>(File.ReadAllBytes(AreaIndex.Objectives))!.Single(p=>p.Quest==753);
        var resource=new Resource(77,-site.Entry,site.Pos,true);
        var s=new Snapshot(1,100,site.Pos,Stage.Unknown,Stage.Unknown,[],new(),Level:5,
            Vitals:new(100,100,[],false,false,false,0,false),
            Journal:[new(part.Quest,Stage.Active)],Sources:[],Completed:[747],Work:[part],Resources:[resource]);
        Director StartPlayer()=>new(1,[],index,QuestAgenda.Isolated(file),CombatExperience.Empty(),null){FieldQuests=true};
        var first=StartPlayer();
        first.Agenda.Commit(s,part.Quest,"active");
        var gather=first.Step(s);
        Check(gather is {Op:Op.Gather,Id:77} && FieldSafety.Allowed(s,gather) &&
            !FieldSafety.Allowed(s with {Vitals=null},gather),"missing first interaction or incomplete frame admitted");
        var second=StartPlayer();
        Check(second.Agenda.Primary==0 && second.Destination==null,"old route survived construction");
        var now=s with {Time=108,Resources=[resource with {Id=91}],Last=new(1,gather,"gather",100)};
        var action=second.Step(now);
        Check(action is {Op:Op.Gather,Id:91} && FieldSafety.Allowed(now,action) &&
            action.Quest==part.Quest && second.Agenda.Primary==part.Quest &&
            second.QuestPickups==0 && !second.episodes.Bodies.Any(),"old command, body or receipt crossed session");
        Console.WriteLine("Director selected fresh resource 77->91, previous command reused 0, unearned pickups 0");
    }

    private static void Stop(FileInfo file)
    {
        var previous=new RunShutdown();
        var old=new Answer(1,new(Op.Gather,"old",41,77),0,Run:"previous");
        Check(previous.Current("previous",1,old),"invalid test session");
        previous.Request("User request");
        Check(!previous.CanSend() && !previous.Current("previous",1,old),"Stop allowed dispatch");
        int calls=0;
        var player=new FieldPlayer(planner:s=>{calls++;return new(Op.Wait,"active");});
        var valid=Frame(1) with
        {
            Vitals=new(100,100,[new(5176,5176,10,1500,30)],false,false,false,0,false,MaxHealth:100),
            View=new(2,30,10,0,0,0,0,0,0,false)
        };
        Check(player.Step(valid).Op==Op.Wait && calls==1,"field executor not started");
        player.Finish();
        Check(player.Step(valid with {Seq=2,Time=2}).Op==Op.Stop &&
            player.Step(valid with {Seq=3,Time=3}).Op==Op.Stop && calls==1,
            "finished player restarted itself");
        var authorized=new RunShutdown();
        Check(!authorized.Current("new",1,old) && authorized.Current("new",1,old with {Run="new"}),
            "new executor accepted stale session");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        var folder=Directory.CreateDirectory(Path.Combine(Paths.Root,"builds","offline","m04save"));
        List<string> errors=[];
        foreach(var sample in new Action<FileInfo>[]{Start,Withdrawal,Budget,Deadlines,Migration,
            Corruption,Atomic,FieldRestart,Stop})
        {
            var file=new FileInfo(Path.Combine(folder.FullName,Guid.NewGuid().ToString("N")+".json"));
            try { sample(file); Console.WriteLine("PASS "+sample.Method.Name); }
            catch(InvalidDataException ex) {errors.Add(ex.Message);Console.WriteLine("FAIL "+ex.Message);}
            finally { file.Delete(); }
        }
        if(errors.Count>0) throw new InvalidDataException(string.Join(" | ",errors));
    }
}
