using System.Globalization;

// Fixed historical windows, never a live policy. Frame.Seq identifies the observation,
// Reply.Seq the earlier planner input. Only an issued, matching receipt starts a pull.
internal static class ProgressArchive
{
    private const int Parent=761;
    private static void Require(bool ok,string reason)
    {
        if(!ok) throw new InvalidDataException(reason);
    }

    private static IEnumerable<FieldRow> Read()
    {
        var path=Path.Combine(Paths.Root,"datasets","agent","field-20261221-155045.jsonl");
        foreach(var line in FieldReview.Lines(path))
        {
            var r=FieldRow.Read(line);
            if(r.Frame.Seq>6732) yield break;
            if(r.Frame.Seq>=2750) yield return r;
        }
    }

    internal static void Run()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        Pilot.UseLocalIndex();
        var rows=Read().ToArray();
        Require(rows.All(r=>r.Mode=="f31" && r.Session==rows[0].Session && r.Frame.Level==7) &&
            rows.Zip(rows.Skip(1)).All(pair=>pair.First.Frame.Seq<pair.Second.Frame.Seq &&
                pair.First.Frame.Time<pair.Second.Frame.Time),"changed route boundary");
        var frames=rows.ToDictionary(r=>r.Frame.Seq,r=>r.Frame);
        var main=rows.Where(r=>r.Frame.Seq>=4950).ToArray();
        Console.WriteLine("field-20261221-155045.jsonl | observed frame.Time | distances in yards");
        Segment(rows.Where(r=>r.Frame.Seq is >=3129).ToArray(),320,1);
        Segment(rows.Where(r=>r.Frame.Seq is >=4424 and <=4950).ToArray(),80,1);
        Segment(main,176,0);
        var openings=Openings(rows).ToArray();
        Console.WriteLine("Confirmed solo openings by life");
        var fights=openings.Select(r=>Fight(rows,r)).ToArray();
        Price(main,fights.Where(x=>x.Sent.Seq>=4950).ToArray());
        Require(openings.Select(r=>r.Frame.Seq).SequenceEqual([2781L,3913,4435,5184,5737,6306]),
            "unexpected number of confirmed openings");
        Require(frames[3129].Work!.Single(w=>w.Quest==Parent).Current==6 &&
            frames[4834].Work!.Single(w=>w.Item==4801).Current==1 &&
            main.All(r=>r.Frame.Work!.Any(w=>w.Quest==Parent && w.Item==4769 && w.Current==6 && w.Need==8)),
            "missing Work evidence");
        Alternatives(main,frames,openings);
        var end=main[^1].Reply!;
        var defer=end.Agenda!.Deferred.Single(q=>q.Quest==Parent);
        Console.WriteLine($"decision {end.Seq} -> {main[^1].Frame.Seq}: {defer.Reason} retry={defer.RetryIn}s");
        Require(end.Seq==6730 && defer.RetryIn==180 && end.Agenda.Quest==0,"missing deferral");
        bool recent=Replay(rows,openings,4950,6306);
        bool warm=Replay(rows,openings,3129,5184);
        Require(recent && warm,"voluntary opening permitted after two sent diversions");
    }

    private static void Segment(FieldRow[] rows,int xp,int work)
    {
        var start=rows[0].Frame;
        var end=rows[^1].Frame;
        var legs=rows.Zip(rows.Skip(1),(x,y)=>(a:x.Frame,b:y.Frame)).ToArray();
        double Seconds(Func<Snapshot,bool> test)=>legs.Where(p=>test(p.a)).Sum(p=>p.b.Time-p.a.Time);
        var changes=legs.SelectMany(p=>ProgressDelta.Between(p.a,p.b)).ToArray();
        long Total(string kind)=>changes.Where(c=>c.Kind==kind).Sum(c=>c.To-c.From);
        int peak=rows.Max(r=>r.Frame.Units.Count(u=>u.Attacker && !u.Dead));
        Console.WriteLine($"{start.Seq}..{end.Seq} n={rows.Length} missing={end.Seq-start.Seq+1-rows.Length} " +
            $"stale={rows.Count(r=>r.Effect=="stale")} dtMax={legs.Max(p=>p.b.Time-p.a.Time):F3} " +
            $"age={end.Time-start.Time:F3} combat={Seconds(s=>s.Combat):F3} moving={Seconds(s=>s.Moving):F3} " +
            $"drinking={Seconds(s=>s.Bag?.Drinking==true):F3} water={start.Bag?.Water}->{end.Bag?.Water} " +
            $"slots={start.Slots}->{end.Slots} minHp={rows.Min(r=>r.Frame.Hp)} peak={peak}");
        Console.WriteLine($"  xy=({start.Pos.X:F1},{start.Pos.Y:F1})->({end.Pos.X:F1},{end.Pos.Y:F1}) " +
            $"flat={legs.Sum(p=>(double)p.a.Pos.Flat(p.b.Pos)):F2} net={start.Pos.Flat(end.Pos):F2} " +
            $"xp={start.Xp}->{end.Xp} Work+={Total("work")} journal_changes={changes.Count(c=>c.Kind=="journal")}");
        Require(Total("xp")==xp && Total("work")==work && changes.All(c=>c.Kind!="journal") && peak==1,
            "changed historical progress");
    }

    // A second projectile before contact is not a second opening. Respawn can
    // reuse an ID, so finish the life at the observed death, not at first contact.
    private static IEnumerable<FieldRow> Openings(FieldRow[] rows)
    {
        var active=new HashSet<ulong>();
        foreach(var r in rows)
        {
            foreach(var u in r.Frame.Units.Where(u=>u.Dead)) active.Remove(u.Id);
            if(!r.Frame.Combat && r.SameCommand && r.Frame.Last is {Issued:true,Command.Op:Op.Cast} cast &&
                active.Add(cast.Command.Id)) yield return r;
        }
    }

    private sealed record Cost(Snapshot Sent,Snapshot Contact,Snapshot Body,Snapshot Loot,ulong Enemy);

    private static Cost Fight(FieldRow[] rows,FieldRow row)
    {
        var a=row.Reply!.Action;
        var start=row.Frame;
        var enemy=start.Units.Single(u=>u.Id==a.Id);
        var after=rows.SkipWhile(r=>r.Frame.Seq<start.Seq).ToArray();
        var hit=after.First(r=>r.Frame.Units.Any(u=>u.Id==a.Id && u.Attacker && !u.Dead)).Frame;
        var body=after.First(r=>r.Frame.Units.Any(u=>u.Id==a.Id && u.Dead && u.OwnLoot)).Frame;
        var gain=after.First(r=>r.Frame.Xp>start.Xp).Frame;
        var loot=after.First(r=>r.Frame.Seq>body.Seq && r.Reply?.Action.Episode is {} note &&
            note.Contains($"/{a.Id}/") && note.Contains("loot_received")).Frame;
        var kind=a.Quest==Parent?"primary":a.ExperiencePull?"XP":$"side{a.Quest}";
        Console.WriteLine($"  {kind} input={row.Reply.Seq} sent={start.Seq} mob={enemy.Entry} contact={hit.Seq} " +
            $"body={body.Seq} xp@{gain.Seq}=+{gain.Xp-start.Xp} loot_note={loot.Seq} " +
            $"cast_to_body={body.Time-start.Time:F3} contact_to_body={body.Time-hit.Time:F3} cast_to_note={loot.Time-start.Time:F3}");
        Require(!start.Units.Any(u=>u.Attacker && !u.Dead) && hit.Seq<body.Seq && Math.Abs(gain.Time-body.Time)<.5,
            "unmatched solo fight");
        Require(loot.BagUnits>start.BagUnits,"missing bag delta");
        return new(start,hit,body,loot,a.Id);
    }

    private static void Price(FieldRow[] rows,Cost[] fights)
    {
        var start=rows[0].Frame;
        double elapsed=rows[^1].Frame.Time-start.Time,cycles=0;
        foreach(var fight in fights)
        {
            var resume=rows.First(r=>r.Frame.Seq>fight.Loot.Seq && r.SameCommand &&
                r.Frame.Last is {Issued:true,Command.Op:Op.Walk,Command.Quest:Parent}).Frame;
            cycles+=resume.Time-fight.Sent.Time;
            Console.WriteLine($"  {fight.Sent.Seq} at ({fight.Sent.Pos.X:F1},{fight.Sent.Pos.Y:F1}) " +
                $"t=+{fight.Sent.Time-start.Time:F3} bag={fight.Sent.BagUnits}->{fight.Loot.BagUnits} " +
                $"resume_walk={resume.Seq} cost_to_walk={resume.Time-fight.Sent.Time:F3}");
        }
        bool covered=rows.All(r=>r.Frame.Units.Where(u=>u.Attacker && !u.Dead).All(u=>
            fights.Any(f=>f.Enemy==u.Id && f.Sent.Seq<r.Frame.Seq && r.Frame.Seq<f.Body.Seq)));
        Require(covered && fights.All(f=>f.Sent.Last!.Command.ExperiencePull),"unclassified combat in XP window");
        double flying=fights.Sum(f=>f.Contact.Time-f.Sent.Time);
        double fighting=fights.Sum(f=>f.Body.Time-f.Contact.Time);
        Console.WriteLine($"  {fights.Length} voluntary, 0 forced, 0 primary: cast_to_contact={flying:F3} " +
            $"contact_to_body={fighting:F3} body_to_walk={cycles-flying-fighting:F3} " +
            $"cycles={cycles:F3} outside={elapsed-cycles:F3}");
    }

    private static void Alternatives(FieldRow[] rows,Dictionary<long,Snapshot> frames,FieldRow[] openings)
    {
        var units=rows.SelectMany(r=>r.Frame.Units.Where(u=>!u.Dead && r.Frame.Wants(Parent,u.Entry))
            .Select(u=>(s:r.Frame,u))).ToArray();
        var direct=units.Count(p=>p.u.Sight && p.s.GuardInRange(p.u) && p.s.CanEngage(p.u));
        Console.WriteLine($"Parent sources: distinct={units.DistinctBy(p=>p.u.Id).Count()} entries={string.Join(',',units.Select(p=>p.u.Entry).Distinct())} " +
            $"sight={units.Count(p=>p.u.Sight)} min={units.Min(p=>p.u.Pos.Distance(p.s.Pos)):F2} direct={direct} " +
            $"local NPC/object sources={rows.Max(r=>r.Frame.Sources!.Length)} resources={rows.Max(r=>r.Frame.Resources!.Length)}");
        Require(direct==0,"new direct alternative in fixed window");
        foreach(var r in openings.Where(r=>r.Frame.Seq>=4950))
        {
            var s=frames[r.Reply!.Seq];
            var mob=s.Units.Single(u=>u.Id==r.Reply.Action.Id);
            var work=Work(s,r.Reply.Agenda!);
            var choice=Local(s,work,true);
            var route=Local(s,work,false);
            Require(choice.Mob?.Id==mob.Id && route.Kind==FieldPriorities.Kind.Continue,"different local competitor");
            var planner=new IntentPlanner(false,false,CombatExperience.Empty());
            string candidates=string.Join(',',s.Units.Where(u=>!u.Dead && s.Wants(Parent,u.Entry))
                .Select(u=>$"{u.Entry}@{s.Pos.Distance(u.Pos):F2}/sight={u.Sight}"));
            string approaches=string.Join(',',planner.Targets(s,work,new Travel(true),true).Select(u=>u.Entry));
            string sites=string.Join(',',s.Work!.Where(w=>w.Current<w.Need).GroupBy(w=>w.Quest)
                .Select(g=>$"{g.Key}@{g.SelectMany(w=>w.Sites).Min(p=>p.Distance(s.Pos)):F1}"));
            Console.WriteLine($"  {s.Seq} observed {mob.Entry}@{s.Pos.Distance(mob.Pos):F2} {r.Reply.Agenda!.Reason} " +
                $"targets=[{candidates}] openingRange={s.OpeningRange:F1} approaches=[{approaches}] " +
                $"sites=[{sites}] reward={QuestCatalog.ClosestHandIn(s):F1} " +
                $"cold={choice.Kind}/{choice.Mob?.Entry} score={choice.Score:F2} vs {route.Kind}/{route.Score:F2}");
        }
    }

    private static int[] Work(Snapshot s,QuestDecision agenda)=>s.Work!.Where(w=>w.Current<w.Need &&
        !agenda.Deferred.Any(d=>d.Quest==w.Quest)).Select(w=>w.Quest).Distinct().ToArray();

    private static FieldPriorities.Choice Local(Snapshot s,int[] work,bool eligible)
    {
        var agenda=new QuestAgenda();
        agenda.Commit(s,Parent,"replay");
        return new FieldPriorities().Choose(s,agenda,new Travel(true),work,
            new IntentPlanner(false,false,CombatExperience.Empty()),new ExperienceHunt(),eligible);
    }

    private static bool Replay(FieldRow[] rows,FieldRow[] openings,long first,long expected)
    {
        // Probe the first targeting proposal, before a later cast could have been sent.
        // The frame at which a cast actually left the adapter only labels the fight.
        var proposals=rows.Where(r=>r.Reply!=null).ToDictionary(r=>r.Reply!.Seq,r=>r.Reply!);
        var decisions=openings.Where(r=>r.Frame.Seq>=first && r.Reply!.Action.ExperiencePull)
            .ToDictionary(open=>rows.First(r=>r.Frame.Seq>=first && r.Frame.Seq<=open.Frame.Seq &&
                r.Reply?.Action is {ExperiencePull:true,Op:Op.Cast} a && a.Id==open.Reply!.Action.Id).Reply!.Seq);
        long denied=0;
        double next=0;
#if !ROUTE_M02
        var history=new StrategicProgress();
#endif
        foreach(var r in rows.Where(r=>r.Frame.Seq>=first))
        {
            var s=r.Frame;
#if !ROUTE_M02
            history.Observe(s,Parent);
            if(proposals.TryGetValue(s.Seq,out var proposal)) history.Plan(s,proposal.Action);
#endif
            if(s.Last is {Issued:true,Command.Op:Op.Cast,Command.ExperiencePull:true} receipt)
                next=receipt.At+5;
            if(!decisions.TryGetValue(s.Seq,out var opening)) continue;
            bool eligible=s.Time>=next;
#if !ROUTE_M02
            eligible&=history.MayDivert(s,Parent);
            var cost=history.Current!.View();
            Console.WriteLine($"  age={cost.Age:F3} starts={cost.Starts} remaining={cost.RemainingStarts} " +
                $"diversion={cost.Diversion:F3} defense={cost.Defense:F3} gap={cost.Gap:F3} " +
                $"xp={cost.Xp} credits={cost.Credits}");
            Require(Math.Abs(cost.Total-cost.Age)<.001 && cost.Defense==0 && cost.Credits==0,
                "misallocated route costs");
            if(!eligible) Require(cost.Starts==2 && cost.RemainingStarts==0 && cost.Xp==(first==4950?112:144),
                "wrong budget at first refusal");
#endif
            var choice=Local(s,Work(s,proposals[s.Seq].Agenda!),eligible);
            Console.WriteLine($"  start={first} input={s.Seq} recorded_cast={opening.Frame.Seq} eligible={eligible} choice={choice.Kind}");
            if(choice.Kind!=FieldPriorities.Kind.Experience) {denied=opening.Frame.Seq;break;}
        }
        Console.WriteLine($"  local-priority start={first} denied_recorded_cast={denied} expected={expected}");
        return denied==expected;
    }
}
