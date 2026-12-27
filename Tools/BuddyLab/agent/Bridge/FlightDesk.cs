using System.IO;
using System.Text.Json;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

// Treat node numbers as catalogue keys only. A taxi map slot is ephemeral.
internal sealed class FlightDesk
{
    private sealed record Station(int Entry,int Map,int Node,float X,float Y,float Z)
    {
        public Point Pos=>new(X,Y,Z);
    }
    private sealed record Registry(Station[] Services);
    private sealed record Route(int From,int To,int Price,int Yards);
    private static readonly string Folder=Path.GetFullPath("../../datasets/world-index",AppContext.BaseDirectory);
    private static readonly Dictionary<int,Station> Nodes=JsonSerializer.Deserialize<Registry>(
        File.ReadAllBytes(Path.Combine(Folder,"local-services.json")))!.Services.Where(n=>n.Node>0).ToDictionary(n=>n.Node);
    private static readonly ILookup<int,Route> Routes=JsonSerializer.Deserialize<Route[]>(
        File.ReadAllBytes(Path.Combine(Folder,"local-flights.json")))!.ToLookup(x=>x.From);
    private static readonly Dictionary<int,string> Names=LoadNames();
    private static Dictionary<int,string> LoadNames()
    {
        using var stream=typeof(FlightDesk).Assembly.GetManifestResourceStream("BuddyLab.FlightNames")!;
        return JsonSerializer.Deserialize<Dictionary<int,string>>(stream)!.GroupBy(x=>x.Value)
            .Where(g=>g.Count()==1 && g.Key.Length>0).ToDictionary(g=>g.Single().Key,g=>g.Key);
    }

    private WoWUnit? nearest;
    private FlightView? view;
    private ulong opened;
    public void Begin()=>nearest=null;
    public void See(WoWUnit unit)
    {
        if(unit.IsFriendly && (nearest==null || unit.Distance<nearest.Distance)) nearest=unit;
    }

    private const string MapQuery="""
        if not TaxiFrame or not TaxiFrame:IsVisible() then return '' end
        local rows={'open'}
        for i=1,NumTaxiNodes() do
            local kind=TaxiNodeGetType(i)
            if kind=='CURRENT' or kind=='REACHABLE' then
                table.insert(rows,kind..'|'..TaxiNodeName(i)..'|'..(TaxiNodeCost(i) or 0))
            end
        end
        return table.concat(rows,';')
        """;
    public void Observe(LocalPlayer me)
    {
        view=null;
        if(nearest is not { } u || me.OnTaxi) return;
        var pos=Observation.At(u.Location);
        var origin=Nodes.Values.FirstOrDefault(n=>n.Entry==u.Entry && n.Map==(int)me.MapId && n.Pos.Distance(pos)<12);
        if(origin==null) return;
        var rows=u.WithinInteractRange?Lua.GetReturnVal<string>(MapQuery,0)??"":"";
        var links=new List<FlightOption>();
        bool verified=false;
        if(rows.Length>0 && opened==u.Guid && Names.TryGetValue(origin.Node,out var here))
        {
            var board=rows.Split(';');
            verified=board.Count(row=>row=="CURRENT|"+here+"|0")==1;
            if(verified)
            foreach(var r in Routes[origin.Node])
            {
                if(!Nodes.TryGetValue(r.To,out var dest) || dest.Map!=origin.Map || !Names.TryGetValue(r.To,out var name)) continue;
                var fares=board.Where(x=>x.StartsWith("REACHABLE|"+name+"|",StringComparison.Ordinal)).ToArray();
                if(fares.Length==1 && int.TryParse(fares[0].Split('|')[2],out var fare) && fare>0 && fare<=r.Price)
                    links.Add(new(r.To,dest.Pos,r.Price,r.Yards/32d,fare));
            }
        }
        view=new(u.Guid,origin.Node,pos,u.WithinInteractRange,rows.Length>0,false,links.ToArray(),verified);
    }

    public FlightView? Current(LocalPlayer me)=>me.OnTaxi?new(0,0,Observation.At(me.Location),false,false,true,[]):view;

    public string Execute(ActionPlan a,Snapshot s,LocalPlayer me,System.Action authorize)
    {
        if(me.OnTaxi || view==null || !view.Allowed(s,a) ||
            ObjectManager.GetObjectByGuid<WoWUnit>(a.Id) is not {IsValid:true,IsFlightMaster:true,IsFriendly:true,
                WithinInteractRange:true,Dead:false} master || master.Entry!=Nodes[view.Node].Entry)
            return "flight-changed";
        if(a.Op==Op.OpenFlight)
        {
            authorize();
            opened=a.Id;
            master.Interact();
            return nameof(Op.OpenFlight);
        }
        if(opened!=a.Id) return "flight-changed";
        if(a.Op==Op.CloseFlight)
        {
            authorize();
            Lua.DoString("if TaxiFrame and TaxiFrame:IsVisible() then CloseTaxiMap() end");
            opened=0;
            return nameof(Op.CloseFlight);
        }
        if(!Names.TryGetValue(a.Node,out var destination) || !Names.TryGetValue(view.Node,out var source))
            return "flight-changed";
        var code=$$"""
            if not TaxiFrame or not TaxiFrame:IsVisible() or GetMoney()<{{a.Item}}+10000 then return 0 end
            local here,slot=false,nil
            for i=1,NumTaxiNodes() do
                local k=TaxiNodeGetType(i)
                if k=='CURRENT' and TaxiNodeName(i)==[=[{{source}}]=] then here=true end
                if k=='REACHABLE' and TaxiNodeName(i)==[=[{{destination}}]=] then
                    if slot or TaxiNodeCost(i)~={{a.Item}} then return 0 end
                    slot=i
                end
            end
            if here and slot then TakeTaxiNode(slot) return 1 end
            return 0
            """;
        authorize();
        return Lua.GetReturnVal<int>(code,0)==1?nameof(Op.TakeFlight):"flight-changed";
    }
}
