// Offline only. Each option belongs to one observed opening, never to an entry type.
internal sealed record AdvisorOption(string Id,ActionPlan Command,Point FightAt,Point TargetAt,Point? Step=null)
{
    internal (long Seq,double Time,int Map,int Zone,Point End)? Verified {get;init;}
}

internal static class AdvisorOptions
{
    public static string Key(ActionPlan command)=>FormattableString.Invariant($"cast/{command.Id}/{command.Spell}");

    internal static bool Trusted(Snapshot s,bool gcd)=>
        s.Seq>0 && s.Level>0 && s.Units.Length<=256 && double.IsFinite(s.Time) && s.Time>=0 && s.Combat && !s.Blocked && !s.Dead &&
        !s.Moving && !s.Casting && s.Ui.Pane==Pane.None && s.Hp is >0 and <=100 && s.Mana is >=0 and <=100 &&
        s.Vitals is {Stunned:false,Silenced:false,CastingId:0,Max:>0,Mana:>=0} v && v.Gcd==gcd &&
        v.Mana<=v.Max && v.Skills.All(a=>a.Cost>=0 && a.Rank>0 && a.CastMs>=0 && float.IsFinite(a.Range)) &&
        v.Skills.DistinctBy(a=>a.Rank).Count()==v.Skills.Length &&
        v.Skills.DistinctBy(a=>a.Base).Count()==v.Skills.Length &&
        Pilot.Supported(s.Map,s.Zone) && Pilot.Inside(s.Map,s.Pos) &&
        s.Units.DistinctBy(u=>u.Id).Count()==s.Units.Length &&
        s.Units.All(u=>u.Id!=0 && float.IsFinite(u.Pos.Distance(s.Pos)) &&
            float.IsFinite(s.Ahead(u).Distance(s.Pos)) && float.IsFinite(u.Aggro));

    private static bool Target(Actor u)=>u is {Attacker:true,Hostile:true,Dead:false,Sight:true,Hp:>0 and <=100,Health:>0};

    public static AdvisorOption[] Allowed(Snapshot s,ActionPlan control,Pathfinder paths)
    {
        if(control is not {Op:Op.Cast,Id:>0,Point:null,Forecast:null} || !Trusted(s,false) ||
            s.Last!=null && !(s.Last is {Command.Op:Op.Focus,Effect:"focus"} focus &&
                focus.Seq==s.Seq-1 && focus.Command.Id==control.Id && s.Target==control.Id &&
                focus.At>=0 && focus.At<s.Time)) return [];
        var life=s.Vitals!;
        var book=life.Skills;
        int heal=book.FirstOrDefault(a=>a.Base==5185 && a.Ready && a.Cost<=life.Mana)?.Cost??0;
        bool exposed=s.Units.Count(u=>u.Attacker && !u.Dead && !u.Stunned)>1;
        long reserve=(exposed || s.Hp<65?2L:1L)*heal;
        var options=new List<AdvisorOption>();
        foreach(var enemy in s.Units.Where(Target).OrderBy(u=>u.Id))
        {
            int quest=IntentPlanner.For(enemy,s);
            foreach(var spell in book.Where(k=>k.Base is 5176 or 8921 && k.Ready).OrderBy(k=>k.Base))
            {
                if(!spell.InRange(enemy.Pos.Distance(s.Pos)) || spell.Cost+reserve>life.Mana) continue;
                bool instant=spell.Base==8921;
                if(instant && (spell.CastMs!=0 || enemy.Dotted || enemy.Hp<65 || s.Mana<=45)) continue;
                var command=enemy.Id==control.Id && spell.Rank==control.Spell && quest==control.Quest
                    ?control:new ActionPlan(Op.Cast,instant?"лунный огонь":"гнев",quest,enemy.Id,Spell:spell.Rank);
                options.Add(new(Key(command),command,s.Pos,enemy.Pos));
            }
        }
        // An unavailable rule action invalidates the entire comparison.
        if(!options.Any(o=>o.Command==control)) return [];
        if(s.Units.Where(u=>u.Attacker && !u.Dead).ToArray() is [var solo] && CanStep(s,solo) &&
            book.FirstOrDefault(k=>k.Base==8921) is { } moon && life.Mana-moon.Cost>=life.Max*.45 &&
            options.FirstOrDefault(o=>o.Command.Spell==moon.Rank) is { } opening &&
            ShortStep(s,solo,paths) is { } end)
            options.Add(opening with {Id=opening.Id+"/step",Step=end,Verified=(s.Seq,s.Time,s.Map,s.Zone,end)});
        return options.ToArray();
    }

    private static bool CanStep(Snapshot s,Actor enemy)=>
        Target(enemy) && enemy.Melee && enemy.Pos.Distance(s.Pos)<=4.5f && s.Hp>=70 && s.Mana>=45 && enemy.Hp>=40 &&
        s.Vitals is {Rooted:false} && s.Motion?.State is not ("blocked" or "stalled");

    private static bool Clear(Snapshot s,Actor enemy,Point end)=>
        s.SafeEscape(end,false) && end.Flat(enemy.Pos)>=s.Pos.Flat(enemy.Pos)+3;

    // A shorter stride than the standard eight yards. Require support along the whole
    // corridor and an unobstructed straight segment on the same local terrain.
    private static Point? ShortStep(Snapshot s,Actor enemy,Pathfinder paths)
    {
        float away=MathF.Atan2(s.Pos.Y-enemy.Pos.Y,s.Pos.X-enemy.Pos.X);
        foreach(int turn in new[]{0,1,-1,2,-2,3,-3})
        {
            float angle=away+turn*MathF.PI/12;
            var aim=new Point(s.Pos.X+6*MathF.Cos(angle),s.Pos.Y+6*MathF.Sin(angle),s.Pos.Z);
            if(!Clear(s,enemy,aim)) continue;
            try
            {
                var map=paths.Map(s.Pos,aim,s.Map);
                var end=map.Ground(aim);
                if(end.Flat(aim)<.25f && Math.Abs(end.Z-s.Pos.Z)<=end.Flat(s.Pos)*.45f &&
                    Clear(s,enemy,end) && map.Straight(s.Pos,end) &&
                    Footing.Sweep(s.Pos,end,.35f).All(map.TrialFloor)) return end;
            }
            catch(InvalidDataException) { } // No verified floor in this direction.
        }
        return null;
    }

    public static ActionPlan? Follow(Snapshot s,AdvisorOption chosen)
    {
        if(chosen.Verified is not { } proof || chosen.Step!=proof.End || chosen.FightAt!=s.Pos ||
            proof.Map!=s.Map || proof.Zone!=s.Zone || s.Seq!=proof.Seq+1 || s.Time-proof.Time is <=0 or >.3 ||
            !Trusted(s,true) || s.Last is not {Effect:"cast"} r || r.Seq!=proof.Seq || r.At!=proof.Time ||
            r.Command!=chosen.Command || s.Target!=r.Command.Id ||
            !s.Vitals!.Skills.Any(k=>k.Base==8921 && k.Rank==r.Command.Spell && k.CastMs==0) ||
            s.Units.Where(u=>u.Attacker && !u.Dead).ToArray() is not [var enemy] ||
            enemy.Id!=s.Target || !enemy.Dotted || !CanStep(s,enemy) || !Clear(s,enemy,proof.End)) return null;
        return new(Op.Kite,"короткий отрыв на перезарядке",Id:enemy.Id,Point:proof.End);
    }
}
