internal static class DeferralTests
{
    private static readonly Point Start=new(-1900,-700,3);
    private static readonly Source Closed=new(21,900,Start,Unavailable:true);
    private static Snapshot Frame(bool delivery=true)=>new(1,100,Start,Stage.Absent,Stage.Absent,[],new(),
        Level:10,Journal:[new(100,Stage.Active,delivery)],Completed:[],Sources:[Closed],Resources:[],
        Work:[new(100,501,1,2,[],[777],[])]);

    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("M03 deferrals · "+why);
    }

    private static void WorkDuringDelivery()
    {
        var s=Frame() with {Resources=[new(31,777,Start,true)]};
        var agenda=new QuestAgenda();
        agenda.BeginReturn(s,100);
        Check(agenda.Deliver && agenda.Primary==100,"missing initial delivery");
        agenda.Defer(s,"получатель закрыт",20,routeOnly:true);
        agenda.Observe(s);
        agenda.Commit(s,100,"виден доступный предмет");
        Check(agenda.Primary==100 && !agenda.Deliver && agenda.PendingDelivery(s),
            "closed receiver suppressed available work of the same quest");
        var travel=new Travel(true);
        travel.Share(agenda);
        var objects=new QuestObjects();
        var gather=objects.Choose(s,[agenda.Primary],travel,null,null);
        Check(gather is {Op:Op.Gather,Quest:100,Id:31},"open resource not selected");
        Check(IntentJournal.Read(s,100)?.Key=="turn-in" &&
            IntentJournal.Read(s,100,"accept")?.Key=="turn-in" &&
            IntentJournal.Read(s,100,"turn-in")?.Key=="turn-in" &&
            IntentJournal.ForSource(s,100,null,777,true) is {Key:"item:501",Current:1} &&
            IntentJournal.Read(s with {Work=[]},100,"item:501")==null,
            "active delivery confused with an explicitly selected work counter");
        objects.Begin(s,gather!);
        var taken=s with {Seq=2,Time=101,Last=new(1,gather!,"gather",100),Resources=[]};
        objects.Observe(taken,travel);
        Check(objects.Pending && objects.Confirmed==0,"command counted as credit");
        objects.Observe(taken with {Seq=3,Time=102,Last=null,Work=[s.Work![0] with {Current=2}]},travel);
        Check(objects.Confirmed==1 && agenda.PendingDelivery(taken),"missing independent work credit");
        Console.WriteLine("synthetic work · t+0 Gather · t+1 issued · t+2 Work 1→2 · rewards 0");
    }

    private static Listing ListingFor(Source source)=>new(1,100,1,0,null,Contact.From(source),215,215);
    private static Goal Receiver(Source source)=>new Opportunity(Contact.From(source),100,true,true,source,0).Goal;

    private static void ReceiverReopens()
    {
        var s=Frame();
        var agenda=new QuestAgenda();
        var travel=new Travel(true);
        var receiver=Receiver(Closed);
        var discovery=new Discovery([ListingFor(Closed)]);
        agenda.BeginReturn(s,100);
        travel.Arrive(receiver);
        var progress=new FieldProgress {Primary=100,RequireObjective=true};
        var wait=progress.DeliveryLoop(s,travel,receiver,"подход закрыт",agenda);
        Check(wait.Op==Op.Wait && agenda.NextReview(s) is {Quest:100,Scope:DeferralScope.Delivery,
            Release:ReopenOn.ReceiverAvailable,Until:120,Reason:"подход закрыт"} &&
            !travel.Allowed(receiver.Key,119.9) && travel.Allowed(receiver.Key,120),
            "delivery deadline or scope");
        var other=Closed with {Id=22,Entry=901,Reach=true,TurnIn=true,Unavailable=false};
        var unrelated=s with {Time=101,Seq=2,Sources=[Closed,other]};
        agenda.Observe(unrelated);
        Check(agenda.NextRetry(unrelated)==120 && discovery.Choose(unrelated,true,travel,agenda)==null,
            "unrelated receiver lifted the lock");
        var open=unrelated with {Time=102,Seq=3,Sources=[Closed with {Unavailable=false,TurnIn=true,Reach=true}]};
        agenda.Observe(open with {LinkRecovering=true});
        Check(!travel.Allowed(receiver.Key,102),"link recovery opened the route");
        agenda.Observe(open);
        var selected=discovery.Choose(open,true,travel,agenda);
        Check(selected is {Quest:100,Return:true,Live.Reach:true} && travel.Allowed(receiver.Key,102) &&
            agenda.NextRetry(open)==null,"opening event did not invalidate both references");
        agenda.BeginReturn(open,selected!.Goal);
        Check(agenda.Deliver && agenda.Primary==100 && open.Status(100)==Stage.Active,
            "delivery not reconsidered");
        Console.WriteLine("synthetic delivery · t+0 deferred 20s · t+1 unrelated ignored · t+2 reopened · rewards 0");
    }

    private static void SecondReceiver()
    {
        var second=Closed with {Id=22,Entry=901,TurnIn=true,Unavailable=false,Reach=true};
        var s=Frame() with {Sources=[Closed,second],Journal=[new(100,Stage.Ready)],Work=[]};
        var agenda=new QuestAgenda();
        var travel=new Travel(true);
        var discovery=new Discovery([ListingFor(Closed),ListingFor(second)]);
        agenda.BeginReturn(s,100);
        travel.Defer(s,Receiver(Closed),"нет прохода",20,agenda);
        var selected=discovery.Choose(s,true,travel,agenda);
        Check(selected?.Live==second && selected.Return,"second receiver excluded");
        agenda.BeginReturn(s,selected!.Goal);
        Check(agenda.Deliver && agenda.Primary==100 && !travel.Allowed(Receiver(Closed).Key,101) &&
            travel.Allowed(selected.Key,101),"second receiver reopened the blocked route");
    }

    private static void SameArea()
    {
        var s=Frame(false) with {Resources=[new(31,777,Start,true),new(32,777,Start,true)]};
        var agenda=new QuestAgenda();
        var travel=new Travel(true);
        var strategy=new IntentPlanner(false,false,CombatExperience.Empty());
        agenda.Commit(s,100,"поиск");
        strategy.SkipArea(s,travel,new(Job.Gather,100,Start,31,"resource31",3),"преграда",180,agenda);
        var next=new QuestObjects().Choose(s,[100],travel,null,null);
        Check(agenda.Primary==100 && !agenda.Cooling(100,s.Time) && next is {Op:Op.Gather,Id:32} &&
            !travel.Allowed("resource31",s.Time),"single obstacle suppressed another source at the same site");
    }

    private static void NoAlternative()
    {
        var s=Frame(false);
        var agenda=new QuestAgenda();
        var travel=new Travel(true);
        var strategy=new IntentPlanner(false,false,CombatExperience.Empty());
        var goal=new Goal(Job.Search,100,Start,0,"area/100/1",3);
        agenda.Commit(s,100,"поиск");
        strategy.SkipArea(s,travel,goal,"пустой проход",180,agenda);
        for(int i=1;i<=120;i++)
        {
            var tick=s with {Seq=i+1,Time=100+i*.25};
            agenda.Observe(tick);
            Check(agenda.WaitForRetry(tick)?.Op==Op.Wait && agenda.NextRetry(tick)==280 &&
                !travel.Allowed(goal.Key,tick.Time),"repeated walk or sliding deadline");
        }
        var contact=s with {Seq=122,Time=131,Combat=true,Units=[new(77,999,Start,Attacker:true)],
            Resources=[new(31,777,Start,true)]};
        agenda.Observe(contact);
        Check(agenda.WaitForRetry(contact)==null && agenda.NextRetry(contact)==280,
            "waiting overrode defense");
        var clear=contact with {Seq=123,Time=132,Combat=false,Units=[]};
        agenda.Observe(clear);
        agenda.Commit(clear,100,"доступен источник");
        var action=new QuestObjects().Choose(clear,[agenda.Primary],travel,null,null);
        Check(agenda.Primary==100 && travel.Allowed(goal.Key,132) && action?.Op==Op.Gather,
            "missed return after defense");
        Console.WriteLine("synthetic search · 120 Wait, 0 Walk/Halt · t+31 combat interrupts wait · t+32 Gather");
    }

    private static void DirectorWork()
    {
        var index=AreaIndex.Load(1);
        var site=index.Sources(-2907).First(x=>!x.Optional && Pilot.Inside(1,x.Pos));
        var part=System.Text.Json.JsonSerializer.Deserialize<QuestPart[]>(
            File.ReadAllBytes(AreaIndex.Objectives))!.Single(p=>p.Quest==753);
        var available=new Resource(77,-site.Entry,site.Pos,true);
        var s=new Snapshot(1,100,site.Pos,Stage.Unknown,Stage.Unknown,[],new(),Level:5,
            Vitals:new(100,100,[],false,false,false,0,false,MaxHealth:100),
            Journal:[new(part.Quest,Stage.Active,true)],Sources:[],Completed:[747],Work:[part],Resources:[available]);
        var agenda=new QuestAgenda();
        var player=new Director(1,[],index,agenda,CombatExperience.Empty(),null){FieldQuests=true};
        agenda.BeginReturn(s,part.Quest);
        agenda.Defer(s,"получатель закрыт",20,routeOnly:true);
        var gather=player.Step(s);
        Check(gather is {Op:Op.Gather,Id:77} && gather.Quest==part.Quest && agenda.PendingDelivery(s),
            $"Director skipped real work during delivery hold: {gather.Op} {gather.Reason}");
        using(var lane=new ExecutionLane(Guid.NewGuid().ToString("N")))
        {
            var fresh=s with {Seq=2,Time=100.1};
            int sent=0;
            Receipt Apply(Snapshot live)=>lane.Run(s,live,new(s.Seq,gather,0),100,
                !FieldSafety.Allowed(live,gather),a=>{sent++;return "gather";},()=>live.Time);
            var incomplete=fresh with {Vitals=null};
            Check(!FieldSafety.Allowed(incomplete,gather) && !Apply(incomplete).Issued && sent==0,
                "gather without current vitals");
            Check(FieldSafety.Allowed(fresh,gather) && Apply(fresh).Issued && sent==1,
                "valid gather was not issued");
            Console.WriteLine("M03 gathered=1 incomplete_vitals=0 eligible=1");
        }
        var loot=player.Step(s with {Seq=2,Time=100.5,Ui=new(Pane.Loot,LootId:available.Id),
            Last=new(1,gather,"gather",100)});
        Check(loot.Op==Op.TakeLoot && player.QuestPickups==0,"Director credited an instruction");
        var pending=s with {Seq=3,Time=101,Resources=[],Last=new(2,loot,"loot",100.5)};
        Check(player.Step(pending).Op==Op.Wait && player.QuestPickups==0,"Director credited missing Work");
        player.Step(pending with {Seq=4,Time=101.5,Journal=[new(part.Quest,Stage.Ready)],Work=[],Last=null});
        Check(player.QuestPickups==1,"Director failed to confirm gathered item");
        Console.WriteLine("synthetic Director · t+0 Gather · t+0.5 TakeLoot · t+1 Wait · t+1.5 Ready · rewards 0");
    }

    private static void Restore()
    {
        var file=new FileInfo(Path.Combine(Paths.Root,"builds","offline","m03-deferrals",
            $"test-{Environment.ProcessId}.json"));
        Directory.CreateDirectory(file.DirectoryName!);
        try
        {
            var s=Frame();
            var first=QuestAgenda.Isolated(file);
            var travel=new Travel(true);
            first.BeginReturn(s,100);
            travel.Defer(s,Receiver(Closed),"сдача отложена",20,first);
            first.Save(s.Time);
            var second=QuestAgenda.Isolated(file);
            var next=new Travel(true);
            next.Share(second);
            second.Observe(s with {Seq=2,Time=108});
            Check(second.NextReview(s) is {Scope:DeferralScope.Delivery,Release:ReopenOn.ReceiverAvailable,
                Until:120,Reason:"сдача отложена"} && !next.Allowed(Receiver(Closed).Key,108),
                "restart reset scope, reason, event or remaining deadline");
            second.Observe(s with {Seq=3,Time=109,Sources=[Closed with {Unavailable=false,TurnIn=true,Reach=true}]});
            Check(second.NextRetry(s)==null && next.Allowed(Receiver(Closed).Key,109),"restart lost early release");
        }
        finally { file.Delete(); }
    }

    private static void NewSource()
    {
        var s=Frame(false);
        var agenda=new QuestAgenda();
        agenda.Commit(s,100,"нет подходов");
        agenda.DeferSearch(s,[100]);
        Check(agenda.Cooling(100,s.Time),"empty search not suspended");
        var open=s with {Seq=2,Time=101,Resources=[new(31,777,Start,true)]};
        agenda.Observe(open);
        Check(!agenda.Cooling(100,open.Time),"new usable source did not release the search");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        var errors=new List<string>();
        foreach(var sample in new Action[]{WorkDuringDelivery,NewSource,ReceiverReopens,SecondReceiver,
            SameArea,NoAlternative,Restore,DirectorWork})
            try {sample();Console.WriteLine("PASS "+sample.Method.Name);}
            catch(InvalidDataException ex) {errors.Add(ex.Message);Console.WriteLine(ex.Message);}
        if(errors.Count!=0) throw new InvalidDataException(string.Join(" | ",errors));
    }
}
