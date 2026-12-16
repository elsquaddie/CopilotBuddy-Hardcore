// The snapshot can rule a spell out. It cannot prove current facing, server
// acceptance, or the age of a client cache whose timestamp was not recorded.
internal sealed class FieldBook
{
    private readonly Dictionary<string,int> reasons=[],changes=[],selected=[],held=[];
    private readonly Dictionary<int,int> candidates=[];
    private readonly Dictionary<string,int> mismatches=[];
    private int rechecked,late,changedTarget;
    private int pairs,windows,alternatives,absent,removed,added,issuedMismatch;

    internal static string Check(Snapshot s,ActionPlan a)
    {
        if(s.Dead || s.Blocked || s.Ui.Pane!=Pane.None) return "state";
        if(s.Vitals is not { } life || life.Skills.FirstOrDefault(k=>k.Rank==a.Spell) is not { } k) return "missing";
        if(DecisionV2.Unavailable(k,life,s) is { } reason) return reason;
        if(a.Op!=Op.Cast) return "candidate";
        var enemy=s.Units.FirstOrDefault(u=>u.Id==a.Id && !u.Dead);
        if(enemy==null) return "target";
        if(!k.InRange(s.Pos.Distance(enemy.Pos),!enemy.Attacker)) return "range";
        if(!enemy.Sight) return "sight";
        if(!enemy.Attacker && (s.Combat || s.Guarding || s.Returning || s.Work==null ||
            !s.CanEngage(enemy) || a.Forecast?.Fits(s,enemy)!=true)) return "openingUnproven";
        return "candidate";
    }

    private static void Count(Dictionary<string,int> d,string key)=>d[key]=d.GetValueOrDefault(key)+1;
    private HashSet<int> Capabilities(Snapshot s,bool measure)
    {
        var set=new HashSet<int>();
        foreach(var k in s.Vitals!.Skills)
        {
            string? why=DecisionV2.Unavailable(k,s.Vitals,s);
            if(why==null) set.Add(k.Rank);
            if(!measure) continue;
            Count(reasons,why??"candidate");
            if(why==null) candidates[k.Base]=candidates.GetValueOrDefault(k.Base)+1;
        }
        return set;
    }

    internal void Compare(FieldRow source,FieldRow row,bool receipt,string gate)
    {
        var a=row.Reply!.Action;
        if(!source.Battle || !row.Battle) {absent++;return;}
        var s=source.Frame;
        var f=row.Frame;
        pairs++;
        var before=Capabilities(s,true);
        var after=Capabilities(f,false);
        removed+=before.Except(after).Count();
        added+=after.Except(before).Count();
        if(a.Op is not (Op.Cast or Op.Heal or Op.Stomp)) return;
        var original=Check(s,a);
        var inspected=Check(f,a);
        Count(selected,original);
        Count(changes,original+"->"+inspected);
        if(receipt && row.Effect=="held") Count(held,inspected);
        if(receipt && f.Last!.Issued && inspected!="candidate")
        {
            issuedMismatch++;
            Count(mismatches,a.Op+"/"+inspected);
        }
        if(original=="candidate" && TacticWindow.Open(s,a) is { } window)
        {
            windows++;
            if(Check(s,window.Other)!="candidate") return;
            alternatives++;
            if(gate!="ready") {late++;return;}
            var refreshed=TacticWindow.Open(f,a);
            if(refreshed?.Other.Id!=window.Other.Id || refreshed.Other.Spell!=window.Other.Spell ||
                Check(f,refreshed.Other)!="candidate") {changedTarget++;return;}
            rechecked++;
        }
    }

    internal object Summary()=>new {pairs,absent,reasons,candidates,added,removed,selected,changes,held,
        issuedMismatch,mismatches,windows,alternatives,rechecked,late,changedTarget};
}
