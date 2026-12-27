using System.Text.Json;

// A sample describes one encounter, not one frame. No character, GUID, loot or chat is persisted.
internal sealed record Encounter(int Map, int Entry, int Level, int Difference, double Strength,
    int Neighbors, bool Fed, double Distance, int Rank, int HealthLost, int ManaSpent,
    int Floor, int Peak, double Seconds, bool Dangerous, bool Fatal, bool Won,
    int CellX,int CellY,int Height,bool? Interrupted=null,string? CostEvidence=null)
{
    // Old archives contain totals but no execution history. Multiple full health
    // bars of loss over a prolonged fight cannot establish an ordinary kill price.
    // In new samples actual attack progress decides, regardless of duration.
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool TimingReliable=>!(Interrupted??(Seconds>=90 && HealthLost>=300));
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool CostReliable=>TimingReliable && (CostEvidence is "damage" or "mixed" ||
        CostEvidence==null && HealthLost>0);

    public static int Cell(float coordinate)=>(int)MathF.Floor(coordinate/64);
    public static Encounter Start(Snapshot s,Actor enemy)
    {
        int others=s.Neighbors(enemy);
        return new(s.Map,enemy.Entry,s.Level,enemy.Level-s.Level,
            enemy.Health/(double)Math.Max(1,s.Vitals!.MaxHealth),others,s.Camp?.Kitchen?.Fed==true,
            enemy.Pos.Distance(s.Pos),s.Vitals.Skills.FirstOrDefault(k=>k.Base==5176)?.Rank??0,
            0,0,s.Hp,0,0,false,false,false,Cell(s.Pos.X),Cell(s.Pos.Y),(int)MathF.Floor(s.Pos.Z/30));
    }
}
internal readonly record struct Estimate(double Damage,double Mana,double Seconds,double Danger,int Similar);
internal sealed class CombatExperience
{
    private const int Limit=512;
    private string FilePath {get;init;}=Path.Combine(Paths.Root,"datasets","agent","combat-experience.json");
    internal int Samples=>samples.Count;
    private readonly List<Encounter> samples=[];
    private Fight? fight;
    private Snapshot? lastPeace;
    private double previous=-1;
    private readonly bool persist;
    private CombatExperience(bool persist=false)=>this.persist=persist;

    internal static CombatExperience Empty()=>new();

    public static CombatExperience Load(bool persist=false,string? history=null)
    {
        var memory=history==null?new CombatExperience(persist):new CombatExperience(persist){FilePath=history};
        string path=memory.FilePath;
        try
        {
            if(File.Exists(path) && new FileInfo(path).Length is >0 and <1_000_000)
                foreach(var item in JsonSerializer.Deserialize<Encounter[]>(File.ReadAllBytes(path))??[])
                    if(item is {Level:>0,Entry:>0,Strength:>0 and <100,HealthLost:>=0,ManaSpent:>=0,
                        Floor:>=0 and <=100,Seconds:>0 and <900,Distance:>=0 and <=120,Peak:>0})
                        memory.Remember(item);
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException)
        { Console.Error.WriteLine("Combat history unavailable: "+e.Message); }
        return memory;
    }

    // Weighted nearest neighbours. Differences in level, health ratio, nearby packs and
    // spell rank limit transfer. Only clean solo victories teach ordinary kill cost.
    private static double Difference(Encounter x,Encounter y)=>
        Math.Abs(x.Difference-y.Difference)*.65+Math.Abs(x.Strength-y.Strength)*3+
        Math.Abs(x.Level-y.Level)*.19+Math.Abs(x.Neighbors-y.Neighbors)*.32+
        Math.Abs(x.Distance-y.Distance)*.018+(x.Rank==y.Rank?0:.7)+
        (x.Fed==y.Fed?0:.15)+(x.Entry==y.Entry?.0:.5)+(x.Map==y.Map?0:.4);

    // An unassisted retreat below the safety reserve is evidence against
    // upgrading the same opponent, not a sample of an ordinary victory.
    internal int SoloDeficit(Encounter input)
    {
        if(input.Difference<=0) return 0;
        int deficit=0;
        foreach(var x in samples)
        {
            if(!x.Dangerous || x.Won || !x.TimingReliable || x.Peak!=1 || x.Neighbors!=0 ||
                x.Map!=input.Map || x.Entry!=input.Entry || x.Level!=input.Level || x.Rank!=input.Rank ||
                x.Difference>input.Difference || x.Strength>input.Strength || x.Distance<input.Distance ||
                x.Floor>=Forecast.SafetyReserve) continue;
            deficit=Math.Max(deficit,Math.Min(x.HealthLost,100-x.Floor));
        }
        return deficit;
    }

    public Estimate Predict(Encounter input)
    {
        double mass=0,loss=0,mana=0,seconds=0,bad=0,total=0;
        int count=0;
        foreach(var (sample,d) in samples.Where(x=>x.CostReliable || x.Dangerous)
                    .Select(x=>(x,Difference(input,x))).Where(pair=>pair.Item2<=2.6)
                    .OrderBy(pair=>pair.Item2).Take(12))
        {
            double weight=1/((1+d)*(1+d));
            total+=weight;
            if(sample.Dangerous) bad+=weight;
            if(!sample.CostReliable || !sample.Won || sample.Peak!=1 || sample.Rank!=input.Rank || sample.Level!=input.Level) continue;
            // Sum of hits can exceed a full bar when the druid heals. For the
            // survival gate predict the worst observed deficit, bounded by hits.
            loss+=weight*Math.Min(sample.HealthLost,100-sample.Floor);
            mana+=weight*sample.ManaSpent;
            seconds+=weight*sample.Seconds;
            mass+=weight;
            count++;
        }
        // Weak matches have little influence. Never use the estimates to bypass safety gates.
        return new(loss/(mass+.25),mana/(mass+.25),seconds/(mass+.25),bad/(1+total),count);
    }

    // Persistent coarse cells only affect preference. A once-dangerous region
    // loses its penalty as the druid levels up or later fights there succeed.
    public double Caution(Snapshot s,Point point,int entry)
    {
        int x=Encounter.Cell(point.X),y=Encounter.Cell(point.Y),z=(int)MathF.Floor(point.Z/30);
        double risk=0;
        foreach(var e in samples)
        {
            if(e.Map!=s.Map || s.Level>e.Level+2) continue;
            bool sameCell=e.CellX==x && e.CellY==y && e.Height==z;
            if(!sameCell && e.Entry!=entry) continue;
            if(e.Dangerous) risk+=(e.Fatal?60:20)*(sameCell?1:.18);
            else if(e.Won && e.CostReliable) risk*=sameCell?.7:.95;
        }
        return Math.Min(140,risk);
    }

    private sealed class Fight(Encounter start,ulong id,Snapshot s)
    {
        private readonly CombatEvidence evidence=new(s);
        private int hp=s.Hp,lowest=s.Hp,mana=s.Vitals!.Mana,spent,loss,peak;
        private bool retreat,kill,interrupted;
        private int targetHealth=int.MaxValue;
        private long receipt=-1;
        private double? failedSince;

        private void CheckProgress(Snapshot frame,Actor target)
        {
            if(interrupted) return;
            if(target.Health<targetHealth) failedSince=null;
            targetHealth=target.Health;
            if(frame.Last is not {Command.Op:Op.Cast or Op.Melee or Op.Focus} action ||
                action.Seq<=receipt || action.Command.Id!=id) return;
            receipt=action.Seq;
            // A rejected command is neither a hit nor evidence of a tough enemy.
            // Ignore a transient rejection and count each receipt only once.
            if(action.Issued) return;
            failedSince??=frame.Time;
            interrupted=frame.Time-failedSince.Value>=FieldLink.GraceSeconds;
        }
        public void Observe(Snapshot frame,bool escaping)
        {
            evidence.Observe(frame);
            int now=frame.Vitals!.Mana;
            spent+=Math.Max(0,mana-now);
            loss+=Math.Max(0,hp-frame.Hp);
            lowest=Math.Min(lowest,frame.Hp);
            hp=frame.Hp;
            mana=now;
            peak=Math.Max(peak,frame.Units.Count(u=>u.Attacker && !u.Dead));
            retreat|=escaping || frame.Last is {Issued:true,Command.Op:Op.Escape};
            if(frame.Units.FirstOrDefault(u=>u.Id==id) is { } target)
            {
                kill|=target.Dead && target.OwnLoot;
                if(!target.Dead) CheckProgress(frame,target);
            }
        }
        public Encounter? Finish(Snapshot end)
        {
            double seconds=end.Time-s.Time;
            bool dead=end.Dead || end.Hp==0;
            if(seconds is <.5 or >=900 || peak==0) return null;
            return start with {HealthLost=loss,ManaSpent=spent,Floor=lowest,Peak=peak,Seconds=seconds,
                Dangerous=dead || retreat || peak>1 || lowest<40,Fatal=dead,Won=kill && !dead && !retreat,
                Interrupted=interrupted,CostEvidence=evidence.Quality};
        }
    }

    private sealed record TerminalRow(string session,string heroId,int pid,string mode,string effect,Snapshot frame);

    // The dead frame is evidence only. It never enters the command loop.
    internal Encounter? CloseSession(string file,string? session,string? owner,int pid,long lastSeq)
    {
        if(fight==null || session is not {Length:32} || owner is not {Length:64} || pid<=0) return null;
        try
        {
            using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(input.Length is <1 or >262144) return null;
            if(JsonSerializer.Deserialize<TerminalRow>(input) is not {mode:"f31",effect:"dead",
                frame:{Dead:true,Hp:0,Units:not null,Vitals.MaxHealth:>0} end} row ||
                row.session!=session || row.heroId!=owner || row.pid!=pid || end.Seq<=lastSeq ||
                !double.IsFinite(end.Time) || end.Time<=previous || end.Time-previous>4 ||
                end.Map!=lastPeace?.Map || end.Level!=lastPeace.Level) return null;
            return Observe(end);
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException)
        {Console.Error.WriteLine("No verified final combat observation.");return null;}
    }

    public Encounter? Observe(Snapshot s,bool retreating=false,bool rebuilding=false)
    {
        bool unavailable=s.Blocked && !(s.Dead && s.Hp==0);
        if(s.Time<=previous || previous>=0 && s.Time-previous>4 || s.Vitals is not {MaxHealth:>0} ||
            unavailable || lastPeace!=null && lastPeace.Map!=s.Map)
        {
            Reset();
            if(unavailable || s.Vitals is not {MaxHealth:>0}) return null;
        }
        previous=s.Time;
        bool dead=s.Dead || s.Hp<=0;
        var enemy=s.Units.FirstOrDefault(u=>u.Attacker && !u.Dead);
        if(fight==null && enemy!=null && !dead && lastPeace is { } start && s.Time-start.Time<8)
        {
            var target=start.Units.FirstOrDefault(u=>u.Id==enemy.Id && !u.Dead);
            if(target is {Health:>0,Level:>0} && start.Hp>=60)
                fight=new(Encounter.Start(start,target),target.Id,start);
        }
        fight?.Observe(s,retreating);
        if(!dead && (s.Combat || enemy!=null)) return null;
        var result=fight?.Finish(s);
        fight=null;
        lastPeace=dead?null:s;
        if(result!=null && !rebuilding)
        {
            Remember(result);
            if(persist) Save();
        }
        return result;
    }

    private void Reset(){fight=null;lastPeace=null;previous=-1;}
    private void Remember(Encounter result)
    {
        samples.Add(result);
        if(samples.Count>Limit) samples.RemoveAt(0);
    }
    private void Save()
    {
        string temp=FilePath+"."+Environment.ProcessId+".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(samples));
            File.Move(temp,FilePath,true);
        }
        catch(Exception e) when(persist && e is IOException or UnauthorizedAccessException)
        { Console.Error.WriteLine("Cannot save combat history: "+e.Message); }
    }

    // Rebuild from immutable session logs in chronological order. Repeating the command
    // does not duplicate evidence. The encounter being evaluated is never its own neighbour.
    public static int Learn(string directory)
    {
        var model=new CombatExperience();
        int files=0,invalid=0,scored=0;
        double error=0;
        foreach(string file in Directory.EnumerateFiles(directory,"field-????????-??????.jsonl").Order())
        {
            files++;
            model.Reset();
            foreach(string line in FieldReview.Lines(file))
            {
                try
                {
                    using var row=JsonDocument.Parse(line);
                    var root=row.RootElement;
                    if(!root.TryGetProperty("mode",out var mode) || mode.GetString() is "observe" or "preview" or "scout")
                    { model.Reset();continue; }
                    if(!root.TryGetProperty("frame",out var raw) || raw.Deserialize<Snapshot>() is not {Units:not null} frame)
                    { invalid++;model.Reset();continue; }
                    if(model.Observe(frame,rebuilding:true) is not { } sample) continue;
                    var prediction=model.Predict(sample);
                    if(prediction.Similar>=2 && sample.Won && sample.Peak==1 && sample.CostReliable)
                    { error+=Math.Abs(prediction.Seconds-sample.Seconds);scored++; }
                    model.Remember(sample);
                }
                catch(JsonException){invalid++;model.Reset();}
            }
        }
        if(model.samples.Count==0){Console.Error.WriteLine("No completed encounters. Keeping previous model.");return 1;}
        model.Save();
        Console.WriteLine(JsonSerializer.Serialize(new {files,invalid,encounters=model.samples.Count,
            solo=model.samples.Count(x=>x.Won && x.Peak==1 && x.CostReliable),
            interrupted=model.samples.Count(x=>!x.CostReliable),danger=model.samples.Count(x=>x.Dangerous),
            fatal=model.samples.Count(x=>x.Fatal),scored,meanSecondsError=scored>0?error/scored:(double?)null}));
        return 0;
    }
}
