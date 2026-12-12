using System.IO;
using System.Xml.Linq;

internal sealed record ObjectiveSpec(int Quest,int Item,int Need,int[] Creatures,int[] Objects,Point[] Sites);

internal static class WorkCatalog
{
    private static readonly Lazy<ObjectiveSpec[]> index=new(()=>
    {
        string location=Path.Combine(AppContext.BaseDirectory,"terrain.txt");
        var profile=File.Exists(location)
            ?Read(Path.GetFullPath(Path.Combine(File.ReadAllText(location).Trim(),"..","Hardcore Profiles","Mulgore-catalog.xml")))
            :Array.Empty<ObjectiveSpec>();
        var catalog=Path.GetFullPath("../../datasets/world-index/objectives.json",AppContext.BaseDirectory);
        if(!File.Exists(catalog)) return profile;
        using var file=File.OpenRead(catalog);
        var items=System.Text.Json.JsonSerializer.Deserialize<QuestPart[]>(file)!.Where(t=>t.Item>0)
            .ToLookup(t=>(t.Quest,t.Item,t.Need));
        var selected=profile.ToList();
        foreach(var links in items)
        {
            var part=links.First();
            int i=selected.FindIndex(t=>t.Quest==part.Quest && t.Item==part.Item && t.Need==part.Need);
            var source=new ObjectiveSpec(part.Quest,part.Item,part.Need,part.Creatures,part.Objects,i<0?[]:selected[i].Sites);
            if(i<0) selected.Add(source);
            else selected[i]=source;
        }
        return selected.ToArray();
    });

    private static readonly Lazy<ILookup<int,ObjectiveSpec>> byQuest=new(()=>index.Value.ToLookup(t=>t.Quest));
    public static QuestPart[] Resolve(JournalEntry[] journal,Objective[] counts,Styx.WoWInternals.WoWObjects.LocalPlayer me)
    {
        var active=journal.Where(j=>j.Phase==Stage.Active).Select(j=>j.Id).ToHashSet();
        if(active.Count==0) return [];
        var candidates=active.SelectMany(id=>byQuest.Value[id]).ToArray();
        if(candidates.Length==0) return [];
        var inventory=me.BagItems.Where(i=>i.IsValid).GroupBy(i=>(int)i.Entry)
            .ToDictionary(g=>g.Key,g=>g.Sum(i=>(int)i.StackCount));
        List<QuestPart> result=[];
        foreach(var spec in candidates)
        {
            // The XML definition and client journal can order objectives differently.
            // Never guess an ambiguous kill counter from its position in the XML.
            var matches=counts.Where(c=>c.Id==spec.Quest && c.Need==spec.Need).ToArray();
            if(matches.Length==0) continue;
            int current;
            if(spec.Item!=0) current=inventory.GetValueOrDefault(spec.Item);
            else
            {
                if(matches.Length!=1 || candidates.Count(c=>c.Quest==spec.Quest && c.Need==spec.Need)>1) continue;
                current=matches[0].Current;
            }
            if(current>=spec.Need || matches.All(c=>c.Current>=c.Need)) continue;
            result.Add(new(spec.Quest,spec.Item,current,spec.Need,spec.Creatures,spec.Objects,spec.Sites));
        }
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
        var local=xml.Descendants("PickUp").Where(p=>Pilot.Catalog(Number(p,"HardcoreMap"),Number(p,"HardcoreZone"),Number(p,"QuestId")))
            .Select(p=>Number(p,"QuestId")).ToHashSet();
        foreach(var quest in xml.Descendants("Quest"))
        {
            int id=Number(quest,"Id");
            if(id<=0 || !local.Contains(id) || Number(quest,"HardcoreMap")!=1) continue;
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
                specs.Add(new(id,item,need,creatures,objects,sites));
            }
        }
        return specs.ToArray();
    }
}
