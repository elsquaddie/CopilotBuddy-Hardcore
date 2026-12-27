// Back up on a verified surface when the current stride is too short.
// The bridge still owns the live ray probes and all actual input.
internal sealed class JumpApproach
{
    private (Point back,Point exit,Point lip,string key,double start)? setup;
    private (int map,Point lip,double until)? recent;
    private bool forward;
    internal void Cancel(){setup=null;forward=false;}

    internal ActionPlan? Step(Snapshot s,Goal goal,Terrain map)
    {
        if(goal.Job is not (Job.HandIn or Job.PickUp or Job.Search or Job.Gather or Job.Trainer or Job.Vendor) ||
            !s.Calm || s.LinkRecovering || s.Ui.Pane!=Pane.None || s.Casting || s.Hp<80 ||
            s.Parking || s.Returning || s.Guarding || s.Vitals is {Rooted:true} or {Stunned:true} ||
            s.Travel is not {Active:false,Swimming:false,Outdoors:true,Grounded:true} ||
            s.Motion is {State:"jump-failed" or "jump-landed" or "jump-airborne" or "jump-pending"})
        { Cancel();return null; }
        if(setup is {} plan && (plan.key!=goal.Key || s.Time-plan.start is <0 or >3.5 ||
            s.Motion is {State:"blocked" or "stalled"} other && other.Start>plan.start+.01 ||
            s.Pos.Flat(plan.lip)>6 || Passage.Unsafe(s,plan.back) || Passage.Unsafe(s,plan.exit)))
        {Cancel();return null;}
        if(setup==null)
        {
            if(s.Motion is not {State:"blocked",Runway:Point exit,Obstacles.Length:>0} hit ||
                FieldProgress.Paused(s) || s.Time-hit.Start is <0 or >.4 ||
                exit.Flat(s.Pos) is <6 or >11 || Math.Abs(exit.Z-s.Pos.Z)>.95f ||
                !Pilot.Inside(s.Map,exit) || Passage.Unsafe(s,exit)) return null;
            var lip=hit.Obstacles.MinBy(p=>p.Flat(s.Pos));
            if(lip.Flat(s.Pos) is <.25f or >=1.95f || Passage.Clearance(lip,s.Pos,exit)>.85f ||
                recent is {} r && r.map==s.Map && s.Time<r.until && r.lip.Flat(lip)<6) return null;
            float d=exit.Flat(s.Pos);
            // A mesh seam under the obstacle need not be walkable. Require
            // a supported approach and a separate walkable landing strip.
            // The adapter still traces the full jump and the actual landing.
            Point far;
            try{far=map.Ground(lip.Toward(exit,1.8f));}catch(InvalidDataException){return null;}
            if(Math.Abs(far.Z-s.Pos.Z)>1.2f || !map.Straight(far,exit) || Passage.Unsafe(s,far)) return null;
            // The rear of a ramp can be a few inches lower than the lip.
            // Search short collinear strides with an unobstructed approach.
            foreach(float retreat in new[]{2.9f,2.5f,2.1f,3.35f})
            {
                var raw=new Point(s.Pos.X+(s.Pos.X-exit.X)*retreat/d,s.Pos.Y+(s.Pos.Y-exit.Y)*retreat/d,s.Pos.Z);
                Point back;
                try{back=map.Ground(raw);}catch(InvalidDataException){continue;}
                if(back.Flat(raw)>.25f || Math.Abs(back.Z-s.Pos.Z)>Math.Min(.82f,retreat*.32f) ||
                    !Pilot.Inside(s.Map,back) || !map.Straight(s.Pos,back) || Passage.Unsafe(s,back) ||
                    back.Distance(exit)>13.25f || Math.Abs(back.Z-exit.Z)>.9f ||
                    JumpWindow.RunUp(back.Flat(lip),back.Flat(lip),back.Flat(exit),false)<=0) continue;
                setup=(back,exit,lip,goal.Key,s.Time);
                break;
            }
            if(setup==null) return null;
            recent=(s.Map,lip,s.Time+25);
        }
        var p=setup.Value;
        if(!forward && s.Pos.Flat(p.back)>.65f)
            return new(Op.Walk,"отхожу для разбега",goal.Quest,goal.Id,p.back);
        forward=true;
        var order=new ActionPlan(Op.Walk,"разбег к проверенной точке приземления",goal.Quest,goal.Id,p.exit,JumpExit:p.exit);
        if(FieldSafety.Landing(s,order)) return order;
        Cancel();
        return null;
    }
}
