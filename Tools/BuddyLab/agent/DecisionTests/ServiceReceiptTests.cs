internal static class ServiceReceiptTests
{
    private static void Check(bool condition,string message)
    {
        if(!condition) throw new InvalidDataException("Service receipt: "+message);
    }

    private static Snapshot At(Shop shop,Pane pane)=>new(1,1,default,Stage.Unknown,Stage.Unknown,[],new(pane),
        Level:6,Bag:new(false,"Old",0,false,null,0,Area:"Village"),
        Camp:new([shop],[],200,[],true,[]));

    private static void Send(Camp camp,Snapshot s,ActionPlan a,string? effect=null)=>
        camp.Dispatched(s,new(s.Seq,a,effect??a.Op.ToString(),s.Time));

    private static void Inn()
    {
        var camp=new Camp();
        var s=At(new(11,1,default,true,true,false,true),Pane.Gossip);
        var visit=new ActionPlan(Op.VisitInn,"inn",Id:11);
        Send(camp,s,visit,"stale");
        Check(!camp.Visiting,"dropped visit acquired the dialog");
        Send(camp,s,visit);
        Check(camp.Visiting && !camp.Answered,"dispatch counted as an answered visit");
        s=s with {Time=1.3};
        var choose=camp.Continue(s);
        Check(choose.Op==Op.ChooseService,"innkeeper service");
        Send(camp,s,choose);
        s=s with {Time=2,Ui=new(),Bag=s.Bag! with {BindPrompt=true}};
        var confirm=camp.Continue(s);
        Check(confirm.Op==Op.ConfirmHome && camp.Answered,"prompt");
        Send(camp,s,confirm);
        s=s with {Time=2.5,Bag=s.Bag! with {Bind="Village"}};
        Check(camp.Continue(s).Op==Op.Wait && camp.Visiting,"prompt still open");
        s=s with {Time=4,Bag=s.Bag! with {Bind="Other",BindPrompt=false}};
        Check(camp.Continue(s).Op==Op.Wait && camp.Visiting,"unrelated binding");
        Check(camp.Continue(s with {Bag=null}).Op==Op.Wait && camp.Visiting,"lost bind telemetry");
        s=s with {Time=5,Bag=s.Bag! with {Bind="Village"}};
        Check(camp.Continue(s).Op==Op.Wait && !camp.Visiting,"binding never confirmed");
    }

    private static void Trainer(int trade)
    {
        var camp=new Camp();
        var s=At(new(21,2,default,true,false,trade==0,Trade:trade),Pane.Trainer);
        var menu=new TrainerMenu(21,2,1);
        var lesson=new Lesson(1,1234,"course",95,trade){Menu=menu};
        s=s with {Camp=s.Camp! with {Lessons=[lesson],KnownLessonTokens=[],Menu=menu,
            Professions=ProfessionFrame.Observe([],[],null)}};
        Send(camp,s,new(Op.VisitTrainer,"teacher",Id:21));
        Check(camp.Continue(s with {Time=1.2,Camp=s.Camp! with {Shops=[]}}).Op==Op.Wait &&
            !camp.Answered,"missing contact considered a real dialog");
        Check(camp.Continue(s with {Time=1.3}).Op==Op.Wait && camp.Answered,"trainer settle");
        s=s with {Time=2};
        var learn=camp.Continue(s);
        Check(learn.Op==Op.Learn && learn.Training==lesson,"lesson");
        Send(camp,s,learn,"held");
        Check(camp.Continue(s).Op==Op.Learn,"held lesson should not start verification");
        Send(camp,s,learn);
        Check(camp.Continue(s with {Time=2.2,Camp=null}).Op==Op.Wait && camp.Visiting,
            "transient post-dispatch service gap abandoned payment");
        var paid=s.Camp! with {Lessons=[],Coins=105};
        s=s with {Camp=paid,Time=2.4};
        Check(camp.Continue(s with {Ui=new(Pane.Merchant)}).Op==Op.Wait,"pending lesson");
        Check(camp.Continue(s with {Ui=new(Pane.Merchant),Time=3}).Op==Op.Wait,
            "empty merchant menu was taken for a class lesson");
        Check(camp.Continue(s with {Time=3.5}).Op==Op.Wait && camp.Visiting,
            "payment and a missing offer without a skill change");
        var verified=s with {Camp=paid with {Skills=trade==0?[]:[trade],
            Professions=ProfessionFrame.Observe(trade==0?[]:[(trade,1,75)],[],null),
            KnownLessonTokens=trade==0?[lesson.Token]:[]},Time=4};
        Check(camp.Continue(verified).Op==Op.Wait,"lesson not confirmed");
        var leave=camp.Continue(verified with {Time=4.4});
        Check(leave.Op==Op.LeaveService && camp.Visiting,"missing close");
        Send(camp,verified,leave);
        Check(camp.Continue(verified with {Time=4.5,Ui=new(Pane.Merchant)}).Op==Op.Stop,
            "close retried on a foreign dialog");
        Check(camp.Continue(verified with {Time=4.7,Ui=new()}).Op==Op.Wait && !camp.Visiting,
            "closure not confirmed");
    }

    private static void Vendor()
    {
        var camp=new Camp();
        var s=At(new(31,3,default,true,true,false),Pane.Merchant);
        s=s with {Camp=s.Camp! with {Junk=[new(17,2,1,1,2,4)]}};
        Send(camp,s,new(Op.VisitVendor,"vendor",Id:31));
        Check(camp.Continue(s with {Time=1.3}).Op==Op.Wait,"merchant settle");
        s=s with {Time=2};
        var sale=camp.Continue(s);
        Check(sale.Op==Op.Sell,"sale");
        Send(camp,s,sale);
        var gone=s.Camp! with {Junk=[]};
        Check(camp.Continue(s with {Time=3,Camp=gone}).Op==Op.Wait,"missing monetary effect");
        Check(camp.Continue(s with {Time=3.2,Camp=gone with {Coins=211}}).Op==Op.Wait,
            "unrelated income");
        Check(camp.Continue(s with {Time=3.6,Camp=gone with {Coins=211}}).Op==Op.Wait,
            "wrong amount approved a sale");
        Check(camp.Continue(s with {Time=4,Camp=gone with {Coins=208}}).Op==Op.Wait,"sale receipt");
        Check(camp.Continue(s with {Time=4.4,Camp=gone with {Coins=208}}).Op==Op.LeaveService,
            "confirmed sale blocked close");
        var uncertain=new Camp();
        Send(uncertain,s,new(Op.VisitVendor,"vendor",Id:31));
        uncertain.Continue(s with {Time=2.3});
        var next=s with {Time=3};
        Send(uncertain,next,uncertain.Continue(next));
        Check(uncertain.Continue(next with {Time=6.1,Camp=gone}).Op==Op.Stop,"uncertain sale must not repeat");
        uncertain.KeepVisits=true;
        // The field gate needs the same live profile as the actual adapter.
        var timeout=next with {Time=6.2,Camp=gone,Pos=new(3364.88f,1014.62f,3.40704f),
            Zone=331,Journal=[],Vitals=new(100,100,[],false,false,false,0,false)};
        Check(FieldSafety.Allowed(timeout,new(Op.LeaveService,"close",Id:31)),"field merchant gate");
        var release=uncertain.FinishVisit(timeout);
        Check(release.Op==Op.LeaveService && release.Id==31,"uncertain sale should end only its own visit");
        Send(uncertain,timeout,release);
        Check(!uncertain.Visiting,"merchant kept the entire route after timeout");
        var reopen=timeout with {Time=40,Camp=next.Camp};
        Send(uncertain,reopen,new(Op.VisitVendor,"vendor",Id:31));
        uncertain.FinishVisit(reopen with {Time=40.4});
        Check(uncertain.FinishVisit(reopen with {Time=41}).Op==Op.LeaveService,"unverified sale replayed");
    }

    private static void Repeated()
    {
        var s=At(new(31,3,default,true,true,false),Pane.Merchant);
        var sale=new Junk(17,2,1,1,2,4);
        s=s with {Camp=s.Camp! with {Junk=[sale]}};
        var ledger=new EffectLedger();
        var command=new ActionPlan(Op.Sell,"same stack",Id:31,Item:sale.Item,Sale:sale);
        ledger.Start(new(1,command,"Sell",1),s);
        ledger.Start(new(2,command,"Sell",1.2),s with {Seq=2,Time=1.2});
        var paid=s with {Time=1.5,Seq=3,Camp=s.Camp with {Junk=[],Coins=208}};
        var results=ledger.Observe(paid).Concat(ledger.Observe(paid with {Seq=4,Time=2})).ToArray();
        Check(results.Count(r=>r.Result=="confirmed")==1,"one payment credited twice");
        Check(results.Count(r=>r.Result=="unknown")==1,"overlapping request must be ambiguous");
    }

    private static void Recorded()
    {
        var file=Path.Combine(Paths.Root,"datasets","agent","field-20261220-062542.jsonl");
        if(!File.Exists(file)) return;
        (int issued,int changed,string evidence)[] cases=[
            (367,425,"product_increased"),(426,480,"product_increased"),
            (481,542,"product_increased"),(543,604,"product_increased"),
            (605,663,"product_increased"),(664,719,"product_increased"),(720,779,"product_increased"),
            (789,1077,"fed_after_portion"),(1456,1459,"sale_paid"),(1463,1465,"sale_paid"),
            (1468,1470,"sale_paid"),(1473,1475,"sale_paid"),(1480,1483,"stock_paid"),
            (1488,1490,"stock_paid"),(1493,1496,"bag_paid"),(1509,1514,"bag_equipped")
        ];
        var keys=cases.SelectMany(c=>new[]{c.issued,c.changed}).Append(790).Append(1464).ToHashSet();
        var rows=FieldReview.Lines(file).TakeWhile(l=>!l.Contains("\"frame\":{\"Seq\":1515,"))
            .Where(l=>keys.Any(i=>l.Contains("\"frame\":{\"Seq\":"+i+",")))
            .Select(FieldRow.Read).ToDictionary(row=>(int)row.Frame.Seq);
        foreach(var (sent,after,proof) in cases)
        {
            var data=rows[sent];
            var ledger=new EffectLedger();
            var r=new Receipt(data.Reply!.Seq,data.Reply.Action,data.Effect,data.Frame.Time);
            Check(r.Issued,"recorded dispatch "+sent);
            ledger.Start(r,data.Frame);
            Check(!ledger.Observe(data.Frame).Any(),"immediate acknowledgement "+sent);
            if(sent==789) Check(!ledger.Observe(rows[790].Frame).Any(),"spent portion without aura");
            if(sent==1463) Check(!ledger.Observe(rows[1464].Frame).Any(),"missing stack without coins");
            var result=ledger.Observe(rows[after].Frame).SingleOrDefault();
            Check(result==new Resolution(r.Seq,"confirmed",proof),"recorded "+sent+" "+result);
            Check(!ledger.Observe(rows[after].Frame).Any(),"receipt credited twice");
        }
        Console.WriteLine("Field replay: "+cases.Length+" service and cooking effects");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        Inn();
        Trainer(0);
        Trainer(356);
        Recorded();
        Vendor();
        Repeated();
        Console.WriteLine("Service receipts: dispatch, trainer, vendor, inn and closure confirmed");
    }
}
