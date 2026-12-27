using System.IO;
using System.Text.Json;

// Shared by the planner and the final pre-cast check in the adapter.
// A risk estimate, not proof of aggro: NPC-to-NPC LOS is not in the feed.
internal static class Assistance
{
    internal const string MeleeFile="plain-melee-v1.json";
    internal const string CombatFile="combat-profiles-v1.json";
    internal enum Role {Unknown,Melee,Caster,Shooter}
    internal readonly record struct CombatProfile(Role Role,bool Beast,bool Ranged)
    {
        internal bool Plain=>Role==Role.Melee && !Ranged;
    }
    internal const string FileName="assistance-v1.json";
    internal sealed record Profile(int Faction,bool Calls,bool Responds,int ScriptRange,int[]? Formation);
    private sealed record Index(Dictionary<int,Profile> Social,Dictionary<int,CombatProfile> Combat);
    private static volatile Index index=new([],[]);
    internal static CombatProfile CombatFor(int entry)=>index.Combat.GetValueOrDefault(entry);
    internal static bool KnownMelee(int entry)=>CombatFor(entry).Plain;
    internal static bool Ranged(int entry)=>CombatFor(entry).Ranged;
    internal static bool Beast(int entry)=>CombatFor(entry).Beast;

    // Both files are required for voluntary openings. Extra facts can veto a
    // candidate, but never grant a new one. Social risk remains independent.
    private static Dictionary<int,CombatProfile> Combat(string folder,Dictionary<int,Profile> social)
    {
        using var input=File.OpenRead(Path.Combine(folder,MeleeFile));
        var plain=JsonSerializer.Deserialize<HashSet<int>>(input)??[];
        var path=Path.Combine(folder,CombatFile);
        using var stream=File.OpenRead(path);
        var facts=JsonSerializer.Deserialize<Dictionary<int,CombatProfile>>(stream)??[];
        if(plain.Count==0 || social.Count==0 || !social.Keys.All(facts.ContainsKey) ||
            facts.Any(p=>p.Key<=0 || !Enum.IsDefined(p.Value.Role) ||
            p.Value.Role==Role.Melee && (!p.Value.Plain || !plain.Contains(p.Key)))) return [];
        foreach(int entry in plain.Where(e=>!social.ContainsKey(e))) facts.Remove(entry);
        return facts;
    }

    internal static void Load(string folder)
    {
        Dictionary<int,Profile> profiles;
        try
        {
            using var file=File.OpenRead(Path.Combine(folder,FileName));
            var data=JsonSerializer.Deserialize<Dictionary<int,Profile>>(file);
            profiles=data!=null && data.Values.All(p=>p is {Faction:>0,ScriptRange:>=0})?data:[];
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException)
        {
            profiles=[];
        }
        try { index=new(profiles,Combat(folder,profiles)); }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException)
        {
            index=new(profiles,[]);
        }
    }

    // Null preserves the old bound for missing data. Formation links and
    // scripted help may bypass both the faction test and the normal radius.
    internal static float? Radius(Actor caller,Actor helper)
    {
        var profiles=index.Social;
        if(!profiles.TryGetValue(caller.Entry,out var a)) return null;
        if(a.Formation?.Contains(helper.Entry)==true) return float.PositiveInfinity;
        if(a.ScriptRange>0) return a.ScriptRange;
        // Ordinary beasts on this realm are pulled individually. Proximity to
        // the player, actual aggro, formations and scripted calls still matter.
        if(caller.Beast && helper.Beast && !caller.Elite && !helper.Elite) return 0;
        if(!profiles.TryGetValue(helper.Entry,out var b)) return null;
        return a.Calls && b.Responds && a.Faction==b.Faction ? 10 : 0;
    }

    internal static bool Risk(Snapshot s,Actor caller,Actor helper,float fallback)
    {
        if(helper.Id==caller.Id || helper.Dead) return false;
        if(helper.Attacker) return true;
        float? radius=Radius(caller,helper);
        if(radius==float.PositiveInfinity) return true;
        if(!helper.Hostile) return false;
        var next=s.Ahead(helper);
        if(radius==null) return Math.Min(helper.Pos.Flat(caller.Pos),next.Flat(caller.Pos))<fallback;
        if(radius==0) return false;
        // Leave two yards for motion between observations. Use the distance
        // between centers in 3D, not the player's line of sight to either NPC.
        var target=s.Ahead(caller);
        float gap=caller.Pos.Distance(helper.Pos);
        if(Math.Min(gap,target.Distance(next))<=radius+2) return true;
        if(!s.CarefulHunt || s.Combat || caller.Attacker || gap>radius+10 ||
            Math.Abs(caller.Pos.Z-helper.Pos.Z)>radius+2) return false;
        // Patrols can turn during a ranged opener. Bound one observed patrol's
        // travel through the cast plus up to 1.5 s of flight and dispatch.
        float drift=Math.Max(caller.Pos.Flat(target),helper.Pos.Flat(next));
        if(drift<.25f || s.Vitals?.Skills.FirstOrDefault(k=>k.Base==5176) is not {CastMs:>0} spell) return false;
        float lead=spell.CastMs/1000f+Math.Min(1.5f,s.Pos.Distance(caller.Pos)/20);
        return gap<=radius+2+Math.Min(8,drift*lead/PatrolModel.Horizon);
    }
}
