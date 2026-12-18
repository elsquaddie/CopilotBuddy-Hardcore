using System.Text.Json;

internal static class QuestObjectTests
{
    private static void Check(bool condition,string message)
    {
        if(!condition) throw new InvalidDataException(message);
    }

    public static void Run()
    {
        var map=AreaIndex.Load(1);
        var work=JsonSerializer.Deserialize<QuestPart[]>(File.ReadAllBytes(AreaIndex.Objectives))!;
        CheckField(map,work.Single(p=>p.Quest==753));
        var finder=new Pathfinder();
        foreach(var (quest,entry,count,start) in new[]{
            (6462,178144,8,new Point(3222.71f,-581.197f,158.441f)),
            (947,11714,5,new Point(6822.92f,-669.145f,64.3505f))})
        {
            var part=work.Single(p=>p.Quest==quest && p.Objects.Contains(entry));
            var points=map.Sources(-entry).Select(p=>p.Pos).ToArray();
            Check(part.Need==count && part.Objects.SequenceEqual([entry]) && points.Length==15,$"catalog {quest}");
            var sites=map.Rank(part,start,25,5,1800,[],_=>true).ToArray();
            Check(sites.Select(p=>p.Key).Distinct().Count()==points.Length &&
                points.All(p=>sites.Any(a=>a.Point==p && a.Entry==-entry)),$"distinct sources {quest}: {sites.Length}/{points.Length}");
            var s=new Snapshot(1,0,start,Stage.Unknown,Stage.Unknown,[],new(),Level:25,Zone:331,
                Journal:[new(quest,Stage.Active)],Sources:[],Completed:[],Work:[part],Resources:[]);
            var areas=new HuntingGrounds();
            areas.Prime(1,map);
            areas.Observe(s);
            var goals=areas.Areas(s,[quest],CombatExperience.Empty()).ToArray();
            var courses=goals.Select(g=>finder.Choose(start,[g],[]).Best).OfType<Course>().ToArray();
            Check(goals.All(g=>g.ObjectEntry==entry && g.Job==Job.Search) &&
                courses.Length==goals.Length && courses.All(c=>c.Route.Path[^1].Distance(c.Goal.Target)<=c.Goal.Radius),
                $"unreachable site {quest}");
            var selected=finder.Choose(start,goals,[]).Best!;
            Check(Math.Abs(selected.Score-courses.Min(c=>c.Score))<.1,$"route cost {quest}");
            if(quest==6462)
            {
                var entrance=new Point(3491.38f,-526.8f,189.4f);
                Check(courses.Length==15 && courses.All(c=>c.Route.Yards>450 &&
                    c.Route.Path.Any(p=>p.Distance(entrance)<4)),"cave approach via entrance");
                Follow(s,selected.Goal);
            }
            else
            {
                var above=courses.Single(c=>c.Goal.Target.Flat(start)<6);
                Check(areas.Scans==1 && goals.Length==14 && above.Route.Yards>150 &&
                    !QuestObjects.Arrived(s,above.Goal),"only the occupied floor can be searched");
                var node=new Resource(41,entry,above.Goal.Target,true);
                var search=new QuestObjects();
                var route=new Travel(true);
                var next=search.Choose(s with {Resources=[node]},[quest],route,null,null);
                Check(next?.Op==Op.Walk && route.Focus?.Id==node.Id,"never gather across floors");
                var closer=courses.MinBy(c=>c.Route.Yards)!;
                var other=node with {Id=42,Pos=closer.Goal.Target,Reach=false};
                route=new(true);
                next=search.Choose(s with {Resources=[node,other]},[quest],route,null,null);
                Check(next?.Op==Op.Walk && route.Focus?.Id==other.Id &&
                    node.Pos.Distance(start)<other.Pos.Distance(start),"choose a shorter walk over a closer floor");
                Follow(s,above.Goal);
            }
            CheckEffects(s,part,selected.Goal);
            Console.WriteLine($"quest {quest}: sources {sites.Length}, scanned empty {areas.Scans}, routes {courses.Length}, " +
                $"distance {courses.Min(c=>c.Route.Yards):F1}–{courses.Max(c=>c.Route.Yards):F1} yd, journal 1/{count} and ready");
        }
    }

    private static void CheckField(AreaIndex map,QuestPart part)
    {
        var site=map.Sources(-2907).First(p=>!p.Optional && Pilot.Inside(1,p.Pos));
        var node=new Resource(77,-site.Entry,site.Pos,true);
        var s=new Snapshot(1,0,site.Pos,Stage.Unknown,Stage.Unknown,[],new(),Level:5,
            Journal:[new(part.Quest,Stage.Active)],Sources:[],Completed:[747],Work:[part],Resources:[node]);
        var director=new Director(1,[],map,new(),CombatExperience.Empty(),null);
        var open=director.Step(s);
        Check(open is {Op:Op.Gather,Id:77} && open.Quest==part.Quest,"field open");
        var loot=director.Step(s with {Seq=2,Time=.5,Ui=new(Pane.Loot,LootId:node.Id),
            Last=new(1,open,"gather",0)});
        Check(loot is {Op:Op.TakeLoot,Id:77} && director.QuestPickups==0,"field loot");
        var delayed=s with {Seq=3,Time=1,Resources=[],Last=new(2,loot,"loot",.5)};
        Check(director.Step(delayed).Op==Op.Wait && director.QuestPickups==0,"field delayed journal");
        director.Step(delayed with {Seq=4,Time=1.5,Journal=[new(part.Quest,Stage.Ready)],Work=[],Last=null});
        Check(director.QuestPickups==1,"field confirmation");
        Console.WriteLine($"quest {part.Quest}: Director Gather / TakeLoot / delayed journal / ready");
    }

    private static void Follow(Snapshot s,Goal goal)
    {
        var travel=new Travel(true);
        var guard=new FieldProgress{Primary=goal.Quest};
        var strategy=new IntentPlanner(false,false,CombatExperience.Empty());
        for(int i=0;i<800 && !QuestObjects.Arrived(s,goal);i++)
        {
            var a=travel.Go(s,[goal]);
            Check(a.Op==Op.Walk && a.Point!=null,$"walk {goal.Quest}/{i}: {a.Reason}");
            Check(guard.Watch(s,travel,strategy)==null,"switchback marked as stalled");
            s=s with {Pos=s.Pos.Toward(a.Point!.Value,Math.Min(2,s.Pos.Distance(a.Point.Value))),Seq=s.Seq+1,Time=s.Time+.3};
        }
        Check(QuestObjects.Arrived(s,goal),"path did not reach search site");
    }

    private static void CheckEffects(Snapshot s,QuestPart part,Goal goal)
    {
        var node=new Resource(47,goal.ObjectEntry,goal.Target,true);
        s=s with {Pos=node.Pos,Resources=[node]};
        var search=new QuestObjects();
        var travel=new Travel(true);
        ActionPlan? Choose(Snapshot snapshot)=>search.Choose(snapshot,[part.Quest],travel,null,null);
        Check(Choose(s with {Slots=0})==null && Choose(s with {Combat=true})==null &&
            Choose(s with {Resources=[node with {Cache=true}]})==null &&
            Choose(s with {Resources=[node with {Entry=0}]})==null,"ineligible source");
        var open=Choose(s)!;
        Check(open is {Op:Op.Gather,Id:47} && open.Quest==part.Quest,"observed source");
        search.Begin(s,open);
        search.Observe(s with {Seq=2,Last=new(1,open,"stale",0)},travel);
        Check(!search.Pending && search.Unconfirmed==0 && travel.Allowed("resource47",1),"decline");
        search.Begin(s,open);
        var gone=s with {Seq=2,Time=1,Resources=[],Last=new(1,open,"gather",0)};
        search.Observe(gone,travel);
        Check(search.Pending && search.Confirmed==0,"issuing and disappearance");
        var loot=gone with {Seq=3,Time=2,Work=[part with {Item=part.Item+1,Current=1}],
            Last=new(2,new(Op.TakeLoot,"loot",Id:node.Id),"loot",2)};
        search.Observe(loot,travel);
        Check(search.Pending && search.Confirmed==0,"receipt and unrelated counter");
        search.Observe(gone with {Seq=4,Time=3.5,Last=null,Work=[part with {Current=1}]},travel);
        Check(!search.Pending && search.Confirmed==1,"matched journal increase");
        search.Begin(s with {Work=[part with {Current=part.Need-1}]},open);
        search.Observe(gone with {Journal=[new(part.Quest,Stage.Ready)],Work=[]},travel);
        Check(!search.Pending && search.Confirmed==2,"final journal change");
        search.Begin(s,open);
        search.Observe(gone,travel);
        search.Observe(gone with {Seq=3,Time=4,Last=null,Work=[]},travel);
        Check(!search.Pending && search.Unconfirmed==1 && search.Confirmed==2 &&
            !travel.Allowed("resource47",5) && travel.Allowed("resource47",25),"no proof, bounded retry");
    }
}
