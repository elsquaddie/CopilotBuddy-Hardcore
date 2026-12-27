internal static partial class CombatProfileTests
{
    private static readonly int[] CoreRanks=[5177,5186,339];
    private static int departures;

    internal static void ExperienceProbe()
    {
        Pilot.UseLocalIndex();
        departures=0;
        Check(CampaignExperience.KillXp(HeroLevel,8)==0,"gray control");
        int credits=0,quests=0,trained=0,trainedCredits=0;
        HashSet<int> trainedLevels=[];
        var eligible=new[]{0,1,530,571}.SelectMany(map=>SurveyAt(map,30)).ToArray();
        var patrols=WorldCompiler.Patrols(eligible.SelectMany(p=>p.Population.Select(m=>(p.Map,m))));
        foreach(var p in eligible)
        {
            var mesh=new Pathfinder().Map(p.First.Pos,p.Second.Pos,p.Map);
            var positions=Approaches(p,mesh).ToArray();
            Console.WriteLine($"xp survey map={p.Map} {p.Label} quest={p.Quest} group={p.Population.Length} " +
                $"levels={p.First.Low}-{p.First.High}+{p.Second.Low}-{p.Second.High} positions={positions.Length}");
            if(positions.Length==0 || !VerifiedNeighborhood(p,patrols)) continue;
            int[] levels=p.Second.High<=10?[12,13]:Enumerable.Range(18,13).Where(l=>
                Math.Max(p.First.High,p.Second.High)<=l+1 && Math.Max(p.First.High,p.Second.High)>Snapshot.GrayLevel(l)).ToArray();
            foreach(int hero in levels)
            {
                if(!QuestCatalog.For(p.Map).Any(q=>q.Quest==p.Quest && q.Start!=null && q.End!=null && q.Level<=hero)) continue;
                var book=StudyCatalog.ClassThrough(hero);
                List<int> partial=[5176,5185];
                foreach(int rank in CoreRanks)
                {
                    Check(StudyCatalog.Offers(hero,[..partial],[]).Any(l=>l.Token==rank),"unavailable lesson");
                    partial.Add(rank);
                }
                foreach(int seed in Enumerable.Range(Seed,4))
                {
                    var full=EvaluateExperience(p,positions,hero,seed,book,"trained");
                    if(full!=null) trainedCredits++;
                    if(full==true) {trained++;trainedLevels.Add(hero);}
                    if(hero is not (12 or 13)) continue;
                    // Isolate the effect of Rejuvenation on the forecast only.
                    EvaluateExperience(p,positions,hero,seed,book.Except([774,1058]).ToArray(),"noHot",riskOnly:true);
                    var progress=EvaluateExperience(p,positions,hero,seed,[..partial],"core");
                    if(progress!=null) credits++;
                    if(progress==true) quests++;
                }
            }
        }
        Console.WriteLine($"xp result coreCredits={credits} coreWithQuest={quests} trainedCredits={trainedCredits} trainedWithQuest={trained}");
        Check(departures==trainedCredits && departures>=5,"missing autonomous prepared departure");
        Check(quests>=4 && trained>=4 && trainedLevels.Contains(12) && trainedLevels.Contains(13) &&
            trainedCredits>trained && credits>quests,"missing native XP, quest receipt or no-drop control");
    }

    private static bool? EvaluateExperience(Pair p,Point[] positions,int level,int seed,int[] learned,string kit,bool riskOnly=false)
    {
        var scene=Start(p,positions[0],seed:seed,level:level,learned:learned);
        var (a,b,s)=(scene.A,scene.B,scene.First);
        var v=s.Vitals!;
        var wrath=v.Skills.Single(k=>k.Base==5176);
        int xp=CampaignExperience.KillXp(level,a.Level)+CampaignExperience.KillXp(level,b.Level);
        int hit=CampaignStats.MinimumHit(level,wrath.Rank);
        int casts=(a.Health+hit-1)/hit+(b.Health+hit-1)/hit+1;
        int required=casts*wrath.Cost+Druid.GroupReserve(v);
        int clear=0,priced=0;
        List<Point> preparation=[];
        var route=new EscapeRoute();
        var strategy=new IntentPlanner(false,false,CombatExperience.Empty());
        foreach(var pos in positions)
        {
            var at=s with {Pos=pos};
            if(at.Neighbors(a)!=1 || at.Neighbors(b)!=1 || !EncounterPlan.Candidate(at,a) || !EncounterPlan.Candidate(at,b)) continue;
            clear++;
            bool Can(Actor first,Actor second)=>PairRisk.Estimate(at,first,second,wrath,CombatExperience.Empty())
                is {Plan:not null} f && f.Refusal(at)==null;
            bool first=Can(a,b),second=Can(b,a);
            if(!first && !second) continue;
            priced++;
            if(!riskOnly && at.MissingBuff && (first && route.Prepare(at,a,strategy,true) is {Length:3} ||
                second && route.Prepare(at,b,strategy,true) is {Length:3})) preparation.Add(pos);
        }
        Console.WriteLine($"xp probe hero={level} seed={seed} kit={kit} hp={v.MaxHealth} ranks={string.Join(',',v.Skills.Select(k=>k.Rank))} " +
            $"mobs={a.Level}+{b.Level} enemyHP={a.Health}+{b.Health} potential={xp} mana={v.Mana} lowest={required} " +
            $"wrath={wrath.Rank} minHit={hit} isolated={clear} riskAccepted={priced}");
        if(riskOnly || priced==0 || xp<=0) return null;
        // Missing buffs veto opening. These points only start autonomous preparation.
        // Director and FieldSafety must approve the eventual shot on its actual frame.
        var approved=s.MissingBuff?preparation.ToArray():WithExit(p,positions,scene).ToArray();
        Console.WriteLine($"positions with exit={approved.Length} preparationRequired={s.MissingBuff}");
        if(approved.Length==0) return null;
        Scene NewTrial(Point point)=>Start(p,point,seed:seed,level:level,learned:learned);
        string label=$"xp native hero={level} seed={seed} kit={kit}";
        if(s.MissingBuff)
            foreach(var point in approved)
                PrepareDeparture(Start(p,point,enabled:false,seed:seed,level:level,learned:learned),rest:false);
        var trip=NewTrial(approved[0]);
        if(s.MissingBuff) trip=PrepareDeparture(trip,rest:true);
        int initialCost=trip.World.SpentMana,limit=0;
        void Inspect(Snapshot frame,ActionPlan order)
        {
            var life=frame.Vitals!;
            var forecast=order.Forecast!;
            var plan=forecast.Plan!;
            limit=forecast.Mana;
            Check(!frame.MissingBuff && life.Mana>=limit+plan.Reserve,"unfunded entry");
            if(s.MissingBuff)
                Check(life.Mark && life.Thorns && plan.BankMobile && plan.RootRank>0 &&
                    plan.Reserve>=Druid.GroupReserve(life),"missing control or mobile reserve");
            Console.WriteLine($"entry t={frame.Time:F1} mana={life.Mana} predicted={limit} reserve={plan.Reserve} bank={plan.BankMobile} root={plan.RootRank} buffs={life.Mark}/{life.Thorns}");
        }
        var result=PlayPair(trip,label+(s.MissingBuff?" rested":""),Inspect);
        if(result==null) return null;
        int spent=trip.World.SpentMana-initialCost;
        Check(spent>0 && spent<=limit,"combat cost exceeded planned budget");
        Check(result.Value.Experience==xp,"XP receipt differs from confirmed kills");
        Console.WriteLine($"xp credited={result.Value.Experience} seed={seed} hero={level} kit={kit} combatCost={spent}/{limit} progress={result.Value.Progress}");
        if(s.MissingBuff)
        {
            if(departures==0)
                foreach(bool attack in new[]{false,true}) Interruption(NewTrial(approved[0]),attack);
            var auto=NewTrial(approved[0]);
            Check(!Readiness.CanRefill(auto.First),"expected no safe seating");
            int paid=-1;
            var resumed=PlayPair(auto,label+" auto",(frame,cmd)=>{
                Inspect(frame,cmd);
                paid=auto.World.SpentMana;
                Check(paid==initialCost && frame.Mana>=85 && frame.Time is >3.1 and <24 &&
                    frame.Pos==auto.First.Pos && frame.Bag!.Water==auto.First.Bag!.Water,"missing autonomous regeneration");
            },true);
            var end=auto.World.Observe(1000);
            int water=auto.First.Bag!.Water-end.Bag!.Water;
            Console.WriteLine($"automatic mana={auto.World.SpentMana-paid}/{limit} waterAfterCombat={water}");
            Check(resumed!=null && resumed.Value.Experience==xp && resumed.Value.Progress==result.Value.Progress &&
                auto.World.SpentMana-paid<=limit && water==1 && water==auto.World.Issued.GetValueOrDefault(Op.Drink),
                "missing automatic recovery or receipt");
            departures++;
        }
        return result.Value.Progress;
    }

    private static void Interruption(Scene scene,bool attack)
    {
        var (world,d,_,_,a,_,_)=scene;
        for(int i=1;i<60;i++)
        {
            world.Advance(i*.1,.1);
            var s=world.Observe(i);
            var order=d.Step(s);
            if(!order.Reason.Contains("ману стоя")) {world.Apply(s,order); continue;}
            Check(order.Op==Op.Wait && order.Forecast==null,"armed a projected attack");
            // Hold observed mana constant to simulate an unavailable recovery.
            var next=s with {Time=s.Time+(attack?.1:20.1),Seq=s.Seq+1,Last=null,
                Units=s.Units.Select(u=>attack && u.Id==a.Id?u with {Attacker=true}:u).ToArray()};
            var cmd=d.Step(next);
            Console.WriteLine($"standing attacked={attack} elapsed={next.Time-s.Time:F1} action={cmd.Op} reason={cmd.Reason}");
            if(attack && cmd.Op==Op.Focus)
            {
                Check(cmd.Id==a.Id && FieldSafety.Allowed(next,cmd),"wrong defensive focus");
                next=next with {Time=next.Time+.1,Seq=next.Seq+1,Target=a.Id,Combat=true,
                    Last=new(next.Seq,cmd,"focus",next.Time)};
                cmd=d.Step(next);
                Console.WriteLine($"standing after focus action={cmd.Op} active={cmd.Id==a.Id}");
            }
            Check(cmd.Forecast?.Plan==null && FieldSafety.Allowed(next,cmd) &&
                (attack?cmd.Op is Op.Cast or Op.Melee && cmd.Id==a.Id:cmd.Op==Op.Walk),
                "standing recovery ignored its limit or a new threat");
            return;
        }
        throw new InvalidDataException("no standing recovery");
    }

    private static Scene PrepareDeparture(Scene scene,bool rest)
    {
        var (world,d,_,_,_,_,first)=scene;
        var s=first;
        int minimum=s.Vitals!.Mana;
        for(int tick=1;tick<=600;tick++)
        {
            world.Advance(tick*.1,.1);
            s=world.Observe(tick);
            var life=s.Vitals!;
            minimum=Math.Min(minimum,life.Mana);
            Check(!s.Dead && !s.Combat && s.Pos==first.Pos && world.BadCommands==0,"unsafe preparation");
            if(rest && !s.MissingBuff && !life.Gcd && life.Mana==life.Max)
            {
                int cost=life.Skills.Where(k=>k.Base is 1126 or 467).Sum(k=>k.Cost);
                Check(world.SpentMana==cost && minimum==life.Max-cost && life.Mark && life.Thorns,
                    "missing spell receipt before departure");
                Console.WriteLine($"rested t={s.Time:F1} paid={cost} min={minimum} mana={life.Mana} buffs={life.Mark}/{life.Thorns}");
                return scene with {First=s};
            }
            // The rested expedition starts only after natural regeneration.
            // The independent cold control takes every actual Director step.
            if(rest && !s.MissingBuff) continue;
            var cmd=d.Step(s);
            if(!rest && cmd.Op==Op.Walk)
            {
                Check(s.Mana<85 && life.Mark && life.Thorns && cmd.Forecast?.Plan==null &&
                    world.Kills==0 && s.Xp==first.Xp && FieldSafety.Allowed(s,cmd),"cold entry was not safely deferred");
                Console.WriteLine($"cold t={s.Time:F1} action={cmd.Op} why={cmd.Reason} mana={life.Mana}/{life.Max} paid={world.SpentMana} neighbors={s.Neighbors(scene.A)}+{s.Neighbors(scene.B)} open=False");
                return scene with {First=s};
            }
            Check(cmd.Op is Op.Wait or Op.Halt or Op.Heal && FieldSafety.Allowed(s,cmd),"unsafe preparation order");
            world.Apply(s,cmd);
        }
        throw new InvalidDataException("preparation did not complete");
    }
}
