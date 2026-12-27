internal static class StrategicProgressTests
{
    private static void Check(bool result,string why)
    {
        if(!result) throw new InvalidDataException(why);
    }
    private static readonly Point Origin=Pilot.Origin;
    private static readonly QuestPart A=new(41,70,1,8,[51],[],[Origin]);
    private static readonly QuestPart B=new(42,71,0,8,[52],[],[Origin]);
    private static readonly Goal Goal=new(Job.Search,41,Origin,0,"site",4);
    private static Snapshot Frame(int seq,float x=0)=>new(seq,seq,Origin with {X=Origin.X+x},
        Stage.Absent,Stage.Absent,[],new(),Level:8,Journal:[new(41,Stage.Active),new(42,Stage.Active)],
        Work:[A,B],Completed:[],Sources:[],Moving:true){Xp=800,NextXp=1000};

    private static void History()
    {
        var h=new StrategicProgress();
        void Observe(Snapshot s,int owner=41)
        {
            var goal=Goal with {Quest=owner};
            h.Observe(s,owner,goal);
            h.Plan(s,new(Op.Walk,"search",owner,Point:goal.Target),goal);
        }
        Observe(Frame(1));
        for(int i=2;i<=10;i++) Observe(Frame(i,i*2));
        var initial=h.Current!.View();
        Observe(Frame(11,22) with {Work=[B with {Current=1},A],Xp=900});
        Observe(Frame(12,24) with {Work=[B]});
        Check(h.Current!.View() is {Quality:"unknown",Credits:0} pending && pending.Revision==initial.Revision,
            "incomplete Work counted as new objective");
        Observe(Frame(13,26) with {Combat=true});
        Observe(Frame(14,28) with {Combat=true,Hp=92});
        Observe(Frame(15,30) with {Bag=new(false,"",0,false,null,0,Eating:true)});
        Observe(Frame(16,32) with {LinkRecovering=true});
        Observe(Frame(25,32));
        var paused=h.Current!.View();
        Check(paused.Defense>=2 && paused.Gap>=9 && paused.Search<paused.Age && paused.Revision==initial.Revision,
            "defense or missing observations charged to search");
        Observe(Frame(26,32),42);
        Observe(Frame(27,34),42);
        var after=Frame(28,36) with {Level=9,Xp=30};
        Observe(after);
        var back=h.Current!.View();
        Observe(after);
        Check(back==h.Current!.View() && back.Xp>=100 && back.Away>=1 && back.Search>=initial.Search &&
            back.Revision==initial.Revision && Math.Abs(back.Total-back.Age)<.000001,"budget reset or duplicate read");
        Observe(after with {Seq=29,Time=29,Work=[B,A with {Current=2}]});
        Check(h.Current!.View() is {Credits:1,RemainingStarts:2} changed && changed.Revision>back.Revision,
            "confirmed Work did not revise allowance");
        Console.WriteLine($"A search {initial.Search}->{back.Search}, age={back.Age}, sum={back.Total}, " +
            $"defense={back.Defense}, gaps={back.Gap}, away={back.Away}, XP={back.Xp}, Work=0 then 1");
    }
    private static void Costs()
    {
        var h=new StrategicProgress();
        var mob=new Actor(601,52,Origin,7,Health:45);
        var start=Frame(1) with {Units=[mob]};
        h.Observe(start,41);
        var side=new ActionPlan(Op.Cast,"side",42,mob.Id,Spell:5176){ExperiencePull=true};
        h.Plan(start,side);
        var rejected=start with {Seq=2,Time=2,Last=new(1,side,"stale",1.9)};
        h.Observe(rejected,41);
        Check(h.Current!.View().Starts==0,"stale cost an attack");
        h.Plan(rejected,side);
        var engaged=start with {Seq=3,Time=3,Last=new(2,side,"cast",2.1),Combat=true,Units=[mob with {Attacker=true}]};
        h.Observe(engaged,41);
        h.Plan(engaged,side);
        h.Observe(engaged with {Seq=4,Time=4,Last=new(3,side,"cast",3.1)},41);
        Check(h.Current!.View().Starts==1,"second projectile charged");
        for(int i=5;i<42;i++)
        {
            var s=engaged with {Seq=i,Time=i,Last=null};
            h.Observe(s,41);
            h.Plan(s,new(Op.Melee,"fight",Id:mob.Id));
        }
        var calm=Frame(42);
        h.Observe(calm,41);
        Check(!h.MayDivert(calm,41) && h.Current!.View().Diversion>=35,
            "long diversion was not bounded");
        var rev=h.Current.Revision;
        h.Observe(Frame(43) with {Journal=[new(42,Stage.Active)],Work=[B],LinkRecovering=true},41);
        h.Observe(Frame(44),41);
        Check(h.Current!.Revision==rev && !h.MayDivert(Frame(44),41),"transient loss of Journal reset the objective");
        h.Select(Frame(44),0);
        Check(!h.MayDivert(Frame(44),0),"clearing primary unlocked unlimited extra pulls");
        var link=new StrategicProgress();
        link.Observe(rejected,41);
        link.Plan(rejected,side);
        link.Observe(engaged,41);
        link.Observe(Frame(4) with {LinkRecovering=true},41);
        Check(!link.Continuing(mob.Id) && link.Current!.View().Starts==1,"prior contact crossed recovery");
        link.Select(Frame(4),0);
        var outside=Frame(5) with {Units=[mob]};
        Check(link.MayDivert(outside,0),"deferred route removed the second allowed opening");
        link.Observe(outside,0);
        link.Plan(outside,side);
        var second=engaged with {Seq=6,Time=6,Last=new(5,side,"cast",5.1)};
        link.Observe(second,0);
        Check(!link.MayDivert(second,0) && link.Find(41)!.View().Starts==2,
            "delaying primary before exhaustion lost its remaining allowance");
        var age=new StrategicProgress();
        for(int i=1;i<=78;i++) age.Observe(Frame(i) with {Combat=i>1},41);
        var peace=Frame(79);
        age.Observe(peace,41);
        Check(age.Current!.View() is {Defense:>=75,Search:0} && !age.MayDivert(peace,41),
            "forced defense age never reviewed");
        Console.WriteLine($"stale=0, two shots one opener, diversion={h.Find(41)!.Spent:F1}, defense={age.Current!.View().Defense:F1}");
    }
    private static void Paths()
    {
        foreach(string mode in new[]{"march","mountain","shorter","loot","single-return","cycle","paused","empty"})
        {
            var h=new StrategicProgress();
            int first=0;
            for(int i=1;i<=(mode is "single-return" or "loot"?49:130);i++)
            {
                float x=mode=="march"?i*4:mode=="empty"?0:Math.Abs(50-i*5%100);
                if(mode is "single-return" or "loot") x=120-Math.Abs(120-(i-1)*5);
                var f=Frame(i,x);
                if(mode=="mountain") f=f with {Pos=f.Pos with {Y=Origin.Y+2*i}};
                if(mode=="paused") f=f with {Combat=i%17==0,LinkRecovering=i%19==0,
                    Work=[B with {Current=i/20},A],Xp=(uint)(800+i)};
                var goal=mode=="loot" && i is >=25 and <=31 ? Goal with {Job=Job.Loot}:Goal;
                float? left=mode=="shorter"?1000-5*i:null;
                h.Observe(f,41,goal,left);
                h.Plan(f,new(Op.Walk,"leg",41,Point:goal.Target),goal,left);
                if(h.Current!.Route.Loop){first=i;break;}
            }
            bool stalled=mode is "paused" or "cycle" or "empty";
            Console.WriteLine($"{mode} signalAt={first} active={h.Current!.Route.Active:F1} yards={h.Current.Route.Distance:F1}");
            Check(stalled?first is >0 and <=95:first==0,"incorrect route classification "+mode);
        }
    }
    private static void Rarity()
    {
        var h=new StrategicProgress();
        h.Observe(Frame(1),41);
        for(int i=1;i<=10;i++)
        {
            h.Current!.Loot(i,51,Frame(i),Frame(i+1));
            h.Current!.Loot(i,51,Frame(i),Frame(i+1));
        }
        var kills=h.Current!.View();
        Check(kills is {ExaminedKills:10,Drops:0,EmptyVisits:0,DropRate:<.1,EmptyRate:null},"rare item vs absent creature");
        var route=new StrategicProgress();
        for(int i=1;i<=100;i++)
        {
            var f=Frame(i,i%10*3);
            route.Observe(f,41,Goal);
            route.Plan(f,new(Op.Walk,"seek",41,Point:Origin),Goal);
        }
        var empty=route.Current!.View();
        Check(empty is {ExaminedKills:0,DropRate:null,EmptyVisits:>=9,EmptyRate:>.9},"false kill or repeated empty evidence");
        Console.WriteLine($"no-drop={kills.ExaminedKills} posterior={kills.DropRate:F3}, " +
            $"empty={empty.EmptyVisits} posterior={empty.EmptyRate:F3}, missing denominators unknown");
    }
    internal static void Run()
    {
        History(); Costs(); Paths(); Rarity(); Bounds();
    }
    private static void Bounds()
    {
        var h=new StrategicProgress();
        var a=Frame(1) with {Bag=new(false,"",0,false,null,0,Water:4),Camp=new([],[],100,[],Skills:[])};
        h.Observe(a,41);
        var b=a with {Seq=2,Time=2,Bag=a.Bag! with {Water=9},Camp=a.Camp! with {Skills=[185]}};
        h.Observe(b,41);h.Observe(b,41);
        Check(h.Current!.View() is {WaterGained:5,SkillsGained:1,Credits:0},"stock or trade is not work credit");
        var micros=new double[10000];
        for(int i=0;i<micros.Length;i++)
        {
            int q=1+i/100;
            var s=Frame(i+3,i*2) with {Journal=[new(q,Stage.Active)],Work=[A with {Quest=q}]};
            var goal=Goal with {Quest=q,Target=Origin with {X=Origin.X+i*25}};
            long start=System.Diagnostics.Stopwatch.GetTimestamp();
            h.Observe(s,q,goal,200);
            h.Plan(s,new(Op.Walk,"search",q),goal,200);
            micros[i]=System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            Check(h.Count<=64 && h.Current!.Sites<=64,"unbounded state");
        }
        Array.Sort(micros);
        Console.WriteLine($"stock +5, trade +1, Work 0 · {micros.Length} observations · retained {h.Count} objectives, "+
            $"{h.Current!.Sites} sites · budget us p50={micros[4999]:F2} p95={micros[9499]:F2} p99={micros[9899]:F2}");
    }
}
