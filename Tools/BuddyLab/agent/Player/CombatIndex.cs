// Only plain melee templates in the local world snapshot are candidates.
// Unknown AI, scripted spawns, spells, auras or any immunity disqualify a
// template. This is a planning prior, never proof of successful control.
internal static partial class WorldCompiler
{
    internal static void BuildCombatIndex()
    {
        var exclude=Rows("creature_template_spell").Select(x=>x.Int("CreatureID")).ToHashSet();
        exclude.UnionWith(Rows("creature_template_addon").Where(x=>x.Get("auras") is not ("NULL" or "''")).Select(x=>x.Int("entry")));
        var scripts=Rows("smart_scripts").Where(x=>x.Int("source_type")==0).Select(x=>x.Int("entryorguid")).ToHashSet();
        exclude.UnionWith(scripts.Where(x=>x>0));
        foreach(var x in Rows("creature"))
        {
            if(x.Get("ScriptName") is "''" or "NULL" && !scripts.Contains(-x.Int("guid"))) continue;
            exclude.Add(x.Int("id1"));exclude.Add(x.Int("id2"));exclude.Add(x.Int("id3"));
        }
        int[] melee=Rows("creature_template").Where(x=>!exclude.Contains(x.Int("entry")) &&
            x.Int("unit_class")==1 && x.Int("rank")==0 && x.Int("type") is 1 or 7 &&
            x.Get("AIName") is "''" or "'AggressorAI'" && x.Get("ScriptName") is "''" or "NULL" &&
            x.Int("CreatureImmunitiesId")==0 && x.Int("VehicleId")==0 && x.Int("PetSpellDataId")==0 &&
            x.Get("npcflag")=="0" && x.Get("flags_extra")=="0")
            .Select(x=>x.Int("entry")).Order().ToArray();
        if(melee.Length==0) throw new InvalidDataException("No eligible melee templates");
        Write(Path.Combine(AreaIndex.Folder,Assistance.MeleeFile),melee);
        Console.WriteLine($"Source=AzerothCore plain melee templates={melee.Length} excluded={exclude.Count}");
    }
}
