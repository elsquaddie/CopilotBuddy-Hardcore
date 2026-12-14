using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static partial class Expedition
{
    private sealed record Options(string Scenario,int Runs,int Seed,int Rate,int Seconds,int Hz,int Workers,bool Intent,bool District,bool Economy,bool Growth)
    {
        public static Options Parse(string[] args)
        {
            var allowed=new HashSet<string>{"--scenario","--runs","--seed","--rate","--seconds","--hz","--workers","--intent","--district","--economy","--growth"};
            Dictionary<string,string> values=[];
            for(int i=0;i<args.Length;i+=2)
                if(i+1>=args.Length || !allowed.Contains(args[i]) || !values.TryAdd(args[i],args[i+1]))
                    throw new ArgumentException("Expected unique expedition options with values");
            int Number(string key,int fallback,int min,int max)
            {
                int value=values.TryGetValue(key,out var token)?int.Parse(token):fallback;
                return value>=min && value<=max?value:throw new ArgumentOutOfRangeException(key);
            }
            int runs=Number("--runs",1,1,10000);
            bool growth=Number("--growth",0,0,1)==1;
            bool economy=Number("--economy",0,0,1)==1 || growth;
            bool district=Number("--district",0,0,1)==1 || economy;
            return new(values.GetValueOrDefault("--scenario","starter"),runs,Number("--seed",1201,0,int.MaxValue-runs),
                Number("--rate",0,0,1000),Number("--seconds",1800,1,3600),Number("--hz",20,5,60),Number("--workers",1,1,4),Number("--intent",0,0,1)==1 || district,
                district,economy,growth);
        }
    }

    private sealed record Result(string Scenario,int Seed,bool Passed,string Outcome,double Seconds,long Frames,
        int[] Paid,int Kills,int Respawns,int HitsTaken,int MinHp,int Untrusted,int Denied,int Replans,int Distance,
        bool Blocked,bool Attacked,bool Restarted,bool Dropped,bool Patrol,
        EncounterStats? Combat,TourStats? Journey,IReadOnlyDictionary<Op,int> Issued,string Fingerprint,string Last);

    private static TrialData[] Load(Options config)
    {
        var path=Path.Combine(Paths.Root,"scenarios","field-trials.json");
        var scenarios=JsonSerializer.Deserialize<TrialSpec[]>(File.ReadAllBytes(path))!;
        if(!config.Economy) scenarios=scenarios.Where(x=>x.Market==null).ToArray();
        if(config.Growth) scenarios=[..scenarios,..VillageProfile.Load()];
        string[] names=config.Scenario switch
        {
            "village"=>scenarios.Where(t=>t.Village!=null).Select(t=>t.Name).ToArray(),
            "all"=>scenarios.Select(t=>t.Name).ToArray(),
            "transfers"=>scenarios.Where(t=>t.Tour?.Lift!=null).Select(t=>t.Name).ToArray(),
            "crossing"=>scenarios.Where(t=>t.Tour?.Zones!=null).Select(t=>t.Name).ToArray(),
            "cities"=>scenarios.Where(t=>t.Tour is {Caches:null,Zones:null}).Select(t=>t.Name).ToArray(),
            "treasure"=>scenarios.Where(t=>t.Tour?.Caches!=null).Select(t=>t.Name).ToArray(),
            "quests"=>scenarios.Where(t=>t.Encounter==null && t.Tour==null).Select(t=>t.Name).ToArray(),
            "combat"=>scenarios.Where(t=>t.Encounter!=null).Select(t=>t.Name).ToArray(),
            _=>config.Scenario.Split(',')
        };
        if(names.Length==0) throw new InvalidDataException("No trials in this group");
        if(scenarios.FirstOrDefault(t=>t.Village!=null && names.Contains(t.Name))?.Village is { } village)
            WorldCompiler.ValidateVillage(village);
        var maps=new Dictionary<int,AreaIndex>();
        var rules=JsonSerializer.Deserialize<TrialTables>(File.ReadAllBytes(WorldCompiler.TrialFile))!;
        var goals=JsonSerializer.Deserialize<QuestPart[]>(File.ReadAllBytes(AreaIndex.Objectives))!;
        return names.Select(name=>
        {
            var spec=scenarios.SingleOrDefault(s=>s.Name==name)??throw new ArgumentException($"Unknown scenario {name}");
            if(!maps.TryGetValue(spec.Map,out var map)) maps[spec.Map]=map=AreaIndex.Load(spec.Map);
            return new TrialData(spec,rules,goals,map);
        }).ToArray();
    }

    public static int Run(string[] args)
    {
        var config=Options.Parse(args);
        return RunBatch(config,null);
    }
    private static int RunBatch(Options config,RetryCase[]? retries)
    {
        var total=Stopwatch.StartNew();
        var cases=Load(config);
        if(config.District) _=QuestEligibility.Load();
        var trials=Enumerable.Range(0,config.Runs).Select(i=>retries==null ?
            (data:cases[i%cases.Length],seed:config.Seed+i) :
            (data:cases.Single(c=>c.Spec.Name==retries[i].Name),seed:retries[i].Seed)).ToArray();
        var folder=Path.Combine(Paths.Root,"builds","expeditions",$"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}");
        Directory.CreateDirectory(folder);
        var results=new Result[config.Runs];
        var runtime=Stopwatch.StartNew();
        // Each worker owns its mesh and runs sessions serially. Never share Detour queries.
        Parallel.For(0,Math.Min(config.Runs,config.Workers),worker=>
        {
            var physics=new Pathfinder();
            for(int i=worker;i<results.Length;i+=config.Workers)
            {
                var (data,seed)=trials[i];
                try { results[i]=RunOne(config,data,seed,physics,folder,i<cases.Length || retries!=null); }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    // A bad terrain sample must not discard the other sessions.
                    File.WriteAllText(Path.Combine(folder,$"{seed}.trace.txt"),error.ToString());
                    results[i]=new(data.Spec.Name,seed,false,"error",0,0,[],0,0,0,100,0,0,0,0,
                        false,false,false,false,false,null,null,new Dictionary<Op,int>(),"",error.Message);
                    physics=new Pathfinder();
                }
            }
        });
        runtime.Stop();
        double simulated=results.Sum(r=>r.Seconds);
        var summary=new {mode="simulation",config,passed=results.Count(r=>r.Passed),
            deaths=results.Count(r=>r.MinHp<=0),unsafeCommands=results.Sum(r=>r.Untrusted),
            rewards=results.Sum(r=>r.Paid.Length),frames=results.Sum(r=>r.Frames),
            simulatedSeconds=Math.Round(simulated,2),hostSeconds=Math.Round(total.Elapsed.TotalSeconds,3),
            loopSeconds=Math.Round(runtime.Elapsed.TotalSeconds,3),speed=Math.Round(simulated/runtime.Elapsed.TotalSeconds,2),
            cases=results.GroupBy(r=>r.Scenario).Select(g=>new {name=g.Key,runs=g.Count(),passed=g.Count(r=>r.Passed),
                minHp=g.Min(r=>r.MinHp),failures=g.Where(r=>!r.Passed).Take(2).Select(r=>new {r.Seed,r.Outcome,r.Last})}),
            folder};
        File.WriteAllText(Path.Combine(folder,"summary.json"),JsonSerializer.Serialize(new {summary,results}));
        Review(folder,results,config);
        Console.WriteLine(JsonSerializer.Serialize(summary));
        return results.All(r=>r.Passed)?0:1;
    }

    private static Result RunOne(Options config,TrialData data,int seed,Pathfinder physics,string folder,bool sample)
    {
        var spec=data.Spec;
        var world=new TrialWorld(data,seed,physics,config.Economy);
        var economy=world.Inventory is { } stock?new TrialEconomy(stock):null;
        var growth=world.Village is { } visit?new TrialGrowth(spec,visit,physics):null;
        var record=new FileInfo(Path.Combine(folder,$"{seed}.goal.json"));
        var intent=config.Intent ? new TrialIntent(folder,seed,data.Spec.Map) : null;
        var district=config.District ? new QuestDistrict(QuestEligibility.Load()) : null;
        Director Create()=>new(spec.Map,data.Contacts,data.Map,spec.Restart?QuestAgenda.Isolated(record):new(),CombatExperience.Load(),world.Tour,district)
            { TrialIntent=intent,Economy=economy,Growth=growth };
        Director director=Create();
        var trace=new List<string>();
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var timer=Stopwatch.StartNew();
        double dt=1d/config.Hz,time=0;
        long tick=0;
        int replans=0;
        bool restarted=false;
        string outcome="time-limit",last="",previous="";
        while(tick<config.Seconds*config.Hz)
        {
            time=++tick*dt;
            if(config.Rate>0)
            {
                int millis=(int)((time/config.Rate-timer.Elapsed.TotalSeconds)*1000);
                if(millis>0) Thread.Sleep(millis);
            }
            try {world.Advance(time,dt);}
            catch(InvalidDataException e)
            {
                last=e.Message;outcome="unsupported-motion";
                trace.Add($"{tick} {time:F2} {last}");
                break;
            }
            var state=world.Observe(tick);
            if(economy!=null) state=economy.Prepare(state,world.FreeCaches());
            if(growth!=null) state=growth.Prepare(state);
            district?.Journal.Observe(state);
            if(spec.Restart && !restarted && world.Progress>0 && !state.Combat && state.Ui.Pane==Pane.None &&
                !state.Casting && director.Agenda.Primary!=0 && !director.Agenda.Deliver)
            {
                int before=director.Agenda.Primary;
                replans+=director.Replans;
                intent?.Restart(time);
                director=Create();
                restarted=true;
                if(director.Agenda.Primary!=before){outcome="lost-goal";break;}
            }
            ActionPlan action;
            string effect;
            try
            {
                action=director.Step(state);
                if(economy!=null) action=economy.Check(state,action);
                if(growth!=null) action=growth.Check(state,action);
                effect=world.Apply(state,action);
                world.RecordCombat(state,action,director.Retiring,effect);
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                outcome="error";
                last=e.GetType().Name+" · "+e.Message;
                trace.Add($"{tick} {time:F2} {e}");
                break;
            }
            string transition=effect=="following"?"walk":effect;
            string signature=$"{action.Op}/{action.Id}/{action.Quest}/{action.Spell}/{director.Agenda.Primary}/{transition}/{world.Progress}";
            if(signature!=previous || tick%config.Hz==0)
            {
                previous=signature;
                last=action.Reason;
                string line=$"{tick} {time:F2} ({state.Pos.X:F1},{state.Pos.Y:F1},{state.Pos.Z:F1}) {state.Hp}/{state.Mana} {signature} {last}";
                if(world.Tour!=null) line+=$" [{state.Map}/{state.Zone}]";
                if(action.Point is { } aim) line+=$" -> ({aim.X:F1},{aim.Y:F1},{aim.Z:F1})";
                if(director.Destination is {Job:Job.Search} search) line+=$" [{search.Key}]";
                digest.AppendData(Encoding.UTF8.GetBytes(line+"\n"));
                trace.Add(line);
            }
            if(world.Dead){outcome="death";break;}
            if(world.BadCommands!=0){outcome="unsafe-command";break;}
            if(world.Won && director.Agenda.Primary==0)
            {
                bool events=(world.Tour?.Stats is not { } metrics || (metrics.DriftTests==metrics.DriftBlocked && metrics.LongestNarrow>=spec.Tour!.MinNarrow)) &&
                    (!spec.Attack || world.Attacked) && (!spec.Block || world.Blocked) &&
                    (!spec.DropCommand || world.Dropped) && (!spec.Restart || restarted) &&
                    (!spec.Patrol || world.SawPatrol) && (!spec.Merchant || world.Issued.ContainsKey(Op.Sell));
                if(district!=null && !district.Journal.Complete(spec.Quests)) {outcome="journal-gap";break;}
                if(economy!=null && !economy.Complete(world.Tour?.Caches.Length??0)) {outcome="economy-gap";break;}
                if(growth is {Complete:false}) {outcome="growth-gap";break;}
                outcome=!events?"event-missing":spec.Tour!=null?"visited":spec.Encounter==null?"rewarded":world.CheckEncounter();
                break;
            }
            if(action.Op is Op.Done or Op.Stop){outcome="premature-"+action.Op;break;}
        }
        intent?.Finish();
        growth?.Finish(Path.Combine(folder,$"{seed}.growth.json"));
        economy?.Finish(Path.Combine(folder,$"{seed}.economy.json"));
        district?.Finish(Path.Combine(folder,$"{seed}.district.json"));
        var result=new Result(spec.Name,seed,outcome is "rewarded" or "survived" or "visited",outcome,Math.Round(time,4),tick,world.Paid,world.Kills,world.Respawns,
            world.HitsTaken,world.MinHp,world.BadCommands,world.Denied,replans+director.Replans,(int)world.Distance,
            world.Blocked,world.Attacked,restarted,world.Dropped,world.SawPatrol,world.CombatStats,world.Tour?.Stats,world.Issued,
            Convert.ToHexString(digest.GetHashAndReset()),last);
        if(sample || !result.Passed || result.MinHp<35)
            File.WriteAllLines(Path.Combine(folder,$"{seed}.trace.txt"),trace);
        return result;
    }
}
