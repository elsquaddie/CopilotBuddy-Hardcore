internal static class LiveOfferTests
{
    private static readonly Point Here=new(-2345.63f,-766.12f,-9.42f);
    private static readonly Source Npc=new(91,2988,Here,Reach:true,Available:true);
    private static void Check(bool value,string message)
    {
        if(!value) throw new InvalidDataException("Live offers: "+message);
    }

    private static Snapshot At(int seq)=>new(seq,seq*.2,Here,Stage.Absent,Stage.Absent,
        [new(101,2959,new(Here.X+44.5f,Here.Y,Here.Z),7,Hostile:true,Aggro:17)],new(),
        Level:7,Slots:11,Journal:[],Completed:[751],Sources:[Npc],Work:[],Form:0,
        Vitals:new(191,191,[new(5176,5177,9,1700,30)],false,false,true,0,false,Mark:true,MaxHealth:200));

    private static void MoreThanOneOffer()
    {
        // Same two menus as Circle04: the second offer survived acceptance of the first.
        var d=new Director(false,rite:true,autonomous:true){FieldQuests=true};
        var open=d.Step(At(1));
        Check(open is {Op:Op.Interact,Id:91},"open source "+open);
        var first=d.Step(At(2) with {Ui=new(Pane.Gossip,Offers:[764,765])});
        Check(first is {Op:Op.SelectOffer,Quest:764},"first choice "+first);
        var accept=d.Step(At(3) with {Ui=new(Pane.Offer,764)});
        Check(accept is {Op:Op.Accept,Quest:764},"first offer "+accept);
        Snapshot After(int seq)=>At(seq) with {Journal=[new(764,Stage.Active)],
            Work=[new(764,0,0,14,[2976],[],[],true)]};
        d.Step(After(4));
        var again=d.Step(After(5));
        Check(again is {Op:Op.Interact,Id:91},"reopen for second offer "+again);
        var second=d.Step(After(6) with {Ui=new(Pane.Gossip,Offers:[765],TurnIns:[764])});
        Check(second is {Op:Op.SelectOffer,Quest:765},"second choice "+second);
        var panel=After(7) with {Ui=new(Pane.Offer,765)};
        var take=d.Step(panel);
        Check(take is {Op:Op.Accept,Quest:765} && FieldSafety.Allowed(panel,take),"second offer "+take);
        Check(take.DeferredOffer && second.DeferredOffer && !accept.DeferredOffer &&
            !FieldSafety.Allowed(panel with {Slots=1},take) &&
            !FieldSafety.Allowed(panel with {LinkRecovering=true},take) &&
            !FieldSafety.Allowed(panel with {Moving=true},take) &&
            !FieldSafety.Allowed(panel with {Ui=new(Pane.Offer,764)},take) &&
            !FieldSafety.Allowed(panel with {Parking=true},take),"stale offer or unsafe executor snapshot");
        var active=After(8) with {Journal=[new(764,Stage.Active),new(765,Stage.Active)],
            Work=[..After(8).Work!,new(765,4819,0,1,[3051],[],[])]};
        var ack=d.Step(active);
        Check(ack.Op!=Op.Accept && d.Agenda.WaitingForLevel(765) &&
            d.Agenda.Describe(active,ack).Deferred.Any(d=>d.Quest==765 && d.UntilLevel>active.Level),
            "journal confirmed, work deferred");
    }

    private static void OtherOffers()
    {
        var rules=new QuestEligibility([
            new(11,13,7),new(12,13,7,Info:1),new(13,13,7,Suggested:2),new(14,13,7,TimeAllowed:60),
            new(15,13,7,Classes:4),new(16,13,7,Races:2),new(17,13,7,Info:41),
            new(18,13,7,Flags:0x40),new(19,13,8),new(20,13,7,Maximum:6),new(21,13,7,Group:4),
            new(22,5,Group:4),new(23,13,7,Info:81)],1024,32);
        var s=At(1) with {Ui=new(Pane.Offer,11),Journal=[new(22,Stage.Active)]};
        var d=new Director(1,[new(1,11,7,0,Contact.From(Npc),null,215,0)],new AreaIndex([]),
            new(),CombatExperience.Empty(),null,trialRules:rules){FieldQuests=true};
        var open=d.Step(At(1));
        Check(open is {Op:Op.Interact,Id:91},"independent provider "+open);
        var direct=d.Step(At(2) with {Ui=new(Pane.Offer,11)});
        Check(direct is {Op:Op.Accept,Quest:11},"direct offer "+direct);
        Check(rules.Reject(s,11)=="red" && rules.RejectOffer(s,11)==null &&
            rules.RejectWork(s,11)=="red","live admission must not authorize a route");
        foreach(int q in new[]{12,13,14,15,16,17,18,19,20,21,23,99999})
            Check(rules.RejectOffer(s with {Ui=new(Pane.Offer,q)},q)!=null,"restricted offer "+q);
        foreach(var bad in new[]{s with {Ui=new()},s with {Ui=new(Pane.Gossip,Offers:[12])},
            s with {Journal=Enumerable.Range(100,25).Select(i=>new JournalEntry(i,Stage.Active)).ToArray()},
            s with {Journal=[new(11,Stage.Active)]},s with {Journal=[new(14,Stage.Active)]},
            s with {Returning=true},s with {Guarding=true},s with {Slots=0},s with {Combat=true},
            s with {Blocked=true},s with {Units=[new(12,1,Here,Hostile:true,Aggro:12)]}})
            Check(rules.RejectOffer(bad,11)!=null,"unsafe or unrelated offer");
        var waiting=s with {Journal=[new(11,Stage.Active)],Ui=new()};
        var agenda=new QuestAgenda();
        agenda.Observe(waiting,rules);
        Check(agenda.WaitingForLevel(11),"delay noncombat work while red");
        agenda.Observe(waiting with {Level=9},rules);
        Check(!agenda.WaitingForLevel(11),"recheck when below the red threshold");
    }

    private static void Withdrawn()
    {
        var d=new Director(false,rite:true,autonomous:true){FieldQuests=true,PreviousJournal=[765]};
        d.ReconcileJournal(At(1));
        Check(d.Agenda.Removed(765) && d.Step(At(1)).Op==Op.Interact,"manual exclusion");
        var menu=At(2) with {Time=4,Ui=new(Pane.Gossip,Offers:[765])};
        var close=d.Step(menu);
        Check(close.Op==Op.Close && !close.Reason.Contains("новых заданий нет"),"filtered offer "+close);
    }

    public static void Run()
    {
        Pilot.UseLocalIndex();
        MoreThanOneOffer();
        OtherOffers();
        Withdrawn();
        Console.WriteLine("PASS live offers, deferred combat, restrictions and manual withdrawal");
    }
}
