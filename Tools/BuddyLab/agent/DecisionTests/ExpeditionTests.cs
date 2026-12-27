// Two independent controls: a specified one-quest round trip, and the
// unmodified automatic policy. All use the same offers, clocks, mesh, travel,
// inventory, loot credit, delayed rewards and initial position per seed.
internal static partial class ExpeditionTests
{
    private static void Require(bool condition,string why)
    {
        if(!condition) throw new InvalidDataException("M06 "+why);
    }

    private sealed record Fixture(TrialData Data,QuestEligibility Rules,Pathfinder Paths,Point Camp,
        Point West,Point East,int[] Quests,int[] Objects);
    private static Fixture Create(int variant,bool interruption=false)
    {
        int offset=100*variant;
        int[] qs=Enumerable.Range(61001+offset,interruption?4:3).ToArray();
        int[] objects=[66001+offset,66002+offset];
        Pathfinder paths=new();
        var raw=new Point(-2598.6f,-711.51f,-6.49f);
        var floor=paths.Map(raw,raw,1);
        var camp=floor.Ground(raw);
        Point At(float dx,float dy)=>floor.Ground(camp with {X=camp.X+dx,Y=camp.Y+dy});
        var west=variant%2==0?At(112,18):At(92,-55);
        var east=variant%2==0?At(175,-22):At(161,13);
        var a=new Contact(71501+offset,false,camp);
        var b=new Contact(71502+offset,false,At(8,3));
        var contacts=qs.Select((q,i)=>new Listing(1,q,6,i==3?qs[1]:0,i%2==0?a:b,i%2==0?a:b,215,215)).ToArray();
        // The two nodes have different entries. Each supplies two distinct
        // items if both applicable quests are active when the loot arrives.
        var nodes=new[]{new Spawn(-objects[0],west,0,0,0,false,false,10),
            new Spawn(-objects[1],east,0,0,0,false,false,10)};
        if(variant>=2) nodes=[..nodes,nodes[0] with {Pos=At(-65,8)}];
        QuestPart Part(int i,int n,int item)=>new(qs[i],item+offset,0,1,[],[objects[n]],[nodes[n].Pos]);
        QuestPart[] work=[Part(0,0,81101),Part(1,1,81102),Part(2,0,81103),Part(2,1,81104)];
        TrialSpec spec=new("expedition",1,215,10,230,270,qs,interruption?[qs[3]]:[],
            [new(5176,5177,12,1700,30),new(5185,5186,18,1800,40)],36,5,Start:camp,Attack:interruption);
        var data=new TrialData(spec,new([],[],[],[]),work,new(nodes),placements:contacts,
            rewards:qs.ToDictionary(q=>q,_=>120));
        var rules=new QuestEligibility(contacts.Select(c=>new QuestEligibility.Rule(c.Quest,6,4,Previous:c.Previous)),
            1u<<10,1u<<5);
        return new(data,rules,paths,camp,west,east,qs,objects);
    }

    // Explicit sequential control, with no foreknowledge of random drops,
    // reward delays, actual journal state, or object IDs.
    private sealed class Serial(TrialData data)
    {
        private readonly Travel travel=new(true);
        private int waiting;
        internal ActionPlan Step(Snapshot s)
        {
            int q=data.Spec.Quests.First(id=>!s.Completed!.Contains(id));
            if(waiting==q) return new(Op.Wait,"receipt",q);
            if(s.Ui.Pane==Pane.Loot) return new(Op.TakeLoot,"loot",q,s.Ui.LootId);
            bool hand=s.CanTurnIn(q);
            var task=data.Contacts.Single(c=>c.Quest==q);
            var contact=(hand?task.End:task.Start)!;
            var source=s.Sources!.FirstOrDefault(contact.Matches);
            if(s.Ui.Pane!=Pane.None)
            {
                if(s.Ui.Pane==Pane.Reward) waiting=q;
                var op=s.Ui.Pane switch {
                    Pane.Offer=>Op.Accept,Pane.Progress=>Op.Continue,Pane.Reward=>Op.Claim,
                    Pane.Gossip when hand && s.Ui.TurnIns!.Contains(q)=>Op.SelectTurnIn,
                    Pane.Gossip when !hand && s.Ui.Offers!.Contains(q)=>Op.SelectOffer,
                    _=>throw new InvalidDataException("serial unexpected dialog "+s.Ui.Pane)};
                return new(op,"dialog",q,source!.Id);
            }
            if(hand || s.Status(q)==Stage.Absent)
            {
                if(source?.Reach==true)
                {
                    travel.Complete();
                    return s.Moving?new(Op.Halt,"stop"):new(Op.Interact,"talk",q,source.Id);
                }
                return travel.Go(s,[new(hand?Job.HandIn:Job.PickUp,q,contact.Pos,source?.Id??0,"serial"+q+hand,3)]);
            }
            var work=s.Work!.First(w=>w.Quest==q);
            int entry=work.Objects[0];
            var site=s.Resources!.FirstOrDefault(r=>r.Entry==entry);
            if(site?.Reach==true)
            {
                travel.Complete();
                return s.Moving?new(Op.Halt,"stop"):new(Op.Gather,"collect",q,site.Id);
            }
            return travel.Go(s,[new(Job.Gather,q,site?.Pos??work.Sites[0],site?.Id??0,"serial-node"+entry,3,0,entry)]);
        }
    }

    private enum Policy { Serial, Existing, Planned }
    private sealed record Outcome(bool Done,double Yards,double Seconds,int Work,int Rewards,int Empty,
        int Low,uint Xp,int Kills,int Loot,int Bodies,int Errors);
    private static Outcome Play(Fixture f,int seed,Policy mode,bool trace=false,ushort copper=7)
    {
        var data=f.Data;
        var world=new TrialWorld(data,seed,f.Paths,true){Outdoors=true,CorpseCopper=copper};
        using var planner=mode==Policy.Planned?new ExpeditionPlanner(TripMethods.Trial(data)):null;
        var d=new Director(1,data.Contacts,data.Map,new(),CombatExperience.Empty(),null,trialRules:f.Rules)
            {FieldQuests=true,Expedition=planner};
        var serial=new Serial(data);
        var start=world.Observe(0);
        var receipts=new TrialXpProof(data,start);
        Require(SpinWait.SpinUntil(()=>{d.Warm(start);return d.Ground(start)!=null;},TimeSpan.FromSeconds(10)),"no warmed terrain");
        var timer=new DecisionTiming();
        bool away=false;
        int empty=0,previous=0,accepted=0,paid=0,loot=0,bodies=0,bad=0;
        HashSet<int> seen=[],claims=[];
        int beforeAttack=0,resumed=0,afterClaim=0,afterLoot=-1,atContact=0,coinReceipt=0;
        double firstThreat=-1,firstDefense=-1;
        long interruptedVersion=0;
        bool extensionPlanned=false;
        int[] mission=[];
        double time=0;
        string last="";
        uint xp=0;
        int applied=0;
        for(int tick=1;tick<=2400 && !world.Dead;tick++)
        {
            time=tick*.1;
            world.Advance(time,.1);
            var s=world.Observe(tick);
            receipts.Observe(s,world);
            xp=s.Xp??0;
            foreach(var j in s.Journal!) if(seen.Add(j.Id))
            {
                accepted++;
                if(j.Id==f.Quests[^1] && data.Spec.Attack)
                {
                    Require(s.Status(data.Contacts.Single(c=>c.Quest==j.Id).Previous)==Stage.Rewarded,
                        "picked up continuation before the receipt");
                    afterClaim++;
                }
            }
            if(world.Paid.Length>paid)
            {
                Require(world.Paid.All(q=>claims.Contains(q) && s.Status(q)==Stage.Rewarded && s.Completed!.Contains(q)),
                    "reward before confirmed hand-in");
                paid=world.Paid.Length;
                Console.WriteLine($"confirmed at={time:F1} paid={string.Join(',',world.Paid)} xp={xp} "+
                    $"rewardXp={receipts.QuestXp} killXp={receipts.KillXp} verified={receipts.Payments}");
            }
            if(s.Pos.Flat(f.Camp)>42 && !away) {away=true;previous=world.Progress;}
            if(away && s.Pos.Flat(f.Camp)<16) {if(previous==world.Progress) empty++;away=false;}
            if(world.Won) break;
            if(s.Combat && firstThreat<0) firstThreat=time;
            if(s.Combat && beforeAttack==0 && planner!=null)
            {
                beforeAttack=d.Agenda.Primary;
                atContact=planner.Applied;
                interruptedVersion=planner.Version;
                mission=planner.Mission;
                Require(beforeAttack!=0 && mission.Contains(beforeAttack),"expedition not committed before attack");
                Console.WriteLine($"interrupted t={time:F1} primary={beforeAttack} plan={interruptedVersion} x={s.Pos.X:F1}");
            }
            var action=mode==Policy.Serial?timer.Decide(serial.Step,s):timer.Decide(d,s);
            if(bodies==1 && s.Camp?.Coins==copper && d.episodes.Bodies.Any(b=>b.Terminal=="loot_received")) coinReceipt=1;
            if(planner?.Calculation is {} background && action.Op is Op.Wait or Op.Halt)
                Require(background.Wait(TimeSpan.FromSeconds(5)),"unbounded planning");
            if(planner!=null && planner.Applied>applied && planner.Last is {Best:{} best} result)
            {
                applied=planner.Applied;
                var first=best.Stops[0];
                Require(!claims.Contains(first.Leaf.Quest),"paid objective survived re-evaluation");
                if(data.Spec.Attack && first.Leaf.Quest==f.Quests[^1] && first.Leaf.Kind==TripKind.Reward)
                    extensionPlanned=planner.Mission.Contains(first.Leaf.Quest) &&
                        s.Status(data.Contacts.Single(c=>c.Quest==first.Leaf.Quest).Previous)==Stage.Rewarded;
                Console.WriteLine($"advice t={time:F1} phase={first.Leaf.Kind} q={first.Leaf.Quest} x={first.Site.At.X:F0} "+
                    $"n={result.Expanded} repeated={result.Repeats} measures={result.Measures} ms={result.Elapsed:F2} end={result.End} "+
                    $"xp={best.Xp} sec={best.Seconds:F2} utility={best.Utility:F2} alternative={result.Alternative?.Utility:F2}");
            }
            var effect=world.Apply(s,action);
            if(data.Spec.Attack && mode==Policy.Planned && time>=4.8 && time<7)
                Console.WriteLine($"contact t={time:F1} op={action.Op} moving={s.Moving} range={action.Point?.Flat(s.Pos):F1} water={action.WaterLevel} "+
                    $"hp={s.Hp} x={s.Pos.X:F1} effect={effect} why={action.Reason}");
            if(firstThreat>=0 && firstDefense<0 && effect is "melee" or "cast" or "heal" or "stomp")
                firstDefense=time;
            if(effect=="accept") Require(!claims.Contains(action.Quest),"retaken after claim");
            if(planner!=null && s.Combat) Require(planner.Active==null,"stale waypoint during defense");
            if(afterLoot>=0 && resumed==0 && planner!=null && world.Progress>afterLoot)
            {
                Require(planner.Version>interruptedVersion && planner.Applied>atContact && planner.Mission.Contains(beforeAttack) &&
                    d.Agenda.Primary==beforeAttack && planner.Interruptions>0 && mission.All(planner.Mission.Contains),
                    "priority, identity or mission lost while collecting");
                resumed++;
                Console.WriteLine($"resumed t={time:F1} primary={beforeAttack} version={planner.Version} work={world.Progress} x={s.Pos.X:F1}");
            }
            timer.Applied(s,action,effect);
            if(effect is "unsafe" or "invalid-step" or "reward-changed" or "unknown") bad++;
            if(effect=="claim") Require(claims.Add(action.Quest),"duplicate claim");
            if(effect=="loot")
            {
                loot++;
                if(s.Units.Any(u=>u.Id==action.Id && u.Dead && u.OwnLoot))
                {
                    bodies++;afterLoot=world.Progress;
                }
            }
            var current=$"{action.Op} q={action.Quest} {effect} {action.Reason}";
            if((trace || effect is "claim" or "accept" or "loot" or "gather" || action.Op is Op.Stop or Op.Done) &&
                current!=last) Console.WriteLine($"step {time:F1} yards={world.Distance:F1} primary={d.Agenda.Primary} work={world.Progress} {current}");
            last=current;
            if(action.Op is Op.Stop or Op.Done) break;
        }
        int errors=bad+world.BadCommands;
        bool won=world.Won && (mode!=Policy.Planned || applied>0) && accepted==f.Quests.Length && paid==accepted && claims.Count==paid &&
            world.Progress==f.Data.Goals.Sum(w=>w.Need) && world.Inventory!.Received==world.Progress &&
            errors==0 && !world.Dead && xp==120*paid+world.Kills*CampaignExperience.KillXp(10,10);
        if(data.Spec.Attack)
            won&=world.Attacked && world.Kills==1 && bodies==1 && afterClaim==1 && coinReceipt==(copper>0?1:0) &&
                (mode!=Policy.Planned || resumed==1 && extensionPlanned && firstDefense>=firstThreat &&
                    firstDefense-firstThreat<=1.01);
        Console.WriteLine($"route mode={mode} seed={seed} won={won} seconds={time:F1} yards={world.Distance:F1} work={world.Progress} "+
            $"accepted={accepted} paid={paid} empty={empty} minHp={world.MinHp} xp={xp} returns={world.Inventory?.Received} kills={world.Kills} "+
            $"loot={loot} bodies={bodies} receipt={coinReceipt} errors={errors} proposals={planner?.Plans} applied={applied} retained={planner?.Retained} "+
            $"discarded={planner?.Discarded} {timer.Report()} last={last}");
        return new(won,world.Distance,time,world.Progress,paid,empty,world.MinHp,xp,world.Kills,loot,bodies,errors);
    }

    internal static void Resume()
    {
        Pilot.UseLocalIndex();
        bool result=true;
        foreach(int variant in new[]{0,3})
        foreach(int seed in new[]{1301,1302})
        {
            Console.WriteLine($"interruption variant={variant} seed={seed}");
            var baseline=Play(Create(variant,true),seed,Policy.Existing);
            var resumed=Play(Create(variant,true),seed,Policy.Planned);
            result&=resumed.Done && resumed.Work==4 && resumed.Rewards==4 && resumed.Loot==3 &&
                (!baseline.Done || resumed.Low>=baseline.Low);
            Console.WriteLine($"paired oldFaster={baseline.Done && baseline.Seconds<resumed.Seconds} oldShorter={baseline.Done && baseline.Yards<resumed.Yards}");
        }
        Require(result,"failed to resume expedition");
    }

    internal static void Routes()
    {
        Pilot.UseLocalIndex();
        bool result=true;
        foreach(int variant in new[]{0,1,2,3})
        foreach(int seed in new[]{1301,1302})
        {
            Console.WriteLine($"routes variant={variant} seed={seed}");
            var serial=Play(Create(variant),seed,Policy.Serial);
            var previous=Play(Create(variant),seed,Policy.Existing);
            var plan=Play(Create(variant),seed,Policy.Planned);
            result&=serial.Done && previous.Done && plan.Done && plan.Yards+1<serial.Yards && plan.Xp==serial.Xp &&
                (variant<2 || plan.Yards+1<previous.Yards) &&
                plan.Work==serial.Work && plan.Rewards==serial.Rewards && plan.Low>=serial.Low && plan.Loot==2;
            Console.WriteLine($"paired oldFaster={previous.Done && previous.Seconds<plan.Seconds} oldShorter={previous.Done && previous.Yards<plan.Yards}");
        }
        Require(result,"shared expedition did not beat serial at equal receipts");
    }
}
