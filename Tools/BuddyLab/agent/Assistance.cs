using System.IO;
using System.Text.Json;

// Shared by the planner and the final pre-cast check in the adapter.
// A risk estimate, not proof of aggro: NPC-to-NPC LOS is not in the feed.
internal static class Assistance
{
    internal const string MeleeFile="plain-melee-v1.json";
    private static volatile HashSet<int> melee=[];
    internal static bool KnownMelee(int entry)=>melee.Contains(entry);
    internal const string FileName="assistance-v1.json";
    internal sealed record Profile(int Faction,bool Calls,bool Responds,int ScriptRange,int[]? Formation);
    private static volatile Dictionary<int,Profile> profiles=[];
    internal static void Load(string folder)
    {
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
        try
        {
            using var input=File.OpenRead(Path.Combine(folder,MeleeFile));
            melee=JsonSerializer.Deserialize<HashSet<int>>(input)??[];
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException)
        {
            melee=[];
        }
    }

    // Null preserves the old bound for missing data. Formation links and
    // scripted help may bypass both the faction test and the normal radius.
    internal static float? Radius(Actor caller,Actor helper)
    {
        var index=profiles;
        if(!index.TryGetValue(caller.Entry,out var a)) return null;
        if(a.Formation?.Contains(helper.Entry)==true) return float.PositiveInfinity;
        if(a.ScriptRange>0) return a.ScriptRange;
        // Ordinary beasts on this realm are pulled individually. Proximity to
        // the player, actual aggro, formations and scripted calls still matter.
        if(caller.Beast && helper.Beast && !caller.Elite && !helper.Elite) return 0;
        if(!index.TryGetValue(helper.Entry,out var b)) return null;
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
