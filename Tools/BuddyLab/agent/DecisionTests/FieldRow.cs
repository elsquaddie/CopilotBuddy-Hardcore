using System.Text.Json;

// A logged frame describes the inspection before dispatch. The answer was
// calculated from another, earlier observation. Missing fields in old schemas
// cannot be inferred from the optional defaults of Snapshot/Actor/Ability.
internal sealed record FieldRow(string Session,string Mode,Snapshot Frame,Answer? Reply,
    double? Age,double ReadMs,string Effect,bool State,bool Book,bool Battle,bool HasForm,
    bool HasSignals,int TimedSkills,bool SameCommand)
{
    private static bool Has(JsonElement obj,params ReadOnlySpan<string> fields)
    {
        foreach(string key in fields)
            if(!obj.TryGetProperty(key,out var item) || item.ValueKind==JsonValueKind.Null) return false;
        return true;
    }

    private static bool Position(JsonElement obj)=>Has(obj,"Pos") && Has(obj.GetProperty("Pos"),"X","Y","Z");

    private static double Time(JsonElement row,string key)
    {
        double value=row.GetProperty(key).GetDouble();
        return double.IsFinite(value) && value>=0?value:throw new InvalidDataException("Invalid "+key);
    }

    public static FieldRow Read(string line)
    {
        using var doc=JsonDocument.Parse(line);
        var row=doc.RootElement;
        var f=row.GetProperty("frame");
        if(!Has(row,"session","mode","effect") || !Has(f,"Seq","Time","Level","Hp","Mana","Ui","Units","Combat","Map","Zone","Dead") ||
           !Position(f)) throw new InvalidDataException("Missing frame identity or units");
        var s=f.Deserialize<Snapshot>()!;
        if(s.Seq<=0 || s.Time<0 || !double.IsFinite(s.Time) || s.Hp is <0 or >100 || s.Mana is <0 or >100 ||
            !float.IsFinite(s.Pos.Distance(default))) throw new InvalidDataException("Invalid field units");
        var a=row.GetProperty("answer");
        var reply=a.Deserialize<Answer>();
        if(reply!=null && (!Has(a,"Seq","Action","ComputeMs") || !Has(a.GetProperty("Action"),"Op","Id") ||
            !Enum.IsDefined(reply.Action.Op) || !double.IsFinite(reply.ComputeMs) || reply.ComputeMs<0))
            throw new InvalidDataException("Invalid answer");
        bool actionFields=reply==null || reply.Action.Op is not (Op.Cast or Op.Heal or Op.Stomp) || Has(a.GetProperty("Action"),"Spell");
        var state=actionFields &&
            Has(f,"Hunt","Delivery","Rite","Chief","Blocked","Returning","Guarding","Moving","Casting") &&
            f.TryGetProperty("Journal",out _) && Has(f.GetProperty("Ui"),"Pane","Quest");
        var battle=Has(f,"Target","Work") && s.Level>0;
        foreach(var u in f.GetProperty("Units").EnumerateArray())
        {
            state&=Has(u,"Id","Dead");
            battle&=Position(u) && Has(u,"Id","Entry","Level","Health","Hp","Dead","Attacker","Hostile",
                "Free","Sight","Elite","Melee","Stunned","Aggro","Dotted","Rooted");
        }
        int timed=0;
        bool book=Has(f,"Vitals") && Has(f.GetProperty("Vitals"),"Mana","Max","Gcd","Skills","Stunned","Silenced","StompReady");
        if(book)
        {
            var v=f.GetProperty("Vitals");
            battle&=Has(v,"MaxHealth","Rooted","CastingId");
            foreach(var k in v.GetProperty("Skills").EnumerateArray())
            {
                book&=Has(k,"Base","Rank","Ready","Cost","CastMs","Range");
                if(Has(k,"CooldownAt") && Time(k,"CooldownAt")<=s.Time) timed++;
            }
            var life=s.Vitals!;
            if(life.Mana<0 || life.Max<life.Mana || life.Skills.Any(k=>k.CastMs<0 || k.Cost<0 ||
                k.Rank<=0 || k.Range<0 || !float.IsFinite(k.Range))) throw new InvalidDataException("Invalid book units");
        }
        if(string.IsNullOrWhiteSpace(row.GetProperty("session").ToString()) || string.IsNullOrWhiteSpace(row.GetProperty("mode").GetString()))
            throw new InvalidDataException("Missing archive boundary");
        bool same=reply!=null && s.Last!=null && Has(f.GetProperty("Last"),"Command","Seq","Effect","At") &&
            CommandMatch.Matches(row.GetProperty("session").ToString(),s,reply,row.GetProperty("effect").GetString()) &&
            s.Last.Seq==reply.Seq && JsonElement.DeepEquals(f.GetProperty("Last").GetProperty("Command"),a.GetProperty("Action"));
        return new(row.GetProperty("session").ToString(),row.GetProperty("mode").GetString()!,s,reply,
            Has(row,"ageMs")?Time(row,"ageMs"):null,Time(row,"readMs"),row.GetProperty("effect").GetString()!,
            state,book,state && book && battle,Has(f,"Form"),Has(f,"Signals"),timed,same);
    }
}
