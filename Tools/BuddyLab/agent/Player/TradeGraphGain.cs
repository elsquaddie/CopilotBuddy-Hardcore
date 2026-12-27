// AzerothCore PlayerUpdates.cpp SkillGainChance, CraftSkillGainChance,
// UpdateFishingSkill, UpdateSkillPro. Defaults from WorldConfig.cpp, without
// server overrides or script hooks. A forecast is never a skill receipt.
internal sealed class TradeGain
{
    internal double Probability {get;}
    internal double Error {get;}
    internal string Source {get;}
    private readonly int value;

    private TradeGain(int skill,double probability,double error,string source)
    {
        value=skill;
        Probability=probability;
        Error=error;
        Source=source;
    }

    // There is no field calibration. Retain the worst absolute error over
    // the entire unit interval, even when a default rule predicts certainty.
    private static TradeGain Defaults(int skill,int permille,string rule)
    {
        double probability=permille/1000d;
        return new(skill,probability,Math.Max(probability,1-probability),
            "AzerothCore PlayerUpdates.cpp/"+rule+", WorldConfig.cpp defaults, uncalibrated");
    }

    internal static TradeGain Gather(int skill,int required)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(required);
        ArgumentOutOfRangeException.ThrowIfNegative(skill);
        int delta=skill-required;
        return Defaults(skill,delta switch {<0=>0,<25=>1000,<50=>750,<100=>250,_=>0},"UpdateGatherSkill");
    }

    internal static TradeGain Craft(int skill,int yellow,int grey)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skill);
        ArgumentOutOfRangeException.ThrowIfNegative(yellow);
        ArgumentOutOfRangeException.ThrowIfNegative(grey);
        int chance=skill>=grey?0:skill<=yellow?1000:(int)(1000L*(grey-skill)/(grey-yellow));
        return Defaults(skill,chance,"CraftSkillGainChance");
    }

    internal static TradeGain Fishing(int skill)
    {
        if(skill is <1 or >450) throw new ArgumentOutOfRangeException(nameof(skill));
        int catches=skill switch
        {
            <=115=>1,<=135=>2,<=160=>3,<=190=>4,<=215=>5,<=295=>6,<=315=>9,<=355=>10,<=425=>11,_=>12
        };
        return Defaults(skill,100/catches*10,"UpdateFishingSkill");
    }

    internal bool Predict(int skill,int cap,double roll)=>
        skill==value && skill>0 && skill<cap && roll>=0 && roll<Probability;
}
