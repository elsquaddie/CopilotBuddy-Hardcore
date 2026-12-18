using System.Globalization;
using System.Text;
using System.Text.Json;

// Passive analysis of the numeric SavedVariables table. No Lua interpreter,
// raw lines, unit IDs, labels, coordinates or executable decisions in output.
internal static partial class ManualSession
{
    private const int MaxRows=72000,MaxBytes=24*1024*1024,GapMs=250,HorizonMs=8000;
    private static InvalidDataException Invalid()=>new("Invalid F2 observation table");

    private sealed record Frame(int Seq,int Ms,int Hp,int Mp,bool Combat,bool Dead,int Entry,int TargetHp,
        bool TargetDead,int Slots,int Start,int Success,int Failed,int Level,int Form,bool TargetFrame,
        bool CastingBar,bool LootFrame,int Kind,int Target,int Advice,CombatSample? Observation,DefenseSample? Defense)
    {
        internal int Spell=>Math.Max(Start,Math.Max(Success,Failed));
        internal bool SameTarget(Frame b)=>Entry>0 && Target>0 && Target==b.Target && Entry==b.Entry;
        internal bool Gap(Frame b)=>Seq!=b.Seq+1 || Ms-b.Ms>GapMs;
    }

    private static readonly int[] Limits=[MaxRows,86400000,100,100,1,1,16777215,100,1,200,
        16777215,16777215,16777215,80,10,1,1,1,2,MaxRows,9492];

    private static readonly HashSet<int> Spells=AllowedSpells();

    private static HashSet<int> AllowedSpells()
    {
        using var stream=typeof(ManualSession).Assembly.GetManifestResourceStream("BuddyLab.F2Observer")
            ??throw new InvalidDataException("Missing F2 spell catalog");
        using var reader=new StreamReader(stream);
        string source=reader.ReadToEnd();
        const string marker="local spellIDs = {";
        int start=source.IndexOf(marker,StringComparison.Ordinal);
        if(start<0) throw new InvalidDataException("Missing F2 spell list");
        start+=marker.Length;
        int end=source.IndexOf('}',start);
        if(end<=start) throw new InvalidDataException("Empty F2 spell list");
        return source[start..end].Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Select(id=>int.Parse(id,NumberStyles.None,CultureInfo.InvariantCulture)).ToHashSet();
    }

    // Only a list of quoted integer tuples and optional WoW array comments.
    private ref struct Table(ReadOnlySpan<char> text)
    {
        private ReadOnlySpan<char> rest=text;
        private void Space()=>rest=rest.TrimStart(" \t\r\n");
        private bool Eat(char c)
        {
            if(rest.IsEmpty || rest[0]!=c) return false;
            rest=rest[1..];
            return true;
        }
        private void Need(char c)
        {
            if(!Eat(c)) throw Invalid();
        }
        private int Number(int max)
        {
            int i=0;
            while(i<rest.Length && char.IsAsciiDigit(rest[i])) i++;
            if(i is 0 or >9 || !int.TryParse(rest[..i],NumberStyles.None,CultureInfo.InvariantCulture,out int n) ||
                n>max) throw Invalid();
            rest=rest[i..];
            return n;
        }
        private Frame ReadFrame()
        {
            Need('"');
            Span<int> n=stackalloc int[Limits.Length];
            for(int i=0;i<n.Length;i++)
            {
                if(i>0) Need(',');
                n[i]=Number(Limits[i]);
            }
            CombatSample? combat=null;
            if(Eat(','))
            {
                ReadOnlySpan<int> limits=[101,6,60001,60001,60000,60001,6,9492,1000000,6,10000000,3];
                Span<int> fields=stackalloc int[limits.Length];
                for(int i=0;i<limits.Length;i++)
                {
                    if(i!=0) Need(',');
                    fields[i]=Number(limits[i]);
                }
                combat=CombatSample.Decode(fields);
            }
            DefenseSample? defense=null;
            if(combat!=null && Eat(','))
            {
                ReadOnlySpan<int> limits=[12,2*MaxRows,16777215,16777215,1000000,255,7,10,8,16777215,60001,100,4,2*MaxRows];
                Span<int> fields=stackalloc int[limits.Length];
                for(int i=0;i<limits.Length;i++)
                {
                    if(i!=0) Need(',');
                    fields[i]=Number(limits[i]);
                }
                defense=DefenseSample.Decode(fields);
            }
            Need('"');
            return new(n[0],n[1],n[2],n[3],n[4]!=0,n[5]!=0,n[6],n[7],n[8]!=0,n[9],n[10],n[11],n[12],
                n[13],n[14],n[15]!=0,n[16]!=0,n[17]!=0,n[18],n[19],n[20],combat,defense);
        }

        internal List<Frame> Parse()
        {
            const string key="F2ObserverDB";
            Space();
            if(!rest.StartsWith(key,StringComparison.Ordinal)) throw Invalid();
            rest=rest[key.Length..];
            Space();Need('=');Space();Need('{');Space();
            var rows=new List<Frame>();
            while(!Eat('}'))
            {
                if(rows.Count>=MaxRows) throw Invalid();
                var frame=ReadFrame();
                Validate(frame,rows.LastOrDefault());
                rows.Add(frame);
                Space();
                if(!Eat(',')) { Need('}');break; }
                Space();
                if(Eat('-'))
                {
                    Need('-');rest=rest.TrimStart(" \t");Need('[');
                    if(Number(MaxRows)!=rows.Count) throw Invalid();
                    Need(']');rest=rest.TrimStart(" \t");Eat('\r');Need('\n');Space();
                }
            }
            Space();
            if(!rest.IsEmpty || rows.Count==0) throw Invalid();
            return rows;
        }
    }

    private static void Validate(Frame row,Frame? prev)
    {
        if(row.Defense?.Valid(row)==false || row.Observation?.Valid(row)==false || !ValidAdvice(row) || row.Level<23 || row.Target>row.Seq || row.Entry==0 && (row.TargetHp!=0 || row.TargetDead) ||
           row.Entry>0 && row.Target==0 || row.Spell>0 && (row.Kind!=0 || !Spells.Contains(row.Spell) ||
           row.Start+row.Success+row.Failed!=row.Spell)) throw Invalid();
        if(row.Kind==1)
        {
            if(row.Seq!=1 || row.Ms!=0) throw Invalid();
            return;
        }
        if(prev==null || (prev.Defense==null)!=(row.Defense==null) || (prev.Observation==null)!=(row.Observation==null) || prev.Kind==2 || row.Seq<=prev.Seq || row.Ms<prev.Ms ||
            row.Target<prev.Target || row.Target-prev.Target>row.Seq-prev.Seq) throw Invalid();
    }

    private static bool CatSpell(int id)=>id is 1079 or 9492 or 1822 or 1082 or 3029;

    // Legacy frames lack energy and aura data. Neither format proves range or cooldown.
    private static bool ValidAdvice(Frame f)
    {
        if(f.Advice==0) return true;
        if(f.Kind!=0 || f.Spell!=0 || f.Dead || f.Hp==0 || !f.TargetFrame || f.CastingBar || f.LootFrame ||
            f.Entry==0 || f.TargetDead || f.TargetHp==0) return false;
        if(f.Form==0 && !f.Combat)
            return f.Advice==(f.Hp<85?1:f.Mp<75?2:f.Slots<=1?3:0);
        if(f.Form<=0 || !f.Combat || f.Hp<70 || !CatSpell(f.Advice) || !Spells.Contains(f.Advice)) return false;
        return f.Observation!=null || f.TargetHp>=(f.Advice switch {1079 or 9492=>50,1822=>35,_=>1});
    }

    private static string Gate(Frame prior,Frame now,bool cat,bool gap)
    {
        if(!cat && now.Start is <5176 or >5180) return "other_spell";
        if(gap) return "gap";
        if(prior.Ms==now.Ms) return "simultaneous";
        if(!now.SameTarget(prior) || prior.TargetDead || prior.TargetHp<=0 || now.TargetDead ||
            !prior.TargetFrame || !now.TargetFrame) return "target";
        if(prior.Dead || now.Dead || prior.Hp==0) return "dead";
        if(prior.Form!=now.Form || cat!=(prior.Form>0)) return "form";
        if(cat && !(now.Combat && prior.Combat)) return "combat";
        if(!cat && prior.Combat) return "already_in_combat";
        if(prior.Advice==0) return "abstain";
        if(cat) return prior.Advice==now.Success?"same":"different";
        return prior.Advice switch {1=>"low_health",2=>"low_mana",3=>"bag_space",_=>"abstain"};
    }

    private static object Onset(List<Frame> rows,int i,int segment,string gate,Frame source,bool gap)
    {
        var now=rows[i];
        var prior=gap?null:source;
        string? alternative=gate switch
        {
            "low_health" or "low_mana"=>"recover","bag_space"=>"make_space",_=>null
        };
        int? recommendation=gate is "same" or "different" or "low_health" or "low_mana" or "bag_space"?
            prior?.Advice:null;
        string outcome="truncated",result=now.Success>0?"success":"unknown";
        int floor=now.Hp;
        var last=now;
        bool combat=now.Combat;
        // Bound the work even for a malformed burst of events in one millisecond.
        for(int j=i+1;j<rows.Count;j++)
        {
            var f=rows[j];
            if(f.Kind==1) {outcome="segment";break;}
            if(f.Gap(last)) {outcome="gap";break;}
            if(f.Kind==2) {outcome="leave";break;}
            if(f.Ms-now.Ms>HorizonMs) {outcome="horizon";break;}
            if(j-i>512) {outcome="burst";break;}
            if(!f.Dead && (f.Target!=now.Target || f.Entry!=now.Entry)) {outcome="target_changed";break;}
            if(result=="unknown")
            {
                if(f.Start>0) result="superseded";
                else if(f.Success==now.Start) result="success";
                else if(f.Failed==now.Start) result="failed";
            }
            last=f;
            floor=Math.Min(floor,f.Hp);
            combat|=f.Combat;
            if(f.Dead) {outcome="player_dead";break;}
            if(f.TargetDead && !now.TargetDead) {outcome="target_dead";break;}
            if(combat && !f.Combat) {outcome="combat_end";break;}
        }
        return new {segment,seq=now.Seq,ms=now.Ms,spell=now.Spell,form=now.Form,gate,alternative,recommendation,
            priorMs=prior?.Ms,priorHp=prior?.Hp,priorMana=prior?.Form==0?prior.Mp:(int?)null,
            targetFrame=now.TargetFrame,castingBar=now.CastingBar,lootFrame=now.LootFrame,
            result,outcome,combatSeen=combat,minHp=floor,spanMs=last.Ms-now.Ms};
    }

    internal static object Analyze(string input)
    {
        var rows=new Table(input).Parse();
        int segments=0,gaps=0,disagreements=0;
        var onsets=new List<object>();
        var timeline=new List<object>();
        var observations=new List<object>();
        var bleedWindows=new List<object>();
        var catActions=new List<object>();
        for(int i=0;i<rows.Count;i++)
        {
            var f=rows[i];
            if(f.Kind==1) segments++;
            else if(f.Gap(rows[i-1])) gaps++;
            if(f.Observation is { } sample)
                observations.Add(new {segment=segments,seq=f.Seq,ms=f.Ms,advice=f.Advice,target=f.Target,
                    entry=f.Entry,hp=f.TargetHp,dead=f.TargetDead,combat=f.Combat,sample});
            // Instant attacks and form changes often have a success signal only.
            // Keep them on the UI clock without manufacturing a pre-cast decision.
            if(f.Spell>0) timeline.Add(new {segment=segments,seq=f.Seq,ms=f.Ms,form=f.Form,spell=f.Spell,
                eventKind=f.Start>0?"start":f.Success>0?"success":"failed",combat=f.Combat,hp=f.Hp,
                targetFrame=f.TargetFrame,castingBar=f.CastingBar,lootFrame=f.LootFrame});
            // Shred can be observed even though the addon cannot verify a rear position.
            bool cat=CatSpell(f.Success) || f.Success==5221;
            if(f.Start!=0 || cat)
            {
                var (source,gap)=Source(rows,i);
                string gate=Gate(source,f,cat,gap);
                if(f.Observation!=null && Bleed(f.Success))
                    bleedWindows.Add(BleedWindow(rows,i,segments,!gap && source.SameTarget(f)?source:null));
                if(gate is "low_health" or "low_mana" or "bag_space" or "different") disagreements++;
                (cat?catActions:onsets).Add(Onset(rows,i,segments,gate,source,gap));
            }
        }
        var forms=rows.GroupBy(f=>f.Form).Select(g=>new {form=g.Key,frames=g.Count(),
            spells=g.Where(f=>f.Spell!=0).GroupBy(f=>f.Spell).Select(s=>new {spell=s.Key,
                starts=s.Count(f=>f.Start>0),successes=s.Count(f=>f.Success>0),failures=s.Count(f=>f.Failed>0)})});
        bool extended=rows.Any(f=>f.Defense!=null);
        var report=new {schema=extended?4:observations.Count==0?2:3,mode="recorded_rules",model="insufficient_fields",frames=rows.Count,
            segments,incomplete=segments-rows.Count(f=>f.Kind==2),gaps,maxGapMs=GapMs,horizonMs=HorizonMs,
            ui=new {target=rows.Count(f=>f.TargetFrame),casting=rows.Count(f=>f.CastingBar),loot=rows.Count(f=>f.LootFrame)},
            forms,proposals=rows.Count(f=>f.Advice!=0 || f.Defense is {Advice:>0}),disagreements,timeline,onsets,catActions};
        if(observations.Count==0) return report;
        var expanded=JsonSerializer.SerializeToNode(report)!;
        expanded["observations"]=JsonSerializer.SerializeToNode(observations);
        expanded["bleedWindows"]=JsonSerializer.SerializeToNode(bleedWindows);
        if(extended)
        {
            expanded["defense"]=JsonSerializer.SerializeToNode(DefenseReview(rows,out int differences));
            expanded["disagreements"]=disagreements+differences;
        }
        return expanded;
    }

    internal static void Run(string path)
    {
        object report;
        try
        {
            using var input=File.OpenRead(path);
            if(input.Length is 0 or >MaxBytes) throw Invalid();
            using var reader=new StreamReader(input,new UTF8Encoding(false,true));
            report=Analyze(reader.ReadToEnd());
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw Invalid();
        }
        Console.WriteLine(JsonSerializer.Serialize(report));
    }
}
