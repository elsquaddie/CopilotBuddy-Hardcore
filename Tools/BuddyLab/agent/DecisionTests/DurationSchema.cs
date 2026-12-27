// Observation and target belong to different objects. Fitting and scoring consume only the former.
internal sealed record DurationRow(string Session,string ActorGroup,string Version,string Population,long Seq,
    double Time,DurationInput Input,DurationResult Result,string Episode,long? IssuedSeq=null,double? IssuedTime=null);
internal sealed record DurationResult(string End,double? Seconds,double Observed,int? MinHp,int? EndMana,
    int? Added,bool Interrupted,string? Reason,int? Xp=null,int? Work=null);
internal sealed record DurationSkill(int Base,int Rank,int Cost,int CastMs,bool Ready);
internal sealed record DurationThreat(int Entry,int Level,int Hp,double Distance,bool Attacker,bool Hostile,
    bool Elite,bool Ranged,bool Joining);
internal sealed record DurationInput(
    int Entry,int Level,int Map,int Zone,int? Form,string? HeroClass,int Hp,int? MaxHealth,int? HealthPoints,
    int Mana,int? Power,int? MaxPower,int? Weapon,int? Chest,int[]? Gear,DurationSkill[]? Skills,
    bool? Mark,bool? Thorns,bool? Hot,int TargetLevel,int TargetHp,int TargetHealth,bool Elite,bool Ranged,
    bool Sight,bool Free,bool Hostile,bool Dotted,double Range,bool InCombat,bool Moving,bool Casting,
    int Neighbors,DurationThreat[] Threats,double RuleSeconds,string[] Missing);

internal static class DurationFeatures
{
    internal const string Schema="duration-solo-v1";
    internal static readonly string[] Names=["ruleSeconds","targetHealth","healthRatio","range","levelGap",
        "level","hp","mana","castMs","cost","equipped","nearbyHostile","mark","thorns","ranged"];
    private static double Distance(Actor x,Snapshot s)
    {
        double d=x.Pos.Distance(s.Pos);
        return double.IsFinite(d)?Math.Round(d,3):-1;
    }
    internal static DurationInput Read(Snapshot s,Actor u,string? heroClass)
    {
        var missing=new List<string>();
        var v=s.Vitals;
        var bag=s.Bag;
        if(string.IsNullOrWhiteSpace(heroClass)) missing.Add("class");
        if(s.Form is null) missing.Add("form");
        if(s.Level<=0 || u.Level<=0 || u.Entry<=0) missing.Add("profile");
        if(s.Map<0 || s.Zone<=0) missing.Add("area");
        if(v is not {MaxHealth:>0,Max:>0,Skills:not null}) missing.Add("vitals");
        if(bag?.Equipped is not {Length:>0}) missing.Add("equipment");
        if(u.Health<=0 || u.Hp<=0) missing.Add("target-health");
        if(Distance(u,s)<0) missing.Add("distance");
        var skills=v?.Skills?.OrderBy(k=>k.Base).ThenBy(k=>k.Rank)
            .Select(k=>new DurationSkill(k.Base,k.Rank,k.Cost,k.CastMs,k.Ready)).ToArray();
        if(skills?.Any(k=>k.Base==5176 && k.Ready)!=true) missing.Add("opener");
        double rule=0;
        if(v?.Skills is not null && !missing.Contains("opener") && !missing.Contains("distance"))
            rule=BattleForecast.ExpectedDuration(s,u,BattleForecast.Estimate(s,u,CombatExperience.Empty()));
        if(!double.IsFinite(rule) || rule<=0) { rule=0; missing.Add("rule"); }
        var helpers=s.Helpers(u).Select(a=>a.Id).ToHashSet();
        var threats=s.Units.Where(a=>!a.Dead && a.Id!=u.Id && (a.Attacker || a.Hostile || helpers.Contains(a.Id)))
            .Select(a=>new DurationThreat(a.Entry,a.Level,a.Hp,Distance(a,s),a.Attacker,a.Hostile,
                a.Elite,a.Ranged,helpers.Contains(a.Id)))
            .OrderBy(a=>a.Distance).ThenBy(a=>a.Entry).ThenBy(a=>a.Level).ThenBy(a=>a.Hp).ToArray();
        return new(u.Entry,s.Level,s.Map,s.Zone,s.Form,heroClass,s.Hp,v?.MaxHealth,s.HealthPoints,s.Mana,
            v?.Mana,v?.Max,bag?.Weapon,bag?.Chest,bag?.Equipped?.ToArray(),skills,v?.Mark,v?.Thorns,v?.Hot,
            u.Level,u.Hp,u.Health,u.Elite,u.Ranged,u.Sight,u.Free,u.Hostile,u.Dotted,Distance(u,s),s.Combat,
            s.Moving,s.Casting,s.Neighbors(u),threats,rule,missing.ToArray());
    }

    // No ids (even surrogate session labels), clocks, results, other frames or mutable state.
    internal static double[] Vector(DurationInput x)
    {
        var spell=x.Skills?.LastOrDefault(k=>k.Base==5176 && k.Ready);
        return [x.RuleSeconds,x.TargetHealth,(double)x.TargetHealth/Math.Max(1,x.MaxHealth??0),
            x.Range,x.TargetLevel-x.Level,x.Level,x.Hp,x.Mana,spell?.CastMs??0,spell?.Cost??0,
            x.Gear?.Count(i=>i>0)??0,x.Threats.Count(a=>a.Hostile && a.Distance<35),
            x.Mark==true?1:0,x.Thorns==true?1:0,x.Ranged?1:0];
    }
}
