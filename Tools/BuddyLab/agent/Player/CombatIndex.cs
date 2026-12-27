// This is a planning prior. A SQL cast is a capability, not a witnessed hit.
internal static partial class WorldCompiler
{
    internal sealed record SmartCast(int Spell,int Target,int Flags,int Event,int Chance,int Phase,int EventFlags,
        int P1,int P2,int P3,int P4,int P5,int P6,bool SpawnOnly,bool Conditional,ThreatAbility? Ability)
    {
        internal (int Low,int High)? InitialMs=>Event is 0 or 9?(P1,P2):null;
        internal (int Low,int High)? HealthPct=>Event==2?(P1,P2):null;
        internal (int Low,int High)? RangeYards=>Event==9?(P5,P6):null;
        internal (int Low,int High)? RepeatMs=>Event is 0 or 2 or 9 && (EventFlags&1)==0?(P3,P4):null;
        internal bool Supported=>Event is 0 or 2 or 4 or 9 && Target is 1 or 2 && !Conditional && Phase==0;
        internal bool Projectile=>Ability is {Ranged:true,MinRange:>0,Speed:>0,Cast:0} &&
            Target==2 && (Flags&64)!=0;
    }

    [Flags]
    internal enum CombatGap { None=0, CustomAI=1, SpawnOverride=2, OtherScript=4, Trigger=8,
        SpellEffect=16, TemplateSpells=32, Aura=64, Immunity=128 }
    internal sealed record CombatTemplate(Assistance.CombatProfile Profile,int[] Spells,SmartCast[] Casts,CombatGap Gaps);

    // A field entry is insufficient to recover a patrol. Only the offline
    // survey has the original map, location and unambiguous spawn variant.
    internal readonly record struct PatrolEnvelope(int Movement,float Radius);
    internal static Dictionary<(int Map,int Entry,Point Position),PatrolEnvelope> Patrols(
        IEnumerable<(int Map,Spawn Spawn)> population)
    {
        var requested=population.Select(x=>(x.Map,x.Spawn.Entry,x.Spawn.Pos)).ToHashSet();
        var entries=requested.Select(k=>k.Entry).ToHashSet();
        Dictionary<(int,int,Point),PatrolEnvelope> result=[];
        foreach(var r in Rows("creature"))
        {
            int entry=r.Int("id1");
            if(!entries.Contains(entry) || !r.Standard || r.Int("id2")!=0 || r.Int("id3")!=0) continue;
            var key=(r.Int("map"),entry,r.Position());
            if(!requested.Contains(key)) continue;
            if(!result.TryAdd(key,new(r.Int("MovementType"),r.Float("wander_distance"))))
                result[key]=new(-1,0);
        }
        return result;
    }

    private static bool HasAuras(Row r)=>r.Get("auras") is not ("NULL" or "''");
    private static Dictionary<int,List<Row>> ScriptSources(HashSet<int> custom,HashSet<int> auras,HashSet<int> scripted)
    {
        var scripts=Rows("smart_scripts").Where(x=>x.Int("source_type")==0)
            .GroupBy(x=>x.Int("entryorguid")).ToDictionary(g=>g.Key,g=>g.ToList());
        var buffs=Rows("creature_addon").Where(HasAuras).Select(r=>r.Int("guid")).ToHashSet();
        foreach(var x in Rows("creature"))
        {
            int guid=x.Int("guid");
            bool own=x.Get("ScriptName") is not ("''" or "NULL");
            bool aura=buffs.Contains(guid);
            scripts.TryGetValue(-guid,out var overrides);
            if(!own && !aura && overrides==null) continue;
            foreach(int entry in new[]{x.Int("id1"),x.Int("id2"),x.Int("id3")}.Where(e=>e>0))
            {
                if(aura) auras.Add(entry);
                if(own) custom.Add(entry);
                if(overrides==null) continue;
                scripted.Add(entry);
                if(!scripts.TryGetValue(entry,out var list)) scripts[entry]=list=[];
                list.AddRange(overrides);
            }
        }
        return scripts;
    }

    private static SmartCast ReadCast(Row r,ThreatAbility[] known,HashSet<(int Entry,int Group)> conditions)
    {
        int spell=r.Int("action_param1"),source=r.Int("entryorguid");
        bool conditional=conditions.Contains((source,r.Int("id")+1)) || conditions.Contains((source,0));
        return new(spell,r.Int("target_type"),r.Int("action_param2"),r.Int("event_type"),
            r.Int("event_chance"),r.Int("event_phase_mask"),r.Int("event_flags"),
            r.Int("event_param1"),r.Int("event_param2"),r.Int("event_param3"),r.Int("event_param4"),
            r.Int("event_param5"),r.Int("event_param6"),source<0,conditional,
            known.FirstOrDefault(a=>a.Spell==spell));
    }

    private static bool Plain(Row x)=>x.Int("unit_class")==1 && x.Int("rank")==0 && x.Int("type") is 1 or 7 &&
            x.Get("AIName") is "''" or "'AggressorAI'" && x.Get("ScriptName") is "''" or "NULL" &&
            x.Int("CreatureImmunitiesId")==0 && x.Int("VehicleId")==0 && x.Int("PetSpellDataId")==0 &&
            x.Get("npcflag")=="0" && x.Get("flags_extra")=="0";

    private static Assistance.Role RoleFor(Row x,bool plain,SmartCast[] casts)
    {
        if(plain) return Assistance.Role.Melee;
        if(x.Get("AIName")!="'SmartAI'" || x.Get("ScriptName") is not ("''" or "NULL"))
            return Assistance.Role.Unknown;
        // A melee skill is also a CAST action. Only classify an aimed instant
        // projectile corroborated by the local spell data as a shooter.
        var active=casts.Where(c=>!c.SpawnOnly && c.Chance>0 && c.Supported).ToArray();
        if(active.Any(c=>c.Projectile)) return Assistance.Role.Shooter;
        if(active.Any(c=>c.Ability is {Cast:>0} || x.Int("unit_class") is 2 or 8 && c.Target==1))
            return Assistance.Role.Caster;
        return Assistance.Role.Unknown;
    }

    internal static Dictionary<int,CombatTemplate> BuildCombatIndex(string? output=null)
    {
        output??=AreaIndex.Folder;
        bool threats=File.Exists(Path.Combine(AreaIndex.Folder,"local-threats.json"));
        var conditions=Rows("conditions").Where(r=>r.Int("SourceTypeOrReferenceId")==22 && r.Int("SourceId")==0)
            .Select(r=>(r.Int("SourceEntry"),r.Int("SourceGroup"))).ToHashSet();
        var spells=Rows("creature_template_spell").ToLookup(r=>r.Int("CreatureID"),r=>r.Int("Spell"));
        var auras=Rows("creature_template_addon").Where(HasAuras).Select(r=>r.Int("entry")).ToHashSet();
        HashSet<int> custom=[],spawnAuras=[],spawnAI=[];
        var scripts=ScriptSources(custom,spawnAuras,spawnAI);
        Dictionary<int,CombatTemplate> result=[];
        List<int> melee=[];
        foreach(var x in Rows("creature_template"))
        {
            int id=x.Int("entry");
            var rows=scripts.GetValueOrDefault(id)??[];
            var known=threats?ThreatBook.For(id):[];
            var casts=rows.Where(r=>r.Int("action_type")==11 && r.Int("action_param1")>0)
                .Select(r=>ReadCast(r,known,conditions)).ToArray();
            bool plain=Plain(x) && rows.Count==0 && !custom.Contains(id) && !auras.Contains(id) && !spells.Contains(id);
            if(plain) melee.Add(id); // Preserve the v1 membership and bytes for the release manifest.
            var gap=CombatGap.None;
            if(custom.Contains(id) || x.Get("ScriptName") is not ("''" or "NULL") ||
                x.Get("AIName") is not ("''" or "'AggressorAI'" or "'SmartAI'")) gap|=CombatGap.CustomAI;
            if(spawnAI.Contains(id) || custom.Contains(id)) gap|=CombatGap.SpawnOverride;
            if(rows.Count!=casts.Length || rows.Any(r=>r.Int("link")!=0)) gap|=CombatGap.OtherScript;
            if(casts.Any(c=>!c.Supported)) gap|=CombatGap.Trigger;
            if(casts.Any(c=>c.Ability==null)) gap|=CombatGap.SpellEffect;
            if(spells.Contains(id)) gap|=CombatGap.TemplateSpells;
            if(auras.Contains(id) || spawnAuras.Contains(id)) gap|=CombatGap.Aura;
            if(x.Int("CreatureImmunitiesId")!=0) gap|=CombatGap.Immunity;
            bool ranged=known.Any(a=>a.Ranged);
            var role=RoleFor(x,plain && gap==CombatGap.None && known.Length==0,casts);
            result.Add(id,new(new(role,x.Int("type")==1,ranged),spells[id].ToArray(),casts,gap));
        }
        if(melee.Count==0) throw new InvalidDataException("No eligible melee templates");
        Write(Path.Combine(output,Assistance.MeleeFile),melee.Order().ToArray());
        Write(Path.Combine(output,Assistance.CombatFile),result.ToDictionary(p=>p.Key,p=>p.Value.Profile));
        Console.WriteLine($"Source=AzerothCore plain-v1={melee.Count} profiles={result.Count} threat-catalog={threats}");
        return result;
    }
}
