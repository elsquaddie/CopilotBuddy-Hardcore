internal static class FieldPlayerTests
{
    private static void Check(bool condition,string reason)
    {
        if(!condition) throw new InvalidDataException("F3.1 player: "+reason);
    }

    // Recorded position in Zoram'gar. Coordinates do not enter the policy.
    private static readonly Point Camp=new(3364.88f,1014.62f,3.40704f);
    private static Snapshot Sample(int seq)=>new(seq,seq*.1,Camp,Stage.Absent,Stage.Absent,[],new(),Level:25,Zone:331,
        Vitals:new(100,100,[new(5176,5176,10,1500,30)],false,false,false,0,false,MaxHealth:100),
        Sources:[],Journal:[],Completed:[],Work:[],Form:0,
        View:new(seq+1,30,10,0,0,0,0,0,0,false));

    private static void RecordedCameraLoss()
    {
        string path=Path.Combine(Paths.Root,"datasets","agent","field-20261219-121457.jsonl");
        if(!File.Exists(path)) return;
        var lost=FieldReview.Lines(path).Where(l=>l.Contains("\"Frames\":26093,"))
            .Select(FieldRow.Read).Where(r=>r.Mode=="f31" && r.Reply?.View?.Frames==26093).ToArray();
        var view=lost.First().Reply!.View!;
        var gate=new FieldCamera();
        Check(FieldSafety.Fresh(view) && gate.Observe(view,0)==null && gate.Started,"capture before recorded freeze");
        double time=0;
        foreach(var r in lost)
        {
            var image=r.Reply!.View!;
            time=image.AgeMs/1000;
            Check(gate.Observe(image,time)==null,"recorded camera freeze never ends active session");
            if(!FieldSafety.Fresh(image)) Check(!gate.Ready,"ordinary dispatch suspended while camera frozen");
        }
        Check(time>=8,"long recorded freeze");
        var recovered=view with {Frames=view.Frames+1,AgeMs=10};
        Check(gate.Observe(recovered,time+.5)==null && !gate.Ready &&
            gate.Observe(recovered with {Frames=recovered.Frames+1},time+.6)==null && gate.Ready,
            "two synthetic fresh frames after recorded freeze");
    }

    private static void RecordedBackground()
    {
        string path=Path.Combine(Paths.Root,"datasets","agent","field-20261220-201726.jsonl");
        if(!File.Exists(path)) return;
        var clip=FieldReview.Lines(path).Take(24).Select(FieldRow.Read)
            .Select(r=>r.Frame).Where(s=>s.Seq>=41).ToArray();
        var d=new Director(false,rite:true,autonomous:true,experience:CombatExperience.Empty()){FieldQuests=true};
        Check(SpinWait.SpinUntil(()=>{d.Warm(clip[0]);return d.Ground(clip[0])!=null;},TimeSpan.FromSeconds(8)),
            "background terrain");
        var player=new FieldPlayer(planner:d.Step);
        var bridge=new FieldSafety();
        foreach(var frame in clip)
        {
            var s=frame with {View=null,Window=FieldWindow.MinimizedReady};
            var a=player.Step(s);
            var answer=new Answer(s.Seq,a,0,Capture:new(0,"minimized",null));
            Check(bridge.Reject(s,answer,s.Time,20)==null && !bridge.Drop,"background permit rejected");
            if(a.Op is Op.Wait or Op.Halt) continue;
            var next=s with {Seq=s.Seq+1,Time=s.Time+.05};
            Check(ExecutionLane.Current(s,next,answer) &&
                !ExecutionLane.Current(s,next with {Window=FieldWindow.Normal},answer) &&
                !ExecutionLane.Current(s,next with {HealthPoints=null},answer),
                "background command survived a display transition");
            Console.WriteLine($"Recorded level {s.Level} background frame {s.Seq} {a.Op} {a.Quest} {a.Reason}");
            return;
        }
        throw new InvalidDataException("No activity on the background recording");
    }

    private static void Frames()
    {
        var calls=0;
        var background=new FieldPlayer(planner:s=>{
            calls++;
            if(s.Window!=FieldWindow.Normal) Check(s.View==null && !s.RepeatingScene,"minimized mode reused pixels");
            return new(Op.Wait,"background plan");
        });
        var pending=Sample(1) with {Window=FieldWindow.MinimizedPending,HealthPoints=100};
        var ready=Sample(2) with {Window=FieldWindow.MinimizedReady,HealthPoints=100,View=null};
        Check(background.Step(pending).Op==Op.Wait && calls==0,"pending window ignored clock verification");
        Check(background.Step(ready).Reason=="background plan" && calls==1,"minimized route needs fresh telemetry");
        Check(background.Step(ready with {Seq=3,Time=.3,HealthPoints=null}).Op==Op.Wait && calls==1,
            "missing health accepted as live background");
        Check(background.Step(ready with {Seq=4,Time=.4,Window=FieldWindow.Normal}).Op==Op.Wait && calls==1,
            "camera outage outside minimized window enabled routing");
        Check(background.Step(Sample(5)).Reason=="background plan" && calls==2,"restore live viewport");
        var cold=new FieldPlayer();
        Check(cold.Step(Sample(1) with {View=null}).Op==Op.Wait,"camera startup");
        Check(cold.Step(Sample(2) with {View=null,Moving=true}).Op==Op.Halt,"moving before first image");
        Check(cold.Step(Sample(3) with {View=null,Time=30}).Op==Op.Wait,"recoverable cold capture");
        Check(cold.Step(Sample(301)).Op==Op.Wait,"first new frame only verifies");
        Check(cold.Step(Sample(302) with {Combat=true,Units=[new Actor(15,100,Camp,24,Attacker:true,Hostile:true)]})
            is {Op:Op.Focus,Id:15},"replan after a second new cold frame");
        var live=new FieldPlayer();
        var target=new Actor(15,100,Camp,24,Attacker:true,Hostile:true,Melee:true);
        var first=Sample(1) with {Combat=true,Units=[target]};
        Check(live.Step(first) is {Op:Op.Focus,Id:15},"defensive target");
        Check(live.Step(first with {Seq=2,Time=.2,Moving=true,View=null}).Op==Op.Halt,"stop moving on loss");
        Check(live.Step(first with {Seq=3,Time=.3}) is {Op:Op.Focus,TelemetryDefense:true,Id:15},"old image permits only verified defense");
        var other=target with {Id=92};
        Check(live.Step(Sample(4) with {Combat=true,Units=[other]}) is {Op:Op.Focus,Id:92},
            "re-plan from a new target rather than replay the old action");
        var gap=new FieldPlayer();
        Check(gap.Step(first).Op==Op.Focus,"ready before delay");
        var slow=Sample(2).View! with {AgeMs=250};
        Check(gap.Step(Sample(2) with {View=slow}).Op==Op.Wait,"age boundary waits");
        Check(gap.Step(Sample(3) with {View=slow,Time=2.6}).Op==Op.Wait,"short gap");
        Check(gap.Step(first with {Seq=4,View=Sample(4).View,Time=4}).Op==Op.Focus,"recover after longer client stall");
        Check(gap.Step(Sample(5) with {View=null,Time=5}).Op==Op.Wait,"second outage");
        Check(gap.Step(Sample(6) with {Time=13}).Op==Op.Wait,"first image after long outage only arms verification");
        Check(gap.Step(Sample(7) with {View=Sample(6).View,Time=13.1}).Op==Op.Wait,"same image cannot finish recovery");
        Check(gap.Step(Sample(8) with {Combat=true,Units=[other],Time=13.2}) is {Op:Op.Focus,Id:92},
            "new target after two advancing frames");
        Check(gap.Step(Sample(9) with {Time=14,View=null}).Op==Op.Wait &&
            gap.Step(Sample(10) with {Time=90,View=null}).Op==Op.Wait &&
            gap.Step(Sample(11) with {Time=91,Blocked=true}).Op==Op.Stop &&
            gap.Step(Sample(12) with {Time=92}).Op==Op.Stop,"loss cannot undo terminal conditions");
        RecordedCameraLoss();
        var replay=new FieldPlayer();
        var before=first with {View=first.View! with {Frames=1106,AgeMs=205}};
        replay.Step(before);
        Check(replay.Step(before with {Seq=2,Time=.3,View=before.View! with {AgeMs=405}}) is {Op:Op.Focus,TelemetryDefense:true} &&
            replay.Step(before with {Seq=3,Time=.48,View=before.View! with {Frames=1107,AgeMs=34}}).Op==Op.Focus,
            "late image followed by fresh capture");
        Check(replay.Step(before with {Seq=4,Time=.5}).Op==Op.Stop,"counter rollback");
        var repeated=new FieldPlayer();
        Check(repeated.Step(first).Op==Op.Focus && repeated.Step(first).Op==Op.Stop,"duplicate snapshot");
        foreach(var invalid in new[]{first with {Map=-1},first with {Level=0},first with {Pos=new(float.NaN,0,0)},
            first with {Blocked=true},first with {Vitals=null},first with {Dead=true},first with {Journal=null}})
            Check(new FieldPlayer().Step(invalid).Op==Op.Stop,"invalid state");
    }

    private static ActionPlan NextDecision(Snapshot start)
    {
        var player=new FieldPlayer();
        ActionPlan? action=null;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        int seq=0;
        // The live navigator plans off the game loop. Give it real time to
        // return its route, without sending keys or advancing a live client.
        var available=SpinWait.SpinUntil(()=>
        {
            var next=Sample(++seq);
            action=player.Step(start with {Seq=seq,Time=clock.Elapsed.TotalSeconds,View=next.View});
            return action.Op!=Op.Wait;
        },TimeSpan.FromSeconds(10));
        Check(available,"decision timeout "+action);
        return action!;
    }

    private static void Approach(Listing npc)
    {
        var local=Sample(1);
        var src=new Source(117,npc.Start!.Entry,npc.Start.Pos,Available:true);
        var action=NextDecision(local with {Sources=[src]});
        Check(action is {Op:Op.Walk,Point:not null} && action.Point.Value.Distance(local.Pos)>0,
            "travel to a live quest source "+action);
    }

    private static void Journal(Snapshot spawn)
    {
        // Current quest log after local providers have been checked. The
        // comparison case adds a nearer object quest on the same map.
        int[] active=[843,1131,6462,6621,6921];
        var objectives=System.Text.Json.JsonSerializer.Deserialize<QuestPart[]>(
            File.ReadAllBytes(AreaIndex.Objectives))!;
        var sources=QuestCatalog.For(spawn.Map).Select(q=>q.Start).OfType<Contact>()
            .Where(c=>c.Pos.Distance(spawn.Pos)<90).DistinctBy(c=>c.Entry)
            .Select(c=>new Source((ulong)c.Entry,c.Entry,c.Pos,Unavailable:true)).ToArray();
        foreach(var selected in new[]{6462,6563})
        {
            var current=active.Append(selected).Distinct().ToArray();
            var logged=current.Select(q=>new JournalEntry(q,Stage.Active)).Append(new(6382,Stage.Ready)).ToArray();
            var state=spawn with {Sources=sources,Journal=logged,Completed=[216,6442,6641],
                Work=objectives.Where(q=>current.Contains(q.Quest)).ToArray()};
            var action=NextDecision(state);
            Check(action.Op==Op.Walk && action.Quest==6462,"quest site "+selected+" "+action);
            Console.WriteLine($"F3.1 travel to quest {action.Quest} from {spawn.Zone}, {current.Length} active, first step {action.Point}");
        }
    }

    private static void ObjectChannel()
    {
        var site=new Source(42,3076,new(-3108,-1200,85.241f),Object:true,Reach:true,Available:true);
        Snapshot At(int seq,double time)=>Sample(seq) with
        {
            Time=time,Pos=new(-3104.846f,-1201.2856f,85.11f),Level=4,Zone=215,
            Completed=[752,747,753,3094,755,750,780],Sources=[site]
        };
        var player=new FieldPlayer();
        var open=player.Step(At(1,0));
        Check(open is {Op:Op.Interact,Id:42},"interact with live quest object");
        player.Step(At(2,.05) with {Last=new(1,open,"provider",.04)});
        player.Step(At(3,.16) with {Casting=true});
        player.Step(At(4,1.12) with {Casting=true});
        player.Step(At(5,1.31));
        Snapshot Accepted(int seq,double t)=>At(seq,t) with {Ui=new(Pane.Offer,24857),
            Sources=[site with {Available=false}],Journal=[new(24857,Stage.Ready)]};
        var panel=player.Step(Accepted(6,1.38));
        Check(panel.Op is Op.Close or Op.Wait,"already accepted automatically");
        var close=panel.Op==Op.Close?panel:player.Step(Accepted(7,2.8));
        Check(close is {Op:Op.Close,Quest:24857},"own offer arrives after object channel: "+close.Reason);
        Check(new FieldPlayer().Step(Accepted(1,1)).Op==Op.Wait,"unowned dialog remains untouched");
        var ambush=Accepted(8,3) with {Combat=true,Ui=new(Pane.Offer,999),
            Units=[new Actor(73,555,site.Pos,4,Hostile:true,Attacker:true,Melee:true)]};
        Check(player.Step(ambush) is {Op:Op.Focus,Id:73},"defense preempts dialog retry");
    }

    private static void LocalFailures()
    {
        var foot=new TravelState(true,true,false,false,false,18990,60,1500,783,72);
        Snapshot Mounted(int i)=>Sample(i) with {Time=i,Travel=foot with {Mounted=true},
            Vitals=Sample(i).Vitals! with {Skills=[new(5185,5185,20,1500,40)]}};
        var rider=new FieldPlayer(planner:_=>new(Op.Heal,"heal",Spell:5185));
        Check(rider.Step(Mounted(1)).Op==Op.Dismount && rider.Step(Mounted(2)).Op==Op.Dismount,
            "start dismount");
        Check(rider.Step(Mounted(3)).Op==Op.Wait && rider.Step(Mounted(4)).Op==Op.Wait,
            "lost dismount confirmation should pause only travel");
        Check(rider.Step(Mounted(5) with {Travel=foot}).Op==Op.Heal,"resume on observed dismount");
        var merchant=new Director(false,rite:true,autonomous:true){FieldQuests=true};
        var refused=new ActionPlan(Op.VisitVendor,"out of reach",Id:35);
        merchant.Step(Sample(1));
        var refusedOnce=Sample(2) with {Last=new(1,refused,"missing",.12)};
        merchant.Step(refusedOnce);
        var again=Sample(3) with {Time=9,Last=new(2,refused,"missing",8.9)};
        Check(merchant.Step(again).Op!=Op.Stop,"repeated executor rejection");
        var discovery=new Discovery([]){OfferAllowed=(_,_)=>true};
        var take=new ActionPlan(Op.Accept,"accept",42);
        discovery.Dispatched(Sample(1),new(1,take,"accept",.1));
        Check(discovery.Confirmation(Sample(2))?.Op==Op.Wait,"missing receipt delay");
        var settled=Sample(3) with {Time=3};
        Check(discovery.Confirmation(settled)?.Op!=Op.Stop && discovery.Confirmation(settled)==null && discovery.Unconfirmed(42),
            "late acceptance must not lock other tasks");
        Check(discovery.Confirmation(settled with {Journal=[new(42,Stage.Active)]})==null && !discovery.Unconfirmed(42),
            "late journal update");
        var reward=settled with {Journal=[new(42,Stage.Ready)]};
        discovery.Dispatched(reward,new(3,new(Op.Claim,"reward",42),"claim",3));
        Check(discovery.Confirmation(reward with {Time=5})?.Op==Op.Wait && discovery.Unconfirmed(42) &&
            discovery.Confirmation(reward with {Time=6})==null,"no second claim before reward confirmation");
        Check(discovery.Confirmation(reward with {Time=8,Completed=[42],Journal=[]})==null &&
            !discovery.Unconfirmed(42),"late reward not reconciled");
    }

    private static void DialogDefense()
    {
        var attacker=new Actor(91,3229,Camp,25,Hostile:true,Attacker:true,Melee:true);
        var other=attacker with {Id=92,Attacker=false};
        foreach(var pane in new[]{Pane.Offer,Pane.Progress,Pane.Gossip,Pane.Reward})
        {
            var s=Sample(1) with {Ui=new(pane,24857),Journal=[new(24857,Stage.Ready)],
                Combat=true,Units=[attacker,other]};
            var player=new FieldPlayer();
            Check(player.Step(s) is {Op:Op.Focus,Id:91},"focus attacker during "+pane);
            var next=s with {Seq=2,Time=.2,View=Sample(2).View,Target=91};
            var a=player.Step(next);
            Check(a is {Op:Op.Cast,Id:91} && FieldBook.Check(next,a)=="candidate",
                "defend during "+pane+" "+a.Op+" "+FieldBook.Check(next,a));
            Check(FieldBook.Check(next,a with {Id=92})=="state" && !FieldSafety.Allowed(next,a with {Id=92}),
                "dialog is no permission to pull");
            Check(FieldBook.Check(next with {Blocked=true},a)=="state","keyboard focus blocks dispatch");
            Check(FieldBook.Check(next with {Ui=new(Pane.Other)},a)=="state","unknown dialog stays protected");
        }
        string path=Path.Combine(Paths.Root,"datasets","agent","field-20261219-114105.jsonl");
        if(!File.Exists(path)) return;
        var row=FieldReview.Lines(path).Where(line=>line.Contains("\"effect\":\"held\"") &&
            line.Contains("\"Pane\":\"Offer\"") && line.Contains("\"Op\":\"Cast\""))
            .Select(FieldRow.Read).First(r=>r.Mode=="f31" && r.Reply?.Action.Op==Op.Cast &&
                r.Frame is {Combat:true,Blocked:false,Casting:false,Vitals.Gcd:false} &&
                r.Frame.Units.Any(u=>u.Attacker && !u.Dead && u.Id==r.Reply.Action.Id));
        var cast=row.Reply!.Action;
        Check(FieldSafety.Allowed(row.Frame,cast) && FieldBook.Check(row.Frame,cast)=="candidate",
            "recorded attacker at "+row.Frame.Seq+" "+FieldBook.Check(row.Frame,cast));
        Console.WriteLine("Dialog defense frame "+row.Frame.Seq+" spell "+cast.Spell);
    }

    private static void Offers(Listing npc)
    {
        var here=npc.Start!.Pos;
        var provider=new Source(117,npc.Start.Entry,here,Reach:true,Available:true);
        Snapshot At(int seq)=>Sample(seq) with {Pos=here,Sources=[provider]};
        var player=new FieldPlayer();
        var talk=player.Step(At(1));
        Check(talk is {Op:Op.Interact,Id:117},"live provider "+talk);
        var offer=player.Step(At(2) with {Ui=new(Pane.Offer,npc.Quest),Last=new(1,talk,"provider",.11)});
        Check(offer.Op==Op.Accept && offer.Quest==npc.Quest,"visible offer "+offer);
        var pending=player.Step(At(3) with {Last=new(2,offer,"accept",.21)});
        Check(pending.Op is Op.Wait or Op.Halt,"wait for journal "+pending);
        var observed=player.Step(At(4) with {Journal=[new(npc.Quest,Stage.Active)]});
        Check(observed.Op!=Op.Accept,"no duplicate acceptance");
        var instant=new FieldPlayer();
        instant.Step(At(1));
        var select=instant.Step(At(2) with {Ui=new(Pane.Gossip,Offers:[npc.Quest])});
        var panel=At(3) with {Last=new(2,select,"offer",.21),Ui=new(Pane.Reward,npc.Quest,DirectReward:true)};
        var claim=instant.Step(panel);
        Check(select.Op==Op.SelectOffer && claim.Op==Op.Claim && claim.Quest==npc.Quest,
            "verified offer can lead directly to reward "+claim);
        Check(!FieldSafety.Allowed(panel with {Ui=new(Pane.Reward,npc.Quest)},claim),"unrelated reward");
        Check(instant.Step(At(4) with {Last=new(3,claim,"claim",.31)}).Op==Op.Wait,"wait for reward history");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        Frames();
        RecordedBackground();
        ObjectChannel();
        LocalFailures();
        DialogDefense();
        foreach(var site in LocalServiceCatalog.Sites.Where(p=>p.Lessons.Length>0 && p.Map==1).Take(2))
        {
            var npc=new LocalNpc(850,site.Entry,site.Pos,true,0,site.Lessons);
            var town=new LocalFrame(site.City,30000,10000,[],[],[npc]);
            var player=new FieldPlayer();
            var frame=Sample(1) with {Pos=site.Pos,Zone=site.Zone,Map=site.Map,Local=town,Camp=new([],[],town.Coins,[])};
            var visit=player.Step(frame);
            Check(visit.Op==Op.VisitMaster && visit.Id==npc.Id,"weapon master visit");
            var menu=frame with {Seq=2,Time=.2,View=Sample(2).View,Ui=new(Pane.Trainer),
                Local=SimulatedTrainer.Menu(town with {Menu=npc.Id},1),
                Last=new(1,visit,"VisitMaster",.12)};
            var study=player.Step(menu);
            Check(study is {Op:Op.StudySkill,Course:not null} &&
                !FieldSafety.Allowed(menu with {Local=menu.Local! with {Coins=100}},study) &&
                !FieldSafety.Allowed(menu with {Local=menu.Local! with {Menu=900}},study),"weapon menu recheck");
        }
        var learning=new FieldLearning(null,testing:true);
        Check(learning.Describe([]) is {PaceSamples:>0,Tactics:>0},"verified calibration");
        var advisor=new FieldPlayer(learning);
        var combat=Sample(1) with {Combat=true,Units=[new Actor(16,100,Camp,24,Attacker:true,Hostile:true,Melee:true)]};
        Check(advisor.Step(combat).Op==Op.Wait && advisor.Plans==0,"discard pre-initialization observation");
        var ready=combat with {Seq=2,Time=3.2,View=Sample(2).View,Units=[combat.Units[0] with {Id=19}]};
        Check(advisor.Step(ready) is {Op:Op.Focus,Id:19} && advisor.Advice?.Changes==0,"fresh target after initialization");
        var delayed=new FieldPlayer(learning);
        Check(delayed.Step(Sample(1) with {View=null}).Op==Op.Wait &&
            delayed.Step(Sample(2) with {Time=2.18,View=null}).Op==Op.Wait &&
            delayed.Step(ready with {Seq=3,View=Sample(3).View}) is {Op:Op.Focus,Id:19},"worker startup must not consume recovery deadline");
        var spawn=Sample(1);
        Check(Pilot.Supported(spawn.Map,spawn.Zone) && Pilot.Inside(spawn.Map,spawn.Pos),"local catalogue");
        var contacts=QuestCatalog.For(spawn.Map).Where(q=>q.Possible(spawn) && QuestEligibility.Load().Find(q.Quest)?.Level<=spawn.Level && q.Start is {Object:false}
            && q.Zone==spawn.Zone && q.Start.Pos.Distance(spawn.Pos) is >8 and <80)
            .OrderBy(q=>q.Start!.Pos.Distance(spawn.Pos)).DistinctBy(q=>q.Start!.Entry).Take(2).ToArray();
        Check(contacts.Length==2,"two nearby quest sources");
        foreach(var contact in contacts)
        {
            var discovery=new Discovery([contact]){OfferAllowed=(_,_)=>true};
            var route=new Travel(true);
            var live=spawn with {Sources=[new Source(117,contact.Start!.Entry,contact.Start.Pos,Available:true)]};
            var selected=discovery.Choose(live,false,route)??throw new Exception("unblocked source");
            route.Defer(selected.Key,live.Time+30);
            Check(discovery.Choose(live,false,route)?.Key!=selected.Key && discovery.BeforeDeparture(live)==null,
                "blocked source must not freeze other work");
            Approach(contact);
            Offers(contact);
        }
        // An offered solo quest can be recorded before the character is ready to hunt.
        var later=QuestCatalog.For(spawn.Map).First(q=>q.Quest==6571 && q.Start!=null);
        Offers(later);
        Journal(spawn);
        Console.WriteLine("F3.1 player checks passed");
    }
}
