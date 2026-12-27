using System.IO;
using System.Xml.Linq;

internal static class WorkCatalog
{
    private static readonly Lazy<ObjectiveSpec[]> index=new(()=>
    {
        string location=Path.Combine(AppContext.BaseDirectory,"terrain.txt");
        var profile=File.Exists(location)
            ?Read(Pilot.CatalogPath(File.ReadAllText(location).Trim()))
            :Array.Empty<ObjectiveSpec>();
        var catalog=Path.GetFullPath("../../datasets/world-index/objectives.json",AppContext.BaseDirectory);
        if(!File.Exists(catalog)) return profile;
        using var file=File.OpenRead(catalog);
        var data=System.Text.Json.JsonSerializer.Deserialize<QuestPart[]>(file)??[];
        return WorkEvidence.Catalog(profile,data);
    });

    private static readonly Lazy<ILookup<int,ObjectiveSpec>> byQuest=new(()=>index.Value.ToLookup(t=>t.Quest));
    public static QuestPart[] Resolve(JournalEntry[] journal,Objective[] counts,Styx.WoWInternals.WoWObjects.LocalPlayer me)
    {
        var active=journal.Where(j=>j.Phase==Stage.Active).Select(j=>j.Id).ToHashSet();
        if(active.Count==0) return [];
        var tasks=Pilot.ItemUses.Where(t=>active.Contains(t.Quest) &&
            counts.Any(o=>o.Id==t.Quest && o.Current<o.Need)).ToArray();
        var candidates=active.Where(id=>!tasks.Any(t=>t.Quest==id)).SelectMany(id=>byQuest.Value[id]).ToArray();
        if(candidates.Length==0 && tasks.Length==0) return [];
        var inventory=me.BagItems.Where(i=>i.IsValid).GroupBy(i=>(int)i.Entry)
            .ToDictionary(g=>g.Key,g=>g.Sum(i=>(int)i.StackCount));
        List<QuestPart> result=[];
        foreach(var t in tasks)
        {
            int held=inventory.GetValueOrDefault(t.Item);
            result.Add(new(t.Quest,t.Item,held,1,held>0?[]:t.Sources,[],[]));
        }
        result.AddRange(WorkEvidence.Resolve(candidates,counts,inventory,(int)me.MapId));
        return result.ToArray();
    }

    private static ObjectiveSpec[] Read(string path)
    {
        if(!File.Exists(path)) return [];
        var xml=XDocument.Load(path);
        static int Number(XElement node,string key)=>int.TryParse((string?)node.Attribute(key),out int id)?id:0;
        static int[] Entries(XElement node,string tag)=>node.Element("CollectFrom")?.Elements(tag)
            .Select(m=>Number(m,"Id")).Where(id=>id>0).Distinct().ToArray()??[];
        List<ObjectiveSpec> specs=[];
        // Index every catalogue map. Resolve only by a confirmed journal entry
        // and never expose hotspot coordinates on a different map.
        foreach(var quest in xml.Descendants("Quest"))
        {
            int id=Number(quest,"Id");
            if(id<=0 || !int.TryParse((string?)quest.Attribute("HardcoreMap"),out int map) || map<0) continue;
            foreach(var node in quest.Elements("Objective"))
            {
                bool kill=(string?)node.Attribute("Type")=="KillMob";
                if(!kill && (string?)node.Attribute("Type")!="CollectItem") continue;
                int item=kill?0:Number(node,"ItemId");
                int need=Number(node,kill?"KillCount":"CollectCount");
                int[] creatures=kill?[Number(node,"MobId")]:Entries(node,"Mob");
                int[] objects=kill?[]:Entries(node,"GameObject");
                if(need<=0 || !kill && item<=0 || creatures.Any(e=>e<=0) || creatures.Length+objects.Length==0) continue;
                var sites=node.Descendants("Hotspot").Select(p=>new Point(
                    (float?)p.Attribute("X")??float.NaN,(float?)p.Attribute("Y")??float.NaN,
                    (float?)p.Attribute("Z")??float.NaN)).Where(p=>float.IsFinite(p.X+p.Y+p.Z)).Distinct().ToArray();
                specs.Add(new(id,item,need,creatures,objects,sites,map));
            }
        }
        return specs.ToArray();
    }
}
