using System.Diagnostics;
using System.Text.Json;

internal static partial class Campaign
{
    public const double Step=.1;
    private static readonly int[] controls=[1,6,10,15,20,25,30];
    internal sealed record Settings(string[] Openings,int[] Vendors,int[] Trainers,int[] Priorities,WaterPack Water);
    private sealed record Inputs(Settings Config,TrialSpec Starter,TrialTables Tables,QuestPart[] Goals,AreaIndex Map,
        CampaignAreas Areas,CampaignLoot Loot);

    public static int Run(string[] args)
    {
        if(args.Length!=2 || args[0] is not ("controls" or "journey" or "strategy") || !int.TryParse(args[1],out int seed) || seed<1)
            throw new ArgumentException("campaign controls|journey|strategy SEED");
        var inputs=LoadInputs();
        return RunCampaign(args[0],seed,inputs);
    }

    private static Inputs LoadInputs()
    {
        var map=AreaIndex.Load(1);
        var areas=CampaignAreas.Load(1,map);
        var rules=JsonSerializer.Deserialize<TrialTables>(File.ReadAllBytes(WorldCompiler.TrialFile))!;
        var goals=JsonSerializer.Deserialize<QuestPart[]>(File.ReadAllBytes(AreaIndex.Objectives))!;
        var config=JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(Path.Combine(Paths.Root,"scenarios","campaign.json")))!;
        var trials=JsonSerializer.Deserialize<TrialSpec[]>(File.ReadAllBytes(Path.Combine(Paths.Root,"scenarios","field-trials.json")))!;
        var open=config.Openings.Select(name=>trials.Single(t=>t.Name==name)).ToArray();
        var starter=open.First() with {
            Quests=open.SelectMany(t=>t.Quests).Distinct().ToArray(),
            Delivery=open.SelectMany(t=>t.Delivery).Distinct().ToArray(),
            Rewards=open.SelectMany(t=>t.Rewards??[]).ToDictionary(r=>r.Key,r=>r.Value)};
        if(starter.Level!=1 || open.Any(t=>t.Map!=1 || t.Prerequisites?.Length>0 || t.Attack || t.Patrol ||
            t.Market!=null || t.Merchant || t.Encounter!=null || t.Village!=null || t.Tour!=null))
            throw new InvalidDataException("Invalid fresh campaign profile");
        var loot=CampaignLoot.Load(areas.Spawns.Select(s=>s.Entry)
            .Concat(goals.Where(g=>starter.Quests.Contains(g.Quest)).SelectMany(g=>g.Creatures)).Distinct());
        return new Inputs(config,starter,rules,goals,map,areas,loot);
    }

    private static int RunCampaign(string mode,int seed,Inputs inputs)
    {
        string folder=Path.Combine(Paths.Root,"builds","campaigns",$"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}");
        Directory.CreateDirectory(folder);
        Console.WriteLine(folder);
        if(mode=="strategy")
        {
            var strategy=new CampaignStrategy(CampaignPace.Load(inputs.Areas));
            return RunOne(inputs,folder,seed,1,false,strategy:strategy)?0:1;
        }
        if(mode=="journey") return RunOne(inputs,folder,seed,1,false)?0:1;
        bool pass=true;
        foreach(var level in controls) pass&=RunOne(inputs,folder,seed+level,level,true);
        return pass?0:1;
    }

    private static bool RunOne(Inputs input,string root,int seed,int level,bool control,TacticSession? tactics=null,CampaignStrategy? strategy=null)
    {
        var elapsed=Stopwatch.StartNew();
        var hero=Guid.NewGuid().ToString("N");
        var dir=Directory.CreateDirectory(Path.Combine(root,hero)).FullName;
        string path=Path.Combine(dir,"events.jsonl");
        using var log=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read));
        int[] initial=control?StudyCatalog.ClassThrough(level):[5176,5185];
        var spec=input.Starter with {Water=0,BagSlots=16};
        if(control) spec=spec with {Water=5,BagSlots=15,Zone=input.Areas.Zone(level),Start=input.Areas.Start(level),Quests=[],Delivery=[],Rewards=null};
        spec=CampaignStats.Profile(spec,level,initial);
        var data=new TrialData(spec,input.Tables,input.Goals,input.Map,input.Areas);
        var journey=new CampaignWorld(hero,log,data,input.Areas,input.Loot,initial,input.Config,strategy);
        var world=new TrialWorld(data,seed,new(),true){Journey=journey};
        var intent=new TrialIntent(dir,seed,1);
        var district=new QuestDistrict(QuestEligibility.Load());
        var economy=new TrialEconomy(world.Inventory!);
        var director=new Director(1,data.Contacts,data.Map,new(),tactics==null?CombatExperience.Load():CombatExperience.Empty(),null,district)
            {TrialIntent=intent,Economy=economy,Campaign=journey.Plan};
        var s=world.Observe(0);
        journey.Note(s,"start",detail:$"{(control?"control":"journey")}/{seed}");
        var trace=new Queue<string>();
        int total=journey.Xp.Total,current=level;
        var returns=new CampaignReturn();
        var measures=new CampaignMeasures();
        int quota=tactics==null?2:3;
        double last=0,lastCredit=0;
        int services=0;
        int lastZone=0,scanned=0,rewards=-1;
        var listings=QuestCatalog.Known(1).Where(q=>q.Level<=30).ToLookup(q=>q.Zone);
        var omissions=new Dictionary<int,string>();
        var rules=QuestEligibility.Load();
        string outcome="deadline",previous="";
        try
        {
            for(long tick=1;tick<=(control?12000:5_000_000);tick++)
            {
                journey.Tick=tick;
                world.Advance(tick*Step,Step);
                s=economy.Prepare(world.Observe(tick),world.FreeCaches());
                district.Journal.Observe(s);
                tactics?.Observe(s,journey.Xp.Total);
                measures.Observe(s,journey.Xp.Total!=total);
                if(!control && (s.Zone!=lastZone || scanned!=s.Level || rewards!=district.Journal.Paid.Count))
                {
                    lastZone=s.Zone;
                    scanned=s.Level;
                    rewards=district.Journal.Paid.Count;
                    foreach(var q in listings[s.Zone].Where(q=>!spec.Quests.Contains(q.Quest)))
                        omissions[q.Quest]=rules.Reject(s,q.Quest)??(q.Start==null?"missing-source":
                            q.End==null?"missing-receiver":"outside-trial-offers");
                }
                if(world.Dead){outcome="death";break;}
                if(world.BadCommands!=0){outcome="unsafe";break;}
                if(journey.Xp.Total!=total){lastCredit=last=s.Time;total=journey.Xp.Total;}
                if(services!=journey.Lessons+journey.Sales || s.Last is {Issued:true,Command.Op:Op.StockWater})
                {
                    services=journey.Lessons+journey.Sales;
                    last=s.Time;
                }
                if(!journey.Plan.Active && district.Journal.Complete(spec.Quests)) journey.Plan.Active=true;
                if(s.Level!=current || tick%30000==0)
                {
                    current=s.Level;
                    log.Flush();
                    Console.WriteLine($"{hero[..8]} L{s.Level} XP={total} kills={world.Kills} loot={journey.Collected} money={s.Camp!.Coins} skills={journey.Lessons} t={s.Time:F1} host={elapsed.Elapsed.TotalSeconds:F1}");
                }
                if(tick%300==0) log.Flush();
                if(s.Time-last>900 || s.Time-lastCredit>2100){outcome="no-progress";break;}
                if((control?world.Kills>=quota && journey.Collected>=quota:s.Level==30) && world.Won && !s.Moving &&
                   !s.Units.Any(a=>a.Dead && a.OwnLoot && a.Reach) &&
                   !s.Casting && s.Ui.Pane==Pane.None && director.Services?.Pending!=true && economy.Complete(0) && district.Journal.Complete(spec.Quests))
                {
                    outcome="finish";
                    break;
                }
                var action=economy.Check(s,director.Step(s));
                if(tactics!=null) action=tactics.Select(s,action,director.Retiring);
                returns.Observe(s,intent.Current,journey);
                var effect=world.Apply(s,action);
                tactics?.Applied(s,action,effect);
                if(effect=="loot")
                    journey.Note(s,s.Units.Any(u=>u.Id==action.Id && u.Dead)?"loot":"gather",id:(long)action.Id);
                if(action.Op==Op.Cast && effect=="cast" && !s.Combat && action.Forecast!=null)
                    journey.Note(s,"pull",action.Quest,JsonSerializer.Serialize(new{action.Forecast.Seconds,
                        action.Forecast.Mana,action.Forecast.DamagePct}), (long)action.Id);
                if(tick%300==0) journey.Note(s,"position",director.Agenda.Primary,action.Op.ToString());
                if(action.Reason!=previous || tick%200==0)
                {
                    previous=action.Reason;
                    if(trace.Count==40) trace.Dequeue();
                    trace.Enqueue($"{tick} enemies={s.Units.Count(a=>a.Attacker)} {s.Pos.X:F1} {s.Pos.Y:F1} {s.Pos.Z:F1} HP{s.Hp} MP{s.Mana} slots{s.Slots} {action.Op} {action.Id} {effect} {action.Reason}");
                }
                if(action.Op is Op.Stop or Op.Done){outcome=action.Reason;break;}
            }
            journey.Note(s,outcome);
            journey.End();
            log.Close();
            if(outcome=="finish") CampaignAudit.Verify(path,level,world.Kills,journey.Collected,returns.Confirmed,spec.Quests,input.Areas);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            outcome="error";
            trace.Enqueue(ex.ToString());
            Console.WriteLine(ex.Message);
        }
        intent.Finish();
        district.Finish(Path.Combine(dir,"district.json"));
        File.WriteAllBytes(Path.Combine(dir,"omissions.json"),JsonSerializer.SerializeToUtf8Bytes(omissions));
        economy.Finish(Path.Combine(dir,"economy.json"));
        bool passed=outcome=="finish";
        var result=new {hero,seed,control,level,passed,outcome,end=s.Level,journey.Xp.Total,world.Kills,journey.Collected,
            world.Paid,world.HitsTaken,world.MinHp,world.BadCommands,world.Denied,world.Distance,journey.Sales,journey.Lessons,
            s.Camp!.Coins,s.Time,resume=returns.Confirmed,journey.Plan.UnsafeReturns,world.Respawns,world.Issued,
            flights=director.Services?.ConfirmedFlights??0,proficiencies=director.Services?.ConfirmedSkills??0,
            uncertain=director.Services?.Unconfirmed??0,measures.Combats,measures.Adds,measures.MinMana,measures.Longest,
            book=s.Vitals!.Skills.Select(k=>new {k.Base,k.Rank}),host=elapsed.Elapsed.TotalSeconds};
        var json=JsonSerializer.Serialize(result);
        File.WriteAllText(Path.Combine(dir,"result.json"),json);
        File.WriteAllLines(Path.Combine(dir,"last.txt"),trace);
        tactics?.Finish(dir,hero,seed,level,outcome,journey.Xp.Total,world,s);
        strategy?.Finish(dir,seed,s);
        if(tactics==null || !passed) Console.WriteLine(json);
        if(!passed) foreach(string line in trace.TakeLast(3)) Console.WriteLine(line);
        return passed;
    }
}
