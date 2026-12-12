using System.IO;
using System.Text.Json;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

internal static class StarterBag
{
    private static readonly Lazy<BagModel?> model=new(()=>
    {
        var path=Path.GetFullPath("../../datasets/world-index/starter-bag.json",AppContext.BaseDirectory);
        return File.Exists(path)?JsonSerializer.Deserialize<BagModel>(File.ReadAllBytes(path)):null;
    });

    // Bag indices 1..4 and equipment slots 20..23 are different namespaces.
    private const string Inspect="""
        local function entry(link) return tonumber((link or ''):match('item:(%d+)')) or 0 end
        local function inspect(id,trade)
            local empty,worn,held,total,offer,cost=0,0,0,0,0,0
            for bag=0,4 do
                local size=GetContainerNumSlots(bag) or 0
                total=total+size
                if bag>0 then
                    local slot=ContainerIDToInventoryID(bag)
                    local item=entry(GetInventoryItemLink('player',slot))
                    if size==0 and item==0 and empty==0 then empty=slot end
                    if item==id then worn=worn+1 end
                end
                for slot=1,size do
                    if entry(GetContainerItemLink(bag,slot))==id then held=held+1 end
                end
            end
            if trade and MerchantFrame and MerchantFrame:IsVisible() then
                for slot=1,GetMerchantNumItems() do
                    if entry(GetMerchantItemLink(slot))==id then
                        local name,_,price,qty,left,usable,extended=GetMerchantItemInfo(slot)
                        if name and qty==1 and left==-1 and not extended and price>0 then
                            offer,cost=slot,price
                            break
                        end
                    end
                end
            end
            return empty,worn,held,total,offer,cost
        end

        """;
    public static BagState? Read(bool trading)
    {
        if(model.Value is not { } bag) return null;
        var command=Inspect+$$"""
            if not ContainerIDToInventoryID then return '' end
            return table.concat({inspect({{bag.Item}},{{(trading?"true":"false")}})},',')
            """;
        var values=(Lua.GetReturnVal<string>(command,0)??"").Split(',');
        if(values.Length!=6 || !values.All(v=>int.TryParse(v,out var n) && n>=0)) return null;
        var a=values.Select(int.Parse).ToArray();
        return new(bag.Item,bag.Capacity,bag.Price,a[0],a[1],a[2],a[3],a[4],a[5]);
    }

    public static bool Buy(Snapshot s,BagState pack)
    {
        if(model.Value?.Item!=pack.Item || s.Camp?.Pouch!=pack || !pack.CanBuy(s)) return false;
        return Lua.GetReturnVal<int>(Inspect+$"""
            if UnitAffectingCombat('player') or CursorHasItem() or GetMoney()~={s.Camp.Coins} then return 0 end
            local empty,worn,held,total,slot,cost=inspect({pack.Item},true)
            if worn~=0 or held~=0 or empty~={pack.EmptySlot} or slot~={pack.MerchantSlot} or cost~={pack.Price}
                or total~={pack.Storage} or cost>GetMoney() then return 0 end
            BuyMerchantItem(slot,1)
            return 1
            """,0)==1;
    }

    public static bool Equip(LocalPlayer me,Snapshot s,BagState pack)
    {
        if(model.Value?.Item!=pack.Item || s.Guarding || s.Returning || s.Camp?.Pouch!=pack || pack.Owned<1 ||
            pack.Equipped!=0 || pack.EmptySlot is <20 or >23 || me.IsFalling) return false;
        var item=me.BagItems.FirstOrDefault(i=>i.IsValid && i.Entry==pack.Item);
        if(item==null || !Equipment.Locate(me,item.Guid,out int bag,out int slot)) return false;
        return Lua.GetReturnVal<int>(Inspect+$"""
            if CursorHasItem() or UnitAffectingCombat('player') then return 0 end
            local empty,worn,held,total=inspect({pack.Item},false)
            local b,i={bag},{slot}
            local _,count,locked=GetContainerItemInfo(b,i)
            if locked or count~=1 or entry(GetContainerItemLink(b,i))~={pack.Item} or worn~=0 or held<1
                or total~={pack.Storage} or empty~={pack.EmptySlot} or GetInventoryItemLink('player',empty) then return 0 end
            PickupContainerItem(b,i)
            if not CursorHasItem() then return 0 end
            EquipCursorItem(empty)
            if CursorHasItem() then PickupContainerItem(b,i) end
            return 1
            """,0)==1;
    }
}
