using System.Text.Json;

// Optional TrialWorld preferences only. Director, QuestAgenda, the path planner,
// the merchant and the trainer retain the final eligibility checks.
internal sealed class CampaignStrategy(CampaignPace pace)
{
    private readonly Dictionary<string,int> visits=[];
    private readonly HashSet<int> learned=[];
    private string? lastArea,returnTo;
    private int quests,alternatives,reviews,departures,resumed,changed,entrances,missing;
    public int Reserve {get;private set;}

    internal double Cost(int zone,string area,Spawn spawn,int level,double distance)
    {
        double baseline=distance+Math.Abs(level-spawn.High)*25;
        int enemy=Math.Min(level,spawn.High);
        int xp=CampaignExperience.KillXp(level,enemy);
        if(xp<=0) return double.PositiveInfinity;
        double? seconds=pace.Predict(zone,spawn.Entry,level-enemy);
        if(seconds==null) return baseline;
        // Express travel plus expected combat time per XP in yard-equivalents.
        // Limit the adjustment so a distant patch cannot win by extrapolation.
        double yards=(distance+7*seconds.Value)*CampaignExperience.KillXp(level,level)/xp;
        double adjustment=Math.Clamp(yards-7*seconds.Value-baseline,-30,30);
        return baseline+adjustment-(returnTo==area?12:0);
    }

    internal void Chosen(CampaignSite site,int level,bool reordered)
    {
        entrances++;
        if(reordered) changed++;
        if(pace.Predict(site.Zone,site.Target.Entry,Math.Max(0,level-site.Target.High))==null) missing++;
    }

    internal void Credit(string area)
    {
        if(returnTo==area) resumed++;
        returnTo=null;
        lastArea=area;
        visits[area]=visits.GetValueOrDefault(area)+1;
    }

    internal void Depart()
    {
        if(lastArea!=null && returnTo==null){departures++;returnTo=lastArea;}
    }

    internal double QuestCost(double cost,int remaining,int total)=>
        cost+Math.Min(30,4*Math.Max(0,remaining-1))-12*(1-remaining/(double)Math.Max(total,1));

    internal void Ranked(int choices)
    {
        quests++;
        if(choices>1) alternatives++;
    }

    internal Lesson? Training(Lesson[] eligible,int coins)
    {
        reviews++;
        Reserve=eligible.Sum(x=>x.Price);
        return eligible.FirstOrDefault(x=>x.Price<=coins)??eligible.FirstOrDefault();
    }

    internal void Learned(int token)
    {
        if(!learned.Add(token)) throw new InvalidDataException("Duplicate lesson");
    }

    internal void Finish(string folder,int seed,Snapshot s)
    {
        var book=s.Vitals!.Skills.Select(a=>new {a.Base,a.Rank}).ToArray();
        var result=new {seed,pace.Source,pace.Samples,quests,alternatives,reviews,learned,book,
            departures,resumed,entrances,changed,missing,visits};
        File.WriteAllBytes(Path.Combine(folder,"strategy.json"),JsonSerializer.SerializeToUtf8Bytes(result));
    }
}

internal sealed class CampaignMeasures
{
    public int Combats,Adds,MinMana=100;
    private double lastCredit;
    public double Longest;
    private bool fighting,added;

    internal void Observe(Snapshot s,bool progress)
    {
        if(s.Combat && !fighting){Combats++;added=false;}
        fighting=s.Combat;
        if(fighting && !added && s.Units.Count(u=>u.Attacker && !u.Dead)>1){added=true;Adds++;}
        if(fighting) MinMana=Math.Min(MinMana,s.Mana);
        Longest=Math.Max(Longest,s.Time-lastCredit);
        if(progress) lastCredit=s.Time;
    }
}
