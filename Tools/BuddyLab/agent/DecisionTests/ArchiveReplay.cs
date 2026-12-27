// Offline counterfactuals are independent one-step queries. Never continue a
// changed decision with the archived future as though it were a simulation.
internal static class ArchiveReplay
{
    private static readonly (int first,int last,int probe)[] Windows=
        [(2823,3464,3374),(5690,6429,5844),(10920,11180,11179),(13106,14311,13480),(16506,17697,17300)];

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        var file=Path.Combine(Paths.Root,"datasets","agent","field-20261221-140231.jsonl");
        var rows=FieldReview.Lines(file).Where(Selected).Select(FieldRow.Read)
            .Where(r=>r.Mode=="f31")
            .ToDictionary(r=>r.Frame.Seq);
        if(rows.Values.Select(r=>r.Session).Distinct().Count()!=1) throw new InvalidDataException("Session changed");
        foreach(var (first,last,probe) in Windows) Measure(rows,first,last,probe);
    }

    private static bool Selected(string line)
    {
        const string prefix="\"frame\":{\"Seq\":";
        int i=line.IndexOf(prefix,StringComparison.Ordinal);
        if(i<0) throw new InvalidDataException("Unexpected field layout");
        var digits=line.AsSpan(i+prefix.Length);
        int n=int.Parse(digits[..digits.IndexOf(',')],System.Globalization.CultureInfo.InvariantCulture);
        return Windows.Any(w=>n>=w.first && n<=w.last);
    }

    private static void Measure(Dictionary<long,FieldRow> rows,int first,int last,int probe)
    {
        ulong id=rows[first].Frame.Units.Single(u=>u.Dead && u.OwnLoot).Id;
        int seen=0,local=0,ready=0,open=0,tried=0;
        var paths=new Pathfinder();
        var patrol=new PatrolModel();
        string? firstRoute=null;
        foreach(var row in rows.Values.Where(r=>r.Frame.Seq>=first && r.Frame.Seq<=last).OrderBy(r=>r.Frame.Seq))
        {
            var s=patrol.Update(row.Frame);
            var body=s.Units.SingleOrDefault(u=>u.Id==id && u.Dead && u.OwnLoot);
            if(row.Reply?.Action is {Op:Op.Interact} a && a.Id==id && row.Effect=="interact") tried++;
            if(body==null) continue;
            seen++;
            float d=s.Pos.Distance(body.Pos);
            if(d<40) local++;
            bool possible=s.Hp>=85 && s.Mana>=55 && s.LootCapacity(body) && s.Ui.Pane==Pane.None &&
                !s.Returning && !s.Guarding && !s.Parking && !s.Combat && !s.Casting && !s.LinkRecovering &&
                s.Bag is not ({Eating:true} or {Drinking:true}) && !s.Units.Any(u=>u.Attacker && !u.Dead);
            if(possible) ready++;
            var near=body.Pos.Toward(s.Pos,Math.Min(d,2.85f));
            bool direct=!Passage.Unsafe(s,body.Pos);
            bool edge=!Passage.Unsafe(s,near);
            if(possible && d<40 && (direct || edge)) open++;
            if(possible && firstRoute==null || s.Seq==probe)
            {
                var route=Find(paths,s,body);
                if(possible && route!=null) firstRoute??=$"{s.Seq}@{d:F1}yd";
                if(s.Seq==probe)
                {
                    var blockers=s.Units.Where(u=>Passage.Unsafe(s with {Units=[u]},near)).Select(u=>u.Entry);
                    Console.WriteLine($"probe={probe} d={d:F1} direct={direct} near={edge} blockers={string.Join(',',blockers)} route={route??"none"} historical={row.Reply?.Action.Op}/{row.Effect}");
                    Decide(s,body);
                }
            }
        }
        if(seen==0 || !rows.ContainsKey(probe)) throw new InvalidDataException("Missing window "+first);
        Console.WriteLine($"{first}..{last} seen={seen} under40={local} ready={ready} readyLocalOpen={open} firstMesh={firstRoute} interact={tried}");
    }

    // A bounded witness to physical access, not a proof about future patrols.
    private static string? Find(Pathfinder paths,Snapshot s,Actor body)
    {
        var map=paths.Map(s.Pos,body.Pos,s.Map);
        float a=MathF.Atan2(s.Pos.Y-body.Pos.Y,s.Pos.X-body.Pos.X);
        foreach(int turn in new[]{0,1,-1,2,-2,3,-3,4})
        {
            float angle=a+turn*MathF.PI/4;
            var p=new Point(body.Pos.X+3*MathF.Cos(angle),body.Pos.Y+3*MathF.Sin(angle),body.Pos.Z);
            if(Passage.Unsafe(s,p)) continue;
            try
            {
                var path=map.FollowSurface(map.Route(s.Pos,p,false,true));
                if(path.Path[^1].Distance(body.Pos)>3.75f) continue;
                var corners=path.Path.Prepend(s.Pos).ToArray();
                if(corners.Zip(corners.Skip(1)).Any(e=>Passage.Unsafe(s with {Pos=e.First},e.Second) ||
                    Passage.Unsafe(s with {Pos=e.Second},e.First))) continue;
                return $"{path.Yards:F1}yd/{turn*45}deg";
            }
            catch(InvalidDataException) { } // MMAP cannot connect this sampled edge.
        }
        return null;
    }

    private static void Decide(Snapshot s,Actor body)
    {
        var d=new Director(false,rite:true,autonomous:true,experience:CombatExperience.Empty()){FieldQuests=true};
        int quest=IntentPlanner.For(body,s);
        if(quest>0) d.Agenda.Commit(s,quest,"archive");
        if(!SpinWait.SpinUntil(()=>{d.Warm(s);return d.Ground(s)!=null;},TimeSpan.FromSeconds(6)))
            throw new InvalidDataException("Missing archive terrain");
        var plan=d.Step(s);
        Console.WriteLine($"independent={plan.Op}/{plan.Reason} sameBody={plan.Id==body.Id}");
    }
}
