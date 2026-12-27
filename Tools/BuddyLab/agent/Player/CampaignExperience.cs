// Local TrialWorld only. One ledger per character, credited on confirmed
// ordinary solo kills and first turn-ins. No rested, group or server-rate bonuses.
internal sealed class CampaignExperience
{
    private static readonly Lazy<Dictionary<int,int>> thresholds=new(WorldCompiler.ExperienceThresholds);
    private static readonly Lazy<Dictionary<int,(int Level,int Difficulty)>> quests=new(WorldCompiler.QuestExperience);
    private static readonly Lazy<Dictionary<int,int[]>> rewards=new(ReadRewards);
    private readonly HashSet<int> paid=[];

    public int Level {get;private set;}
    public int Current {get;private set;}
    public int Total {get;private set;}
    public int Required=>thresholds.Value[Level];

    public CampaignExperience(int level=1,int current=0)
    {
        if(level<1 || !thresholds.Value.ContainsKey(level)) throw new ArgumentOutOfRangeException(nameof(level));
        Level=level;
        if(current<0 || current>=Required) throw new ArgumentOutOfRangeException(nameof(current));
        Current=current;
        Total=current+Enumerable.Range(1,level-1).Sum(i=>thresholds.Value[i]);
    }

    private int Credit(int amount)
    {
        Current+=amount;
        Total+=amount;
        while(Current>=Required)
        {
            Current-=Required;
            Level++;
        }
        return amount;
    }

    public int Kill(int mobLevel)=>Credit(KillXp(Level,mobLevel));

    // AzerothCore Miscellaneous/Formulas.{h,cpp}, BaseGain for CONTENT_1_60.
    public static int KillXp(int level,int mobLevel)
    {
        int gray=Snapshot.GrayLevel(level);
        if(mobLevel<=gray) return 0;
        int basis=5*level+45;
        if(mobLevel>=level) return (basis*(20+Math.Min(4,mobLevel-level))/10+1)/2;
        int zero=level switch
        {
            <8=>5,<10=>6,<12=>7,<16=>8,<20=>9,<30=>11,<40=>12,
            <45=>13,<50=>14,<55=>15,<60=>16,_=>17
        };
        return basis*(zero+mobLevel-level)/zero;
    }

    // questxp_dbc.sql contains only the schema. The installed WotLK DBC
    // export has ID followed by Difficulty[0] through Difficulty[9].
    private static Dictionary<int,int[]> ReadRewards()
    {
        var file=Path.Combine(Paths.Root,"repositories","databases","Questie--Questie",
            "ExternalScripts(DONOTINCLUDEINRELEASE)","DBC - WoW.tools","questxp_wotlk.csv");
        return File.ReadLines(file).Skip(1).Select(line=>line.Split(',').Select(int.Parse).ToArray())
            .ToDictionary(row=>row[0],row=>row[1..]);
    }

    internal static void WarmRewards()
    {
        _=quests.Value;
        _=rewards.Value;
    }

    public static bool CanReward(int questId)=>Forecast(questId,1)!=null;

    // QuestDef.cpp, Quest::XPValue. Eligibility and completion belong to
    // the journal. A scaling quest resolves its level only at turn-in.
    internal static int? Forecast(int questId,int heroLevel)
    {
        if(heroLevel is <1 or >80 || !quests.Value.TryGetValue(questId,out var q)) return null;
        int level=q.Level==-1?heroLevel:q.Level;
        if(!rewards.Value.TryGetValue(level,out var row) || (uint)q.Difficulty>=row.Length) return null;
        int factor=Math.Clamp(2*(level-heroLevel)+20,1,10);
        int xp=factor*row[q.Difficulty]/10;
        int step=xp switch {<=100=>5,<=500=>10,<=1000=>25,_=>50};
        return (xp+step/2)/step*step;
    }

    public int Reward(int questId)=>Forecast(questId,Level) is int xp && paid.Add(questId)?Credit(xp):0;
}

internal static partial class WorldCompiler
{
    internal static Dictionary<int,int> ExperienceThresholds()=>
        Rows("player_xp_for_level").ToDictionary(r=>r.Int("Level"),r=>r.Int("Experience"));

    internal static Dictionary<int,(int Level,int Difficulty)> QuestExperience()=>
        Rows("quest_template").ToDictionary(r=>r.Int("ID"),r=>(r.Int("QuestLevel"),r.Int("RewardXPDifficulty")));
}
