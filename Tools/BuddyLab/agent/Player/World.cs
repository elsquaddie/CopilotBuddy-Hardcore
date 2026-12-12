using System.Globalization;
using System.Xml.Linq;

internal sealed record Place(int Entry, Point Pos,int Trade=0,bool Water=false,bool Druid=false,bool Bags=false,int Map=1,int EnemyGroups=0);
internal sealed record TaskSpec(int Id, Place Giver, Place Receiver, int Mob, Point[] Sites);

// Only the static content is imported. The order of the XML nodes never runs the character.
internal static class World
{
    public const int Hunt=747, Delivery=752, Rite=757, Chief=3376;
    public static readonly TaskSpec Gather=ReadHunt();
    public static readonly TaskSpec Letter=new(Delivery,
        new(2981,new(-2877.95f,-221.83f,54.9039f)),
        new(2991,new(-3052.54f,-522.498f,27.0143f)),0,[]);
    // Mulgore-catalog.xml, quest 757, item 4770. Candidate areas, never fixed waypoints.
    public static readonly TaskSpec Strength=new(Rite,
        new(2982,new(-3430.31f,-139.28f,103.16f)),Letter.Giver,2952,
        [new(-3072.1f,-936.33f,92.72f),new(-2952.32f,-962.38f,55.06f),
         new(-3005.55f,-958.69f,58.26f),new(-2961.44f,-1005.93f,54.92f),
         new(-2861.6f,-1027.31f,55.61f),new(-2909.94f,-1016.85f,54.04f),
         new(-3004.19f,-1020.06f,55.32f),new(-2948.75f,-1038.97f,56.05f)]);
    private static readonly Place Brave=new(3209,new(-2893.19f,-239.584f,53.6285f));
    public static readonly TaskSpec Sharptusk=new(Chief,Brave,Brave,8554,[new(-2932.87f,-1276.25f,72.29f)]);
    public static bool CombatQuest(int id)=>id is Hunt or Rite or Chief;
    public static TaskSpec Quest(int id) => id switch
    {
        Hunt=>Gather, Delivery=>Letter, Rite=>Strength, Chief=>Sharptusk, _=>throw new ArgumentOutOfRangeException(nameof(id))
    };
    public static readonly Point Spawn=Pilot.Origin;
    private static TaskSpec ReadHunt()
    {
        var xml=XDocument.Load(Path.Combine(Paths.Root,"scenarios","q747-buddy-profile.xml"));
        Point Position(XElement node)
        {
            float Axis(string name)=>float.Parse(node.Attribute(name)!.Value,CultureInfo.InvariantCulture);
            return new(Axis("X"),Axis("Y"),Axis("Z"));
        }
        Place Npc(string tag,string attr)
        {
            var n=xml.Descendants(tag).Single(a=>(int)a.Attribute("QuestId")! == Hunt);
            return new((int)n.Attribute(attr)!,Position(n));
        }
        var mob=xml.Descendants("Mob").Select(m=>(int)m.Attribute("Id")!).Distinct().Single();
        return new(Hunt,Npc("PickUp","GiverId"),Npc("TurnIn","TurnInId"),mob,
            xml.Descendants("Hotspot").Select(Position).Distinct().ToArray());
    }
}

internal static class Paths
{
    public static readonly string Root=Environment.GetEnvironmentVariable("BUDDYLAB_ROOT") ??
        Path.GetFullPath("../../../../../",AppContext.BaseDirectory);
    public static readonly string Maps=Environment.GetEnvironmentVariable("BUDDYLAB_MAPS") ??
        Path.Combine(Root,"repositories","bots","elsquaddie--CopilotBuddy-Hardcore","output","win-x86","mmaps");
}
