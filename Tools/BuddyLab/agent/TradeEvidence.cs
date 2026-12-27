using System.Text.Json.Serialization;

internal sealed record TradeNode(ulong Id,int Entry,Point Place,int Skill,int Required,int Item,int Capacity);
internal sealed partial record ProfessionFrame
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public TradeNode[]? Nodes {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int,int>? Committed {get;init;}
}

// A proposal carries its spending ceiling and resume point across a serialized
// round trip. Neither a SQL row nor this description is a dispatch capability.
internal sealed record TradeOrder(int Skill,int Spell,int Item,int Quantity,int Batches,
    int Level,int Balance,int Reserve,int Ceiling,int Resume,int Entry,int Station,string Formula);
internal sealed partial record ActionPlan
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public TradeOrder? Trade {get;init;}
}

internal static class TradeEvidence
{
    internal static string Formula(Material[] inputs)=>string.Join("/",inputs.OrderBy(m=>m.Item)
        .Select(m=>FormattableString.Invariant($"{m.Item}x{m.Required}")));

    // Old village exercises model a remaining batch count. With detailed
    // observations, require the exact decrease in each ingredient as well.
    internal static bool Crafted(Snapshot before,Snapshot after,int product)
    {
        if(product<=0 || before.Camp?.Kitchen?.Dishes.Where(d=>d.Item==product).Take(2).ToArray() is not [var old] ||
            after.Camp?.Kitchen?.Dishes.Where(d=>d.Item==product).Take(2).ToArray() is not [var current] ||
            old.Owned<0 || current.Owned!=(long)old.Owned+1) return false;
        bool inventory=before.InventoryTracked || after.InventoryTracked;
        if(old.Needs==null)
            return !inventory && current.Needs==null && old.Available>0 && current.Available==old.Available-1;
        if(old.Needs is not {Length:>0 and <=8} inputs || current.Needs is not {} now ||
            inputs.Length!=now.Length || inputs.DistinctBy(m=>m.Item).Count()!=inputs.Length ||
            inventory && (before.ItemUnits(product)!=old.Owned || after.ItemUnits(product)!=current.Owned)) return false;
        foreach(var m in inputs)
        {
            if(m.Item<=0 || m.Required<=0 || m.Owned<m.Required ||
                now.Count(x=>x.Item==m.Item && x.Required==m.Required && x.Owned==m.Owned-m.Required)!=1 ||
                inventory && (before.ItemUnits(m.Item)!=m.Owned || after.ItemUnits(m.Item)!=m.Owned-m.Required))
                return false;
        }
        return true;
    }

    internal static long QuestDemand(Snapshot s,int item)
    {
        if(s.Work==null) return int.MaxValue;
        var closed=s.Camp?.Professions?.Committed;
        bool known=closed?.ContainsKey(item)==true;
        long held=known?Math.Max(0,closed![item]):0;
        return held+s.Work.Where(w=>w.Item==item && (!known || w.Current<w.Need))
            .GroupBy(w=>w.Quest).Sum(g=>(long)g.Max(w=>Math.Max(0,w.Need)));
    }

    internal static bool Allowed(Snapshot s,ActionPlan a)
    {
        if(a.Trade is not {Skill:>0,Quantity:>0,Batches:>0,Resume:>0,Reserve:>=0,Ceiling:>=0} t ||
            s.Camp is not {Loaded:true,Professions:{} frame} town || !s.Calm || s.Moving || s.Casting ||
            s.Guarding || s.Returning || s.Parking || s.LinkRecovering || s.Vitals?.Gcd!=false ||
            s.Bag is not {Drinking:false,Eating:false} || s.Level!=t.Level || town.Coins!=t.Balance ||
            !s.InventoryTracked || s.ItemCounts==null || s.Work==null) return false;
        if(a.Op==Op.CloseKitchen) return town.Kitchen is {Open:true,Owned:true} && s.Ui.Pane==Pane.None;
        if(a.Op==Op.LeaveService) return s.Ui.Pane is Pane.Trainer or Pane.Merchant &&
            town.Shops.Any(x=>x.Id==a.Id && x.Entry==t.Entry && x.Reach);
        if(frame.Find(t.Skill) is not {Known:true,Value:>=0,Cap:>0} skill || skill.Value>skill.Cap ||
            s.Status(t.Resume)!=Stage.Active || s.Slots<2 || town.Skills?.Contains(t.Skill)!=true ||
            (long)t.Reserve+t.Ceiling>town.Coins) return false;
        if(a.Op==Op.HarvestTrade)
            return s.Ui.Pane==Pane.None && town.Kitchen?.Open!=true && a.Id>0 && a.Item==t.Item &&
                frame.Primary?.Contains(t.Skill)==true && skill.Value<skill.Cap &&
                frame.Nodes?.Where(n=>n.Id==a.Id).Take(2).ToArray() is [var n] &&
                n.Skill==t.Skill && n.Required>=0 && skill.Value>=n.Required && n.Item==t.Item &&
                n.Entry==t.Entry && n.Capacity>=t.Quantity && s.Pos.Distance(n.Place)<=4.2 &&
                !Passage.Unsafe(s,n.Place);
        if(a.Op is Op.Learn or Op.VisitTrainer or Op.VisitVendor or Op.StockReagent)
        {
            if(town.Shops.Where(x=>x.Id==a.Id).Take(2).ToArray() is not [{Reach:true} shop] ||
                shop.Entry!=t.Entry || town.Kitchen?.Open==true || Passage.Unsafe(s,shop.Pos)) return false;
            if(a.Op is Op.Learn or Op.VisitTrainer)
                return shop.Trade==t.Skill && (a.Op==Op.VisitTrainer ||
                    a.Training is {Rank:{} rank} l && rank.Learned==t.Spell && l.Price<=t.Ceiling) &&
                    FieldSafety.Allowed(s,a with {Trade=null},true);
            if(!shop.Vendor) return false;
        }
        if(town.Kitchen is not {} k || skill.Recipes?.Contains(t.Spell)!=true ||
            k.Skill!=skill.Value || k.Dishes.Where(x=>x.Item==t.Item).Take(2).ToArray() is not [var d] ||
            d.Needs is not {Length:>0 and <=8} needs || !d.Bonus || d.Index<=0 ||
            !needs.Select(m=>m.Item).SequenceEqual(d.Materials) || d.Materials.Distinct().Count()!=needs.Length ||
            needs.Any(m=>m.Required is <1 or >20 || m.Item<=0 || m.Owned!=s.ItemUnits(m.Item)) ||
            d.Owned!=s.ItemUnits(t.Item) || s.Work.Any(w=>w.Item==t.Item) ||
            frame.Committed?.GetValueOrDefault(t.Item)>0) return false;
        if(t.Formula!=Formula(needs) || a.Op!=Op.EatBuff &&
            (t.Station<=0 || frame.Stations?.Contains(t.Station)!=true || k.Fires.Length==0)) return false;
        if(a.Op==Op.VisitVendor) return s.Ui.Pane==Pane.None;
        if(a.Op==Op.StockReagent)
            return s.Ui.Pane==Pane.Merchant && a.Pack is {Price:>0,Quantity:>0,Slot:>0} p &&
                p.Item==a.Item && p.Price<=t.Ceiling && a.Spell==t.Item &&
                town.Reagents?.Where(x=>x.Slot==p.Slot).Take(2).ToArray() is [var offer] && offer==p &&
                FieldKitchenSafety.Staple(p.Item) && needs.Any(m=>m.Item==p.Item);
        if(s.Ui.Pane!=Pane.None) return false;
        if(a.Op==Op.EatBuff) return d.Owned>1 && a.Item==t.Item && FieldKitchenSafety.Allowed(s,a);
        if(!FieldKitchenSafety.StopForCooking(s,k) || !FieldKitchenSafety.Warm(s,k) ||
            t.Batches>FieldKitchenSafety.Portions ||
            needs.Where(m=>WaterPack.Standard(m.Item)).Sum(m=>(long)m.Required*t.Batches)>
                Math.Max(0,s.Bag.Water-WaterPack.Target) ||
            needs.Any(m=>m.Owned<(long)m.Required*t.Batches+QuestDemand(s,m.Item) ||
                !(FieldKitchenSafety.Staple(m.Item) || town.Ingredients?.Contains(m.Item)==true))) return false;
        return a.Op==Op.OpenKitchen && !k.Open || a.Op==Op.Cook && k.Open && k.Owned &&
            d.Available>0 && a.Item==t.Item && a.Spell==t.Spell;
    }

    internal static string? Read(Snapshot prior,Snapshot s,ActionPlan a)
    {
        if(a.Trade is not {} t || s.Seq<=prior.Seq || s.Time<prior.Time || s.Level!=prior.Level ||
            !Allowed(prior,a) || s.Camp is not {Professions:{} frame} town || s.ItemCounts==null ||
            !s.InventoryTracked || s.Map!=prior.Map || s.Dead || s.LinkRecovering) return null;
        var old=prior.Camp!;
        int? Change(int item)=>s.ItemUnits(item)-prior.ItemUnits(item);
        long debit=(long)old.Coins-town.Coins;
        return a.Op switch
        {
            Op.HarvestTrade when frame.Nodes!=null && !frame.Nodes.Any(x=>x.Id==a.Id) &&
                Change(t.Item)>=t.Quantity && Change(t.Item)<=old.Professions!.Nodes!.Single(x=>x.Id==a.Id).Capacity
                =>"node_material",
            Op.Learn when a.Training is {Rank:{} rank} lesson && debit==lesson.Price &&
                frame.Book?.Contains(rank.Learned)==true && frame.Find(t.Skill) is {Known:true} skill &&
                skill.Cap==rank.Cap && old.Professions!.Find(t.Skill)!.Cap<skill.Cap=>"rank_book_cap_paid",
            Op.StockReagent when a.Pack is {} pack && debit==pack.Price &&
                Change(pack.Item)==pack.Quantity=>"reagent_paid",
            Op.Cook when Change(t.Item)==t.Quantity && old.Kitchen!.Dishes.Single(d=>d.Item==t.Item)
                .Needs!.All(m=>Change(m.Item)==-m.Required)=>"inputs_and_product",
            Op.EatBuff when Change(t.Item)==-1 && town.Kitchen is {Fed:true,Count:>=1} meal &&
                meal.Food==t.Item && meal.Count==s.ItemUnits(t.Item)=>"fed_after_portion",
            Op.OpenKitchen when town.Kitchen is {Open:true,Owned:true}=>"kitchen_open",
            Op.CloseKitchen when town.Kitchen?.Open==false=>"kitchen_closed",
            Op.VisitTrainer when s.Ui.Pane==Pane.Trainer && town.Menu?.Owns(a.Id,t.Entry)==true=>"trainer_open",
            Op.VisitVendor when s.Ui.Pane==Pane.Merchant && town.Shops.Any(x=>x.Reach && x.Id==a.Id && x.Entry==t.Entry)
                =>"merchant_open",
            Op.LeaveService when s.Ui.Pane==Pane.None=>"dialog_closed",
            _=>null
        };
    }
}
