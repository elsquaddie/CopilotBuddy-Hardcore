using System.Diagnostics;

internal static partial class ExpeditionTests
{
    internal static void Methods()
    {
        Pilot.UseLocalIndex();
        Values();
        BudgetAndObligations();
        SharedHunt();
        Mixed(0,1301);
        Mixed(1,1302);
        Mixed(0,1301,levelGate:true);
        Mixed(1,1302,levelGate:true);
        Console.WriteLine("receipt control zero copper, no contents");
        var empty=Play(Create(0,true),1302,Policy.Planned,copper:0);
        Require(empty.Done && empty.Work==4 && empty.Rewards==4,"missing loot receipt stalled the trip");
    }

    private static void SharedHunt()
    {
        var f=Create(0);
        var world=new TrialWorld(f.Data,1301,f.Paths,true);
        world.StartWith(f.Quests[..2]);
        var s=world.Observe(1);
        var site=new TripSite(123,f.Camp,true){Actor=42,KillXp=60,FightSeconds=5,RecoverSeconds=1};
        TripLeaf Part(int q,int item,int count,double? chance)=>new(TripKind.Gather,q,0,
            [site with {Probability=chance}],1,BagCost:item==0?0:1,Count:count){Item=item};
        TripRoute Offer(params TripLeaf[] actions)=>TripSearch.Run(new(s,actions,(a,b)=>new(0,0,0,0,true),
            new(16,1000))).Best??throw new InvalidDataException("shared forecast missing");
        int a=f.Quests[0],b=f.Quests[1];
        var both=Offer(Part(a,0,2,null),Part(b,0,2,null));
        var single=Offer(Part(a,0,1,null),Part(b,232,1,.5));
        var uncertain=Offer(Part(a,230,1,.5),Part(b,255,1,.25));
        foreach(var r in new[]{both,single,uncertain}) Show("counts",r);
        // The time budget includes repeated encounters. Only the one
        // observed actor gives a known XP quote. No speculative spawn does.
        Require(both is {Completed:3,Stops.Length:1,Xp:60,Service:10,Recovery:2} &&
            single is {Completed:3,Stops.Length:1,Xp:60,Service:10,Recovery:2} &&
            uncertain is {Completed:3,Stops.Length:2,Xp:60,Service:30,Recovery:6},
            "repeated kill XP or free random item");
    }

    private static void Show(string key,TripRoute route)
    {
        var stops=string.Join(" ",route.Stops.Select(x=>$"{x.Leaf.Kind}/{x.Leaf.Quest}@{x.Site.At.X:F1}"));
        Console.WriteLine($"offer {key} path={route.Journey:F3} search={route.Search:F3} actions={route.Service:F3} "+
            $"recovery={route.Recovery:F3} seconds={route.Seconds:F3} copper={route.Copper} xp={route.Xp:F2} "+
            $"extra={route.Benefit:F2} successor={route.Unlock:F2} utility={route.Utility:F3} stops={stops}");
    }

    private static void Values()
    {
        var f=Create(2,true);
        var ids=f.Quests[..3];
        var world=new TrialWorld(f.Data,1301,f.Paths,true){Outdoors=true};
        world.StartWith(ids);
        var s=world.Observe(0);
        var m=TripMethods.Trial(f.Data);
        var leaves=m.Decompose(new(s,ids,0,[],[],0,null,true,0));
        TripPath? Measure(Point a,Point b)=>a==b?new(0,0,0,0,true):TripTerrain.Measure(f.Paths,s,a,b);
        var result=TripSearch.Run(new(s,leaves,Measure,new(900,3000,72,10)){Rules=f.Rules});
        var best=result.Best??throw new InvalidDataException("no competing routes");
        var other=result.Alternative??throw new InvalidDataException("only one arrival");
        Show("preferred",best);
        Show("alternative",other);
        foreach(var r in new[]{best,other})
            Require(r.Rewards==3 && r.Xp==360 && r.Unlock==15 && r.Stops.Count(x=>x.Leaf.Work)==2 &&
                r.Stops.Where(x=>x.Leaf.Kind==TripKind.Reward).Select(x=>x.Leaf.Quest).Distinct().Count()==3 &&
                Math.Abs(r.Utility-375+2*r.Seconds)<.001,"duplicate credit or missing return");
        Require(best.Utility>other.Utility && best.Journey<other.Journey && result.End=="complete" &&
            result.Repeats>0 && world.Paid.Length==0 && world.Progress==0,"ambiguous or committed alternatives");

        // Is a stop worthwhile compared to continuing from the original position?
        // Evaluate the tail from the new position, not from the original one.
        var frame=s with {Camp=s.Camp! with {Coins=150}};
        TripLeaf work=new(TripKind.Gather,ids[0],0,[new(-1,f.East,true)],1);
        var direct=TripSearch.Run(new(frame,[work],Measure,new(80,2000))).Best!;
        Show("continue",direct);
        foreach(bool onWay in new[]{true,false})
        {
            var via=onWay?f.West:f.Data.Spawns.First(x=>x.Pos.X<f.Camp.X).Pos;
            TripLeaf stop=new(TripKind.Profession,987,0,[new(1,via,true)],1,Copper:20,Benefit:20,Optional:true);
            var joint=TripSearch.Run(new(frame,[work,stop],Measure,new(80,2000),Reserve:130));
            var offer=new[]{joint.Best!,joint.Alternative!}.Single(r=>r.Stops[0].Leaf==stop);
            Show(onWay?"via":"detour",offer);
            double seconds=offer.Seconds-direct.Seconds;
            double gain=offer.Utility-direct.Utility;
            Console.WriteLine($"marginal via={onWay} delta={seconds:F3} benefit={gain:F3}");
            Require(offer.Stops.Length==2 && offer.Stops[1].Leaf==work &&
                Math.Abs(gain-(20-2*seconds-2))<.001 && (gain>0)==onWay &&
                (joint.Best!.Stops[0].Leaf==stop)==onWay,"detour price");
        }
    }

    private static void BudgetAndObligations()
    {
        var f=Create(0);
        var world=new TrialWorld(f.Data,1302,f.Paths,true);
        var s=world.Observe(1);
        var m=TripMethods.Trial(f.Data);
        int q=f.Quests[0];
        var input=new TripInputs(s,[q],0,[],[],0,null,true,0);
        var moves=m.Decompose(input);
        Require(moves.Length==3,"missing complete optional method");
        var closed=m.Decompose(input with {Closed=moves[1].Sites});
        Require(closed.Length==0,"accepted obligation without sources");
        var full=s with {Journal=Enumerable.Range(1,25).Select(id=>new JournalEntry(id,Stage.Active)).ToArray()};
        Require(m.Decompose(input with {Frame=full}).Length==0,"overfull journal");
        static TripPath? Ground(Point a,Point b)=>new(a.Distance(b),0,0,0,true);
        var request=new TripRequest(s,moves,Ground,new(32,1000,8,4));
        var valid=TripSearch.Run(request);
        Require(valid.Best is {Rewards:1,Xp:120},"positive receipt projection");
        var noRoute=TripSearch.Run(request with {Metric=(a,b)=>a==b?Ground(a,b):new(0,0,0,0,false,"closed")});
        var low=TripSearch.Run(request with {Frame=s with {Slots=1}});
        var steps=TripSearch.Run(request with {Limits=new(1,1000)});
        var paths=TripSearch.Run(request with {Limits=new(16,1000,1)});
        var slow=TripSearch.Run(request with {Limits=new(16,5),Metric=(a,b)=>{
            var start=Stopwatch.GetTimestamp();
            SpinWait.SpinUntil(()=>Stopwatch.GetElapsedTime(start).TotalMilliseconds>9);
            return Ground(a,b);
        }});
        Console.WriteLine($"budget empty={noRoute.Best==null} full={full.Journal!.Length} low={string.Join(',',low.Refusals)} "+
            $"steps={steps.Expanded}:{steps.End} paths={paths.Measures}:{paths.End} slow={slow.Measures}:{slow.End} elapsed={slow.Elapsed:F2}");
        Require(noRoute.Best==null && low.Best==null && low.Refusals.Contains("bags") &&
            steps is {End:"expansions",Expanded:1,Best:null} && paths is {End:"measurements",Measures:1,Best:null} &&
            slow is {End:"time",Measures:1,Best:null},"budget published a partial pickup");
        var service=new TripService(500,TripKind.Profession,new(900,f.Camp,true),71,1,18,1,s.Level,1,"quote");
        var goals=input with {Quests=[],Services=[service],Frame=s with {Camp=s.Camp! with {Coins=100}}};
        var quote=m.Decompose(goals);
        var priced=new TripRequest(goals.Frame,quote,Ground,new(16,1000),Reserve:29);
        Require(quote.Length==1 && TripSearch.Run(priced).Best is {Copper:71} &&
            TripSearch.Run(priced with {Reserve=30}).Best==null && m.Decompose(goals with
                {Frame=goals.Frame with {Time=service.ValidUntil}}).Length==0,"expired or overspent service");
        Console.WriteLine("service balance=100 allowed=71+29 denied=71+30 expired=0");
    }
}
