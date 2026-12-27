using static MemoryReplay;

// Fixed observation schedule over a closed TrialWorld. An initially obscured
// guard is still simulated from tick zero. Only the world changes its health,
// issues receipts, moves the patrol, rolls drops and updates Work.
internal sealed class MemoryTrial
{
    private const int A=761,B=756,C=748;
    private const int Main=2969,Side=2959,Guard=2956;
    private readonly TrialWorld world;
    private readonly Director player;
    private readonly bool patrol,reverse;
    private readonly int seed;
    private readonly Point destination;
    private readonly ulong side,guard,main;
    private readonly List<ulong> shots=[],opened=[],taken=[],confirmed=[];
    private readonly Dictionary<ulong,ActionIdentity> firstShot=[];
    private readonly List<(double Time,TaskChange Task)> history=[];
    private int blocked,checkedAgain,peak;
    private double? firstShotAt,resumedAt,firstProgress;

    private MemoryTrial(int seed,bool patrol,bool reverse)
    {
        this.patrol=patrol;
        this.seed=seed;
        this.reverse=reverse;
        var paths=new Pathfinder();
        var home=new Point(-2598.6f,-711.51f,-6.49f);
        var mesh=paths.Map(home,home);
        Point At(int x,int y=0)=>mesh.Ground(home with {X=home.X+x,Y=home.Y+y});
        destination=At(46);
        var b=At(20,17);
        var c=At(6,23);
        var spec=new TrialSpec("returns",1,215,10,220,340,[A,B,C],[],
            [new(5176,5177,12,1500,30),new(5185,5185,20,1500,40)],36,6,Start:At(0),Patrol:patrol);
        var index=new AreaIndex([new(Main,destination,9,9,0,false,false),new(Side,b,9,9,0,false,false),
            new(Guard,c,9,9,5,false,false)]);
        var data=new TrialData(spec,new([new(Main,1,1,1,5,2),new(Side,1,2,.4f,5,2),new(Guard,1,3,1,5,2)],
            [new(1,9,65)],[new(1,4769,100),new(2,4801,100),new(3,4759,100)],[]),
            [new(A,4769,0,8,[Main],[],[destination]),new(B,4801,0,6,[Side],[],[b]),
             new(C,4759,0,4,[Guard],[],[c])],index);
        world=new TrialWorld(data,seed,paths);
        world.StartWith(A,B,C);
        var start=world.Observe(0);
        main=start.Units.Single(u=>u.Entry==Main).Id;
        side=start.Units.Single(u=>u.Entry==Side).Id;
        guard=start.Units.Single(u=>u.Entry==Guard).Id;
        player=AutoTargets.Start(Observe(start),A);
        player.Prime(1,index);
    }

    // All hostiles continue to approach and aggro in TrialWorld outside the
    // observation radius. The guard clears the blind spot at t=1.6.
    private Snapshot Observe(Snapshot s)
    {
        var visible=s.Units.Where(u=>(u.Id!=guard || s.Time>=1.6) &&
            (u.Attacker || u.Pos.Flat(s.Pos)<31.5f)).ToArray();
        if(reverse) Array.Reverse(visible);
        return s with {Units=visible};
    }

    private void Readback(Snapshot s)
    {
        if(s.Last is not {Issued:true,Command.Op:Op.TakeLoot} r) return;
        ulong id=r.Command.Id;
        int quest=id==side?B:id==guard?C:A;
        var body=player.episodes.Find(id);
        int item=id==side?4801:id==guard?4759:4769;
        Require(Count(s,quest,item)==1 && !s.Units.Any(u=>u.Id==id) &&
            body is {Closed:true,State:"loot_received"} && body.Parent==A && body.Life==firstShot[id].Life,
            $"Missing independent work/receipt for q{quest} state={body?.State}");
        confirmed.Add(id);
        if(id==side)
        {
            float d=s.Pos.Flat(destination);
            bool visible=s.Units.Any(u=>u.Id==main);
            Console.WriteLine($"after_side={s.Time:F1} distance_A={d:F3} visible_A={visible} " +
                $"unsafe_A={Passage.Unsafe(s,destination)} delays={player.Agenda.Delays.Scheduled.Count()}");
            Require(visible!=patrol && d<36 && !Passage.Unsafe(s,destination),
                "Missing return across the observation boundary");
        }
        if(id==main) firstProgress=s.Time;
    }

    private void CheckHistory()
    {
        var events=history.Select(t=>t.Task).ToArray();
        var root=events.First(t=>t.Kind=="objective" && t.Quest==A && t.State=="active");
        var sideShot=firstShot[side];
        var clearing=firstShot[guard];
        var b=events.Single(t=>t.Kind=="loot" && t.Life==sideShot.Life && t.State=="loot_received");
        var c=events.Single(t=>t.Kind=="loot" && t.Life==clearing.Life && t.State=="loot_received");
        Require(events.Any(t=>t.Kind=="encounter" && t.Node==sideShot.Episode && t.Parent==root.Node) &&
            b.Parent==sideShot.Episode && b.Life!=c.Life && clearing.GuardLife==b.Life && c.Parent==clearing.Episode &&
            events.Any(t=>t.Kind=="clear" && t.Parent==b.Node && t.Node==clearing.Episode) &&
            events.Where(t=>t.Kind=="clear").All(t=>t.Parent==b.Node) &&
            new[]{root,b,c}.All(t=>t.Quest==A && t.Revision==root.Revision),
            "Missing root -> side -> body -> clear -> body relationship");
        var resume=history.First(t=>t.Task.Node==root.Node && t.Task.State=="resume-planned");
        var advanced=history.Single(t=>t.Task.Node==root.Node && t.Task.State=="advanced");
        Require(advanced.Time==firstProgress && resume.Time<=resumedAt && advanced.Time>resumedAt &&
            events.Any(t=>t.Node==b.Node && t.Reason=="corridor" && t.Wake=="patrol-or-route") &&
            events.Any(t=>t.Node==b.Node && t.Reason=="reachable"),"Missing readback or deferred return");
        Console.WriteLine($"tree root={root.Node} side={sideShot.Episode} body={b.Node} clear={clearing.Episode} " +
            $"guard_body={c.Node} planned={resume.Time:F1} advanced={advanced.Time:F1} revision={root.Revision}");
    }

    private void CheckRoute(Snapshot s,ActionPlan a)
    {
        if(!s.Units.Any(u=>u.Id==side && u.OwnLoot)) return;
        var body=player.episodes.Find(side)!;
        var source=s.Units.Single(u=>u.Id==side);
        bool closed=LootRoute.Approach(s,source)==null;
        if(closed) Require(a.Id!=side || a.Op is not (Op.TakeLoot or Op.Interact),"Unsafe interaction");
        if(!confirmed.Contains(guard)) return;
        if(closed)
        {
            var withoutPatrol=s with {Units=s.Units.Where(u=>!u.Hostile || u.Dead).ToArray()};
            Require(withoutPatrol.Units.Length==s.Units.Length-1 && LootRoute.Approach(withoutPatrol,source)!=null,
                "Blocker must be the remaining patrol");
            Require(body.Active(s.Time) && body.Access=="corridor" && !double.IsNaN(body.BlockedSince),
                $"Unexplained loss of deferred body at {s.Time:F1}s, state={body.State}");
            blocked++;
        }
        if(!closed && body.Approach!=null && body.Active(s.Time) && body.Access=="reachable") checkedAgain++;
    }

    private void Dispatch(Snapshot s,ActionPlan a)
    {
        if(a.Op is Op.Interact or Op.TakeLoot)
        {
            Require(FieldSafety.Allowed(s,a) && LootEvidence.Owned(s,a) &&
                s.Work!.Single(w=>w.Quest==a.Quest).Current==0,"Invalid or repeated collection");
            if(a.Id==guard) Require(s.Units.Any(u=>u.Id==side && u.OwnLoot),"Side body disappeared");
        }
        var effect=world.Apply(s,a);
        if(effect=="cast" && a.Forecast!=null && !shots.Contains(a.Id))
        {
            Require(FieldSafety.Allowed(s,a) && !s.Combat,"Unsafe opener");
            shots.Add(a.Id);
            firstShot.Add(a.Id,a.Identity??throw new InvalidDataException("Missing opening identity"));
            firstShotAt??=s.Time;
            if(a.Id==guard) Require(a.LootGuard==side,"Guard not linked to side obligation");
            if(a.Id==main && a.Quest==A && confirmed.Count==2) resumedAt=s.Time;
        }
        if(effect=="interact") opened.Add(a.Id);
        if(effect=="loot") taken.Add(a.Id);
        if(effect is "cast" or "interact" or "loot" || s.Seq%40==1)
            Console.WriteLine($"t={s.Time:F1} op={a.Op} q={a.Quest} effect={effect} work={world.Progress} " +
                $"side={player.episodes.Find(side)?.State} reason={a.Reason}");
    }

    private void Play()
    {
        Console.WriteLine($"trial seed={seed} patrol={patrol} reverse={reverse}");
        int tick=0;
        while(tick<450 && !world.Dead && firstProgress==null)
        {
            world.Advance(++tick*.1,.1);
            var s=Observe(world.Observe(tick));
            var a=player.Step(s);
            foreach(var change in a.TaskEvents??[])
            {
                history.Add((s.Time,change));
                if(change.State is "active" or "preparing" or "resume-planned" or "advanced" or "loot_received" or "corridor")
                    Console.WriteLine($"trace {s.Time:F1} {change.Kind}={change.Node} parent={change.Parent} " +
                        $"rev={change.Revision} life={change.Life} {change.State}");
            }
            peak=Math.Max(peak,s.Units.Count(u=>u.Attacker && !u.Dead));
            Require(player.Agenda.Primary==A,$"Parent changed to {player.Agenda.Primary} at {s.Time:F1}s, {a.Reason}");
            Readback(s);
            CheckRoute(s,a);
            if(firstProgress==null) Dispatch(s,a);
        }
        Console.WriteLine($"seconds={tick*.1:F1} diversion={resumedAt-firstShotAt:F1} progress_at={firstProgress:F1} " +
            $"kills={world.Kills} opened={opened.Count} taken={taken.Count} confirmed={confirmed.Count} " +
            $"blocked_after_guard={blocked} reachable_after_guard={checkedAgain} work={world.Progress} " +
            $"min_hp={world.MinHp} peak={peak} yd={world.Distance:F1} denied={world.Denied} bad={world.BadCommands}");
        Require(!world.Dead && world.BadCommands==0 && world.Denied==0 && peak<=1 && world.Kills==3 &&
            shots.SequenceEqual([side,guard,main]) && opened.SequenceEqual([guard,side,main]) &&
            taken.SequenceEqual(opened) && confirmed.SequenceEqual(opened) && firstProgress>resumedAt &&
            world.Progress==3 && checkedAgain>0 && world.SawPatrol==patrol && (blocked>0)==patrol,
            "Incomplete diversion, clearance, return or parent credit");
        CheckHistory();
    }

    internal static void Run()
    {
        foreach(var (seed,reverse) in new[]{(1201,false),(2026,true)})
        {
            new MemoryTrial(seed,false,reverse).Play();
            new MemoryTrial(seed,true,reverse).Play();
        }
    }
}
