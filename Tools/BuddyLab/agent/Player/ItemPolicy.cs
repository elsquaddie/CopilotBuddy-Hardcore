// Stack is the observed identity and unit price, not permission to sell.
// Evaluated requires a complete classification, including binding and slot checks.
// Upgrade is an automatic swap. WouldImprove also covers items requiring consent.
// IncompatibleArmor is positive ArmorSale evidence, including profession checks.
// Special covers sets, unique items, effects, enchantments and sockets.
internal sealed record BagItem(Junk Stack,bool Evaluated=false,bool Quest=false,bool Protected=false,
    bool Reagent=false,bool Equipped=false,Upgrade? Upgrade=null,bool WouldImprove=false,
    bool IncompatibleArmor=false,bool Special=false);

internal static class ItemPolicy
{
    internal static bool IsEquipment(Snapshot s,int id)=>s.Bag?.Equipped?.Contains(id)==true ||
        s.Bag?.Weapon==id || s.Bag?.Chest==id || s.Camp?.Professions?.Tools?.Contains(id)==true ||
        s.Camp?.Professions?.Equipment?.Contains(id)==true;

    private static bool Located(BagItem[] items,Junk stack)
    {
        if(stack is not {Guid:>0,Item:>0,Bag:>=0 and <=4,Slot:>0,Count:>0}) return false;
        bool found=false;
        foreach(var item in items)
        {
            var other=item.Stack;
            if(other.Guid!=stack.Guid && (other.Bag!=stack.Bag || other.Slot!=stack.Slot)) continue;
            if(found || other!=stack) return false;
            found=true;
        }
        return found;
    }

    public static Upgrade? Best(Snapshot s,BagItem[] items)
    {
        if(s.Combat || s.Casting || s.Dead || s.Bag?.Equipped is not { } worn) return null;
        Upgrade? best=null;
        foreach(var item in items)
        {
            if(!item.Evaluated || item.Equipped || item.Quest || item.IncompatibleArmor ||
                item.Protected || item.Reagent || item.Special || item.WouldImprove ||
                item.Upgrade is not { } u || u.Item!=item.Stack.Item || u.Guid!=item.Stack.Guid ||
                u.Slot is <1 or 4 or >18 || u.Slot>worn.Length || u.Old<0 || u.Old==u.Item ||
                worn[u.Slot-1]!=u.Old || !float.IsFinite(u.Gain) || u.Gain<=(best?.Gain??.25f)) continue;
            if(Located(items,item.Stack)) best=u;
        }
        return best;
    }

    private static string? Keep(Snapshot s,BagItem[] items,Junk sale,TradeReserve? reserve)
    {
        int id=sale.Item;
        if(s.WorkItem(id) || s.Camp?.Professions?.Committed?.GetValueOrDefault(id)>0) return "quest";
        if((s.Camp?.Ingredients?.Contains(id)==true || reserve?.Covers(id)==true) &&
            reserve?.Surplus(s,sale)!=true) return "reagent";
        if(IsEquipment(s,id)) return "equipped";
        if(s.Bag?.Wear?.Item==id) return "upgrade";
        if(id==6948 || WaterPack.Standard(id) || s.Bag?.Drink==id || s.Bag?.Food==id ||
            s.Camp?.Kitchen?.Food==id || s.Camp?.Pouch?.Item==id) return "reserve";
        foreach(var item in items)
        {
            if(item.Stack.Item!=id) continue;
            if(item.Quest) return "quest";
            if(item.Protected) return "protected";
            if(item.Reagent) return "reagent";
            if(item.Equipped) return "equipped";
            if(item.Upgrade!=null || item.WouldImprove) return "upgrade";
            if(!item.Evaluated) return "unknown";
        }
        return null;
    }

    public static string? Reject(Snapshot s,BagItem[] items,Junk sale,TradeReserve? reserve=null)
    {
        if(!Located(items,sale)) return "sale-changed";
        if(sale.Price<=0 || sale.Quality<0 || s.Bag==null) return "unknown";
        if(Keep(s,items,sale,reserve) is { } reason) return reason;
        var item=items.First(i=>i.Stack==sale);
        if(item.Special) return "special";
        return sale.Kind switch
        {
            "junk" when sale.Quality==0=>null,
            "food" when sale.Quality<=1 && s.Bag.Food>0=>null,
            "future-food" when sale.Quality<=1=>null,
            "spare" when sale.Quality<=2 && !item.IncompatibleArmor && s.Bag.Equipped!=null=>null,
            "incompatible-armor" when sale.Quality is 2 or 3 && item.IncompatibleArmor &&
                s.Bag.Equipped!=null=>null,
            _=>"ineligible"
        };
    }
}
