internal static class ObjectOfferTests
{
    private static void Check(bool ok,string what,ActionPlan plan)
    {
        if(!ok) throw new InvalidDataException($"Object offer: {what}, got {plan.Op} #{plan.Quest} · {plan.Reason}");
    }

    // Reduced replay of field-20261226-231848, frames 12298..12363.
    // The reward pane changed to an offer before the history caught up.
    private static (Director Director,Snapshot Offered) AfterClaim(int offer)
    {
        var box=new Source(42,2908,new(-1922.88f,-712.922f,3.69f),Object:true,Reach:true,TurnIn:true);
        int[] done=[757,24857,3376,748,750,752,754,771,3094,1656,747,780,767,753,755,763,761,766];
        var at=new Snapshot(1,1,box.Pos,Stage.Rewarded,Stage.Rewarded,[],new(),Slots:11,Level:7,Zone:215,
            Vitals:new(191,191,[new(5176,5177,9,1700,30)],false,false,false,0,false,Mark:true,MaxHealth:200),
            Sources:[box],Journal:[new(749,Stage.Active,true)],Completed:done,Work:[],Resources:[],Form:0);
        var director=AutoSafetyReplayTests.Player(at);
        director.Agenda.BeginReturn(at,749);
        var talk=director.Step(at);
        Check(talk is {Op:Op.Interact,Id:42,Quest:749},"interact with reward object",talk);
        var reward=at with {Seq=2,Time=2.42,Ui=new(Pane.Reward,749),Last=new(1,talk,"provider",1.04)};
        var claim=director.Step(reward);
        Check(claim is {Op:Op.Claim,Quest:749},"claim original reward",claim);
        var pending=at with {Seq=3,Time=2.62,Journal=[],Ui=new(Pane.Offer,offer),
            Sources=[box with {TurnIn=false,Available=true}],Last=new(2,claim,"claim",2.46)};
        var wait=director.Step(pending);
        Check(wait.Op==Op.Wait,"neither accept nor repeat while reward history is missing",wait);
        return (director,pending with {Seq=4,Time=3.08,Completed=[..done,749],Last=null});
    }

    public static void Run()
    {
        Pilot.UseLocalIndex();
        var (owner,offered)=AfterClaim(751);
        var accept=owner.Step(offered);
        Check(accept is {Op:Op.Accept,Quest:751} && FieldSafety.Allowed(offered,accept),
            "direct offer by the same object after confirmed reward",accept);
        var pending=offered with {Seq=5,Time=3.23,Last=new(4,accept,"accept",3.11)};
        var wait=owner.Step(pending);
        Check(wait.Op==Op.Wait,"one dispatch while awaiting journal",wait);
        var observed=owner.Step(pending with {Seq=6,Time=3.54,Last=null,Journal=[new(751,Stage.Ready)]});
        Check(observed.Op!=Op.Accept,"no duplicate after journal confirmation",observed);

        var (other,foreign)=AfterClaim(743);
        var unrelated=other.Step(foreign);
        Check(unrelated.Op is Op.Wait or Op.Halt,"unrelated offer stays untouched",unrelated);
        var (changed,missing)=AfterClaim(751);
        var lost=changed.Step(missing with {Sources=[missing.Sources![0] with {Id=88}]});
        Check(lost.Op is Op.Wait or Op.Halt,"same entry with another GUID is not the owned object",lost);
        Console.WriteLine("PASS object reward then direct offer: history, accept, journal, foreign quest and changed source");
    }
}
