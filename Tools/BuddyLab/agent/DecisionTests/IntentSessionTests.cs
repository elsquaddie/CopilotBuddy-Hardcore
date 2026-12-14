using System.Text.Json;

internal static class IntentSessionTests
{
    private const int TaskId=8312;
    private static readonly QuestOffer primary=new(TaskId,1,3), peer=new(TaskId+1,1,3);
    private static readonly Resource chest=new(11,800,new(4,0,0),true,true);
    private static readonly Actor foe=new(31,200,new(3,0,0),Attacker:true,Hostile:true,Free:false);
    private static readonly Actor body=foe with {Dead=true,Attacker=false,OwnLoot=true,Reach=true};
    private static Snapshot Frame(int n,int progress=0)=>new(n,n*.1,default,Stage.Unknown,Stage.Unknown,[],new(),
        Journal:[new(TaskId,Stage.Active),new(TaskId+1,Stage.Active)],Completed:[],
        Work:[new(TaskId,17,progress,3,[],[],[]),new(TaskId+1,18,0,2,[],[],[])],Resources:[]);

    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidOperationException(why);
    }

    private static IntentDecision Tick(IntentSession session,Snapshot s,params QuestOffer[] offers)
        =>session.Decide(s,s.Time,offers.Length==0?[primary,peer]:offers);

    private static string[] Chain(int level,bool restart)
    {
        var session=new IntentSession();
        var frames=new[]{
            Frame(1),
            Frame(2) with {Resources=[chest]},
            Frame(3) with {Combat=true,Units=[foe],Resources=[chest],Hp=42},
            Frame(4) with {Units=[body],Hp=42},
            Frame(5) with {Units=[body],Hp=98},
            Frame(6,1) with {Slots=9,Resources=[chest],Last=new(5,new(Op.TakeLoot,"test",Id:body.Id),"loot",.55)}
        };
        List<string> trace=[];
        foreach(var frame in frames)
        {
            var d=Tick(session,frame with {Level=level},peer,primary);
            Check(d.Quest==TaskId && d.Step?.Key=="item:17" && d.Step.Need==3,"lost primary");
            Check(d.ReviewAt>frame.Time && d.Success.Length>0 && d.Reason.Length>0,"incomplete pause");
            trace.Add(d.Choice.Kind.ToString());
            if(restart && frame.Seq==3)
            {
                var bytes=session.Save("local",frame.Time);
                session=IntentSession.Restore(bytes,"local",frame.Time);
                Check(session.Current?.Reason==d.Reason,"lost pause");
            }
        }
        Check(trace.SequenceEqual(["Quest","Cache","Defend","Recover","Loot","Quest"]),string.Join(",",trace));
        Check(session.Current!.Step!.Current==1,"counter did not advance");
        return trace.ToArray();
    }

    private static void MapAndOffers()
    {
        var session=new IntentSession();
        for(int i=1;i<=100;i++)
        {
            var d=Tick(session,Frame(i),i%2==0?[primary,peer]:[peer,primary]);
            Check(d.Quest==TaskId,"equivalent quest switch");
        }
        var moved=Frame(101) with {Map=0};
        Check(Tick(session,moved).Choice.Kind==IntentKind.Review,"old map reused");
        Check(Tick(session,moved with {Seq=102,Time=10.2}).Choice.Kind==IntentKind.Review,"lost map gate");
        var here=primary with {Map=0};
        Check(Tick(session,moved with {Seq=103,Time=10.3},here).Choice.Kind==IntentKind.Quest,"no revalidation");
        var switched=Tick(session,moved with {Seq=104,Time=10.4},here with {Reachable=false},peer with {Map=0});
        Check(switched.Quest==peer.Quest,"unreachable task retained");
    }

    private static void Progress()
    {
        var session=new IntentSession();
        Tick(session,Frame(1,1));
        var missing=Tick(session,Frame(2) with {Work=[]});
        Check(missing.Quest==TaskId && missing.Choice.Kind==IntentKind.Review,"missing progress");
        Check(Tick(session,Frame(3)).Choice.Kind==IntentKind.Review,"silent regression");
        var ready=Frame(4) with {Journal=[new(TaskId,Stage.Ready)]};
        Check(Tick(session,ready).Success=="reward_in_history","ready");
        var claim=ready with {Seq=5,Time=.5,Last=new(4,new(Op.Claim,"test",TaskId),"claim",.45)};
        Check(Tick(session,claim).Quest==TaskId,"receipt treated as reward");
        Check(Tick(session,Frame(6) with {Journal=[new(peer.Quest,Stage.Active)],Completed=[TaskId]}).Quest==peer.Quest,
            "confirmed reward did not release primary");
    }

    private static void Boundaries()
    {
        var session=new IntentSession();
        Tick(session,Frame(1));
        Check(Tick(session,Frame(1)).Choice.Kind==IntentKind.Wait,"duplicate");
        Check(session.Decide(Frame(2),1,[primary]).Choice.Kind==IntentKind.Wait,"expired");
        var bytes=session.Save("trial",1);
        bool rejected=false;
        try {IntentSession.Restore(bytes,"foreign",1);}
        catch(InvalidDataException){rejected=true;}
        Check(rejected,"foreign state");
        var state=System.Text.Json.Nodes.JsonNode.Parse(bytes)!;
        state["Step"]!["Current"]=999;
        rejected=false;
        try {IntentSession.Restore(JsonSerializer.SerializeToUtf8Bytes(state),"trial",1);}
        catch(InvalidDataException){rejected=true;}
        Check(rejected,"invalid progress");
        Check(session.Decide(Frame(3),1,[],stop:true).Choice.Kind==IntentKind.Stop,"manual stop");
        var restored=IntentSession.Restore(session.Save("trial",1),"trial",1);
        Check(Tick(restored,Frame(20)).Choice.Kind==IntentKind.Stop,"automatic restart");
        var other=new IntentSession();
        Check(Tick(other,Frame(1) with {Dead=true}).Choice.Kind==IntentKind.Stop,"death");
        Check(Tick(other,Frame(2)).Choice.Kind==IntentKind.Stop,"resurrection");
    }


    private static void Evidence()
    {
        var session=new IntentSession();
        Tick(session,Frame(1));
        var pause=Tick(session,Frame(2) with {Resources=[chest]});
        var again=Tick(session,Frame(3) with {Resources=[chest]});
        Check(pause.ReviewAt==again.ReviewAt,"sliding deadline");
        var late=Tick(session,Frame(60) with {Resources=[chest]});
        Check(late.Choice.Kind==IntentKind.Quest && session.LastExit=="recheck_timeout","unbounded diversion");
        var stillHere=Frame(61) with {Resources=[chest]};
        Check(Tick(session,stillHere).Choice.Kind==IntentKind.Quest,"immediate retry");
        Tick(session,Frame(62) with {Units=[body]});
        Tick(session,Frame(63) with {Last=new(62,new(Op.TakeLoot,"test",Id:body.Id),"loot",6.2)});
        Check(session.LastExit=="unconfirmed","receipt alone");
        Tick(session,Frame(64) with {Units=[body]});
        Tick(session,Frame(65,1) with {Last=new(64,new(Op.TakeLoot,"test",Id:body.Id),"loot",6.4)});
        Check(session.LastExit=="observed_change","confirmed counter");
        var outcome=Tick(session,Frame(66) with {Journal=[],Work=[]});
        Check(outcome.Choice.Kind==IntentKind.Review,"unknown journal");
        outcome=Tick(session,Frame(200) with {Journal=[new(peer.Quest,Stage.Active)]});
        Check(outcome.Quest==peer.Quest && session.LastRelease=="absent","abandoned is not rewarded");
    }

    private static void SecondObjective()
    {
        var session=new IntentSession();
        var old=Frame(1);
        Tick(session,old);
        Tick(session,Frame(2) with {Combat=true,Units=[foe]});
        var other=new QuestPart(TaskId,99,0,2,[],[],[]);
        var next=Tick(session,Frame(3) with {Work=[other]});
        Check(next.Choice.Kind==IntentKind.Review,"no fabricated credit");
        next=Tick(session,Frame(60) with {Work=[other]});
        Check(next.Step?.Key=="item:99" && next.Quest==TaskId,"verified rebind");
        next=Tick(session,Frame(61) with {Work=[other],Units=[body]});
        Check(next.Choice.Kind==IntentKind.Loot,"new loot");
        next=Tick(session,Frame(62) with {Work=[other],Units=[body with {OwnLoot=false}]});
        Check(next.Choice.Kind==IntentKind.Quest && session.LastExit=="unconfirmed","ownership loss");
        bool rejected=false;
        try {IntentSession.Restore([1,2,3],"test",0);}
        catch(InvalidDataException){rejected=true;}
        Check(rejected,"corrupt state");
    }


    private static void Approach()
    {
        var session=new IntentSession();
        var far=chest with {Pos=new(42,0,0),Reach=false};
        Tick(session,Frame(1) with {Resources=[far]});
        var moving=Tick(session,Frame(52) with {Pos=new(27,0,0),Resources=[far]});
        Check(moving.Choice==new IntentChoice(IntentKind.Cache,chest.Id),"expired despite approaching");
        var stalled=Tick(session,Frame(104) with {Pos=new(27,0,0),Resources=[far]});
        Check(stalled.Choice.Kind==IntentKind.Quest,"stalled approach not released");
    }

    private static void RevalidatedTarget()
    {
        var session=new IntentSession();
        var s=Frame(1);
        Tick(session,s);
        var after=Tick(session,Frame(2) with {Map=0,Combat=true,Units=[foe]});
        Check(after.Choice.Kind==IntentKind.Defend,"late defense on transfer");
        var unverified=Tick(session,Frame(3) with {Map=0});
        Check(unverified.Choice.Kind==IntentKind.Review,"unverified return after transfer");
        var resumed=Tick(session,Frame(4) with {Map=0},primary with {Map=0});
        Check(resumed.Quest==TaskId && resumed.Choice.Kind==IntentKind.Quest,"transfer lost quest");

        var moved=Frame(5) with {Map=0,Journal=[new(TaskId,Stage.Failed),new(peer.Quest,Stage.Active)]};
        var next=Tick(session,moved,primary with {Map=0},peer with {Map=0});
        Check(session.LastRelease=="failed" && next.Quest==peer.Quest,"failed quest retained");
    }

    public static void Run()
    {
        int[] levels=[1,6,10,15,20,25,30];
        foreach(int level in levels) Chain(level,false);
        var trace=Chain(10,true);
        MapAndOffers();
        Progress();
        Boundaries();
        Evidence();
        SecondObjective();
        var absent=new IntentSession();
        Tick(absent,Frame(1));
        Tick(absent,Frame(2) with {Journal=null,Completed=null});
        var firstAbsence=Tick(absent,Frame(150) with {Journal=[new(peer.Quest,Stage.Active)]});
        Check(firstAbsence.Quest==TaskId,"missing sensor counted as abandonment");
        var multi=new IntentSession();
        var together=Frame(1) with {Work=[new(TaskId,17,0,1,[],[27],[]),new(TaskId,18,0,1,[],[28],[])]};
        Tick(multi,together);
        multi.Bind(together,TaskId,28,true);
        var back=Tick(multi,together with {Seq=2,Time=.2});
        Check(back.Step?.Key=="item:18" && back.Step.Current==0,"source not retained or counted early");
        Approach();
        RevalidatedTarget();
        Console.WriteLine(JsonSerializer.Serialize(new {levels,trace,restart=true,stable=100}));
    }
}
