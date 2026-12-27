// Recorded inputs are probes, never outcomes for a different first action.
// A matching simulated receipt carries today's complete action identity.
internal static class FollowupTrials
{
    internal static void Run()
    {
        Pilot.UseLocalIndex();
        var rows=AutoSafetyReplayTests.Read("20261221-105724",23269,23273,23316,25398,25400,25452);
        bool all=true;
        foreach(var (open,start,finish) in new[]{(23269,23273,23316),(25398,25400,25452)})
        {
            var s=rows[open].Frame with {Last=null};
            var old=rows[open].Reply!.Action;
            var d=AutoSafetyReplayTests.Player(s);
            if(old.Quest>0) d.Agenda.Commit(s,old.Quest,"контрольный выстрел");
            var a=d.Step(s);
            if(old.GuardedSource!=0)
            {
                var enemy=s.Units.Single(u=>u.Id==old.Id);
                var estimate=BattleForecast.Estimate(s,enemy,CombatExperience.Empty(),true);
                Console.WriteLine($"guard frame={open} primary={d.Agenda.Primary} open={d.Agenda.WorkOpen(s,old.Quest)} rule={QuestEligibility.Load().RejectWork(s,old.Quest)} "+
                    $"guarded={FieldSafety.Guarded(s,old.Quest,old.GuardedSource,enemy)} canEngage={s.CanEngage(enemy,true,true)} "+
                    $"helpers={s.Neighbors(enemy)} oldAllowed={FieldSafety.Allowed(s,old)} forecast={BattleForecast.Refuse(s,enemy,estimate,true)} priority={d.Agenda.Priority}");
                // M01 sees six possible helpers here. The archived receipt
                // cannot be attached to the safe replacement. Isolate only
                // the same guard and its node for the continuation probe.
                if(s.Neighbors(enemy)==0 || FieldSafety.Allowed(s,old) || a.Id==enemy.Id && a.Op==Op.Cast ||
                    a.Op!=Op.Cast || !FieldSafety.Allowed(s,a) || d.Agenda.Primary!=old.Quest)
                    throw new InvalidDataException("Expected refusal of crowded guard and safe alternative");
                Console.WriteLine($"archive replacement={a.Op} newTarget={a.Id!=old.Id} retained={d.Agenda.Primary} variant=isolated");
                s=s with {Units=[enemy],Resources=[s.Resources!.Single(x=>x.Id==old.GuardedSource)],ForecastPositions=null};
                d=AutoSafetyReplayTests.Player(s);
                d.Agenda.Commit(s,old.Quest,"контрольный выстрел без помощников");
                a=d.Step(s);
            }
            bool accepted=a.Op==Op.Cast && a.Spell==old.Spell && a.Id==old.Id && a.GuardedSource==old.GuardedSource &&
                a.ExperiencePull==old.ExperiencePull && FieldSafety.Allowed(s,a);
            Console.WriteLine($"open={open} same={accepted} now={a.Op} spell={a.Spell}/{old.Spell} quest={a.Quest}/{old.Quest} "+
                $"match={a.Id==old.Id} link={s.LinkRecovering} reason={a.Reason}");
            if(!accepted){all=false;continue;}
            Snapshot Conditions(Snapshot frame)=>a.GuardedSource==0?frame:
                frame with {Units=[frame.Units.Single(u=>u.Id==a.Id)],Resources=s.Resources,ForecastPositions=null};
            var windup=Conditions(rows[start].Frame) with {Last=new(s.Seq,a,"cast",s.Time)};
            var during=d.Step(windup);
            var end=Conditions(rows[finish].Frame) with {Last=null};
            bool farOk=true;
            if(a.GuardedSource!=0)
            {
                var far=end.Units.Single(u=>u.Id==a.Id);
                farOk=!end.GuardInRange(far) && !far.Sight && d.Step(end).Op!=Op.Cast;
                end=end with {Seq=end.Seq+1,Time=end.Time+.04,Units=s.Units,Resources=s.Resources};
            }
            var blocked=d.Step(end with {Target=0});
            end=end with {Seq=end.Seq+1,Time=end.Time+.04};
            var next=d.Step(end);
            var same=next.Op==Op.Cast && next.Spell==a.Spell && next.Id==a.Id &&
                next.GuardedSource==a.GuardedSource && next.ExperiencePull==a.ExperiencePull && FieldSafety.Allowed(end,next);
            var ack=end with {Seq=end.Seq+1,Time=end.Time+.05,Last=new(end.Seq,next,"cast",end.Time)};
            var replay=same?d.Step(ack):null;
            var ok=same && during.Op==Op.Wait && farOk && blocked.Op!=Op.Cast && replay?.Op!=Op.Cast;
            Console.WriteLine($"finish={finish} ok={ok} windup={during.Op} farOK={farOk} noTarget={blocked.Op} "+
                $"after={next.Op} same={same} duplicate={replay?.Op==Op.Cast} guard={a.GuardedSource!=0} "+
                $"link={end.LinkRecovering} reason={next.Reason}");
            all&=ok;
        }
        if(!all) throw new InvalidDataException("Follow-up shot or invalid receipt");
    }
}
