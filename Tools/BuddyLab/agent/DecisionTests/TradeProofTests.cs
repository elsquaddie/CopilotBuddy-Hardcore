using System.Text.Json;

internal static partial class ExpeditionTests
{
    internal static void TradeProof()
    {
        Pilot.UseLocalIndex();
        int tested=0,station=0,rechecked=0,variants=0;
        List<string> errors=[];
        void Check(bool valid,string claim)
        {
            tested++;
            if(!valid) errors.Add(claim);
        }
        using var field=new ExecutionLane("negative-lane-"+Guid.NewGuid().ToString("N"));
        void Probe(Snapshot s,ActionPlan a)
        {
            var c=s.Camp!;
            var p=c.Professions!;
            var k=c.Kitchen!;
            Snapshot Next(CampFrame town)=>s with {Seq=s.Seq+1,Time=s.Time+.1,Camp=town};
            if(a.Op==Op.Wait)
            {
                var without=s with {Camp=c with {Professions=p with {Primary=null}}};
                var planner=new TradePlanning(TradeGraph.Offline);
                var candidates=planner.Compare(without);
                var possible=planner.Options(without,a.Quest,_=>{}).ToArray();
                var automatic=new TripTrades(TradeGraph.Offline);
                var proposal=automatic.Offer(without,a.Quest);
                Check(candidates.Length==11 && candidates.All(x=>!x.Selected) && candidates.Any(x=>x.Gatherable>0) &&
                    possible.All(r=>!ProfessionFrame.IsPrimary(r.Skill)) && automatic.Alternatives.SequenceEqual(candidates) &&
                    !ProfessionFrame.IsPrimary(proposal?.Key??0),"unsolicited primary");
                Console.WriteLine($"M07 candidates with no preference={candidates.Length} offered="+
                    $"{possible.Count(r=>ProfessionFrame.IsPrimary(r.Skill))} teacherHints={candidates.Sum(x=>x.Teachers)}");
                return;
            }
            var wire=JsonSerializer.Deserialize<ActionPlan>(JsonSerializer.Serialize(a))!;
            Check(CommandMatch.Same(a,wire) && !CommandMatch.Same(a,a with {Trade=a.Trade! with {Ceiling=1+a.Trade.Ceiling}}),
                "identity "+a.Op);
            int sends=0;
            var no=field.Run(s,Next(c),new(s.Seq,a,0),0,false,_=>{sends++;return "accepted";});
            Check(sends==0 && !no.Issued && !FieldSafety.Allowed(s,a),"field capability "+a.Op);
            Check(TripTrades.Validate(s,a) && !TripTrades.Validate(s with {Combat=true},a) &&
                !TripTrades.Validate(s with {InventoryTracked=false},a),"recheck "+a.Op);
            rechecked++;
            if(a.Op==Op.Learn)
            {
                var changed=Next(c with {Coins=c.Coins-a.Training!.Price,Lessons=[]});
                Check(!ServiceEvidence.Confirmed(s,changed,a),"menu or money only");
                Check(!TripTrades.Validate(s with {Camp=c with {Menu=c.Menu! with {Version=c.Menu.Version+1}}},a),
                    "reopened lesson");
            }
            if(a.Op==Op.StockReagent)
            {
                Check(!ServiceEvidence.Confirmed(s,Next(c with {Coins=c.Coins-a.Pack!.Price}),a),"unseen goods");
                Check(!TripTrades.Validate(Next(c with {Reagents=[a.Pack with {Slot=a.Pack.Slot+1}]}),a),"reordered pack");
            }
            if(a.Op is not (Op.StockReagent or Op.Cook or Op.OpenKitchen)) return;
            var d=k.Dishes.Single();
            var old=d.Needs!;
            var swapped=old.Select(m=>m.Item==159?m with {Required=m.Required+1}:m).ToArray();
            var unlike=Next(c with {Kitchen=k with {Dishes=[d with {Needs=swapped}]}});
            var cold=Next(c with {Professions=p with {Stations=[]}});
            Check(!TripTrades.Validate(cold,a),"cold station "+a.Op);
            Check(!TripTrades.Validate(unlike,a),"changed formula "+a.Op);
            station++;
            if(a.Op!=Op.Cook) return;
            Dictionary<int,int> counts=new(s.ItemCounts!){[a.Item]=d.Owned+1};
            var extra=d with {Owned=d.Owned+1};
            var productOnly=Next(c with {Kitchen=k with {Dishes=[extra]},Stock=counts}) with {ItemCounts=counts};
            var legacy=a with {Trade=null};
            Check(!ServiceEvidence.Confirmed(s,productOnly,a) && !ServiceEvidence.Confirmed(s,productOnly,legacy) &&
                !GrowthProof.Effect(s,productOnly,legacy,[]),"output only without cost");
            var remaining=old.Select(m=>m with {Owned=m.Owned-m.Required}).ToArray();
            var exact=new Dictionary<int,int>(counts);
            foreach(var m in remaining) exact[m.Item]=m.Owned;
            var cooked=Next(c with {Kitchen=k with {Dishes=[extra with {Needs=remaining}]},Stock=exact}) with {ItemCounts=exact};
            Check(ServiceEvidence.Confirmed(s,cooked,a) && ServiceEvidence.Confirmed(s,cooked,legacy) &&
                GrowthProof.Effect(s,cooked,legacy,[]),"input and output");
            Check(!ServiceEvidence.Confirmed(s,cooked with {ItemCounts=null},a),"missing inventory");
            Check(!TripTrades.Validate(Next(c with {Professions=p with {Committed=new(){{5503,1}}}}),a),"lost reservation");
            variants++;
        }
        var result=StockTrip(0,1301,true,probe:Probe);
        Console.WriteLine($"M07 assertions={tested} commands={rechecked} stations={station} craft={variants} "+
            $"invalid={errors.Count} {string.Join(" / ",errors)}");
        Require(result.Reward==1 && variants==2 && rechecked==12 && station==4 && errors.Count==0,"proof failure");
    }
}
