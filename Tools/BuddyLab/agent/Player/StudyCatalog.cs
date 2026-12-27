// Offline Tauren druid profile only. In a trial Lesson.Token is the trainer spell ID.
// The live bridge uses an opaque menu token and must never pass it to this catalog.
internal static class StudyCatalog
{
    // SharedDefines.h SkillType -> apprentice teaching spell in db_world.trainer_spell.
    // Secondary.Trades already distinguishes the teaching spell from the learned spell.
    private static readonly Dictionary<int,int> primary=new()
    {
        [164]=2020,[165]=2155,[171]=2275,[182]=2372,[186]=2581,[197]=3911,
        [202]=4039,[333]=7414,[393]=8615,[755]=25245,[773]=45375
    };
    public static bool Primary(int skill)=>ProfessionFrame.IsPrimary(skill);

    internal sealed record Course(int Token,int Level,int Price,int Trade,int[] Requires)
    {
        public bool Form=>Token is 783 or 1066 or 768;
        public bool Available(int level,HashSet<int> book)=>Level<=level && !book.Contains(Token) && Requires.All(book.Contains);
    }

    private static readonly Course[] courses=WorldCompiler.StudyCourses(
        primary.Concat(Secondary.Trades.Select(t=>KeyValuePair.Create(t.Key,t.Value.lesson)))
            .ToDictionary(t=>t.Value,t=>t.Key));

    public static Lesson[] Offers(int level,int[] spells,int[] skills)
    {
        var book=spells.ToHashSet();
        return courses.Where(c=>c.Available(level,book) && (c.Trade==0 || !skills.Contains(c.Trade)))
            .Select((c,i)=>new Lesson(i+1,c.Token,c.Trade==0?$"Урок {c.Token}":$"Профессия {c.Trade}",c.Price,c.Trade)
                {TeachingSpell=c.Token,TeachingLevel=c.Level})
            .ToArray();
    }

    // Budget for ranks unlocked by earlier purchases, including prerequisites on the
    // same level. Only Offers may authorize a purchase from the current menu.
    internal static IEnumerable<Course> Reachable(int level,int[] spells)
    {
        var book=spells.ToHashSet();
        bool changed;
        do
        {
            changed=false;
            foreach(var course in courses)
            {
                if(course.Trade!=0 || !course.Available(level,book)) continue;
                book.Add(course.Token);
                changed=true;
                yield return course;
            }
        } while(changed);
    }

    // Fixture setup, never infer actual purchases from level. Start with Wrath and Healing Touch.
    public static int[] ClassThrough(int level)
    {
        int[] initial=[5176,5185];
        return [..initial,..Reachable(level,initial).Select(c=>c.Token)];
    }
}

internal static partial class WorldCompiler
{
    internal static StudyCatalog.Course[] StudyCourses(Dictionary<int,int> trades)
    {
        // trainer.sql: 33 = full druid trainer (class 11), 34 = start area subset.
        // trainer_spell.sql: up to 30 plus the next cost horizon. Mining uses skill
        // line 186 even for the apprentice lesson with a required rank of zero.
        var result=new Dictionary<int,StudyCatalog.Course>();
        foreach(var row in Rows("trainer_spell"))
        {
            int token=row.Int("SpellId"),level=row.Int("ReqLevel");
            int trade=trades.GetValueOrDefault(token);
            if(trade==0 && row.Int("TrainerId")!=33 || level>32) continue;
            if(row.Int("ReqSkillRank")!=0 || row.Int("ReqSkillLine") is int line && line!=0 && line!=trade)
                throw new InvalidDataException($"Unsupported skill requirement for {token}");
            int[] required=[row.Int("ReqAbility1"),row.Int("ReqAbility2"),row.Int("ReqAbility3")];
            var course=new StudyCatalog.Course(token,level,row.Int("MoneyCost"),trade,required.Where(x=>x!=0).ToArray());
            if(result.TryGetValue(token,out var other) && (course.Level!=other.Level || course.Price!=other.Price ||
                !course.Requires.SequenceEqual(other.Requires)))
                throw new InvalidDataException($"Conflicting training facts for {token}");
            result[token]=course;
        }
        if(trades.Keys.Except(result.Keys).Any() || !result.Values.Any(c=>c.Trade==0) ||
            !trades.Values.Where(x=>!Secondary.Trades.ContainsKey(x)).ToHashSet().SetEquals(ProfessionFrame.MainSkills))
            throw new InvalidDataException("Missing apprentice or druid training data");
        return result.Values.OrderBy(c=>c.Level).ThenBy(c=>c.Token).ToArray();
    }
}
