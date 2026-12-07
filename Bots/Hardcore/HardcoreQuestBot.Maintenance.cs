using Styx;
using Styx.Database;
using Styx.Logic.Inventory;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.Merchant;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.Inventory.Frames.Trainer;
using Styx.Logic.POI;
using Styx.Logic.Profiles;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace Bots.Hardcore;

public sealed partial class HardcoreQuestBot
{
    private static readonly WeightSet BalanceLevelingGear = new("Hardcore Balance Leveling", new Dictionary<Stat, float>()
    {
        [Stat.Armor] = .12f, [Stat.Health] = .25f, [Stat.Stamina] = 2.5f, [Stat.Intellect] = 2f,
        [Stat.Spirit] = 1.2f, [Stat.SpellPower] = 3f, [Stat.HitRatingSpell] = 1.25f,
        [Stat.Mana] = .12f, [Stat.Agility] = .4f, [Stat.DPS] = 1.3f
    });

    private sealed record GearUpgrade(WoWItem Item, InventorySlot Slot, float Gain);
    private (ulong Guid, uint Entry, InventorySlot Slot, double Expires)? _pendingEquip;
    private double _nextGearScan, _nextTrainerScan, _refreshmentUntil;
    private int _trainerBracket;

    private void ResetEquipmentCheck()
    {
        _pendingEquip = null;
        _nextGearScan = _refreshmentUntil = 0;
    }

    private void ResetTownTraining()
    {
        _trainerBracket = 0;
        _nextTrainerScan = 0;
    }

    private bool TryQueueTownTraining()
    {
        var me = _scene.Me;
        int bracket = me.Level / 2;
        if (bracket <= _trainerBracket || me.IsCasting || me.IsFalling || _scene.Now < _nextTrainerScan ||
            BotPoi.Current.Type != PoiType.None || QuestFrame.Instance.IsVisible || me.FactionTemplate is not { } faction) return false;
        _nextTrainerScan = _scene.Now + 30;
        var trainer = NpcQueries.GetNearestTrainer(faction, me.MapId, me.Location, me.Class);
        if (trainer == null || trainer.Location.Distance(me.Location) > 55) return false;
        var local = ObjectManager.CachedUnits.FirstOrDefault(unit => unit.Entry == trainer.Entry && unit.IsValid &&
            unit.IsFriendly && unit.IsTrainer && !unit.Dead && unit.Distance <= 55);
        if (local == null) return false;
        var position = HardcoreTelemetry.XY(me.Location);
        if (local.WithinInteractRange ? !Clear([new(position, 0), new(position, 2)], NoTarget) :
            !TryStep(local.Location, NoTarget, out _)) return false;
        _trainerBracket = bracket;
        BotPoi.Current = new BotPoi(new Vendor(local, Vendor.VendorType.Train), PoiType.Train);
        Status($"checking druid trainer NPC {local.Entry} for spells through level {bracket * 2}");
        return true;
    }

    private bool TryRefreshment()
    {
        var me = _scene.Me;
        if (me.IsCasting || me.IsMoving || me.IsFalling) return false;
        var position = HardcoreTelemetry.XY(me.Location);
        if (!Clear([new(position, 0), new(position, 2)], NoTarget)) return false;
        if (_scene.Now < _refreshmentUntil || me.GetAllAuras().Any(aura => aura.Name is "Food" or "Drink" or "Refreshment")) return true;
        if (me.HealthPercent >= 80 && me.ManaPercent >= 60) return false;
        var item = me.HealthPercent < 80 ? Consumable.GetBestFood(false) : Consumable.GetBestDrink(false);
        if (item is not { IsValid: true, Usable: true } || item.CooldownTimeLeft > TimeSpan.Zero) return false;
        item.UseContainerItem();
        _refreshmentUntil = _scene.Now + 2;
        Status($"recovering with item {item.Entry} (health {me.HealthPercent:0}%, mana {me.ManaPercent:0}%)");
        return true;
    }

    private bool TryWearUpgrade()
    {
        var me = _scene.Me;
        var equipped = me.Inventory?.Equipped;
        if (equipped == null) return false;
        if (_pendingEquip is { } pending)
        {
            if (_scene.Now < pending.Expires && equipped.GetItemBySlot((uint)pending.Slot)?.Guid != pending.Guid) return true;
            bool equippedNow = equipped.GetItemBySlot((uint)pending.Slot)?.Guid == pending.Guid;
            Status(equippedNow ? $"equipped upgrade item {pending.Entry} in {pending.Slot}" :
                $"client did not confirm equipping item {pending.Entry}");
            _pendingEquip = null;
        }
        if (_scene.Now < _nextGearScan || BotPoi.Current.Type != PoiType.None || me.IsMoving || me.IsCasting || me.IsFalling) return false;
        _nextGearScan = _scene.Now + 8;
        if (QuestFrame.Instance.IsVisible || TrainerFrame.Instance.IsVisible || MerchantFrame.Instance.IsVisible ||
            GossipFrame.Instance.IsVisible) return false;
        var position = HardcoreTelemetry.XY(me.Location);
        if (!Clear([new(position, 0), new(position, 1)], NoTarget)) return false;

        var upgrades = from item in me.BagItems
                       where IsWearable(item, me)
                       from slot in InventoryManager.GetInventorySlotsByEquipSlot(item.ItemInfo.InventoryType)
                       where IsSafeSlot(item, slot, equipped)
                       let gain = BalanceLevelingGear.EvaluateItem(item.ItemInfo) -
                           BalanceLevelingGear.EvaluateItem(equipped.GetItemBySlot((uint)slot)?.ItemInfo)
                       where gain > .25f
                       select new GearUpgrade(item, slot, gain);
        var best = upgrades.MaxBy(upgrade => upgrade.Gain);
        if (best == null || best.Item.BagSlot < 0) return false;
        var chosen = best.Item;
        Lua.DoString("if not CursorHasItem() then local link=GetContainerItemLink({0},{1}); " +
            "if link and tonumber(link:match('item:(%d+)'))=={2} then PickupContainerItem({0},{1}); " +
            "if CursorHasItem() then EquipCursorItem({3}); if CursorHasItem() then PickupContainerItem({0},{1}) end end end end",
            chosen.BagIndex + 1, chosen.BagSlot + 1, chosen.Entry, (int)best.Slot);
        _pendingEquip = (chosen.Guid, chosen.Entry, best.Slot, _scene.Now + 2);
        return true;
    }

    private static bool IsWearable(WoWItem item, LocalPlayer me) => item.IsValid &&
        item.ItemInfo is { ItemClass: WoWItemClass.Armor or WoWItemClass.Weapon } info &&
        info.Bond != WoWItemBondType.Quest && info.BeginQuestId == 0 && !item.IsUniqueEquipped &&
        (item.IsSoulbound || info.Bond is WoWItemBondType.None or WoWItemBondType.OnPickup) && me.CanEquipItem(item);

    private static bool IsSafeSlot(WoWItem item, InventorySlot slot, WoWPaperDoll equipped) => slot switch
    {
        InventorySlot.AmmoSlot or InventorySlot.ShirtSlot or >= InventorySlot.TabardSlot => false,
        InventorySlot.MainHandSlot => item.ItemInfo.InventoryType != InventoryType.TwoHandWeapon || equipped.OffHand == null,
        InventorySlot.SecondaryHandSlot => item.ItemInfo.InventoryType != InventoryType.Weapon &&
            equipped.MainHand?.ItemInfo.InventoryType != InventoryType.TwoHandWeapon,
        _ => true
    };
}
