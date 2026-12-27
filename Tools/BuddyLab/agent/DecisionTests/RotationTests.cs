internal static class RotationTests
{
    private static readonly Point Origin=new(-2598.6f,-711.51f,-6.49f);
    private static readonly Ability Wrath=new(5176,5177,10,1700,30,RequiredForm:0);
    private static readonly Ability Touch=new(5185,5186,20,2000,40,RequiredForm:0);
    private static readonly Ability Moon=new(8921,8924,14,0,30,RequiredForm:0);
    private static readonly Ability Hot=new(774,1058,12,0,40,RequiredForm:0);
    private static readonly Ability Stomp=new(20549,20549,0,500,8);
    private static readonly Ability[] Book=[Wrath,Touch,Moon,Hot,Stomp];
    private static Snapshot Scene(int health=240)
    {
        Actor target=new(11,91,Origin with {X=Origin.X+3},9,Attacker:true,Hostile:true,
            Melee:true,Health:health,KnownMelee:true);
        return new(1,10,Origin,Stage.Absent,Stage.Absent,[target],new(),Level:10,Hp:96,Mana:90,
            Combat:true,Target:target.Id,Form:0,Journal:[],Sources:[],Completed:[],Work:[],
            Vitals:new(180,200,Book,false,false,true,0,false,Mark:true,MaxHealth:250,StompReady:true),
            View:new(2,30,10,0,0,0,0,0,0,false)){HealthPoints=240};
    }

    private static Snapshot Spells(Snapshot s,params Ability[] book)=>s with {Vitals=s.Vitals! with {Skills=book}};
    private static Snapshot Mana(Snapshot s,int mana)=>s with {Vitals=s.Vitals! with {Mana=mana},Mana=mana/2};

    private static ActionPlan Attack(Snapshot frame)
    {
        var druid=new Druid();
        var enemy=druid.Threat(frame)!;
        return druid.Fight(frame,enemy,true);
    }

    private static void Expect(bool ok,string label)
    {
        if(!ok) throw new InvalidDataException(label);
    }

    private static void Order(Snapshot s,ActionPlan a,Op op,int spell=0)
    {
        Expect(a.Op==op && a.Spell==spell,$"expected {op}/{spell}, got {a.Op}/{a.Spell}");
        Expect(FieldSafety.Allowed(s,a),"action failed safety");
        if(a.Op is Op.Cast or Op.Heal or Op.Stomp)
            Expect(FieldBook.Check(s,a)=="candidate","executor rejected "+FieldBook.Check(s,a));
    }

    private static void RankAndForm(Action<string,Action> check)
    {
        var scene=Scene();
        var v=scene.Vitals!;
        var s=Spells(scene,Wrath,Touch);
        foreach(var k in new[]{Wrath,Wrath with {Rank=5176}})
            check($"rank {k.Rank}",()=>{var f=Spells(s,k,Touch);Order(f,Attack(f),Op.Cast,k.Rank);});
        var malformed=new (string label,Ability spell)[]
        {
            ("no rank",Wrath with {Rank=0}),("unlearned",Wrath with {Ready=false}),
            ("other form",Wrath with {RequiredForm=1}),("negative price",Wrath with {Cost=-1}),
            ("bad time",Wrath with {CastMs=-1}),("instant wrath",Wrath with {CastMs=0}),
            ("short range",Wrath with {Range=2}),("unbounded range",Wrath with {Range=float.PositiveInfinity}),
            ("cooling",Wrath with {CooldownMs=400,CooldownAt=s.Time}),
            ("stale cooldown",Wrath with {CooldownMs=400,CooldownAt=double.NaN})
        };
        foreach(var (label,k) in malformed)
            check(label,()=>{var f=Spells(s,k,Touch);Order(f,Attack(f),Op.Melee);});
        foreach(var (label,f) in new[]{
            ("unknown form",s with {Form=null}),("unsupported form",s with {Form=5}),
            ("shifted legacy book",Spells(s with {Form=5},Wrath with {RequiredForm=null},Touch)),
            ("rank collision",Spells(s,Wrath,Touch with {Rank=Wrath.Rank})),
            ("family collision",Spells(s,Wrath,Wrath with {Rank=5176},Touch)),
            ("exact reserve less one",Mana(s,29)),("oom",Mana(s,0)),
            ("heal cooling reserve",Mana(Spells(s,Wrath,Touch with {CooldownMs=600,CooldownAt=s.Time}),29))})
            check(label,()=>Order(f,Attack(f),Op.Melee));
        check("exact reserve",()=>{var f=Mana(s,30);Order(f,Attack(f),Op.Cast,Wrath.Rank);});
        check("global cooldown",()=>{var f=scene with {Vitals=v with {Gcd=true}};Order(f,Attack(f),Op.Wait);});
        check("group reserve",()=>Expect(Druid.GroupReserve(v)==52 && Druid.GroupReserve(v with {Hot=true})==40,
            "wrong HoT accounting"));
        check("mana alone cannot activate form",()=>{var f=s with {Form=5,Hp=38};
            Expect(new Druid().Recover(f,true)==null && Attack(f).Op==Op.Melee,"cast while shifted");});
    }

    private static void Timing(Action<string,Action> check)
    {
        var s=Scene();
        var foe=s.Units.Single();
        check("moonfire long",()=>Order(s,Attack(s),Op.Cast,Moon.Rank));
        check("moonfire short",()=>{var f=Scene(23);Order(f,Attack(f),Op.Cast,Wrath.Rank);});
        check("active dot",()=>{var f=s with {Units=[foe with {Dotted=true}]};Order(f,Attack(f),Op.Cast,Wrath.Rank);});
        check("finish while direct heal is slower",()=>{
            var f=s with {Hp=49,Units=[foe with {Hp=5,Health=7,Melee=false,Pos=Origin with {X=Origin.X+12}}]};
            var d=new Druid();
            var enemy=d.Threat(f)!;
            var a=d.Finish(f,enemy)??d.Recover(f,true)??d.Fight(f,enemy,true);
            Order(f,a,Op.Cast,Moon.Rank);
        });
        check("moving mobile heal",()=>{
            var f=s with {Hp=41,Moving=true};
            var d=new Druid();
            d.Threat(f);
            Order(f,d.Recover(f,true)!,Op.Heal,Hot.Rank);
        });
        check("do not refresh hot",()=>{
            var f=s with {Hp=41,Vitals=s.Vitals! with {Hot=true}};
            var d=new Druid();
            d.Threat(f);
            Order(f,d.Recover(f,true)!,Op.Heal,Touch.Rank);
        });
    }

    private static void Forecasts(Action<string,Action> check)
    {
        var s=Scene(120);
        var target=s.Units.Single();
        var memory=CombatExperience.Empty();
        Forecast Estimate(Snapshot f)=>BattleForecast.Estimate(f,target,memory);
        check("forecast rank and wounded floor",()=>{
            var f=Estimate(s);
            var slow=Estimate(Spells(s,Wrath with {CastMs=2200},Touch,Moon,Hot,Stomp));
            var price=Estimate(Spells(s,Wrath with {Cost=13},Touch,Moon,Hot,Stomp));
            Expect(f.Seconds<slow.Seconds && f.Mana<price.Mana && f.Reserve==32 && price.Reserve==32,
                "time, price or reserve ignored");
            var wound=target with {Hp=18,Health=18};
            var safety=BattleForecast.Estimate(s,wound,memory);
            Expect(safety.Seconds>=2*BattleForecast.CastTime(Wrath) &&
                BattleForecast.ExpectedDuration(s,wound,safety)==BattleForecast.CastTime(Wrath),"wounded target floor");
            Console.WriteLine($"forecast seconds={f.Seconds:F1}->{slow.Seconds:F1} mana={f.Mana}->{price.Mana} reserve={f.Reserve} "+
                $"wounded={BattleForecast.ExpectedDuration(s,wound,safety):F2}/{safety.Seconds:F1}");
        });
        check("forecast rejects missing rank",()=>{
            foreach(var f in new[]{Spells(s,Touch),Spells(s,Wrath with {Ready=false},Touch),
                Spells(s,Wrath with {Range=0},Touch),s with {Form=5}})
                Expect(Estimate(f).Refusal(f)==PullAdmission.Missing,"voluntary pull without executable rank");
        });
        check("group active HoT charged once",()=>{
            var mate=target with {Id=12,Entry=95};
            var attack=new ActionPlan(Op.Cast,"quoted",Id:target.Id,Spell:Wrath.Rank,
                Forecast:new(9,22,40,52,.1,1,0,target.Health));
            var d=new Druid();
            d.Sent(s,new(1,attack,"cast",s.Time));
            var f=s with {Units=[target,mate],Time=s.Time+2,Vitals=s.Vitals! with {Hot=true}};
            d.Threat(f);
            var enough=Mana(f,50);
            Order(enough,d.Fight(enough,target,true),Op.Cast,Wrath.Rank);
            var shortByOne=Mana(f,49);
            Order(shortByOne,d.Fight(shortByOne,target,true),Op.Melee);
            var expired=enough with {Vitals=enough.Vitals! with {Hot=false}};
            Order(expired,d.Fight(expired,target,true),Op.Melee);
            Expect(Estimate(enough).Reserve+Hot.Cost==Estimate(expired).Reserve,"forecast charged active HoT");
        });
        check("receipt delay changes useful tick horizon",()=>{
            var frame=Scene(114);
            var action=new ActionPlan(Op.Cast,"previous",Id:target.Id,Spell:Wrath.Rank);
            Snapshot Lag(int ms)=>frame with {Last=new(0,action,"cast",frame.Time-.1,ms)};
            Order(Lag(50),Attack(Lag(50)),Op.Cast,Wrath.Rank);
            Order(Lag(240),Attack(Lag(240)),Op.Cast,Moon.Rank);
        });
        check("measured decline outruns ticks",()=>{
            var d=new Druid();
            var first=Scene();
            d.Threat(first);
            d.Threat(first with {Time=first.Time+.2});
            d.Threat(first with {Time=first.Time+1});
            var f=first with {Time=first.Time+1.9,Units=[first.Units[0] with {Hp=66,Health=158}]};
            var foe=d.Threat(f)!;
            Order(f,d.Fight(f,foe,true),Op.Cast,Wrath.Rank);
        });
    }

    private static void Execution(Action<string,Action> check)
    {
        var s=Scene();
        var a=Attack(s);
        var target=s.Units.Single();
        Snapshot Next(Snapshot f)=>f with {Seq=s.Seq+1,Time=s.Time+.1};
        check("fresh command once",()=>Expect(AutoTargets.Calls(s,Next(s),a)==1,"fresh spell blocked"));
        foreach(var (label,f) in new[]{
            ("rank replaced",Spells(s,Wrath,Touch,Moon with {Rank=8921},Hot,Stomp)),
            ("cost replaced",Spells(s,Wrath,Touch,Moon with {Cost=19},Hot,Stomp)),
            ("windup replaced",Spells(s,Wrath,Touch,Moon with {CastMs=1500},Hot,Stomp)),
            ("range replaced",Spells(s,Wrath,Touch,Moon with {Range=29},Hot,Stomp)),
            ("form changed",s with {Form=5}),("spent mana",Mana(s,13)),
            ("reserve depleted",Mana(s,32)),
            ("duplicate rank",Spells(s,Wrath,Touch,Moon,Hot with {Rank=Moon.Rank},Stomp)),
            ("cooldown appeared",s with {Vitals=s.Vitals! with {Gcd=true}}),
            ("aura appeared",s with {Units=[target with {Dotted=true}]}),
            ("moved out",s with {Units=[target with {Pos=Origin with {X=Origin.X+31}}]}),
            ("target lost",s with {Units=[]})})
            check("dispatch "+label,()=>Expect(AutoTargets.Calls(s,Next(f),a)==0,"obsolete command issued"));
        check("healing price drift at dispatch",()=>{
            var exact=Mana(Spells(s,Wrath,Touch),30);
            var quote=Attack(exact);
            var changed=Next(Spells(exact,Wrath,Touch with {Cost=21}));
            Expect(quote.Op==Op.Cast && Attack(changed).Op==Op.Melee &&
                AutoTargets.Calls(exact,Next(exact),quote)==1 && AutoTargets.Calls(exact,changed,quote)==0,
                "old attack spent new healing reserve");
        });
        foreach(int mana in new[]{50,49})
            check($"fresh roots block old damage {mana}",()=>{
                var both=Mana(s with {Units=[target,target with {Id=22}],Vitals=s.Vitals! with {Hot=true}},mana);
                var quote=Attack(both);
                var held=Next(both with {Units=[target with {Rooted=true},both.Units[1]]});
                Expect(quote.Id==target.Id && quote.Op==(mana==50?Op.Cast:Op.Melee) && Attack(held).Id==22 &&
                    AutoTargets.Calls(both,Next(both),quote)==1 && AutoTargets.Calls(both,held,quote)==0,
                    "would break newly acquired control");
            });
        check("HoT expires before dispatch",()=>{
            var both=Mana(s with {Units=[target,target with {Id=22}],Vitals=s.Vitals! with {Hot=true}},50);
            var quote=Attack(both);
            var expired=Next(both with {Vitals=both.Vitals! with {Hot=false}});
            Expect(quote.Op==Op.Cast && Attack(expired).Op==Op.Melee &&
                AutoTargets.Calls(both,Next(both),quote)==1 && AutoTargets.Calls(both,expired,quote)==0,
                "old attack used stale HoT credit");
        });
        check("own cast only",()=>{
            foreach(bool stale in new[]{false,true})
            {
                var d=new Director(false,rite:true,autonomous:true){FieldQuests=true};
                var shot=d.Step(s);
                Expect(shot.Op==Op.Cast,"missing opener");
                var ack=Next(s) with {Last=new(1,shot,stale?"stale":"cast",s.Time+.05)};
                Expect(d.Step(ack).Op==(stale?Op.Cast:Op.Wait),"wrong ownership or dropped command");
            }
        });
        check("interrupt direct cast",()=>{
            var d=new Druid();
            var f=s with {Hp=40,Casting=true,Vitals=s.Vitals! with {CastingId=Wrath.Rank}};
            var cancel=d.DuringCast(f);
            Expect(cancel.Op==Op.CancelCast && cancel.Spell==Wrath.Rank && FieldSafety.Allowed(f,cancel),
                "missing attack cancellation");
            var heal=f with {Vitals=f.Vitals! with {CastingId=Touch.Rank}};
            Expect(d.DuringCast(heal).Op==Op.Wait,"interrupted own protection");
        });
    }

    private static void Boundaries(Action<string,Action> check)
    {
        var s=Scene();
        var foe=s.Units.Single();
        check("incomplete field book",()=>{
            var empty=s with {Vitals=null,CanHeal=true,Hp=45};
            var d=new Druid();
            d.Threat(empty);
            Expect(d.Recover(empty,true)==null && d.Fight(empty,foe,true).Op==Op.Melee,
                "invented a rank in a field snapshot");
        });
        check("no melee opener",()=>{
            var neutral=foe with {Attacker=false,Hostile=false};
            var f=Mana(s with {Combat=false,Units=[neutral]},0);
            Expect(new Druid().Fight(f,neutral,false).Op==Op.Wait,"voluntary melee without a quote");
        });
        check("conditional melee stop",()=>{
            var active=Mana(s with {AutoAttacking=true},0);
            Order(active,Attack(active),Op.Wait);
            var lost=active with {AutoAttacking=false};
            Order(lost,Attack(lost),Op.Melee);
        });
        check("unsupported form no power substitution",()=>{
            var shifted=s with {Form=5};
            foreach(int family in new[]{5176,5185,8921,774,20549})
                Expect(new CombatBook(shifted).Ready(family)==null,"unsupported form admitted "+family);
        });
        check("overdue forecast and in-flight attack",()=>{
            var unit=foe with {Health=50,Hp=49};
            var f=s with {Hp=69,Casting=true,Units=[unit],Vitals=s.Vitals! with {CastingId=Wrath.Rank,Gcd=true}};
            bool Abandon(Snapshot frame,double ago=1.2)
            {
                var d=new Druid();
                var action=new ActionPlan(Op.Cast,"wrath",Id:foe.Id,Spell:Wrath.Rank);
                var opening=action with {Forecast=new(3,35,50,32,.1,0,0,100)};
                d.Sent(frame,new(1,opening,"cast",frame.Time-8));
                d.Sent(frame,new(2,action,"cast",frame.Time-ago));
                d.Disengage(frame,d.Threat(frame),true);
                return d.Retreating;
            }
            Expect(!Abandon(f),"abandoned a safe shot before impact");
            Expect(Abandon(f with {Hp=38}) && Abandon(Mana(f,39)) && Abandon(f,3) &&
                Abandon(f with {Target=0}) && Abandon(f with {Units=[unit with {Elite=true}]}) &&
                Abandon(f with {Units=[unit with {Health=240,Hp=98}]}) &&
                Abandon(f with {Signals=[new(Wrath.Rank,null,"interrupted")]}),"unsafe cast grace");
        });
        check("control target restrictions",()=>{
            var root=new Ability(339,339,12,1500,30,RequiredForm:0);
            var helper=foe with {Id=22,Entry=92,Melee=false,Pos=Origin with {X=Origin.X+16}};
            var both=Spells(s,Wrath,Touch,root) with {Units=[foe,helper],Travel=new(true,true,false,false,false,0,0,0,0,0)};
            ActionPlan? Split(Snapshot f)
            {
                var d=new Druid();
                d.Threat(f);
                return d.SplitPair(f,foe);
            }
            var order=Split(both);
            Expect(order is {Op:Op.Cast,Id:22,Spell:339},"missing valid defensive root");
            foreach(var other in new[]{helper with {RootImmune=true},helper with {Ranged=true},
                helper with {Dotted=true},helper with {Sight=false}})
            {
                var f=both with {Units=[foe,other]};
                Expect(Split(f)==null && AutoTargets.Calls(both,f with {Seq=f.Seq+1,Time=f.Time+.1},order!)==0,
                    "invalid root delivered");
            }
            Expect(Split(both with {Travel=both.Travel! with {Outdoors=false}})==null,"indoor roots");
        });
        check("hold focus without an opening plan",()=>{
            var other=foe with {Id=22,Entry=93};
            var f=Spells(s,Wrath,Touch,new(339,339,12,1500,30,RequiredForm:0)) with {Units=[foe,other]};
            var d=new Druid();
            Expect(d.Threat(f)?.Id==foe.Id,"initial focus changed");
            d.Sent(f,new(f.Seq,new(Op.Cast,"root",Id:other.Id,Spell:339),"cast",f.Time));
            var switched=f with {Seq=2,Time=f.Time+.2,Target=other.Id,HitBy=other.Id,MobHitAt=f.Time+.15};
            Expect(d.Threat(switched)?.Id==foe.Id,"focus lost while waiting for roots");
            Expect(d.Threat(switched with {Units=[foe,other with {Rooted=true}]})?.Id==foe.Id,
                "focus lost on aura");
            Expect(d.Threat(switched with {Units=[other]})?.Id==other.Id,"failed to switch after kill");
        });
    }

    // Keep the planner's actual prehistory: starting a new Director here
    // would turn a committed fight into an unplanned +2 attacker. TrialWorld
    // uses fresh unit IDs and a clock starting at zero. Translate only at
    // this in-memory boundary, never in the production receipt matcher.
    private static void Fork(List<Snapshot> history,ActionPlan choice)
    {
        var s=history[^1];
        var trial=GroupTrials.FromSnapshot(s);
        var data=new TrialData(trial,new([],[],[],[]),[],new([]));
        var world=new TrialWorld(data,551,new()){PeriodicDamage=true,TrialForm=s.Form};
        world.RestoreFight(s,0,1);
        var d=AutoSafetyReplayTests.Player(history[0]);
        ActionPlan? a=null;
        foreach(var past in history) a=d.Step(past);
        Expect(a!=null && CommandMatch.Same(a,choice),"fork history changed");
        var now=world.Observe(0);
        var original=s.Units.Where(u=>!u.Dead && (u.Hostile || u.Attacker)).ToArray();
        var synthetic=now.Units;
        Expect(synthetic.Length==original.Length && original.Zip(synthetic).All(p=>
            p.First.Entry==p.Second.Entry && p.First.Pos==p.Second.Pos),"ambiguous fork actors");
        var toWorld=original.Zip(synthetic).ToDictionary(p=>p.First.Id,p=>p.Second.Id);
        var toSource=original.Zip(synthetic).ToDictionary(p=>p.Second.Id,p=>p.First.Id);
        toWorld[0]=toSource[0]=0;
        int tick=0;
        string last="";
        while(tick<600 && !world.Dead && !world.Won)
        {
            var order=a! with {Id=toWorld[a!.Id]};
            var effect=world.Apply(now,order);
            string actual=$"{order.Op}/{order.Spell} {effect}";
            if(Environment.GetEnvironmentVariable("ROTATION_TRACE")=="1" && last!=actual)
                Console.WriteLine($"forkTrace={s.Seq} t={now.Time:F1} hp={now.Hp} mana={now.Vitals!.Mana} "+
                    $"mob={now.Units.FirstOrDefault(u=>u.Attacker)?.Health} moving={now.Moving} cast={now.Casting} "+
                    $"gcd={now.Vitals.Gcd} retreat={d.Retiring} {actual} {order.Reason}");
            last=actual;
            world.RecordCombat(now,order,d.Retiring,effect);
            world.Advance(++tick*.1,.1);
            now=world.Observe(tick);
            if(world.Dead || world.Won) break;
            var observed=now with
            {
                Time=s.Time+now.Time,Seq=s.Seq+now.Seq,Target=toSource[now.Target],
                Units=now.Units.Select(u=>u with {Id=toSource[u.Id]}).ToArray(),
                Last=now.Last is {} r?r with {Seq=s.Seq+r.Seq,At=s.Time+r.At,Command=a}:null
            };
            a=d.Step(observed);
        }
        Console.WriteLine($"fork={s.Seq} first={choice.Op}/{choice.Spell} won={world.Won} killed={world.Kills} " +
            $"evaded={world.CombatStats!.Evaded} dead={world.Dead} minHp={world.MinHp} mana={world.SpentMana} " +
            $"seconds={tick*.1:F1} bad={world.BadCommands} last={last}");
        Expect(world.Won && world.Kills==1 && !world.Dead && world.BadCommands==0,"fork outcome at "+s.Seq);
    }

    private static void Recorded(string log,int start,int[] checks)
    {
        var path=Path.Combine(Paths.Root,"datasets","agent",$"field-20261220-{log}.jsonl");
        Director? director=null;
        int count=0,misses=0,owned=0;
        bool retreat=false;
        Dictionary<long,ActionPlan> prior=[];
        Director? compatible=null;
        Dictionary<long,ActionPlan> projection=[];
        int simulated=0,identityOnly=0;
        var reference=new Druid();
        List<Snapshot> history=[];
        foreach(var line in FieldReview.Lines(path))
        {
            if(!line.Contains("\"mode\":\"f31\"") ||
                director==null && !line.Contains($"\"frame\":{{\"Seq\":{start},")) continue;
            var s=FieldRow.Read(line).Frame;
            director??=AutoSafetyReplayTests.Player(s with {Last=null});
            compatible??=AutoSafetyReplayTests.Player(s with {Last=null});
            var attached=s;
            if(s.Last is {Command.Identity:null} receipt && projection.TryGetValue(receipt.Seq,out var oldOrder) &&
                CommandMatch.Same(oldOrder with {Identity=null},receipt.Command))
            {
                attached=s with {Last=receipt with {Command=receipt.Command with {Identity=oldOrder.Identity}}};
                if(receipt.Issued) simulated++;
            }
            history.Add(attached);
            var linked=projection[s.Seq]=compatible.Step(attached);
            var action=prior[s.Seq]=director.Step(s);
            if(s.Last is {Issued:true} r && prior.TryGetValue(r.Seq,out var proposed))
            {
                if(CommandMatch.Same(proposed with {Identity=null},r.Command)) identityOnly++;
                if(CommandMatch.Same(proposed,r.Command)) owned++;
                else if(++misses<=3) Console.WriteLine($"mismatch seq={s.Seq} then={r.Command.Op}/{r.Command.Spell} now={proposed.Op}/{proposed.Spell} reason={proposed.Reason}");
            }
            if(!retreat && director.Retiring)
            {
                retreat=true;
                var first=s.Units.FirstOrDefault(u=>u.Attacker);
                Console.WriteLine($"retreat seq={s.Seq} hp={s.Hp} mana={s.Vitals!.Mana} enemy={first?.Hp} " +
                    $"level={first?.Level} melee={first?.Melee} gcd={s.Vitals.Gcd} last={s.Last?.Command.Op}/{s.Last?.Effect} reason={action.Reason}");
            }
            if(s.Last is {} old) reference.Sent(s,old);
            var focus=reference.Threat(s);
            reference.Response.Observe(s,s.Combat || focus!=null);
            if(!checks.Contains((int)s.Seq)) continue;
            var mob=s.Units.Single(u=>u.Attacker && !u.Dead);
            var last=s.Last;
            var v=s.Vitals!;
            string age=last==null?"-":$"{s.Time-last.At:F3}";
            var matching=last!=null && prior.TryGetValue(last.Seq,out var sent) && CommandMatch.Same(sent,last.Command);
            Console.WriteLine($"owned={owned} other={misses} sameExceptIdentity={identityOnly} match={matching} projected={simulated} " +
                $"new={linked.Op}/{linked.Spell} retiring={compatible.Retiring} due={reference.Response.Due} stalled={reference.Response.Stalled}");
            Console.WriteLine($"archive={log} seq={s.Seq} hp={s.Hp} mana={v.Mana} mob={mob.Hp}/{mob.Health} "+
                $"stun={mob.Stunned} melee={mob.Melee} auto={s.AutoAttacking} gcd={v.Gcd} busy={s.Casting} "+
                $"last={last?.Command.Op}/{last?.Effect} issued={last?.Issued} age={age} "+
                $"op={action.Op}/{action.Spell} allowed={FieldSafety.Allowed(s,action)} retiring={director.Retiring} {action.Reason}");
            bool pending=s.Last is {Issued:true,Command.Op:Op.Cast};
            bool kept=pending?linked.Op==Op.Wait:linked.Op switch
            {
                Op.Wait=>s.AutoAttacking && s.Target==mob.Id,
                Op.Cast or Op.Melee=>linked.Id==mob.Id,
                _=>false
            };
            Expect(!compatible.Retiring && kept && FieldSafety.Allowed(s,linked) && simulated>0 && owned==0 &&
                identityOnly>0,"archive projection at "+s.Seq);
            if(!pending) Fork(history,linked);
            if(++count==checks.Length) break;
        }
        Expect(count==checks.Length,"missing archive");
    }

    private static void FormChanged()
    {
        var hero=new FieldPlayer();
        var travel=new TravelState(true,true,false,true,false,0,0,0,768,30,CatSpeed:30,ActiveForm:768);
        var s=Scene() with {Hp=41,HealthPoints=102,Form=1,Travel=travel};
        Snapshot Step(int tick)=>s with {Seq=tick,Time=s.Time+tick*.1,View=s.View! with {Frames=tick+1}};
        ActionPlan first=hero.Step(Step(1));
        Expect(first.Op==Op.Dismount,"form not cancelled "+first.Op+" "+first.Reason);
        var confirm=Step(2) with {Last=new(1,first,nameof(Op.Dismount),Step(1).Time)};
        Expect(hero.Step(confirm).Op==Op.Wait,"repeat before confirmation");
        var normal=Step(3) with {Form=0,Travel=travel with {Form=false,ActiveForm=0}};
        var protect=hero.Step(normal);
        Expect(protect.Op==Op.Heal && FieldBook.Check(normal,protect)=="candidate","missing defense after dismount "+protect.Op);
        var next=normal with {Time=normal.Time+.1,Seq=4,View=normal.View! with {Frames=5},
            Last=new(3,protect,"heal",normal.Time),Vitals=normal.Vitals! with {Gcd=true}};
        Expect(hero.Step(next).Op==Op.Wait,"reshift or duplicate heal in GCD");
        Expect(!TravelState.Allowed(normal,new(Op.TravelForm,"test",Spell:768)),"travel shift in combat");
    }

    private static void Periodic()
    {
        var trial=new TrialSpec("moon",1,215,10,250,200,[],[],Book,32,1,Start:Origin,
            Encounter:new([new(250,3,0)],1));
        var data=new TrialData(trial,new([],[],[],[]),[],new([]));
        var world=new TrialWorld(data,551,new()){PeriodicDamage=true,TrialForm=0};
        world.Advance(.1,.1);
        var state=world.Observe(1);
        var unit=state.Units.Single();
        var moon=new ActionPlan(Op.Cast,"probe",Id:unit.Id,Spell:Moon.Rank);
        Expect(world.Apply(state,moon)=="cast","periodic dispatch");
        int old=unit.Health,ticks=0;
        for(int step=1;step<=131;step++)
        {
            world.Advance(step*.1+.1,.1);
            var frame=world.Observe(step+1);
            var mob=frame.Units.Single();
            if(step==1)
            {
                Expect(old-mob.Health==16 && frame.Vitals!.Mana==200-Moon.Cost,"instant component");
                Expect(frame.Vitals is {Gcd:true} && mob.Dotted,"missing GCD/aura");
            }
            else if(old>mob.Health) { ticks++;Expect(old-mob.Health==8 && step%30==0,"early/late periodic damage"); }
            Expect(mob.Dotted==(step<120),"incorrect aura expiry");
            old=mob.Health;
        }
        Expect(ticks==4 && old==unit.Health-48,"unresolved periodic damage");
        Console.WriteLine($"physics ticks={ticks} damage={unit.Health-old} cost={Moon.Cost}");
    }

    private sealed record Scenario(string Label,int Health=180,int InitialHp=96,int Mana=90,
        int Form=0,Ability[]? Skills=null,int First=8924,bool Interrupt=false,int DelayMs=0);

    private static void Closed(Scenario c,int seed)
    {
        const int quest=748,source=2949,next=2956;
        var paths=new Pathfinder();
        var floor=paths.Map(Origin,Origin);
        var start=floor.Ground(Origin);
        var end=floor.Ground(start with {X=start.X+42});
        var map=new AreaIndex([new Spawn(next,end,6,6,0,false,false)]);
        var fight=new TrialEncounter([new(c.Health,3,0,RankDelta:-1,Entry:source)],1,c.InitialHp,
            InterruptHeal:c.Interrupt);
        var spec=new TrialSpec("rotation",1,215,10,250,200,[quest],[],c.Skills??Book,32,4,
            Start:start,InitialMana:c.Mana,Encounter:fight);
        QuestPart[] goals=[new(quest,123,0,2,[source,next],[],[end])];
        TrialTables tables=new([new(source,1,source,1,5,2),new(next,1,next,1,5,2)],
            [new(1,6,90)],[new(source,123,100),new(next,123,100)],[]);
        var data=new TrialData(spec,tables,goals,map);
        var world=new TrialWorld(data,seed,paths){PeriodicDamage=true,TrialForm=c.Form,Outdoors=true,SyntheticMelee=true};
        world.StartWith(quest);
        var d=new Director(1,data.Contacts,map,new(),CombatExperience.Empty(),null){FieldQuests=true};
        var s=world.Observe(0);
        d.Agenda.Commit(s,quest,"возврат после защиты");
        Expect(SpinWait.SpinUntil(()=>{d.Warm(s);return d.Ground(s)!=null;},TimeSpan.FromSeconds(8)),"MMAP");
        int tick=0,first=-1,melee=0,fire=0,direct=0,hot=0,stomp=0,denied=0,wait=0;
        int mana=s.Vitals!.Mana,minimum=mana;
        double kill=0,loot=0,begin=0;
        bool resumed=false;
        string last="";
        while(++tick<=600 && !world.Dead)
        {
            world.Advance(tick*.1,.1);
            s=world.Observe(tick);
            mana=s.Vitals!.Mana;
            minimum=Math.Min(minimum,mana);
            if(world.Dead) break;
            if(world.Kills==1 && kill==0) kill=s.Time;
            if(world.Progress==1 && loot==0) loot=s.Time;
            if(loot>0 && (c.Form!=0 || s.Units.Any(u=>u.Entry==next && u.Health<90)))
            {
                resumed=c.Form==0 && begin>0;
                break;
            }
            if(wait>0) {wait--;continue;}
            var a=d.Step(s);
            if(a.Op is Op.Cast or Op.Heal or Op.Stomp)
            {
                Expect(FieldSafety.Allowed(s,a) && (a.Forecast!=null || FieldBook.Check(s,a)=="candidate"),
                    $"disallowed {a.Op}/{a.Spell} at {s.Time:F1}");
                if(a.Spell==Moon.Rank) Expect(!s.Units.Single(u=>u.Id==a.Id).Dotted,"refreshed active moon");
                if(a.Spell==Hot.Rank) Expect(!s.Vitals.Hot,"refreshed active HoT");
            }
            var effect=world.Apply(s,a);
            string trace=$"{a.Op}/{a.Spell}/{effect} {a.Reason}";
            if(last!=trace && seed==551 && c.Label is "base" or "short" && Environment.GetEnvironmentVariable("ROTATION_TRACE")=="1")
            {
                var candidate=s.Units.FirstOrDefault(u=>u.Entry==next);
                Console.WriteLine($"trace={c.Label} t={s.Time:F1} hp={s.Hp} mana={s.Mana} q={d.Agenda.Primary}/{a.Quest} "+
                    $"move={s.Moving} pick={s.Status(quest)} want={s.Wants(quest,next)} pos={candidate!=null && s.CanPosition(candidate)} "+
                    $"near={candidate?.Pos.Distance(s.Pos):F1} {trace}");
            }
            last=trace;
            if(effect is "held" or "invalid-step" or "unsafe" or "unknown") denied++;
            if(effect is "cast" or "heal" or "melee" or "stomp")
            {
                if(first<0) first=a.Spell;
                if(effect=="melee") melee++;
                if(a.Spell==Moon.Rank) fire++;
                if(a.Spell==Touch.Rank) direct++;
                if(a.Spell==Hot.Rank) hot++;
                if(effect=="stomp") stomp++;
                if(loot>0 && effect=="cast" && a.Quest==quest && s.Units.Any(u=>u.Id==a.Id && u.Entry==next)) begin=s.Time;
                wait=c.DelayMs/100;
            }
            world.RecordCombat(s,a,d.Retiring,effect);
        }
        string result=world.Dead?"death":kill==0 || loot==0 || c.Form==0 && !resumed?"timeout":"won";
        Console.WriteLine($"loop={c.Label} seed={seed} result={result} first={first} kill={kill:F1} loot={loot:F1} "+
            $"resume={begin:F1} hitNext={resumed} seconds={s.Time:F1} minHp={world.MinHp} minMana={minimum} spend={world.SpentMana} "+
            $"mana={mana} melee={melee} moon={fire} direct={direct} hot={hot} stomp={stomp} interrupted={world.CombatStats!.Interrupted} "+
            $"rejected={denied+world.BadCommands} last={last}");
        Expect(result=="won" && world.Kills==1 && world.Progress==1 && world.MinHp>=Forecast.SafetyReserve &&
            world.BadCommands==0 && denied==0,"cycle missing result or unsafe action");
        Expect(first==c.First,$"expected first rank {c.First}, got {first}");
        if(c.Interrupt) Expect(world.CombatStats!.Interrupted && direct>=2,"missing interrupted and repeated direct heal");
        if(c.Form!=0) Expect(world.SpentMana==0 && melee>=1,"unsupported form used mana");
    }

    private static void Simulations(Action<string,Action> check)
    {
        Scenario[] cases=[new("base"),new("short",Health:23,First:Wrath.Rank),
            new("rank",Skills:[Wrath with {Rank=5176},Touch,Moon,Hot,Stomp]),
            new("resource",Mana:14,First:0),new("form",Form:5,First:0),
            new("direct",InitialHp:41,First:Touch.Rank),
            new("interrupt",InitialHp:41,First:Touch.Rank,Interrupt:true),
            new("stun",InitialHp:52,First:Stomp.Rank),
            new("hot",InitialHp:41,Skills:[Wrath,Touch with {CooldownMs=2500,CooldownAt=0},Moon,Hot,Stomp],First:Hot.Rank),
            new("slow",DelayMs:700)];
        foreach(int seed in new[]{551,552})
            foreach(var trial in cases) check($"closed {trial.Label} {seed}",()=>Closed(trial,seed));
    }

    internal static int Run()
    {
        Pilot.UseLocalIndex();
        int tests=0,failed=0;
        void Check(string name,Action test)
        {
            tests++;
            try { test(); Console.WriteLine($"PASS {name}"); }
            catch(Exception e) when(e is InvalidDataException or NotImplementedException) {failed++;Console.WriteLine($"FAIL {name} {e.Message}");}
        }
        RankAndForm(Check);
        Timing(Check);
        Forecasts(Check);
        Boundaries(Check);
        Execution(Check);
        Check("archive early",()=>Recorded("202949",33352,[33731,33910,34103,34310]));
        Check("archive late",()=>Recorded("202949",45944,[46372,46622]));
        Check("archive cast",()=>Recorded("213348",2320,[2631,2688]));
        Check("form confirmation",FormChanged);
        Check("periodic physics",Periodic);
        Simulations(Check);
        Console.WriteLine($"M05-05 groups={tests} failed={failed}");
        return failed==0?0:1;
    }
}
