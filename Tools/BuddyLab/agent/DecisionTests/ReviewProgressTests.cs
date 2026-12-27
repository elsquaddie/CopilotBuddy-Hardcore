internal static class ReviewProgressTests
{
    private static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException("M03 · "+reason);
    }
    private static Snapshot Camp()
    {
        var index=AreaIndex.Load(1);
        var site=index.Sources(-2907).First(x=>!x.Optional && Pilot.Inside(1,x.Pos));
        var part=System.Text.Json.JsonSerializer.Deserialize<QuestPart[]>(
            File.ReadAllBytes(AreaIndex.Objectives))!.Single(p=>p.Quest==753);
        return new Snapshot(1,100,site.Pos,Stage.Unknown,Stage.Unknown,[],new(),Level:5,
            Journal:[new(part.Quest,Stage.Active)],Sources:[],Completed:[747],Work:[part],Resources:[],
            Vitals:new(100,100,[new(5176,5177,12,1500,30),new(5185,5186,14,1500,40),
                new(774,1058,15,0,40),new(20549,20549,0,500,0)],false,false,false,0,false,MaxHealth:150),
            Form:0,View:new(4,30,15,0,0,0,0,0,0,false));
    }

    private static void Standby()
    {
        var player=new FieldPlayer(new FieldLearning(null,testing:true));
        var f=Camp();
        int q=f.Work!.Single().Quest;
        player.Agenda.Commit(f,q,"нет места сбора");
        player.Agenda.Defer(f,"источник исчерпан",180,routeOnly:true);
        // Observed shelter, no remote fallback. One physical stop at most.
        var rest=f with {Camp=new([new(97,123,f.Pos,true,true,false)],[],0,[])};
        Snapshot At(int seq)=>rest with {Seq=seq,Time=100+(seq-1)*.25,View=rest.View! with {Frames=seq+4}};
        int halt=0,guard=0;
        for(int i=1;i<=481;i++)
        {
            var s=At(i) with {Moving=i is 2 or 3};
            var a=player.Step(s);
            if(a.Op==Op.Halt) halt++;
            if(a.Reason.Contains("охрана")) guard++;
            Check(a.Op is Op.Wait or Op.Halt,$"spam at {i} {a.Op} {a.Reason}");
        }
        Console.WriteLine($"120s · 481 ticks · guard={guard}, halt={halt}, retry={player.Agenda.NextRetry(At(481))}");
        Check(halt<=1 && guard>=400 && player.Agenda.NextRetry(At(481))==280,"busy-wait instead of guarding");
        var enemy=new Actor(81,52,f.Pos with {X=f.Pos.X+4},5,Attacker:true,Melee:true,Health:80);
        var battle=At(482) with {Combat=true,Target=enemy.Id,Units=[enemy]};
        var defense=player.Step(battle);
        Check(defense.Op is Op.Cast or Op.Melee or Op.Stomp or Op.Kite or Op.Heal &&
            FieldSafety.DefenseAllowed(battle,defense),$"late defense {defense.Op} {defense.Reason}");
        var body=enemy with {Dead=true,Attacker=false,Hp=0};
        var place=new Resource(77,f.Work![0].Objects[0],f.Pos,true);
        int begin=0;ActionPlan? gather=null;
        for(int seq=483;seq<=500;seq++)
        {
            var fresh=At(seq) with {Units=[body],Resources=[place]};
            var a=player.Step(fresh);
            if(a.Op==Op.Gather){begin=seq;gather=a;break;}
            Check(a.Op is Op.Wait or Op.Halt,$"did not resume at {seq}: {a.Op} {a.Reason}");
        }
        Check(gather!=null && gather.Id==place.Id && gather.Quest==q && player.Agenda.NextRetry(At(begin))==null,
            $"missed source after defense, active={player.Agenda.Primary}");
        var loot=player.Step(At(begin+1) with {Resources=[place],Ui=new(Pane.Loot,LootId:place.Id),
            Last=new(begin,gather!,"gather",At(begin).Time)});
        Check(loot.Op==Op.TakeLoot,"did not collect");
        var pending=At(begin+2) with {Last=new(begin+1,loot,"loot",At(begin+1).Time)};
        Check(player.Step(pending).Op==Op.Wait,"did not await receipt");
        var done=At(begin+3) with {Journal=[new(q,Stage.Ready)],Work=[]};
        var decided=player.Step(done);
        Check(decided.Op!=Op.Stop && (player.Agenda.Deliver || decided.Progress?.Reason=="journal-confirmed"),
            $"missed confirmed stage {decided.Op} {decided.Reason} primary={player.Agenda.Primary}");
        Console.WriteLine($"seq 482 {defense.Op} defense delay=0 ticks, safe source at 483, "+
            $"Gather {begin}, TakeLoot {begin+1}, Ready {begin+3}, rewards 0");
    }
    private static void Switch()
    {
        var f=Camp();
        var part=f.Work!.Single();
        int q=part.Quest;
        var watch=new FieldProgress{Primary=q,RequireObjective=true};
        var plan=new IntentPlanner(false,false,CombatExperience.Empty());
        var agenda=new QuestAgenda();
        agenda.Commit(f,q,"поиск");
        var travel=new Travel(true);
        travel.EnterMap(f.Map);
        travel.Share(agenda);
        var goal=new Goal(Job.Search,q,f.Pos with {X=f.Pos.X+120},0,"search/corridor",4);
        travel.Arrive(goal);
        var history=new StrategicProgress();
        Snapshot frame=f;
        int first=0,second=0;
        for(int i=1;i<=110;i++)
        {
            frame=f with {Seq=i,Time=100+i,Pos=f.Pos with {X=f.Pos.X+Math.Abs(50-i*5%100)},Moving=true,
                Combat=i%17==0,LinkRecovering=i%19==0,View=f.View! with {Frames=i+4}};
            history.Observe(frame,q,goal);
            history.Plan(frame,new(Op.Walk,"проверяю путь",q),goal);
            if(frame.Combat || frame.LinkRecovering) continue; // Early Director return.
            // Start the local watchdog late on purpose. Only the full budget
            // can still recognize the loop across these interruptions.
            if(history.Current!.Route.Active<32) continue;
            if(watch.Watch(frame,travel,plan,agenda,history.Current) is not {} redirect) continue;
            Check(redirect.Op==Op.Halt && history.Current.View().Search>=35,"missed cumulative work");
            if(first==0)
            {
                first=i;
                Check(history.Current.Reason=="change-approach" && travel.Allowed(goal.Key,frame.Time) &&
                    !travel.TryDetour(frame,goal),"no alternate approach or repeated the same approach");
            }
            else
            {
                second=i;
                Check(history.Current.Reason=="search-deferred" && !travel.Allowed(goal.Key,frame.Time),
                    "same failed approach still open");
                break;
            }
        }
        Check(first is >=36 and <=55 && second>first && second<=first+55,$"loop redirects {first}/{second}");
        var resource=new Resource(78,part.Objects[0],frame.Pos,true);
        var fresh=f with {Seq=frame.Seq+1,Time=frame.Time+1,Pos=frame.Pos,Resources=[resource]};
        agenda.Observe(fresh);
        agenda.Commit(fresh,q,"новый источник");
        var objects=new QuestObjects();
        var gather=objects.Choose(fresh,[agenda.Primary],travel,null,null);
        Check(gather is {Op:Op.Gather,Id:78} && gather.Quest==q,"replan did not select the available source");
        objects.Begin(fresh,gather!);
        var receipt=fresh with {Seq=fresh.Seq+1,Time=fresh.Time+.2,Resources=[],Last=new(fresh.Seq,gather!,"gather",fresh.Time)};
        objects.Observe(receipt,travel);
        Check(objects.Confirmed==0,"proposal counted");
        var done=receipt with {Seq=receipt.Seq+1,Time=receipt.Time+.3,Last=null,Work=[],Journal=[new(q,Stage.Ready)]};
        objects.Observe(done,travel);
        history.Observe(done,q);
        Check(objects.Confirmed==1 && history.Current!.ConfirmedAt==done.Time && history.Current.View().Search>=70,
            "missing independent confirmation or lost lifetime budget");
        Console.WriteLine($"loop · detour +{first}s, deferred +{second}s, Gather +{second+1}s, Ready +{second+1.5:F1}s · "+
            $"search={history.Current!.View().Search:F1}, gaps={history.Current.View().Gap:F1}, defense={history.Current.View().Defense:F1}");
    }
    internal static void Run()
    {
        Pilot.UseLocalIndex();
        Standby();Switch();
    }
}
