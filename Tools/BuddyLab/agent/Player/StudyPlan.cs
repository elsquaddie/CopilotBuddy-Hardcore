// Pure review of one simulated spellbook, skill list and current trainer menu.
// Due includes outstanding class lessons. Reserve also protects the next even
// level before discretionary spending. No review grants a skill or spends a point.
internal sealed record StudyPlan(Lesson? Next,int Due,int Future,int[] MissingForms,int[] QuestForms,
    string Talents,int[] MissingTrades,bool ShouldReview)
{
    public int Reserve=>checked(Due+Future);

    public static StudyPlan Review(int level,int coins,int[] spells,int[] skills,int[] primary,
        int? talentPoints,Lesson[] offers,int reviewedLevel=0)
    {
        int even=level-level%2;
        var pending=StudyCatalog.Reachable(even+2,spells).ToArray();
        var current=pending.Where(c=>c.Level<=level).ToArray();
        var menu=CurrentMenu(level,spells,skills,offers);
        int due=current.Sum(c=>menu.TryGetValue(c.Token,out var offer)?offer.Price:c.Price);
        int future=pending.Where(c=>c.Level>level).Sum(c=>c.Price);
        bool review=even>=2 && (reviewedLevel<even || reviewedLevel>level || due>0);

        // quest_template: Body and Heart (6002 for Tauren), MinLevel 10.
        // Bear form is checked against the spellbook, never offered as a paid lesson.
        int[] quest=level>=10 && !spells.Contains(5487)?[5487]:[];
        int[] forms=[..quest,..current.Where(c=>c.Form).Select(c=>c.Token)];
        int[] trades=Missing(skills,primary);
        Lesson? next=review?current.Where(c=>menu.ContainsKey(c.Token))
            .OrderByDescending(c=>c.Form).ThenBy(c=>menu[c.Token].Price)
            .Select(c=>menu[c.Token]).FirstOrDefault(l=>l.Price<=coins):null;
        next??=trades.SelectMany(skill=>menu.Values.Where(l=>l.Trade==skill))
            .FirstOrDefault(l=>(long)l.Price+due+future<=coins);
        return new(next,due,future,forms,quest,TalentState(level,talentPoints),trades,review);
    }

    // Preserve the next class level and chosen services when a cheaper full
    // refill is available. Essential water still takes priority on a shortfall.
    public WaterPack? Refill(Snapshot s,int[] spells,Recipe pattern)
    {
        if(s.Camp is not { } town || town.Skills==null || town.Water is not {Length:>0} packs) return null;
        var menu=StudyCatalog.Offers(s.Level,spells,town.Skills);
        int trades=menu.Where(l=>MissingTrades.Contains(l.Trade)).Sum(l=>l.Price);
        int recipe=town.Recipes?.Any(r=>r.Item==pattern.Item && (r.Owned || r.Known))==true?0:pattern.Price;
        long available=(long)town.Coins-Reserve-trades-recipe;
        if(available>0 && WaterPack.Choose(s with {Camp=town with {Coins=(int)available}}) is { } choice)
            return choice;
        return packs.Where(p=>p.Fits(s)).MinBy(p=>p.Price/(double)p.Quantity);
    }

    private static Dictionary<int,Lesson> CurrentMenu(int level,int[] spells,int[] skills,Lesson[] offers)
    {
        var allowed=StudyCatalog.Offers(level,spells,skills).ToDictionary(l=>l.Token);
        return offers.Where(l=>l.Index>0 && l.Price>=0 && allowed.TryGetValue(l.Token,out var course) &&
                l.Trade==course.Trade && l.Price<=course.Price)
            .GroupBy(l=>l.Token).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
    }

    private static int[] Missing(int[] skills,int[] primary)
    {
        int free=Math.Max(0,2-skills.Distinct().Count(StudyCatalog.Primary));
        return [..Secondary.Trades.Keys.Except(skills),..primary.Where(StudyCatalog.Primary).Except(skills).Take(free)];
    }

    // Player::CalculateTalentsPoints, standard druid profile (rate 1, no bonuses).
    private static string TalentState(int level,int? points)
    {
        if(points<0 || points>Math.Max(0,level-9)) return "invalid";
        if(level<10) return "locked";
        return points switch {null=>"unknown",0=>"spent",_=>"unspent"};
    }
}
