// Replay the admission question at each independent observation. Do not
// assume the outcome of a rejected order or copy a stale proposal identity.
internal static class GuardTrials
{
    private const int TaskId=771;
    private static readonly (string date,long[] ids)[] Groups=[
        ("20261221-105724",[23269,23659,23664]),
        ("20261221-113202",[20494,20495,20497]),
        ("20261221-054302",[262,2901,4997,5046]),
        ("20261221-005536",[3461,14361,22805,30432])];

    private static void ObjectPatrol()
    {
        var index=AreaIndex.Load(1);
        var site=index.Sources(-2907).First(x=>!x.Optional && Pilot.Inside(1,x.Pos));
        var part=System.Text.Json.JsonSerializer.Deserialize<QuestPart[]>(File.ReadAllBytes(AreaIndex.Objectives))!
            .Single(p=>p.Quest==753);
        var node=new Resource(77,-site.Entry,site.Pos,true);
        var origin=node.Pos with {X=node.Pos.X-2};
        var walker=new Actor(101,111,origin with {X=origin.X-22},Hostile:true,Aggro:15);
        var s=new Snapshot(1,100,origin,Stage.Unknown,Stage.Unknown,[walker],new(),Level:5,
            Vitals:new(100,100,[],false,false,false,0,false),
            Journal:[new(part.Quest,Stage.Active)],Sources:[],Completed:[747],Work:[part],Resources:[node]);
        Director Plan()
        {
            var d=new Director(1,[],index,new(),CombatExperience.Empty(),null){FieldQuests=true};
            d.Agenda.Commit(s,part.Quest,"проверка границы патруля");
            return d;
        }
        var blocked=Plan();
        var first=blocked.Step(s);
        var deadline=blocked.Step(s with {Seq=2,Time=103.1});
        var next=blocked.Step(s with {Seq=3,Time=103.2,Units=[],Resources=[node,node with {Id=91}]});
        Console.WriteLine($"object veto={first.Op} expiry={deadline.Op}/{deadline.Reason} next={next.Op}/{next.Id}");
        if(!Passage.Unsafe(s,origin) || first.Op!=Op.Wait || deadline.Op!=Op.Wait ||
            next is not {Op:Op.Gather,Id:91}) throw new InvalidDataException("Unbounded hold at second source");

        var returning=Plan();
        var clear=s with {Units=[]};
        var gather=returning.Step(clear);
        var opened=s with {Seq=2,Time=100.1,Ui=new(Pane.Loot,LootId:node.Id),Last=new(1,gather,"gather",100)};
        var hold=returning.Step(opened);
        var safe=opened with {Seq=3,Time=100.9,Units=[],Last=null};
        var take=returning.Step(safe);
        Console.WriteLine($"object before={gather.Op} patrol={hold.Op} cleared={take.Op} count={returning.QuestPickups}");
        if(gather.Op!=Op.Gather || !FieldSafety.Allowed(clear,gather) || FieldSafety.Allowed(s,gather) ||
            hold.Op!=Op.Wait || take.Op!=Op.TakeLoot || take.Id!=node.Id ||
            FieldSafety.Allowed(opened,take) || !FieldSafety.Allowed(safe,take) || returning.QuestPickups!=0)
            throw new InvalidDataException("Patrol in the loot window");
    }

    private static void Patrol()
    {
        var rows=AutoSafetyReplayTests.Read("20261221-113202",9973,10680,12425,12436,12438);
        var actual=rows[12425].Reply!.Action;
        var s=rows[12425].Frame with {Last=null};
        var initial=rows[9973].Frame with {Last=null};
        var expired=AutoSafetyReplayTests.Player(initial);
        expired.Agenda.Commit(initial,TaskId,"давняя цель");
        expired.Step(initial);
        var (resume,after)=AutoSafetyReplayTests.AwaitRoute(expired,s);
        Console.WriteLine($"old parent gap={s.Time-initial.Time:F1} divert={expired.episodes.MayDivert(after,TaskId)} "+
            $"plan={resume.Op} quest={resume.Quest} why={resume.Reason}");
        if(expired.episodes.MayDivert(after,TaskId) || resume.ExperiencePull ||
            resume.Op!=Op.Walk || resume.Quest!=TaskId || !FieldSafety.Allowed(after,resume))
            throw new InvalidDataException("Expired detour budget did not return to parent");
        var near=rows[10680].Frame with {Last=null,Motion=null,Moving=false};
        var approaching=AutoSafetyReplayTests.Player(near);
        approaching.Agenda.Commit(near,TaskId,"дорога к предмету");
        var (stride,before)=AutoSafetyReplayTests.AwaitRoute(approaching,near);
        Console.WriteLine($"patrol 10680 op={stride.Op} idMatch={stride.Id==actual.Id} approach={stride.HuntApproach} "+
            $"road={stride.RoadEnd!=null} allowed={FieldSafety.Allowed(before,stride)} why={stride.Reason}");
        var dropped=before with {Seq=before.Seq+1,Time=before.Time+.04,LinkRecovering=true,Last=null};
        if(stride is not {Op:Op.Walk,HuntApproach:true} || stride.Id!=actual.Id || !FieldSafety.Allowed(before,stride) ||
            FieldSafety.Allowed(dropped,stride) || approaching.Step(dropped).HuntApproach)
            throw new InvalidDataException("Missing approach or followed a stale heading");
        var d=AutoSafetyReplayTests.Player(s);
        d.Agenda.Commit(s,TaskId,"попутная цель при открытом бюджете");
        var (opening,at)=AutoSafetyReplayTests.AwaitRoute(d,s);
        string Describe(Snapshot f,ActionPlan a)=>$"op={a.Op} idMatch={a.Id==actual.Id} xp={a.ExperiencePull} road={a.RoadEnd!=null} "+
            $"allowed={FieldSafety.Allowed(f,a)} primary={d.Agenda.Primary} divert={d.episodes.MayDivert(f,TaskId)} why={a.Reason}";
        Console.WriteLine($"patrol 12425 {Describe(at,opening)}");
        if(opening.Op!=Op.Cast || !opening.ExperiencePull && opening.RoadEnd==null ||
            opening.Id!=actual.Id || !FieldSafety.Allowed(at,opening))
            throw new InvalidDataException("No admissible opening with a fresh objective");
        var face=rows[12436].Frame with {Seq=at.Seq+11,Time=at.Time+.38,Last=new(at.Seq,opening,"target",at.Time)};
        var turn=d.Step(face);
        Console.WriteLine("patrol 12436 "+Describe(face,turn));
        if(turn.Op!=Op.Cast || turn.Id!=actual.Id || !FieldSafety.Allowed(face,turn))
            throw new InvalidDataException("Lost target after selection");
        var moved=rows[12438].Frame with {Seq=face.Seq+2,Time=face.Time+.07,Last=new(face.Seq,turn,"face",face.Time)};
        var step=d.Step(moved);
        Console.WriteLine("patrol 12438 "+Describe(moved,step));
        if(step is not {Op:Op.Walk,HuntApproach:true,Point:Point p} || step.Id!=actual.Id ||
            !FieldSafety.Allowed(moved,step) || FieldSafety.Allowed(moved with {LinkRecovering=true},step))
            throw new InvalidDataException("No legal casting step or stale motion allowed");
        var close=moved with {Last=null,Pos=p,Time=moved.Time+.4,Seq=moved.Seq+1,Motion=null};
        var shot=d.Step(close);
        Console.WriteLine("patrol modified arrival "+Describe(close,shot));
        if(shot.Op!=Op.Cast || shot.Id!=actual.Id || !FieldSafety.Allowed(close,shot) || d.Agenda.Primary!=TaskId)
            throw new InvalidDataException("Lost patrol after the stride");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        int cases=0,invalid=0,links=0;
        foreach(var (date,ids) in Groups)
        {
            var rows=AutoSafetyReplayTests.Read(date,ids);
            foreach(long id in ids)
            {
                var s=rows[id].Frame with {Last=null,Moving=false,Motion=null};
                var d=AutoSafetyReplayTests.Player(s);
                d.Agenda.Commit(s,TaskId,"контроль охраны");
                if(s.LinkRecovering)
                {
                    var pause=d.Step(s);
                    if(pause.Op is not (Op.Halt or Op.Wait) || d.Agenda.Cooling(TaskId,s.Time) ||
                        !pause.Reason.Contains("связ")) invalid++;
                    links++;
                    s=s with {Seq=s.Seq+1,Time=s.Time+.2,LinkRecovering=false};
                }
                var guards=s.Units.Where(u=>s.Resources!.Any(r=>FieldSafety.Guarded(s,TaskId,r.Id,u))).ToArray();
                int helpers=guards.Select(u=>s.Neighbors(u)).DefaultIfEmpty(-1).Min();
                var a=d.Step(s);
                bool oldAttack=rows[id].Reply?.Action is {Op:Op.Cast,GuardedSource:>0};
                bool ok=helpers>0 && a.GuardedSource==0 && !(a.Op==Op.Cast && guards.Any(g=>g.Id==a.Id)) &&
                    (a.Op is not (Op.Cast or Op.Walk or Op.Gather) || FieldSafety.Allowed(s,a));
                cases++;
                if(!ok) invalid++;
                Console.WriteLine($"date={date} seq={id} protected={guards.Length} minHelpers={helpers} "+
                    $"archiveGuard={oldAttack} plan={a.Op} q={a.Quest} ok={ok} reason={a.Reason}");
            }
        }
        Console.WriteLine($"crowd trials={cases} interrupted={links} invalid={invalid}");
        if(cases!=14 || links!=2 || invalid!=0) throw new InvalidDataException("Crowded guard admitted or stale command");
        Patrol();
        ObjectPatrol();
    }
}
