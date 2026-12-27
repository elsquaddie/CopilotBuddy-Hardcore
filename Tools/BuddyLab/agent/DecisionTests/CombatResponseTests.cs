internal static class CombatResponseTests
{
    private static void Check(bool pass,string message)
    {
        if(!pass) throw new InvalidDataException("Combat response: "+message);
    }

    private static Director Auto()=>new(false,rite:true,autonomous:true){FieldQuests=true};
    private static readonly Ability Wrath=new(5176,5177,12,1500,30);
    private static readonly Ability Touch=new(5185,5186,14,1500,40);
    private static readonly Ability Hot=new(774,1058,12,0,40);

    private static Snapshot Fight()
    {
        var s=OpenAiStrategyTests.Scene();
        var foe=new Actor(15,17,s.Pos with {X=s.Pos.X+3},5,true,true,Melee:true,Health:85);
        return s with {Level=5,Combat=true,Units=[foe],Target=foe.Id,Form=0,
            Vitals=new(100,100,[Wrath,Touch,Hot],false,false,false,0,false,MaxHealth:140)};
    }

    private static Snapshot Next(Snapshot s,double dt=.1,ActionPlan? action=null,string effect="cast-rejected")=>
        s with {Time=s.Time+dt,Seq=s.Seq+1,Last=action==null?null:new(s.Seq,action,effect,s.Time+.01)};

    private static void Denials()
    {
        foreach(bool healing in new[]{false,true})
        foreach(var effect in new[]{"face","target","held","stale"})
        {
            var d=Auto();
            var s=Fight() with {Hp=healing?52:94};
            var first=d.Step(s);
            var retry=Next(s,.12,first,effect);
            var after=Next(retry,.12,d.Step(retry),effect);
            Check(d.Step(after).Spell==first.Spell,$"{effect} was counted as a failed {first.Op}");
        }
        foreach(bool healing in new[]{false,true})
        {
            var d=Auto();
            var s=Fight() with {Hp=healing?52:94};
            var first=d.Step(s);
            Check(first.Spell==(healing?Touch:Wrath).Rank,"unexpected first ability "+first);
            var n=Next(s,.12,first);
            var retry=d.Step(n);
            Check(retry.Spell==first.Spell,"must reevaluate one refusal");
            var changed=d.Step(Next(n,.12,retry));
            Check(healing?changed is {Op:Op.Heal,Spell:1058}:changed is {Op:Op.Melee,Id:15},
                "two refusals must switch on the next observation "+changed);
        }

        var frame=Fight();
        var owner=Auto();
        var attack=owner.Step(frame);
        var one=Next(frame,.11,attack,"stale");
        var two=Next(one,.11,owner.Step(one),"cast-rejected");
        Check(owner.Step(two).Op==Op.Cast,"discarded command counted as a refusal");
        var stalled=Auto();
        var sent=stalled.Step(frame);
        var delayed=Next(frame,.54,sent,"cast") with {Hp=98};
        var again=stalled.Step(delayed);
        var later=Next(delayed,.54,again,"cast") with {Hp=96};
        Check(stalled.Step(later).Op==Op.Melee,"issued commands masked stalled offense");
        var working=Auto();
        working.Step(frame);
        var started=Next(frame,.8,sent,"cast") with {Casting=true,Vitals=frame.Vitals! with {CastingId=Wrath.Rank}};
        Check(working.Step(started).Op==Op.Wait,"actual attack ignored");
        var cooldown=Next(started,.3) with {Casting=false,Hp=93,Vitals=frame.Vitals! with {Gcd=true}};
        Check(working.Step(cooldown).Op==Op.Wait,"ignored observed GCD after starting attack");
        Check(working.Step(Next(cooldown,1.1) with {Hp=92}).Op==Op.Wait,"abandoned actual GCD under fire");
    }

    private static void LostTarget()
    {
        var fight=Fight();
        var shooter=fight.Units.Single() with {Melee=false,Pos=fight.Pos with {X=fight.Pos.X+38}};
        var bystander=shooter with {Id=28,Attacker=false,Pos=fight.Pos with {X=fight.Pos.X+5}};
        foreach(bool hidden in new[]{false,true})
        {
            var d=Auto();
            var s=fight with {Units=hidden?[bystander]:[shooter,bystander],Target=hidden?0:shooter.Id};
            var initial=d.Step(s);
            Check(initial.Op==Op.Wait,"invented a target or path");
            var n=Next(s,.4) with {Hp=93};
            Check(d.Step(n).Op==Op.Wait,"early escalation");
            var danger=Next(n,.65) with {Hp=80};
            var answer=d.Step(danger);
            Check(answer is {Op:Op.Heal,Id:0} && FieldSafety.Allowed(danger,answer),
                "no self-defense against a distant or missing attacker "+answer);
        }
        var untracked=Fight() with {Units=[bystander],Target=0,Hp=37};
        Check(Auto().Defend(untracked) is {Op:Op.Heal,Id:0},"healing without video or target");
    }

    private static void RealDelay()
    {
        var s=Fight();
        var d=Auto();
        var stunned=s with {Moving=true,Vitals=s.Vitals! with {Stunned=true}};
        Check(d.Step(stunned).Op==Op.Wait,"movement while stunned");
        var freed=Next(s,.04);
        Check(d.Step(freed).Op==Op.Cast,"missed first frame after stun");
        var gcd=Next(freed,.05) with {Vitals=s.Vitals! with {Gcd=true}};
        Check(d.Step(gcd).Op==Op.Wait,"GCD ignored");
        Check(d.Step(Next(gcd,.12) with {Vitals=s.Vitals}).Op==Op.Cast,"false post-GCD delay");
        var cooldown=s with {Vitals=s.Vitals! with {Skills=[Wrath with {CooldownMs=700,CooldownAt=s.Time},Touch]}};
        Check(Auto().Step(cooldown).Op==Op.Melee,"spurious spell during measured cooldown");
        var direct=s with {Casting=true,Hp=31,Vitals=s.Vitals! with {CastingId=Touch.Rank}};
        Check(Auto().Step(direct).Op==Op.Wait,"interrupted useful heal");
        Check(Auto().Step(direct with {Vitals=s.Vitals! with {CastingId=Wrath.Rank}}).Op==Op.CancelCast,
            "offensive cast blocks emergency heal");
    }

    private static void Windows()
    {
        foreach(var pane in new[]{Pane.None,Pane.Gossip,Pane.Offer,Pane.Loot,Pane.Merchant,Pane.Trainer})
        {
            var frame=Fight() with {Ui=new(pane),Hp=50};
            var first=Auto().Step(frame);
            Check(first.Op==Op.Heal && FieldSafety.Allowed(frame,first),"first blow through "+pane);
        }
        var s=Fight() with {Target=0};
        var director=Auto();
        var target=director.Step(s);
        Check(target.Op==Op.Focus,"defensive focus");
        var n=Next(s,.12,target,"held");
        var retry=director.Step(n);
        var fresh=Next(n,.12,retry,"held") with {Hp=74};
        Check(director.Step(fresh).Op!=Op.Focus,"target selection monopolized defense");
        Check(director.Step(fresh).Op==Op.Wait,"duplicate frame");
        var dialog=Auto();
        dialog.Step(Fight() with {Ui=new(Pane.Offer,81)});
        Check(dialog.Step(Next(Fight()) with {Combat=false,Units=[]}).Op==Op.Wait,
            "transaction resumed before fresh evidence");
    }

    private static void Observation()
    {
        var s=Fight();
        var d=Auto();
        var frame=s with {Vitals=s.Vitals! with {Skills=[]},AutoAttacking=true};
        Check(d.Step(frame).Op==Op.Wait,"restarted active melee");
        var off=Next(frame) with {AutoAttacking=false};
        Check(d.Step(off).Op==Op.Melee,"failed to resume lost melee");
        var source=s.Units[0] with {Id=77};
        var two=s with {HitBy=77,MobHitAt=s.Time,Units=[s.Units[0],source]};
        var pair=Auto();
        var protection=pair.Step(two);
        Check(protection.Op==Op.Heal && protection.Spell==Hot.Rank && protection.Id==0,"pair must protect self first");
        Check(pair.Step(Next(two,1.6,protection,"heal") with {Vitals=two.Vitals! with {Hot=true},MobHitAt=s.Time+1.6}) is
            {Op:Op.Focus,Id:77},"observed source lost to selected target");
        var owner=Auto();
        var prior=s with {Combat=false,Target=0,Units=[],Guarding=true};
        owner.Defend(prior);
        var unexplained=Next(prior) with {Guarding=false,Hp=80,Units=[source with {Attacker=false}]};
        Check(owner.Step(unexplained).Op==Op.Wait,"unexplained loss must preempt ordinary activity");
        var far=source with {Melee=false,Sight=false,Pos=s.Pos with {X=s.Pos.X+37}};
        var first=s with {Units=[far],Target=far.Id};
        var response=Auto();
        response.Step(first);
        var lost=Next(first,.6) with {Units=[],Hp=92};
        response.Step(lost);
        var next=Next(lost,.5) with {Units=[far with {Id=55}],Hp=78,Target=0};
        Check(response.Step(next).Op==Op.Heal,"changing or losing a target reset the response clock");
        var emergency=Auto();
        emergency.Step(first);
        Check(emergency.Step(Next(first,.1) with {Hp=44}) is {Op:Op.Heal,Spell:1058},
            "next blow is faster than the cast");
        var firstHit=Auto();
        firstHit.Defend(prior);
        Check(firstHit.Step(Next(first,.1) with {Hp=44}) is {Op:Op.Heal,Spell:1058},
            "dropped first hit between calm and combat");
    }

    private static void StompResponse()
    {
        foreach(string outcome in new[]{"covered","missed","add","rejected"})
        {
            var d=Auto();
            var s=Fight() with {Hp=79};
            var life=s.Vitals! with {StompReady=true,Skills=[Wrath,Touch,Hot,new(20549,20549,0,500,0)]};
            d.Step(s);
            var hit=Next(s) with {Hp=54,Vitals=life};
            var guard=d.Step(hit);
            Check(guard.Op==Op.Stomp,"missing control on a second melee target");
            var foe=s.Units[0];
            var read=Next(hit,.1,guard,outcome=="rejected"?"cast-rejected":"stomp") with {Vitals=s.Vitals};
            var first=d.Step(read);
            if(outcome=="rejected")
            {
                Check(first is {Op:Op.Heal,Spell:1058},"waiting for a rejected stomp");
                continue;
            }
            var after=Next(read,outcome=="missed"?1.25:.65) with
            {
                Units=outcome switch
                {
                    "missed"=>[foe],
                    "add"=>[foe with {Stunned=true},foe with {Id=90}],
                    _=>[foe with {Stunned=true}]
                }
            };
            var action=d.Step(after);
            Check(action.Op==Op.Heal && action.Spell==(outcome=="covered"?Touch:Hot).Rank,
                $"stomp {outcome} chose {action.Op} {action.Spell}");
        }
    }

    private static void Trail()
    {
        var s=Fight() with {Units=[],Target=0,Mana=0,Vitals=Fight().Vitals! with {Mana=0,Skills=[]}};
        var map=new Terrain(Paths.Maps,s.Pos,s.Pos,s.Map);
        var here=map.Ground(s.Pos);
        var old=Enumerable.Range(0,12).Select(i=>here with {X=here.X+6*MathF.Cos(i),Y=here.Y+6*MathF.Sin(i)})
            .Select(p=>EscapeRoute.Walkable(map,here,p)).First(p=>p.HasValue)!.Value;
        var quiet=s with {Combat=false,Pos=old};
        var start=Next(quiet) with {Combat=true,HitBy=77,MobHitAt=s.Time+.1,Pos=here};
        var fresh=Next(start,1.05);
        Director Prior()
        {
            var d=Auto();
            d.Defend(quiet);
            d.Step(start);
            return d;
        }
        var action=Prior().Step(fresh);
        Check(action is {Op:Op.Escape,Id:0,Point:Point p,TrailOrigin:Point origin} && origin==old &&
            fresh.SafeTrailEscape(p,origin) && FieldSafety.Allowed(fresh,action),"missing checked trail exit "+action);
        Check(Prior().Defend(fresh).Op!=Op.Escape,"movement while blind");
        Check(Prior().Step(fresh with {Time=s.Time+9,MobHitAt=s.Time+8}).Op!=Op.Escape,"stale trail");
        Check(Prior().Step(fresh with {MobHitAt=-1,Hp=85}).Op!=Op.Escape,"inferred source from HP");
        Check(Prior().Step(fresh with {Vitals=s.Vitals! with {Rooted=true}}).Op!=Op.Escape,"movement while rooted");
        var shooter=Fight().Units[0];
        var far=shooter with {Pos=here with {X=here.X+39},Melee=false};
        var d=Auto();
        var known=start with {HitBy=far.Id,Units=[far],Target=far.Id};
        d.Step(known);
        var retreat=d.Step(Next(known,1.05) with {Hp=91});
        Check(retreat is {Op:Op.Escape,Point:Point escape} && known.SafeEscape(escape) && d.Retiring,
            "ranged fire did not start a sustained safe retreat "+retreat);
        Check(d.Defend(Next(known,1.2) with {Hp=88,View=null}).Op is not (Op.Escape or Op.Walk or Op.Kite),
            "continued maneuvering without video");
    }

    private static void Interruptions()
    {
        var s=Fight();
        foreach(int spell in new[]{3365,8690,7620})
        {
            var busy=s with {Casting=true,Fishing=spell==7620?new(7620,0,false,0):null,
                Vitals=s.Vitals! with {CastingId=spell}};
            var action=Auto().Step(busy);
            Check(action.Op==Op.CancelCast && action.Spell==spell && FieldSafety.Allowed(busy,action),
                "recognized non-combat cast blocks first response "+spell);
            var blind=Auto().Defend(busy);
            // Independent directors allocate different arrays for identical life events.
            Check(System.Text.Json.JsonSerializer.Serialize(blind)==System.Text.Json.JsonSerializer.Serialize(action) &&
                FieldSafety.DefenseAllowed(busy,blind),"restricted cancellation "+spell);
            var healed=Next(busy) with {Vitals=s.Vitals! with {CastingId=Touch.Rank}};
            Check(!FieldSafety.Allowed(healed,action) && !FieldSafety.DefenseAllowed(healed,action) &&
                !ExecutionLane.Current(busy,healed,new(busy.Seq,action with {TelemetryDefense=true},1)),
                "changed cast must invalidate cancellation");
            Check(!FieldSafety.Allowed(busy with {Combat=false,Units=[]},action),"lost threat");
        }
        foreach(int spell in new[]{0,5173,Touch.Rank,8936,20549,7620})
        {
            var busy=s with {Casting=true,Vitals=s.Vitals! with {CastingId=spell}};
            Check(Auto().Step(busy).Op==Op.Wait && !FieldSafety.Allowed(busy,new(Op.CancelCast,"",Spell:spell)),
                "unverified or useful cast "+spell);
        }
        var file=Path.Combine(Paths.Root,"datasets","agent","field-20261220-062542.jsonl");
        var recorded=FieldRow.Read(FieldReview.Lines(file).First(l=>l.Contains("\"CastingId\":3365"))).Frame;
        Check(recorded.Casting && !recorded.Combat &&
            Auto().Step(recorded with {Combat=true,Last=null}) is {Op:Op.CancelCast,Spell:3365},
            "observed object cast with inserted threat");
        Console.WriteLine($"Recorded object cast {recorded.Seq}, simulated threat");
    }

    private static void MeasuredSolo()
    {
        ActionPlan Choose(int lastHp,double interval)
        {
            var player=Auto();
            var start=Fight();
            ActionPlan action=new(Op.Wait,"initial");
            for(int i=0;i<=4;i++)
            {
                // Each target-health change confirms damage. Two ordinary
                // incoming swings, then a choice with time for one more cast.
                int hp=i==4?lastHp:72-(i/2)*8;
                var state=start with {Seq=start.Seq+i,Time=start.Time+i*interval/2,Hp=hp,
                    Units=[start.Units[0] with {Hp=80-i*10,Health=80-i*10}]};
                action=player.Step(state);
            }
            return action;
        }
        Check(Choose(56,2).Op==Op.Cast,"stable single opponent healed above half");
        Check(Choose(50,2).Op==Op.Heal,"late heal at half");
        Check(Choose(56,.55).Op==Op.Heal,"rapid incoming damage treated as slow swings");
    }

    internal static void Run()
    {
        Pilot.UseLocalIndex();
        Denials();
        MeasuredSolo();
        LostTarget();
        RealDelay();
        Windows();
        Observation();
        StompResponse();
        Trail();
        Interruptions();
        Console.WriteLine("Combat response checks passed");
    }
}
