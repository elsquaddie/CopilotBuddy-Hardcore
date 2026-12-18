internal static class AdvisorOptionsTests
{
    private static void Check(bool condition,string message)
    {
        if(!condition) throw new InvalidDataException("Advisor options: "+message);
    }

    public static void Run()
    {
        var paths=new Pathfinder();
        var start=new Point(-2310,-527,-8);
        var here=paths.Map(start,start).Ground(start);
        var enemy=new Actor(42,99003,here with {X=here.X+3},8,Attacker:true,Hostile:true,Melee:true,Health:120);
        Ability moon=new(8921,8921,14,0,30),wrath=new(5176,5177,9,1800,30),heal=new(5185,5185,13,1500,40);
        var life=new Vital(180,200,[moon,wrath,heal],false,false,false,0,false,MaxHealth:172);
        var frame=new Snapshot(2,.2,here,Stage.Absent,Stage.Absent,[enemy],new(),Level:8,Mana:90,
            Combat:true,Vitals:life,Target:enemy.Id,Work:[],Last:new(1,new(Op.Focus,"",Id:42),"focus",.1));
        var control=new ActionPlan(Op.Cast,"правила",Id:42,Spell:moon.Rank);
        AdvisorOption[] Allowed(Snapshot s)=>AdvisorOptions.Allowed(s,control,paths);
        var choices=Allowed(frame);
        var baseline=choices.Single(o=>o.Id==AdvisorOptions.Key(control));
        Check(baseline.Command==control && baseline.FightAt==here && baseline.TargetAt==enemy.Pos && baseline.Step==null,
            "preserve the actual rules action and positions");
        Check(choices.Single(o=>o.Command.Spell==wrath.Rank).Command.Id==42 &&
            choices.Select(o=>o.Id).Distinct().Count()==choices.Length,"rank and unique action keys");
        foreach(var bad in new[]{frame with {Level=0},frame with {Blocked=true},frame with {Casting=true},frame with {Combat=false},
            frame with {Last=new(2,new(Op.Focus,"",Id:42),"focus",.1)},
            frame with {Vitals=life with {Gcd=true}},frame with {Vitals=life with {Silenced=true}},
            frame with {Vitals=life with {Mana=26}},frame with {Units=[enemy with {Sight=false}]},
            frame with {Units=[enemy with {Attacker=false}]},frame with {Units=[enemy with {Dead=true}]},
            frame with {Units=[enemy with {Pos=here with {X=here.X+31}}]},frame with {Units=[enemy,enemy]},
            frame with {Units=[enemy with {Pos=here with {Z=float.NaN}}]}})
            Check(Allowed(bad).Length==0,"untrusted control");
        Check(AdvisorOptions.Allowed(frame,control with {Spell=wrath.Base},paths).Length==0 &&
            AdvisorOptions.Allowed(frame,control with {Op=Op.Heal},paths).Length==0,"no rank guessing or healing override");
        Check(Allowed(frame with {Vitals=life with {Skills=[moon,heal]}}).All(o=>o.Command.Spell==moon.Rank),
            "unknown spell excluded");
        var other=enemy with {Id=43,Pos=here with {Y=here.Y+2}};
        var pair=frame with {Units=[other,enemy]};
        var targets=Allowed(pair);
        Check(targets.Length==4 && targets.All(o=>o.Step==null) && targets.Count(o=>o.Command.Id==43 && o.TargetAt==other.Pos)==2,
            "same entry, distinct live attackers");
        Check(Allowed(pair with {Vitals=life with {Mana=39}}).Length==0,"double healing reserve under pressure");
        var stride=choices.Single(o=>o.Step!=null);
        var step=stride.Step!.Value;
        var next=frame with {Seq=3,Time=.3,Last=new(2,stride.Command,"cast",.2),
            Units=[enemy with {Dotted=true,Hp=70,Health=84}],Vitals=life with {Mana=166,Gcd=true}};
        Check(AdvisorOptions.Follow(next,stride) is {Op:Op.Kite,Id:42} move &&
            move.Point==step && next.SafeEscape(step,false) && step.Flat(enemy.Pos)>=here.Flat(enemy.Pos)+3,
            "one verified step after instant cast");
        var ambush=other with {Attacker=false,Pos=step};
        foreach(var stale in new[]{next with {Seq=4},next with {Time=.6},next with {Last=null},
            next with {Target=43},next with {Last=new(2,control,"held",.2)},next with {Vitals=life},
            next with {Vitals=life with {Gcd=true,Rooted=true}},next with {Units=[enemy]},
            next with {Units=[..next.Units,other]},next with {Units=[..next.Units,ambush]}})
            Check(AdvisorOptions.Follow(stale,stride)==null,"recheck next frame and new aggro");
        Check(AdvisorOptions.Follow(next,baseline)==null,"rules do not force movement");
    }
}
