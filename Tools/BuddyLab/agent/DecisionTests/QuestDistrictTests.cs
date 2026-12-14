internal static class QuestDistrictTests
{
    private static void Check(bool ok,string failure)
    {
        if(!ok) throw new InvalidOperationException(failure);
    }

    private static Snapshot Frame(int n)=>new(n,n*.05,Pilot.Origin,Stage.Unknown,Stage.Unknown,[],new(),
        Journal:[],Completed:[],Sources:[],Work:[],Level:10);

    private static QuestDistrict District()=>new(new QuestEligibility([
        new(71,Level:10),new(72,Previous:71),new(73,Minimum:11),new(74,Info:1),
        new(75,Info:81),new(76,Level:15),new(77)
    ],1,1));

    private static void Refresh()
    {
        var policy=District();
        var travel=new Travel(true);
        var s=Frame(1) with {Completed=[88]};
        var npc=new Source(15,31,s.Pos,Reach:true,Available:true);
        var contact=Contact.From(npc);
        var discovery=new Discovery([new(1,72,1,71,contact,null,215,0)],policy);
        s=s with {Sources=[npc]};
        var pick=discovery.Choose(s,true,travel);
        Check(pick?.Quest==0,"fabricated chain before reward");
        discovery.CheckLater(pick!.Key,90);
        Check(discovery.Choose(s,true,travel)==null,"busy loop");
        var paid=s with {Seq=2,Time=.1,Completed=[71]};
        var next=discovery.Choose(paid,true,travel);
        Check(next?.Quest==72,"reward replacement with same history length");
        discovery.CheckLater(next!.Key,90);
        var up=paid with {Seq=3,Time=.15,Level=11};
        Check(discovery.Choose(up,true,travel)!=null && policy.Rescans==3,"level did not refresh contacts");
        var dialog=up with {Ui=new(Pane.Gossip,Offers:[74,75,73,72])};
        Check(policy.Offer(dialog,72)==72,"chain offer");
        Check(policy.Offer(dialog with {Ui=new(Pane.Gossip,Offers:[74,75,73])},72)==73,"new level");
        Check(policy.Offer(dialog with {Level=10,Ui=new(Pane.Gossip,Offers:[74,75,76,73])},72)==0,
            "ineligible accepted");
        Check(policy.Deferred[74]=="group" && policy.Deferred[75]=="instance" &&
            policy.Deferred[76]=="red" && policy.Deferred[73]=="min_level","wrong deferral reason");
        Check(policy.Offer(dialog with {Completed=null},72)==0,"unknown history");
    }

    private static void Pins()
    {
        var policy=District();
        var travel=new Travel(true);
        var discovery=new Discovery([],policy);
        var s=Frame(1) with {Radar=new(0,0,.1f,1,1,false,false),
            View=new(1,30,10,0,0,0,0,0,1,false,[new(0,.2f)])};
        Check(discovery.Choose(s,true,travel)==null && policy.Unresolved==1,"unbound pin");
        var point=MinimapReader.Locations(s).Single();
        var obj=new Source(42,999,point,Object:true);
        var bound=s with {Seq=2,Time=.1,Sources=[obj]};
        var match=discovery.Choose(bound,true,travel);
        Check(match is {Quest:0,Marked:true,Live.Object:true},"object not associated");
        var expired=bound with {Seq=3,Time=.15,View=s.View! with {AgeMs=181}};
        Check(discovery.Choose(expired,true,travel)==null,"stale pin retained");
        var unavailable=bound with {Sources=[obj with {Unavailable=true}]};
        Check(discovery.Choose(unavailable,true,travel)==null,"pin overrode observation");
        var marked=bound with {Sources=[obj with {Available=true}]};
        var danger=marked with {Units=[new(9,18,point,Hostile:true)]};
        Check(discovery.Choose(marked,true,travel)!=null,"missed object");
        Check(discovery.Choose(danger,true,travel)==null,"cached unsafe contact");
        Check(discovery.Choose(marked with {Time=1,Seq=20},true,travel)!=null,"did not revisit after threat");
        var at=new Contact(obj.Entry,true,point);
        var catalog=new Discovery([new(1,71,1,0,at,null,215,0)],policy);
        Check(catalog.Choose(danger,true,travel)==null && policy.Deferred.ContainsKey(71),
            "dangerous pickup without recorded reason");
        Check(catalog.Choose(marked with {Time=1,Seq=20},true,travel)?.Quest==71 &&
            !policy.Deferred.ContainsKey(71),"contact still postponed after the threat left");
    }

    private static void DistinctSources()
    {
        var travel=new Travel(true);
        var s=Frame(1);
        var first=new Source(80,27,s.Pos,Available:true);
        var second=first with {Id=81,Pos=new(s.Pos.X+10,s.Pos.Y,s.Pos.Z)};
        var scan=new Discovery([],District());
        s=s with {Sources=[first,second]};
        var equal=second with {Pos=first.Pos};
        var tie=s with {Sources=[equal,first]};
        var preferred=scan.Choose(tie,true,travel);
        var reverse=scan.Choose(tie with {Sources=[first,equal]},true,travel);
        Check(preferred?.Live==reverse?.Live && preferred!=null,"equal sources depended on scan order");
        var near=scan.Choose(s,true,travel)!;
        scan.CheckLater(near.Key,90);
        var other=scan.Choose(s,true,travel);
        Check(other?.Live==second,"cooldown leaked to another spawn of same type");

        var at=new Contact(15,true,s.Pos);
        var policy=District();
        var area=new Discovery([new(1,71,1,0,at,null,215,0)],policy);
        var start=Frame(1);
        var absent=area.Choose(start,true,travel)!;
        Check(absent.Live==null && absent.Quest==71,"catalog source");
        Check(area.Navigate(start,absent,travel)?.Op==Op.Wait,"catalog was treated as live");
        var later=Frame(44);
        Check(area.Navigate(later,absent,travel)?.Op==Op.Wait && policy.Deferred[71]=="missing_contact",
            "missing catalog contact not postponed");
        Check(area.Choose(later,true,travel)==null,"approach loop");
        var found=later with {Sources=[new(89,15,s.Pos,Object:true,Available:true)]};
        Check(area.Choose(found,true,travel)?.Live?.Id==89,"current source should override missing catalog");
    }

    private static void AlongRoute()
    {
        var s=Frame(1);
        Point At(int x,int y)=>new(s.Pos.X+x,s.Pos.Y+y,s.Pos.Z);
        var on=new Source(1,2,At(25,3),Available:true);
        var off=new Source(3,4,At(0,36),Available:true);
        var end=new Source(5,6,At(21,0),TurnIn:true);
        var receiver=new Listing(1,71,1,0,null,Contact.From(end),215,215);
        var discovery=new Discovery([receiver],District());
        var route=new Goal(Job.Search,77,At(95,0),0,"area",4);
        var travel=new Travel(true);
        var ready=s with {Journal=[new(71,Stage.Ready)],Sources=[off,on,end]};
        Check(discovery.Choose(ready,false,travel,route:route) is {Return:true,Quest:71},"missed nearby reward");
        Check(discovery.Choose(s with {Sources=[off,on]},false,travel,route:route)?.Live==on,"pickup on way");
        Check(discovery.Choose(s with {Sources=[off]},false,travel,route:route)==null,"excessive detour");
    }

    private static void Proof()
    {
        var invalid=new QuestProof();
        invalid.Observe(Frame(1) with {Ui=new(Pane.Offer,74)});
        invalid.Observe(Frame(2) with {Journal=[new(71,Stage.Active)],Last=new(1,new(Op.Accept,"take",71),"accept",.05)});
        Check(!invalid.Accepted.Contains(71),"unrelated dialog counted");
        var ledger=new QuestProof();
        ledger.Observe(Frame(1) with {Ui=new(Pane.Offer,71)});
        ledger.Observe(Frame(2) with {Last=new(1,new(Op.Accept,"take",71),"accept",.05)});
        Check(ledger.Accepted.Count==0,"accept receipt alone");
        ledger.Observe(Frame(3) with {Journal=[new(71,Stage.Active)]});
        Check(ledger.Accepted.Contains(71) && ledger.Ready.Count==0,"journal acceptance");
        ledger.Observe(Frame(4) with {Journal=[new(71,Stage.Ready)],Ui=new(Pane.Reward,71)});
        ledger.Observe(Frame(5) with {Last=new(4,new(Op.Claim,"turn",71),"claim",.2)});
        Check(!ledger.Complete([71]),"disappearance is not payment");
        ledger.Observe(Frame(6) with {Completed=[71]});
        Check(ledger.Complete([71]),"reward not observed");
    }

    private static void ChooseGroup()
    {
        var near=new Actor(1,800,new(50,0,0),10,Hostile:true,Health:100);
        var far=near with {Id=2,Pos=new(0,64,0)};
        var guard=near with {Id=3,Entry=801,Pos=new(50,21,0)};
        var s=Frame(1) with {Pos=default,Units=[near,far,guard],Journal=[new(71,Stage.Active)],
            Work=[new(71,99,0,3,[800],[],[])],Vitals=new(100,100,[new(5176,5176,1,1000,30)],false,false,false,0,false,MaxHealth:100)};
        var planner=new IntentPlanner(false,false);
        var travel=new Travel(true);
        planner.Observe(s);
        Check(planner.Targets(s,[71],travel).FirstOrDefault()==near,"control target changed");
        planner.District=District();
        Check(planner.Targets(s,[71],travel).FirstOrDefault()==far,"unsafe group preferred");
        var clear=s with {Time=1,Seq=2,Units=[near,far]};
        planner.Observe(clear);
        Check(planner.Targets(clear,[71],travel).FirstOrDefault()==near,"safe group still excluded");
    }

    private static void DialogSources()
    {
        var index=AreaIndex.Load(1);
        foreach(bool obj in new[]{false,true})
        {
            var s=Frame(1) with {Completed=[88]};
            var provider=new Source(90,81,s.Pos,Object:obj,Reach:true,Available:true);
            s=s with {Sources=[provider]};
            var entry=new Listing(1,71,1,0,Contact.From(provider),null,215,0);
            var director=new Director(1,[entry],index,new(),CombatExperience.Load(),null,District());
            var contact=director.Step(s);
            Check(contact is {Op:Op.Interact,Id:90},"live source "+contact.Reason);
            var menu=s with {Seq=2,Time=.1,Ui=new(Pane.Gossip,Offers:[74,75,76,71]),Last=new(1,contact,"provider",.05)};
            var select=director.Step(menu);
            Check(select is {Op:Op.SelectOffer,Quest:71},"unsafe dialog "+select);
            var detail=s with {Seq=3,Time=.15,Ui=new(Pane.Offer,71),Last=new(2,select,"offer",.1)};
            var accept=director.Step(detail);
            Check(accept is {Op:Op.Accept,Quest:71},"wrong offer");
            var gap=s with {Seq=4,Time=.2,Last=new(3,accept,"accept",.15)};
            Check(director.Step(gap).Op==Op.Wait,"accepted before journal");
        }
    }

    public static void Run()
    {
        var travel=new Travel(true);
        var s=Frame(1);
        var provider=new Source(15,31,s.Pos,Reach:true,Available:true);
        var nearby=s with {Sources=[provider]};
        var discovery=new Discovery([],District());
        var first=discovery.Choose(nearby,true,travel);
        Check(first?.Live?.Id==provider.Id,"missing live contact");
        discovery.CheckLater(first!.Key,90);
        var moved=nearby with {Map=0,Seq=2,Time=.1};
        Check(discovery.Choose(moved,true,travel)?.Live?.Id==provider.Id,"old map blocked a new provider");
        Refresh();
        Pins();
        DistinctSources();
        AlongRoute();
        Proof();
        ChooseGroup();
        DialogSources();
        Console.WriteLine("D2: map, level, reward, NPC/object, pins, route, group, journal and eligibility passed");
    }
}
