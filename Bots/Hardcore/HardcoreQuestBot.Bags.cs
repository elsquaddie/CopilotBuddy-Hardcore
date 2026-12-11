using Styx;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private readonly HashSet<ulong> _unconfirmedBags = [];
    private (ulong Guid, uint Entry, uint Slot, ulong PreviousGuid, double Deadline)? _pendingBag;
    private double _nextBagScan;

    private static bool IsNormalBag(ItemInfo? info) =>
        info is { ItemClass: WoWItemClass.Container, SubClassId: 0, BagFamily: 0, BagSlots: > 0 };

    private bool TryEquipCarriedBag()
    {
        var me = _scene.Me;
        if (_pendingBag is { } pending)
        {
            bool equipped = me.GetBagGuidAtIndex(pending.Slot) == pending.Guid;
            bool retained = pending.PreviousGuid == 0 || me.BagItemGuids.Contains(pending.PreviousGuid);
            if (equipped && retained)
                Status($"equipped bag {pending.Entry} ({me.FreeNormalBagSlots} free slots)");
            else if (_scene.Now < pending.Deadline)
                return true;
            else
            {
                _unconfirmedBags.Add(pending.Guid);
                Status($"client did not confirm bag {pending.Entry} and retention of the previous bag");
            }
            _pendingBag = null;
            return false;
        }

        if (_scene.Now < _nextBagScan || _pendingEquip != null || me.IsMoving || me.IsCasting || me.IsFalling ||
            WoWMovement.ClickToMoveInfo.IsClickMoving || me.Level >= _options.StopLevel)
            return false;
        _nextBagScan = _scene.Now + 2;
        var position = HardcoreTelemetry.XY(me.Location);
        if (!Clear([new(position, 0), new(position, 1)], NoTarget)) return false;

        var candidate = me.BagItems
            .Where(item => !_unconfirmedBags.Contains(item.Guid) && IsNormalBag(item.ItemInfo) && item.RequiredLevel <= me.Level)
            .Where(item => item.BagIndex is >= -1 and <= 3 && item.BagSlot >= 0)
            .MaxBy(item => item.ItemInfo.BagSlots);
        if (candidate == null) return false;

        var destination = FindBagDestination(me, candidate.ItemInfo.BagSlots);
        return destination is { } slot && RequestBagEquip(candidate, slot.Index, slot.Previous);
    }

    private static (uint Index, WoWContainer? Previous)? FindBagDestination(LocalPlayer me, int capacity)
    {
        (uint Index, WoWContainer? Previous)? smallest = null;
        for (uint index = 0; index < 4; ++index)
        {
            if (me.GetBagGuidAtIndex(index) == 0) return (index, null);
            var current = me.GetBagAtIndex(index);
            if (current is not { IsValid: true, IsEmpty: true, Slots: > 0 } || !IsNormalBag(current.ItemInfo))
                continue;
            if (current.Slots < capacity && (smallest == null || current.Slots < smallest.Value.Previous!.Slots))
                smallest = (index, current);
        }
        return smallest;
    }

    private bool RequestBagEquip(WoWItem candidate, uint destination, WoWContainer? previous)
    {
        int sourceBag = candidate.BagIndex + 1;
        int sourceSlot = candidate.BagSlot + 1;
        uint targetBag = destination + 1;
        uint previousEntry = previous?.Entry ?? 0;
        bool requested = Lua.GetReturnVal<bool>($$"""
            if GetCursorInfo() or UnitAffectingCombat('player') then return false end
            if (MerchantFrame and MerchantFrame:IsShown()) or (TradeFrame and TradeFrame:IsShown())
                or (BankFrame and BankFrame:IsShown()) or (MailFrame and MailFrame:IsShown())
                or (LootFrame and LootFrame:IsShown()) or StaticPopup_Visible('EQUIP_BIND') then return false end
            local function entry(link)
                return link and tonumber(link:match('item:(%d+)')) or 0
            end
            local sourceBag, sourceSlot, targetBag = {{sourceBag}}, {{sourceSlot}}, {{targetBag}}
            local _, _, locked = GetContainerItemInfo(sourceBag, sourceSlot)
            local _, sourceFamily = GetContainerNumFreeSlots(sourceBag)
            if locked or sourceFamily ~= 0 or entry(GetContainerItemLink(sourceBag, sourceSlot)) ~= {{candidate.Entry}} then
                return false
            end
            local targetSlot = ContainerIDToInventoryID(targetBag)
            local slots = GetContainerNumSlots(targetBag)
            local free, family = GetContainerNumFreeSlots(targetBag)
            if entry(GetInventoryItemLink('player', targetSlot)) ~= {{previousEntry}} then return false end
            if {{previousEntry}} ~= 0 and (slots < 1 or slots >= {{candidate.ItemInfo.BagSlots}} or free ~= slots or family ~= 0) then
                return false
            end
            PickupContainerItem(sourceBag, sourceSlot)
            local kind, item = GetCursorInfo()
            if kind ~= 'item' or item ~= {{candidate.Entry}} then
                if kind == 'item' then ClearCursor() end
                return false
            end
            EquipCursorItem(targetSlot)
            if CursorHasItem() then ClearCursor() end
            return true
            """, 0);
        if (!requested) return false;
        _pendingBag = (candidate.Guid, candidate.Entry, destination, previous?.Guid ?? 0, _scene.Now + 3);
        return true;
    }
}
