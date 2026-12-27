using System.Text.Json;

// Offline, per-target admission only. No Director, command lane, live profile or mutable combat history.
internal static class JudgePull
{
    internal sealed record Enemy(int Level,int Hp,int Entry,bool Elite,float? X=null,float? Y=null,
        float? Z=null,bool Hostile=true,bool Sight=true,float Aggro=0);
    internal sealed record Skill(int Base,int Rank,int Cost,int CastMs,float? Range=null,bool Ready=true,
        int? CooldownMs=null);
    internal sealed record Trial(JsonElement Key,int Level,int Hp,int MaxHp,int Mana,int MaxMana,int Form,
        Enemy[] Enemies,Skill[] Skills,float Range,string Role,bool Mark=false,bool Thorns=false,bool StompReady=false);
    internal sealed record Result(JsonElement Key,bool Accept,string Reason);
    private static readonly JsonSerializerOptions Schema=new() {RespectRequiredConstructorParameters=true};

    // In this experiment AttackStart binds all members. A formation conveys that fact through
    // Assistance.Risk without relocating enemies or treating a planned pull as self-defense.
    // Every non-primary actor in the input is a linked enemy, never an ambient bystander.
    internal static void WithLinks(IEnumerable<Trial> rows,Action read)
    {
        var graph=new Dictionary<int,HashSet<int>>();
        foreach(var trial in rows)
        {
            if(trial.Enemies.Length<2) continue;
            int entry=trial.Enemies[0].Entry;
            if(!graph.TryGetValue(entry,out var members)) graph[entry]=members=[];
            foreach(var other in trial.Enemies.Skip(1)) members.Add(other.Entry);
        }
        // Faction is unused for explicit formation links. No social fallback is enabled.
        var linked=graph.ToDictionary(p=>p.Key,p=>new Assistance.Profile(1,false,false,0,[..p.Value]));
        var dir=Directory.CreateTempSubdirectory("BuddyLab-JudgePull-");
        var path=Path.Combine(dir.FullName,Assistance.FileName);
        try
        {
            File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(linked));
            Assistance.Load(dir.FullName);
            read();
        }
        finally
        {
            Assistance.Load(Path.Combine(Paths.Root,"datasets","world-index"));
            File.Delete(path);
            dir.Delete();
        }
    }

    private static Actor Unit(Trial t,Enemy e,int i)
    {
        Point p=(e.X,e.Y,e.Z) switch
        {
            (float x,float y,float z)=>new(x,y,z),
            (null,null,null) when t.Enemies.Length==1=>new(t.Range,0,0),
            _=>throw new InvalidDataException("Expected relative X,Y,Z for every pack member")
        };
        if(e.Level<=0 || e.Entry<=0 || e.Hp<=0 || e.Aggro<0 || !float.IsFinite(p.Distance(default)))
            throw new InvalidDataException("Invalid opponent");
        return new((ulong)i+1,e.Entry,p,e.Level,Hostile:e.Hostile,Sight:e.Sight,
            Aggro:e.Hostile?e.Aggro:0,Health:e.Hp,Elite:e.Elite);
    }

    private static Snapshot Start(Trial t)
    {
        if(t.Level<=0 || t.MaxHp<=0 || t.Hp<=0 || t.Hp>t.MaxHp ||
            t.MaxMana<=0 || t.Mana<0 || t.Mana>t.MaxMana || t.Range<0 ||
            t.Enemies.Length==0 || t.Skills.DistinctBy(k=>k.Base).Count()!=t.Skills.Length ||
            t.Skills.Any(k=>k.Base<=0 || k.Rank<=0 || k.Cost<0 || k.CastMs<0 || k.Range<0 || k.CooldownMs<0))
            throw new InvalidDataException("Invalid resources, spellbook or empty pack");
        var units=t.Enemies.Select((u,i)=>Unit(t,u,i)).ToArray();
        var book=t.Skills.Select(k=>new Ability(k.Base,k.Rank,k.Cost,k.CastMs,
            k.Range??(k.Base==5176?30:0),k.Ready,RequiredForm:k.Base==20549?null:0,CooldownMs:k.CooldownMs)).ToArray();
        var vitals=new Vital(t.Mana,t.MaxMana,book,false,false,t.Thorns,0,false,
            Mark:t.Mark,MaxHealth:t.MaxHp,StompReady:t.StompReady);
        // A synthetic active objective permits testing the actual quest rules. Work=null
        // would bypass resource checks and Work=[] would disallow every assisted pull.
        const int objective=int.MaxValue;
        return new(1,1,default,Stage.Unknown,Stage.Unknown,units,new(),Slots:2,Level:t.Level,
            Hp:(int)(100L*t.Hp/t.MaxHp),Mana:(int)(100L*t.Mana/t.MaxMana),Vitals:vitals,Form:t.Form,
            Target:units[0].Id,Journal:[new(objective,Stage.Active)],
            Work:[new(objective,0,0,1,[units[0].Entry],[],[],BasicKill:true)]);
    }

    internal static Result Assess(Trial trial)
    {
        var s=Start(trial);
        var enemy=s.Units[0];
        int adds=s.Neighbors(enemy);
        if(adds!=s.Units.Length-1) throw new InvalidDataException("Incomplete simultaneous pack");
        Result Verdict(string why,bool ok=false)=>new(trial.Key,ok,adds>0?$"{why}|linked={adds}":why);

        if(!enemy.Sight) return Verdict("sight");
        if(s.MissingBuff) return Verdict("MissingBuff");
        if(s.Pos.Distance(enemy.Pos)>s.OpeningRange) return Verdict("range");
        if(s.TooStrong(enemy)) return Verdict("TooStrong");
        if(!s.CanPullGroup(enemy)) return Verdict("CanPullGroup");
        if(!s.CanEngage(enemy)) return Verdict("CanEngage");
        // The forecast also needs a usable opener. Preserve the precise rejection
        // reason before CombatBook collapses an unusable rank to a missing estimate.
        if(s.Vitals is {} v && v.Skills.SingleOrDefault(k=>k.Base==5176) is {} opener &&
            DecisionV2.Unavailable(opener,v,s) is {} unavailableOpener) return Verdict(unavailableOpener);
        var memory=CombatExperience.Empty();
        var strategy=new IntentPlanner(false,false,memory);
        if(!strategy.Targets(s,[s.Work![0].Quest],new Travel(true),contact:true).Any(u=>u.Id==enemy.Id))
            return Verdict("IntentPlanner.Targets");
        var prediction=BattleForecast.Estimate(s,enemy,memory);
        if(BattleForecast.Refuse(s,enemy,prediction) is {} problem) return Verdict("forecast:"+problem);
        var shot=new Druid().Fight(s,enemy,false);
        if(shot.Op!=Op.Cast || shot.Id!=enemy.Id) return Verdict("Fight:"+shot.Op);
        var skill=s.Vitals!.Skills.Single(k=>k.Rank==shot.Spell);
        return DecisionV2.Unavailable(skill,s.Vitals,s) is {} unavailable
            ? Verdict(unavailable) : Verdict("cast",true);
    }

    private static IEnumerable<Trial> Read(string path)
    {
        foreach(string line in File.ReadLines(path))
        {
            var trial=JsonSerializer.Deserialize<Trial>(line,Schema);
            if(trial is not {Key.ValueKind:JsonValueKind.String or JsonValueKind.Number,Enemies:not null,Skills:not null})
                throw new InvalidDataException("Invalid trial key or arrays");
            yield return trial;
        }
    }

    internal static void Run(string input,string output)
    {
        if(string.Equals(Path.GetFullPath(input),Path.GetFullPath(output),StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Output must be separate from input");
        WithLinks(Read(input),()=>
        {
            using var writer=new StreamWriter(output);
            foreach(var row in Read(input)) writer.WriteLine(JsonSerializer.Serialize(Assess(row)));
        });
    }
}
