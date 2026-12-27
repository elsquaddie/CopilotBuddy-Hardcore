internal static partial class AutoPairs
{
    private const int ReturnEntry=2956;

    private sealed record Tactic(string Name,int Seed,int Size,int Rank,int Immune=0,bool Contact=false,bool Weak=false)
    {
        public int Setup=>Immune==0?0:8;
        public int ExpectedRoot=>Weak?0:Rank;
        public (TrialWorld world,Director director) Create(bool resist=false,double duration=7)
        {
            if(Contact) return AtContact(this,resist);
            var (world,d)=Scene(Size,Seed,ExpectedRoot==0?76:108,Rank,resist:resist,duration:duration,pursuit:true);
            if(Setup==0) return (world,d);
            // In the original geometry the nearest actor is 24 yd away.
            // It cannot safely be the helper (exit buffer is 25). Let it
            // patrol 1.5 yd on the mesh before comparing the two orders.
            var s=world.Observe(0);
            var actor=s.Units.Single(u=>u.Entry==2949);
            world.Patrol(actor.Id,d.Ground(s)!.Ground(actor.Pos with {X=actor.Pos.X+1.5f}),3);
            for(int tick=1;tick<=Setup;tick++)
            {
                world.Advance(tick*.1,.1);
                s=world.Observe(tick);
            }
            Require(!s.Combat && s.Neighbors(s.Units.Single(u=>u.Id==actor.Id))==1 &&
                s.Units.Where(u=>u.Hostile).All(u=>u.Pos.Flat(s.Pos)>=Passage.Buffer(u)+2),
                "unsafe order comparison");
            return (world,d);
        }

        // Swap the observation order independently of identity. A declared
        // immunity may change who can be held but never who receives a hit.
        public Snapshot View(Snapshot s)
        {
            if(Immune!=0)
                s=s with {Units=s.Units.Select(u=>u.Entry==Immune?u with {RootImmune=true}:u).ToArray()};
            return s.Seq%2==0?s with {Units=s.Units.Reverse().ToArray()}:s;
        }
    }

    // Forced defense uses the encounter lane, with actual item drops on
    // both bodies and a third, unengaged quest source in the same map.
    private static (TrialWorld,Director) AtContact(Tactic row,bool resist)
    {
        Pathfinder paths=new();
        var terrain=paths.Map(Start,Start);
        var origin=terrain.Ground(Start);
        var site=terrain.Ground(origin with {X=origin.X+42});
        var index=new AreaIndex([new(ReturnEntry,site,6,6,0,false,false)]);
        int[] entries=[2949,2950,ReturnEntry];
        TrialSpec spec=new("contact-loot",1,215,row.Rank==1062?18:8,200,210,[Quest],[],
            [new(5176,5177,10,1700,30),new(5185,5185,20,1500,40),new(339,row.Rank,12,1500,30)],
            34,5,Start:origin,Encounter:new([new(75,3,0,Entry:2949),new(80,3,1,Entry:2950)],2));
        TrialTables tables=new(entries.Select(e=>new TrialMob(e,1,e,1,7.5f,2)).ToArray(),
            [new(1,6,76)],entries.Select(e=>new TrialDrop(e,123,100)).ToArray(),[]);
        var data=new TrialData(spec,tables,[new(Quest,123,0,3,entries,[],[site])],index);
        var world=new TrialWorld(data,row.Seed,paths){Outdoors=true,SyntheticMelee=true,RootResisted=resist,Pursuit=true};
        world.StartWith(Quest);
        var director=new Director(1,data.Contacts,index,new(),CombatExperience.Empty(),null){FieldQuests=true};
        var initial=world.Observe(0);
        director.Agenda.Commit(initial,Quest,"защита и продолжение");
        Require(SpinWait.SpinUntil(()=>{director.Warm(initial);return director.Ground(initial)!=null;},
            TimeSpan.FromSeconds(8)),"contact MMAP");
        return (world,director);
    }

    // The second world replays exactly the issued commands and timing until
    // the first kill, changing only the effectiveness of the root. Counting
    // auras or observing a wide gap cannot establish how many swings it saved.
    private sealed class SplitProof(TrialWorld control)
    {
        private Snapshot? prior;
        private int exposed,held;
        private double seconds;
        private int focusDamage;
        private double maxGap;
        private bool applied,close;
        public int Prevented=>exposed-held;
        public string Summary=>$"split={seconds:F1}s gap={maxGap:F1}yd damage={focusDamage} helperHits={held}/{exposed} prevented={Prevented}";
        public bool Success(bool contact)=>applied && close==contact && seconds>0 && focusDamage>0 && Prevented>0;

        public void Frame(Snapshot s,ActionPlan command,string effect,TrialWorld world,ulong first,ulong second,int rank)
        {
            control.Advance(s.Time,.1);
            var twin=control.Observe(s.Seq);
            Require(twin.Pos.Distance(s.Pos)<.01 && !control.Dead && control.AppliedRoots==0,"counterfactual diverged");
            if(second!=0)
            {
                var helper=s.Units.Single(u=>u.Id==second);
                var focus=s.Units.Single(u=>u.Id==first);
                Require(twin.Units.Single(u=>u.Id==first).Health==focus.Health,"divergent focus damage");
                if(command.Op==Op.Cast && command.Spell==rank && effect=="cast")
                {
                    Require(command.Id==second && helper.Attacker && focus.Attacker && !helper.Rooted,
                        "control before contact or on focus");
                    close=helper.Melee;
                }
                if(!focus.Dead && command.Op is Op.Cast or Op.Melee or Op.Focus && command.Spell!=rank)
                    Require(command.Id==first,"damage aimed at held secondary");
                var old=prior?.Units.SingleOrDefault(u=>u.Id==second);
                if(old!=null) Require(old.Health==helper.Health,"secondary took damage before first kill");
                applied|=helper.Rooted;
                if(helper.Rooted && helper.Attacker)
                {
                    maxGap=Math.Max(maxGap,helper.Pos.Flat(s.Pos));
                    if(helper.Pos.Flat(s.Pos)>=9 && old?.Rooted==true)
                    {
                        seconds+=.1;
                        focusDamage+=prior!.Units.Single(u=>u.Id==first).Health-focus.Health;
                    }
                }
                held=world.HitsBy.GetValueOrDefault(second);
                exposed=control.HitsBy.GetValueOrDefault(second);
            }
            if(world.Kills==0) Require(control.Apply(twin,command)==effect,"counterfactual command diverged");
            prior=s;
        }
    }

    private static void FullCycle(Tactic row)
    {
        var (world,d)=row.Create();
        SplitProof? proof=row.ExpectedRoot==0?null:new(row.Create(true).world);
        int minMana=int.MaxValue,peak=0,first=0,opened=0,returned=0;
        ulong focus=0,helper=0;
        EncounterPlan? plan=null;
        HashSet<ulong> seen=[],openedLoot=[],received=[];
        Snapshot s=world.Observe(row.Setup);
        for(int tick=1;tick<=900 && !world.Dead;tick++)
        {
            world.Advance((tick+row.Setup)*.1,.1);
            var previous=s;
            s=row.View(world.Observe(tick+row.Setup));
            minMana=Math.Min(minMana,s.Vitals!.Mana);
            if(helper!=0 && s.Units.Any(u=>u.Id==helper && u.Rooted) &&
                !previous.Units.Any(u=>u.Id==helper && u.Rooted))
                s=s with {Target=helper,HitBy=helper,MobHitAt=s.Time-.02};
            peak=Math.Max(peak,s.Units.Count(u=>u.Attacker && !u.Dead));
            foreach(var body in s.Units.Where(u=>u.Dead && u.OwnLoot)) seen.Add(body.Id);
            if(world.Progress==row.Size+1 || world.Dead) break;
            if(world.Kills>0 && first==0) first=tick;
            var cmd=d.Step(s);
            var effect=world.Apply(s,cmd);
            if(tick==1 && row.Size==2 && !row.Contact)
                EvaluateOrders(row,s);
            if(effect=="cast" && !s.Combat && opened==0 && !row.Contact)
            {
                opened=tick;
                focus=cmd.Id;
                plan=cmd.Forecast?.Plan;
                helper=plan?.Other??0;
            }
            if(row.Contact && cmd.Spell==row.Rank && effect=="cast")
            {
                helper=cmd.Id;
                focus=s.Units.Single(u=>u.Attacker && u.Id!=helper).Id;
            }
            if(effect=="cast" && !s.Combat && s.Units.Any(u=>u.Id==cmd.Id && u.Entry==ReturnEntry))
            {
                Require(world.Progress==row.Size && cmd.Quest==Quest && d.Agenda.Primary==Quest,
                    $"quest target reached with progress={world.Progress} cmd={cmd.Quest} held={d.Agenda.Primary} opening={plan?.FocusEntry}");
                returned=tick;
            }
            if(effect=="interact" && seen.Contains(cmd.Id)) openedLoot.Add(cmd.Id);
            if(effect=="loot")
                Require(openedLoot.Contains(cmd.Id) && received.Add(cmd.Id) && world.Progress==received.Count &&
                    (world.Progress<=row.Size || returned>0 && s.Units.Any(u=>u.Id==cmd.Id && u.Entry==ReturnEntry)),
                    "unconfirmed pickup or missing item on return");
            if(world.Kills==0 || first==tick) proof?.Frame(s,cmd,effect,world,focus,helper,row.Rank);
        }
        bool won=!world.Dead && !s.Combat && world.Progress==row.Size+1 && world.Kills==row.Size+1 &&
            s.Journal!.Single(j=>j.Id==Quest).Phase==Stage.Ready && !s.Work!.Any(w=>w.Quest==Quest);
        Console.WriteLine($"{row.Name} seed={row.Seed} outcome={(won?"win":world.Dead?"death":"timeout")} " +
            $"cycle={s.Time-row.Setup*.1:F1}s first={(first-opened)*.1:F1}s resume={returned*.1:F1}s peak={peak} kills={world.Kills} " +
            $"bodies={seen.Count}/{openedLoot.Count}/{received.Count} progress={world.Progress}/{row.Size+1} " +
            $"minHP={world.MinHp}% manaSpent={world.SpentMana} minMana={minMana} finalMana={s.Vitals!.Mana} " +
            $"focus={plan?.FocusEntry} roots={world.AppliedRoots} {proof?.Summary} bad={world.BadCommands}");
        Require(won && first>0 && returned>first && peak==row.Size && received.Count==row.Size+1 &&
            seen.SetEquals(received) && world.MinHp>=Forecast.SafetyReserve && world.BadCommands==0,"cycle");
        Require(row.Contact || opened>0 && (row.Size==1?plan==null:
            plan?.RootRank==row.ExpectedRoot && minMana>=plan.Reserve && (row.Immune==0 || plan.FocusEntry==row.Immune)),
            "wrong opening or exhausted reserve");
        Require(proof==null?world.AppliedRoots==0:world.AppliedRoots==1 && proof.Success(row.Contact),
            "ineffective separation");
        if(plan!=null) Require(plan.FailureMana>=plan.Reserve,"no mana floor on control failure");
    }

    private static void EvaluateOrders(Tactic row,Snapshot s)
    {
        var pair=s.Units.Where(u=>u.Entry!=ReturnEntry).ToArray();
        var wrath=s.Vitals!.Skills.Single(k=>k.Base==5176);
        foreach(var first in pair)
        {
            var other=pair.Single(u=>u.Id!=first.Id);
            var f=PairRisk.Estimate(s,first,other,wrath,CombatExperience.Empty());
            var p=f?.Plan;
            string label=$"{row.Name} order={first.Entry}/{other.Entry}";
            if(other.RootImmune)
            {
                Require(p==null,"priced a root-dependent order against immunity");
                Console.WriteLine(label+" rejected=immune-helper");
                continue;
            }
            Require(p!=null && p.RootRank==row.ExpectedRoot && p.FirstKill>0 && p.FirstKill<=f!.Seconds &&
                p.MinHp>=Forecast.SafetyReserve && p.FailedControlHp>=Forecast.SafetyReserve &&
                p.ManaLeft>=p.Reserve && p.FailureMana>=p.Reserve && p.FailureMana<=p.Mana,
                "invalid order estimate "+label);
            Console.WriteLine($"{label} pricedCycle={PairRisk.Cycle(s,f!):F2}s control={p!.RootRank} " +
                $"first={p.FirstKill:F2}s lowHP={p.MinHp}% mana={p.ManaLeft} " +
                $"failureHP={p.FailedControlHp}% failureMana={p.FailureMana} reserve={p.Reserve}");
        }
    }

    private static void PatrolPull(int seed)
    {
        var (world,d)=Scene(2,seed,76,0,pursuit:true);
        var s=world.Observe(0);
        var helper=s.Units.Single(u=>u.Entry==2950);
        var focus=s.Units.Single(u=>u.Entry==2949);
        var end=d.Ground(s)!.Ground(helper.Pos with {Y=helper.Pos.Y-26});
        world.Patrol(helper.Id,end,4);
        int waits=0,peak=0,shot=0;
        double gap=0;
        bool loot=false;
        for(int tick=1;tick<=300 && !world.Dead;tick++)
        {
            world.Advance(.1*tick,.1);
            s=world.Observe(tick);
            if(tick<11) continue; // prime the patrol model with actual movement
            peak=Math.Max(peak,s.Units.Count(u=>u.Attacker && !u.Dead));
            var order=d.Step(s);
            var effect=world.Apply(s,order);
            var other=s.Units.Single(u=>u.Id==helper.Id);
            if(shot==0 && s.Neighbors(focus)>0)
            {
                Require(order.Op==Op.Wait && order.Id==focus.Id,
                    $"patrol t={s.Time:F1} gap={focus.Pos.Distance(other.Pos):F1} next={focus.Pos.Distance(s.Ahead(other)):F1} waits={waits} {order.Reason}");
                waits++;
            }
            if(shot==0 && effect=="cast")
            {
                Require(order.Id==focus.Id && s.Neighbors(focus)==0 && order.Forecast is {Plan:null,Neighbors:0},
                    "solo opened with helper in range");
                gap=focus.Pos.Flat(other.Pos);
                shot=tick;
            }
            if(effect=="loot" && order.Id==focus.Id && world.Progress==1)
            {
                var journal=world.Observe(tick);
                loot=journal.Work!.Single(w=>w.Quest==Quest).Current==1 &&
                    !journal.Units.Any(u=>u.Id==focus.Id);
                break;
            }
        }
        Console.WriteLine($"patrol seed={seed} waits={waits} gap={gap:F1}yd opened={shot*.1:F1}s peak={peak} " +
            $"kills={world.Kills} loot={world.Progress} cycle={s.Time:F1}s minHP={world.MinHp}% " +
            $"manaSpent={world.SpentMana} mana={s.Vitals!.Mana} bad={world.BadCommands}");
        Require(waits>0 && shot>0 && gap>12 && peak==1 && loot && !world.Dead && !s.Combat &&
            world.Kills==1 && world.BadCommands==0,"patrol did not yield isolated kill and pickup");
    }

    private static void Refusals(int seed,int rank)
    {
        var (baseWorld,baseDirector)=Scene(2,seed,108,rank,pursuit:true);
        var initial=baseWorld.Observe(1);
        var proposed=baseDirector.Step(initial);
        Require(proposed.Forecast?.Plan?.RootRank==rank && FieldSafety.Allowed(initial,proposed),"invalid control");
        var f=proposed.Forecast!;
        var p=f.Plan!;
        foreach(int forged in new[]{p.Reserve-1,p.Mana+1})
            Require(!FieldSafety.Allowed(initial,proposed with {Forecast=f with {Plan=p with {FailureMana=forged}}}),
                "impossible post-failure reserve");
        var variants=new (string label,Func<Actor,Actor> change)[]
        {
            ("archer-a",u=>u.Entry==2949?u with {Ranged=true}:u),
            ("archer-b",u=>u.Entry==2950?u with {Ranged=true}:u),
            ("immune",u=>u with {RootImmune=true}),
            ("no-exit",u=>u.Entry==2950?u with {RootImmune=true}:u),
            ("unknown",u=>u with {KnownMelee=false}),
        };
        foreach(var (label,change) in variants)
        {
            var (world,d)=Scene(2,seed,108,rank,pursuit:true);
            Snapshot Change(Snapshot s)=>s with {Units=s.Units.Select(change).ToArray()};
            Require(!FieldSafety.Allowed(Change(initial),proposed),"stale opening "+label);
            for(int tick=1;tick<=40;tick++)
            {
                world.Advance(tick*.1,.1);
                var s=Change(world.Observe(tick));
                var cmd=d.Step(s);
                Require(!s.Combat && cmd.Op is not (Op.Cast or Op.Melee),"prohibited opening "+label);
                world.Apply(s,cmd);
            }
            Require(world.Progress==0 && world.Kills==0 && world.BadCommands==0 &&
                world.SpentMana==0 && world.MinHp==100,"unexpected effects "+label);
        }
        Console.WriteLine($"veto seed={seed} rank={rank} archer-a/archer-b/immune/no-exit/unknown refused=5/5 stale=5/5 forged=2/2 t=4s openings=0 minHP=100% manaSpent=0");
    }

    private static void HotAccounting()
    {
        var (world,_)=Scene(2,2026,108,339,pursuit:true);
        var initial=world.Observe(1);
        var skills=initial.Vitals!.Skills;
        var wrath=skills.Single(k=>k.Base==5176);
        var first=initial.Units.Single(u=>u.Entry==2949) with {Health=97};
        var other=initial.Units.Single(u=>u.Entry==2950);
        var v=initial.Vitals with {Skills=[..skills,new(774,774,10,0,40)],Max=142};
        // Four + four strikes (including a miss), root, one mobile heal
        // at contact, and a reserve for two direct heals. One mana short
        // must not open. The failure budget includes the same mobile heal.
        Forecast? Price(int mana)=>PairRisk.Estimate(initial with
            {Vitals=v with {Mana=mana},Hp=99,Units=[first,other]},first,other,wrath,CombatExperience.Empty());
        var f=Price(142);
        Console.WriteLine($"hot mana={f?.Mana} reserve={f?.Reserve} root={f?.Plan?.RootRank} left={f?.Plan?.ManaLeft} failure={f?.Plan?.FailureMana} shortRefused={Price(141)==null}");
        Require(f is {Mana:102,Reserve:40,Plan:{RootRank:339,ManaLeft:40,FailureMana:100}} && Price(141)==null,
            "mobile heal missing from projected expenditure, duplicated, or not reserved");
    }

    private static void FailedControl(Tactic row,bool resist)
    {
        var (world,d)=row.Create(resist,.3);
        var s=world.Observe(row.Setup);
        EncounterPlan? plan=null;
        int quiet=0,home=0,retreat=0,peak=0,firstKill=0,manaAtExit=-1,hpAtExit=-1,minMana=s.Vitals!.Mana;
        bool disengaged=false,cast=false,rooted=false;
        for(int tick=1;tick<=900 && !world.Dead;tick++)
        {
            world.Advance((tick+row.Setup)*.1,.1);
            s=row.View(world.Observe(tick+row.Setup));
            int attackers=s.Units.Count(u=>u.Attacker && !u.Dead);
            peak=Math.Max(peak,attackers);
            minMana=Math.Min(minMana,s.Vitals!.Mana);
            if(world.Kills>0 && firstKill==0) firstKill=tick;
            rooted|=s.Units.Any(u=>u.Rooted && u.Id==plan?.Other);
            quiet=retreat>0 && attackers==0 && !s.Combat?quiet+1:0;
            home=world.ReturnedHome==2?home+1:0;
            if(quiet>=151 && home>=51 && world.StableExit(2)){disengaged=true;break;}
            if(world.Dead || world.Kills==2) break;
            var cmd=d.Step(s);
            var effect=world.Apply(s,cmd);
            if(cmd.Forecast?.Plan is {} opened && effect=="cast")
            {
                Require(plan==null && opened.FocusEntry==row.Immune,"unexpected opening or immediate reentry");
                plan=opened;
            }
            if(cmd.Spell==row.Rank && effect=="cast")
            {
                Require(cmd.Id==plan?.Other && s.Combat && attackers==2,"root on wrong actor");
                cast=true;
            }
            if(retreat==0 && cmd.Op==Op.Escape && effect=="walk")
            {
                retreat=tick;
                manaAtExit=s.Vitals.Mana;
                hpAtExit=s.Hp;
            }
        }
        string result=world.Dead?"death":disengaged?"exit":world.Kills==2?"win":"timeout";
        Console.WriteLine($"{row.Name} seed={row.Seed} outcome={result} cycle={s.Time-row.Setup*.1:F1}s " +
            $"focus={plan?.FocusEntry} peak={peak} aura={rooted} retreat={retreat*.1:F1}s hpAtRetreat={hpAtExit}% " +
            $"manaAtRetreat={manaAtExit} minHP={world.MinHp}% manaSpent={world.SpentMana} minMana={minMana} finalMana={s.Vitals!.Mana} " +
            $"kills={world.Kills} first={(firstKill==0?"none":(firstKill*.1).ToString("F1"))} xp={s.Xp} loot={world.Progress} " +
            $"quiet={(quiet-1)*.1:F1}s home={world.ReturnedHome} repeat={world.Reengaged} bad={world.BadCommands}");
        Require(plan!=null && cast && rooted!=resist && world.AppliedRoots==(resist?0:1) && peak==2 &&
            retreat>0 && hpAtExit>=plan.FailedControlHp && manaAtExit>=plan.FailureMana && minMana>=plan.Reserve,
            "failure did not exercise expected control, escape or budget");
        Require(disengaged && !world.Dead && world.Kills==0 && world.Progress==0 && s.Xp==0 &&
            !s.Units.Any(u=>u.OwnLoot) && world.LostAggro==2 && world.Reengaged==0 && world.BadCommands==0,
            "unresolved escape, reengagement or false credit");
    }

    public static void StrictTactics()
    {
        Pilot.UseLocalIndex();
        List<string> failures=[];
        void Check(string name,Action test)
        {
            try {test();}
            catch(InvalidDataException e){failures.Add(name);Console.WriteLine($"FAIL {name} {e.Message}");}
        }
        void Test(Tactic row)=>Check(row.Name,()=>FullCycle(row));
        Check("hot",HotAccounting);
        Test(new("solo",2026,1,0));
        Test(new("fast",2026,2,0));
        foreach(int rank in new[]{339,1062})
        {
            int seed=rank==339?2026:2027;
            Test(new($"r{rank}-fast",seed,2,rank,Weak:true));
            Test(new($"r{rank}-far",seed,2,rank));
            Test(new($"r{rank}-first",seed,2,rank,2949));
            Test(new($"r{rank}-other",seed,2,rank,2950));
            Test(new($"r{rank}-contact",seed,2,rank,Contact:true));
            Check($"veto-{rank}",()=>Refusals(seed,rank));
            Check($"patrol-{rank}",()=>PatrolPull(seed));
            foreach(int immune in new[]{2949,2950})
            foreach(bool resist in new[]{true,false})
            {
                string name=$"r{rank}-{immune}-"+(resist?"resist":"break");
                Check(name,()=>FailedControl(new(name,seed,2,rank,immune),resist));
            }
        }
        Require(failures.Count==0,"M05 tactics: "+string.Join(", ",failures));
    }
}
