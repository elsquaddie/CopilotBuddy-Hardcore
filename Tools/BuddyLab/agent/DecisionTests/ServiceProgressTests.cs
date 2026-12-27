using System.Text.Json;

internal static class ServiceProgressTests
{
    private sealed record Row(string session,string mode,Snapshot frame,Answer? answer,string? effect);
    private sealed record Outcome(long? seq,string command_id,string result,string evidence);
    private static readonly List<string> errors=[];
    private static void Check(bool condition,string why)
    {
        if(!condition) errors.Add(why);
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        Replay("113202",51771,55803,3884,1648,3373,431,283);
        Replay("122737",2,4810,4661,1528,489,58,46);
        Replay("124132",2,12154,12076,47,0,0,0);
        Routes();
        if(errors.Count>0) throw new InvalidDataException(string.Join(", ",errors));
        Console.WriteLine("M03-06 service checks OK");
    }

    private static IEnumerable<Row> Rows(string file,int start,int end)
    {
        const string marker="\"frame\":{\"Seq\":";
        var path=Path.Combine(Paths.Root,"datasets","agent","field-20261221-"+file+".jsonl");
        foreach(string line in FieldReview.Lines(path))
        {
            int offset=line.IndexOf(marker,StringComparison.Ordinal);
            if(offset<0) throw new InvalidDataException("Missing archive frame");
            var digits=line.AsSpan(offset+marker.Length);
            long seq=long.Parse(digits[..digits.IndexOf(',')],System.Globalization.CultureInfo.InvariantCulture);
            if(seq<start) continue;
            if(seq>end) yield break;
            yield return JsonSerializer.Deserialize<Row>(line)!;
        }
    }

    private static Dictionary<long,Outcome> Outcomes(string session,int start,int end)
    {
        var path=Path.Combine(Paths.Root,"datasets","agent","decisions-"+session+".jsonl");
        return FieldReview.Lines(path).Where(line=>line.Contains("\"event\":\"effect\"",StringComparison.Ordinal))
            .Select(line=>JsonSerializer.Deserialize<Outcome>(line)!)
            .Where(effect=>effect.seq>=start && effect.seq<=end)
            .ToDictionary(effect=>long.Parse(effect.command_id,System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void Replay(string file,int start,int end,int frames,int recovering,int walks,int stale,int progress)
    {
        var camp=new Camp {KeepVisits=true};
        Row? first=null,prev=null;
        Dictionary<long,Outcome>? outcomes=null;
        int count=0,links=0,seen=0,dropped=0,advanced=0,follows=0,expired=0;
        long? signal=null;
        (Snapshot before,Answer command)? purchase=null;
        var paid=new List<long>();
        var credits=new List<long>();
        foreach(var row in Rows(file,start,end))
        {
            first??=row;
            outcomes??=Outcomes(row.session,start,end);
            var s=row.frame;
            bool initial=prev==null && s.Seq==2 && row.mode=="observe" && row.answer==null;
            Check((initial || row.mode=="f31") && row.session==first.session && s.Seq>(prev?.frame.Seq??0),"session or sequence "+s.Seq);
            count++;
            if(s.LinkRecovering) links++;
            Goal? goal=null;
            if(row.answer is {Action:{Op:Op.Walk,Reason:"к торговцу за водой",Point:{} step}} move)
            {
                Check(move.Action.Quest==0 && CommandMatch.Matches(row.session,s,move,row.effect),"unmatched walk "+s.Seq);
                // The archive has the next stride only. Never pass it off as a merchant location.
                goal=new(Job.Water,move.Action.Quest,step,move.Action.Id,"water",3);
                seen++;
                if(row.effect=="stale") dropped++;
                if(row.effect=="following") follows++;
                if(outcomes.GetValueOrDefault(move.Seq) is {result:"confirmed",evidence:"progress_yd"}) advanced++;
                if(outcomes.GetValueOrDefault(move.Seq) is {result:"unknown",evidence:"expired"}) expired++;
            }
            var change=camp.ObserveService(s,goal,null);
            if(change is {Until:>0} && signal==null)
            {
                signal=s.Seq;
                Console.WriteLine($"{file} first signal={signal} after={s.Time-first.frame.Time:F3}s walk={change.Walked:F2} attempts={change.Attempts}");
            }
            if(s.LinkRecovering || FieldProgress.Dropped(s)) Check(change==null,"recovery triggered a decision "+s.Seq);
            if(file=="113202" && s.Seq==53798) Visit(s);
            if(file=="122737" && s.Seq==1091) Check(s.LinkRecovering && s.Last?.Effect=="stale","B pause missing");
            if(file=="122737" && s.Seq==1092) Check(row.answer?.Seq==1091 && row.answer.Action.Reason.Contains("петля"),"B historical choice missing");
            if(prev!=null && ProgressDelta.Between(prev.frame,s).Any(d=>d.Kind=="work" && d.Quest==745 && d.Units>0))
                credits.Add(s.Seq);
            if(row.answer is {Action.Op:Op.StockWater} buy)
            {
                Check(purchase==null && row.effect=="StockWater" && CommandMatch.Matches(row.session,s,buy,row.effect),"payment overlap");
                purchase=(s,buy);
            }
            if(purchase is {} p && ServiceEvidence.Confirmed(p.before,s,p.command.Action))
            {
                Check(outcomes.GetValueOrDefault(p.command.Seq) is {result:"confirmed",evidence:"stock_paid"} proof &&
                    proof.seq==s.Seq && s.Bag?.Water==5*(paid.Count+1),"payment not matched "+s.Seq);
                paid.Add(s.Seq);
                Console.WriteLine($"payment {p.command.Seq} issued={p.before.Seq} paid={s.Seq} water={s.Bag?.Water} coins={s.Camp?.Coins}");
                purchase=null;
            }
            prev=row;
        }
        Check((count,links,seen,dropped,advanced)==(frames,recovering,walks,stale,progress) &&
            follows+dropped+advanced+expired==seen,"archive coverage "+file);
        Check(file=="113202"?signal<53708:signal==null,"unexpected warning "+file);
        Check(purchase==null && (file=="124132" ? paid.SequenceEqual([551L,560,572,582]) &&
            credits.SequenceEqual([4318L,4997,6364]) && prev?.frame.Bag?.Water==18 :
            paid.Count==0 && credits.Count==0),"effects "+file);
        Console.WriteLine($"{file} frames={count} recovering={links} waterWalk={seen} following={follows} stale={dropped} progress={advanced} expired={expired} signal={signal??0} water={first?.frame.Bag?.Water}->{prev?.frame.Bag?.Water} XP={first?.frame.Xp}->{prev?.frame.Xp} work={string.Join(',',credits)}");
    }

    private static void Visit(Snapshot original)
    {
        var start=original with {Last=null,Motion=null,Moving=false,LinkRecovering=false};
        var travel=new Travel(false);
        var camp=new Camp {KeepVisits=true};
        if(!SpinWait.SpinUntil(()=>{camp.Resupply(start,travel,false,true);return camp.Committed;},TimeSpan.FromSeconds(4)))
            throw new InvalidDataException("Water visit was not reserved");
        var here=start;
        ServiceSignal? signal=null;
        ActionPlan? outcome=null;
        for(int i=1;i<=6;i++)
        {
            here=start with {Seq=start.Seq+i,Time=start.Time+i*3,Pos=start.Pos with {Y=start.Pos.Y-(i%2)*18},
                LinkRecovering=i==4};
            signal=camp.ObserveService(here,travel.Focus,travel.Remaining);
            outcome=camp.Resume(here,travel);
            if(i==2) camp.Provision(here,travel,false,true);
            if(i<6) Check(camp.Committed && signal==null,"gap charged or route released early "+i);
        }
        Check(signal is {Attempts:2,Walked:>=71 and <=73} && outcome?.Reason.Contains("петля")==true &&
            !camp.Committed && !camp.NeedsWater(here),"lost costs on second reservation");
        Check(camp.Provision(here,travel,false,true)==null && camp.Resupply(here,travel,false,true)==null &&
            !camp.Committed && camp.NeedsWater(here with {Time=here.Time+181}) &&
            camp.NeedsWater(here with {Bag=here.Bag! with {Water=0}}),"reopened deferred trip or missed retry");
        var pack=new WaterPack(1,159,25,5);
        var local=here with {Seq=here.Seq+1,Time=here.Time+1,Units=[],ItemCounts=new(){{159,here.Bag!.Water}},
            Camp=new([new(34,3,here.Pos,true,true,false,true)],[],100,[],true,Water:[pack])};
        var visit=camp.Provision(local,travel,false,true);
        Check(camp.NeedsWater(local) && visit?.Op==Op.VisitVendor,"deferred approach hid a present local vendor");
        Console.WriteLine($"reserved attempts={signal?.Attempts} movement={signal?.Walked:F1} after={here.Time-start.Time:F1}s decision={outcome?.Op} retry={signal?.Until-here.Time:F0}s local={camp.Committed}");
        if(visit?.Op==Op.VisitVendor) Payment(camp,local,visit,pack);
    }

    private static void Routes()
    {
        var camp=new Camp {KeepVisits=true};
        var start=new Snapshot(1,1,default,Stage.Absent,Stage.Absent,[],new(),Camp:new([],[],100,[]),
            Bag:new(false,"",0,false,null,0,Water:1),Moving:true);
        var goal=new Goal(Job.Water,0,new(400,0,0),0,"merchant",3){ServiceEntry=2};
        var walk=new ActionPlan(Op.Walk,"supplies",Point:goal.Target);
        Snapshot At(int i,float x,float y)=>start with {Seq=i,Time=i,Pos=new(x,y,0),Last=new(i-1,walk,"walk",i)};
        for(int i=1;i<=95;i++)
            Check(camp.ObserveService(At(i,i*3,0),goal,420-i*3)==null,"long road");
        camp=new Camp {KeepVisits=true};
        ServiceSignal? signal=null;
        for(int i=1;i<=12;i++)
        {
            var s=At(i,0,(i%2)*18);
            signal??=camp.ObserveService(s,i==5?null:goal with {Key="merchant"+i,Id=(ulong)i},null);
            Check(camp.ObserveService(s,goal,null)==null,"duplicate frame");
        }
        Check(signal!=null,"replans erased costs");
        Console.WriteLine($"replanned route signal={signal?.Walked??0:F1}");
        camp=new Camp {KeepVisits=true};
        signal=null;
        for(int i=1;i<=800 && signal==null;i++)
            signal=camp.ObserveService(At(i,0,Math.Abs(i%400-200)*.1f),goal,null);
        Check(signal is {Walked:>70 and <71},"lost short strides");
        foreach(string scenario in new[]{"detour","other job","other quest","combat","stale","gaps","jump","near","merchant"})
        {
            camp=new Camp {KeepVisits=true};
            for(int i=1;i<=32;i++)
            {
                var s=At(i,0,(i%2)*20);
                var target=goal;
                float? left=null;
                switch(scenario)
                {
                    case "detour": left=900-i*18; break;
                    case "other job": target=goal with {Job=Job.Vendor}; break;
                    case "other quest": target=goal with {Quest=12}; break;
                    case "combat": s=s with {Combat=i%2==0}; break;
                    case "stale": if(i%2==0) s=s with {Last=s.Last! with {Effect="stale"}}; break;
                    case "gaps": s=s with {Time=i*7}; break;
                    case "jump": s=s with {Pos=new(0,(i%2)*75,0)}; break;
                    case "near": target=goal with {Target=new(95,0,0)}; break;
                    case "merchant": s=s with {Camp=s.Camp! with {Shops=[new(44,3,new(80,0,0),true,true,false)]}}; break;
                }
                Check(camp.ObserveService(s,target,left)==null,"false refusal "+scenario);
            }
        }
    }

    private static void Payment(Camp camp,Snapshot s,ActionPlan visit,WaterPack pack)
    {
        camp.Dispatched(s,new(s.Seq,visit,"VisitVendor",s.Time));
        var shop=s with {Seq=s.Seq+1,Time=s.Time+1,Ui=new(Pane.Merchant)};
        camp.FinishVisit(shop);
        var quote=shop with {Seq=s.Seq+2,Time=s.Time+2};
        var offer=camp.FinishVisit(quote);
        Check(offer.Op==Op.StockWater && offer.Pack==pack,"missing water quote");
        if(offer.Op!=Op.StockWater || offer.Pack==null) return;
        camp.Dispatched(quote,new(quote.Seq,offer,"StockWater",quote.Time));
        int water=s.Bag!.Water+offer.Pack.Quantity;
        var partial=shop with {Seq=s.Seq+3,Time=s.Time+2.1,Bag=s.Bag with {Water=water},ItemCounts=new(){{offer.Item,water}}};
        Check(camp.ObserveService(partial,null,null)==null && camp.FinishVisit(partial).Op==Op.Wait,"count alone paid");
        var paid=partial with {Seq=s.Seq+4,Time=s.Time+2.2,Camp=s.Camp! with {Coins=s.Camp.Coins-offer.Pack.Price}};
        Check(camp.ObserveService(paid,null,null) is {Until:0} payment && payment.Reason.Contains("покупка") &&
            camp.ObserveService(paid,null,null)==null && camp.FinishVisit(paid).Reason.Contains("подтверждена"),
            "lost or duplicated payment");
        Console.WriteLine($"simulation {visit.Op}->{offer.Op} water={s.Bag.Water}->{water} coins={s.Camp.Coins}->{paid.Camp.Coins}");
    }
}
