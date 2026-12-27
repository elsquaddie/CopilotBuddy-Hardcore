using System.Text.Json;

internal static class CampDeliveryTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidDataException("Camp delivery: "+message);
    }

    private static void Recorded(Snapshot[] frames)
    {
        Snapshot At(long seq)=>frames.Single(f=>f.Seq==seq);
        var first=At(450);
        var catalog=QuestCatalog.For(first.Map);
        var end=catalog.First(c=>c.Quest==756 && c.End!=null).End!;
        var far=catalog.First(c=>c.Quest==772 && c.End!=null).End!;
        Check(first.Status(756)==Stage.Ready && first.CanTurnIn(772) &&
            end.Pos.Distance(first.Pos) is >100 and <102 && far.Pos.Distance(first.Pos)>1000 &&
            frames.All(f=>!f.Sources!.Any(end.Matches)),"wrong field samples");
        var agenda=new QuestAgenda();
        agenda.BeginReturn(first,772);
        var travel=new Travel(true);
        var discovery=new Discovery(){OfferAllowed=(_,_)=>false};
        foreach(var s in frames.OrderBy(f=>f.Seq))
        {
            discovery.ObserveCamp(s);
            if(s.Seq is not (450 or 910 or 1190 or 1487 or 1580 or 1594 or 1800)) continue;
            var chosen=discovery.Choose(s,true,travel,agenda);
            Check(chosen is {Return:true,Quest:756,Live:null} && chosen.Local(s) &&
                agenda.Primary==772 && agenda.Deliver,"lost local reward at "+s.Seq+" selected "+chosen?.Quest);
            if(!QuestAgenda.FreshJournal(s))
                Check(discovery.Navigate(s,chosen!,travel)?.Op==Op.Wait,"stale observation issued an action");
        }
        var after=At(1800);
        Check(!FieldSafety.AtCamp(after) && end.Pos.Distance(after.Pos)>110,"left service radius");
        var probe=after with {Pos=end.Pos,Moving=false,Time=after.Time+1,Motion=null,Last=null};
        var pending=discovery.Choose(probe,true,travel,agenda)!;
        Check(pending.Quest==756 && discovery.Navigate(probe,pending,travel)?.Op==Op.Wait,
            "catalog alone cannot interact");
        Check(discovery.Navigate(probe with {Time=probe.Time+3},pending,travel)?.Op==Op.Wait,
            "missing source should defer, not terminate");
        Check(discovery.Choose(probe with {Time=probe.Time+4},true,travel,agenda)?.Quest==772,
            "missing local receiver blocked the original reward");
    }

    private static void AnotherCamp()
    {
        var at=new Point(-2366,-347,-9);
        var local=new Contact(51,false,at with {Y=at.Y-95});
        var far=new Contact(52,false,at with {Y=at.Y+725});
        Listing[] catalog=[new(1,81,1,0,null,local,215,215),new(1,82,1,0,null,far,215,215)];
        var start=new Snapshot(1,1,at,Stage.Absent,Stage.Absent,[],new(),Level:9,Journal:[
            new(81,Stage.Ready),new(82,Stage.Ready)],Sources:[],Completed:[],Work:[],
            Camp:new([new(31,1,at,true,true,false),new(32,2,at,true,false,true)],[],50,[]));
        var agenda=new QuestAgenda();
        agenda.BeginReturn(start,82);
        var scan=new Discovery(catalog){OfferAllowed=(_,_)=>false};
        scan.ObserveCamp(start);
        var travel=new Travel(true);
        var outpost=start with {Seq=2,Time=2,Camp=null,Pos=at with {X=at.X+100}};
        Opportunity? Pick(Snapshot s)=>scan.Choose(s,true,travel,agenda);
        var chosen=Pick(outpost);
        Check(chosen is {Quest:81,Return:true,Live:null},"second camp");
        var live=new Source(70,51,local.Pos,TurnIn:true,Reach:true);
        var near=outpost with {Time=3,Pos=local.Pos,Sources=[live]};
        Check(Pick(near) is {Quest:81,Live.Reach:true},"live handoff");
        Check(Pick(near with {Time=4,Journal=[new(82,Stage.Ready)],Completed=[81]})?.Quest==82 &&
            agenda.Primary==82,"resume only after reward");
        foreach(var invalid in new[]{outpost with {Slots=0},outpost with {Sources=[live with {Unavailable=true,Reach=false}]},
            outpost with {Units=[new(77,98,local.Pos,Hostile:true,Aggro:16)]},
            outpost with {Journal=[new(81,Stage.Active),new(82,Stage.Ready)]}})
            Check(Pick(invalid with {Time=5})?.Quest!=81,"suppressed or unsafe local reward");
        travel.Defer(chosen!.Key,20);
        Check(Pick(outpost with {Time=6})?.Quest==82,"route cooldown ignored");
        Check(Pick(outpost with {Time=21})?.Quest==81,"lost eligible receiver");
        Check(Pick(outpost with {Time=22,Pos=at with {X=at.X+260}})?.Quest==82,"left camp area");
    }

    public static void Run(string path)
    {
        Pilot.UseLocalIndex();
        Recorded(JsonSerializer.Deserialize<Snapshot[]>(File.ReadAllText(path))!);
        AnotherCamp();
        Console.WriteLine("PASS field 450..1800, other camp, ready journal, live receiver, approach refusal and resumption");
    }
}
