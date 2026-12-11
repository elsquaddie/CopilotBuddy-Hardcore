using System.IO;
using System.Text.Json;
using Styx;
using Styx.CommonBot.CharacterManagement;
using Styx.Database;
using Styx.Helpers;
using Styx.Logic;
using Styx.Logic.Inventory;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.Merchant;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.Inventory.Frames.Trainer;
using Styx.Logic.Pathing;
using Styx.Logic.POI;
using Styx.Logic.Profiles;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private static readonly WeightSet BalanceLevelingGear = new("Hardcore Balance Leveling", new Dictionary<Stat, float>()
    {
        [Stat.Armor] = .12f, [Stat.Health] = .25f, [Stat.Stamina] = 2.5f, [Stat.Intellect] = 2f,
        [Stat.Spirit] = 1.2f, [Stat.SpellPower] = 3f, [Stat.HitRatingSpell] = 1.25f,
        [Stat.Mana] = .12f, [Stat.Agility] = .4f, [Stat.DPS] = 1.3f
    });

    private static readonly WeightSet FeralLevelingGear = CreateFeralLevelingGear();

    private static WeightSet CreateFeralLevelingGear()
    {
        var weights = new Dictionary<Stat, float>(BalanceLevelingGear.Weights);
        foreach (var (itemStat, weight) in AutoEquipper.DruidHybridStatWeights)
            if (Enum.TryParse(itemStat.ToString(), out Stat stat))
                weights[stat] = weight;
        return new WeightSet("Hardcore Feral/Balance Leveling", weights);
    }

    internal WeightSet LevelingGear => _options.EnableSoloFeralMelee &&
        SoloFeralRotation.Form(_scene.Me.Level, Known(SoloFeralRotation.BearForm) != null,
            Known(SoloFeralRotation.CatForm) != null) != 0 ? FeralLevelingGear : BalanceLevelingGear;

    private sealed record GearUpgrade(WoWItem Item, InventorySlot Slot, float Gain);
    private (ulong Guid, uint Entry, InventorySlot Slot, double Expires)? _pendingEquip;
    private double _nextGearScan, _nextTrainerScan, _refreshmentUntil;
    private int _trainerBracket;
    private double _nextPriorityRead;
    private PriorityHint? _priorityHint;
    private Guid _lastAppliedRecovery;
    private readonly HashSet<int> _missingTrainers = [];
    private (int Entry, int Bracket, int Checks, double Expires, WoWPoint Position)? _trainerVisit;
    private CharacterHistory _characterHistory = new();
    private string? _characterHistoryPath;

    private void ResetEquipmentCheck()
    {
        _pendingEquip = null;
        _nextGearScan = _refreshmentUntil = 0;
    }

    private void ResetTownTraining()
    {
        var me = StyxWoW.Me;
        var spellIds = me.KnownSpells.Select(spell => spell.Id).ToHashSet();
        var realm = me.RealmName;
        _characterHistoryPath = string.IsNullOrWhiteSpace(realm) || me.Guid == 0 ? null :
            Path.Combine(Logging.ApplicationPath, "Hardcore", "characters", CharacterHistory.FileName(realm.Trim(), me.Guid));
        _characterHistory = new();
        if (_characterHistoryPath != null)
        {
            try { _characterHistory = CharacterHistory.Load(_characterHistoryPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { Logging.WriteDebug("[Hardcore] Character history could not be read: {0}", ex.GetType().Name); }
        }
        _trainerBracket = Math.Clamp(_characterHistory.TrainingLevel, 0, me.Level) / 2;
        if (_trainerBracket < 2 && me.Level >= 4 && spellIds.Contains(8921) && spellIds.Contains(774))
        {
            _trainerBracket = 2;
            _characterHistory = _characterHistory.WithTrainingCheck(4);
            SaveCharacterHistory();
        }
        _nextTrainerScan = 0;
        _trainerVisit = null;
        _missingTrainers.Clear();
        _nextPriorityRead = 0;
        _priorityHint = null;
        _lastAppliedRecovery = _detourExchange?.ReadPriority()?.Id ?? Guid.Empty;
    }

    private void SaveCharacterHistory()
    {
        if (_characterHistoryPath == null) return;
        try { _characterHistory.Save(_characterHistoryPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Logging.WriteDebug("[Hardcore] Character history could not be saved: {0}", ex.GetType().Name); }
    }

    private string? CurrentDecisionsPriority()
    {
        if (_detourExchange == null || _scene.Busy) return null;
        if (_scene.Now >= _nextPriorityRead)
        {
            _nextPriorityRead = _scene.Now + .5;
            _priorityHint = _detourExchange.ReadPriority();
        }
        var me = _scene.Me;
        return _priorityHint?.Select(DateTimeOffset.UtcNow, me.MapId, me.ZoneId, me.Level);
    }

    private bool TryApplyDecisionsRecovery(string choice, WoWPoint? goal = null)
    {
        if (CurrentDecisionsPriority() != choice || _priorityHint is not { } hint || hint.Id == _lastAppliedRecovery ||
            goal is { } destination && !hint.MatchesGoal(Describe(destination)))
            return false;
        _lastAppliedRecovery = hint.Id;
        Logging.Write("[Hardcore] Decisions recovery accepted: {0} ({1})", choice, hint.Id);
        return true;
    }

    private void ConfirmTownTraining()
    {
        if (_trainerVisit is not { } visit) return;
        if (Vendors.TrainerChecks != visit.Checks)
        {
            _trainerBracket = visit.Bracket;
            _characterHistory = _characterHistory.WithTrainingCheck(visit.Bracket * 2);
            SaveCharacterHistory();
            _trainerVisit = null;
            Status($"checked available druid spells through level {visit.Bracket * 2} with NPC {visit.Entry}");
        }
        else if (BotPoi.Current.Type != PoiType.Train || _scene.Now >= visit.Expires)
        {
            if (BotPoi.Current.Type == PoiType.Train) BotPoi.Clear("Hardcore: trainer visit not confirmed");
            _missingTrainers.Add(visit.Entry);
            if (_scene.Me.Location.Distance(visit.Position) <= 8 &&
                !ObjectManager.CachedUnits.Any(unit => unit.Entry == visit.Entry && unit.IsValid && !unit.Dead))
            {
                _characterHistory = _characterHistory.WithMissingTrainer(_scene.Me.MapId, visit.Entry, DateTimeOffset.UtcNow);
                SaveCharacterHistory();
            }
            _trainerVisit = null;
            _nextTrainerScan = _scene.Now + 1;
            Status($"trainer NPC {visit.Entry} unavailable; searching for another druid trainer");
        }
    }

    private bool TryQueueTownTraining()
    {
        var me = _scene.Me;
        int bracket = me.Level / 2;
        if (bracket <= _trainerBracket || me.IsCasting || me.IsFalling || _scene.Now < _nextTrainerScan ||
            BotPoi.Current.Type != PoiType.None || QuestFrame.Instance.IsVisible || me.FactionTemplate is not { } faction) return false;
        _nextTrainerScan = _scene.Now + 30;
        var excludedTrainers = _characterHistory.MissingOn(me.MapId, DateTimeOffset.UtcNow);
        excludedTrainers.UnionWith(_missingTrainers);
        var visible = ObjectManager.CachedUnits.Where(unit => unit.IsClassTrainer && unit.IsValid && unit.IsFriendly &&
                !unit.Dead && unit.Distance <= 55 && !excludedTrainers.Contains((int)unit.Entry))
            .OrderBy(unit => unit.Distance).Take(6)
            .FirstOrDefault(unit => NpcQueries.GetNpcById(unit.Entry)?.TrainerClass == (int)me.Class);
        var trainer = visible == null ? NpcQueries.GetNearestTrainer(faction, me.MapId, me.Location, me.Class, excludedTrainers) :
            NpcQueries.GetNpcById(visible.Entry);
        if (trainer == null || trainer.Location.Distance(me.Location) > 250)
        {
            Status($"level {bracket * 2} training due; no verified class trainer nearby");
            return false;
        }
        var local = visible ?? ObjectManager.CachedUnits.FirstOrDefault(unit => unit.Entry == trainer.Entry && unit.IsValid &&
            unit.IsFriendly && unit.IsTrainer && !unit.Dead && unit.Distance <= 55);
        var position = HardcoreTelemetry.XY(me.Location);
        var location = local?.Location ?? trainer.Location;
        if (local?.WithinInteractRange == true ? !Clear([new(position, 0), new(position, 2)], NoTarget) : !TryStep(location, NoTarget, out _))
        {
            Status($"level {bracket * 2} training due; approach to trainer NPC {trainer.Entry} is blocked");
            return false;
        }
        _trainerVisit = (trainer.Entry, bracket, Vendors.TrainerChecks, _scene.Now + 55, location);
        BotPoi.Current = new BotPoi(new Vendor(trainer.Entry, trainer.Name, Vendor.VendorType.Train, location), PoiType.Train);
        Status($"checking druid trainer NPC {trainer.Entry} for spells through level {bracket * 2}");
        return true;
    }

    private bool TryRefreshment()
    {
        var me = _scene.Me;
        if (me.IsCasting || me.IsMoving || me.IsFalling) return false;
        var position = HardcoreTelemetry.XY(me.Location);
        if (!Clear([new(position, 0), new(position, 2)], NoTarget)) return false;
        if (_scene.Now < _refreshmentUntil || me.GetAllAuras().Any(aura => Consumable.IsRefreshmentEffect(aura.Name))) return true;
        if (me.HealthPercent >= 65 && me.ManaPercent >= 50) return false;
        var item = me.HealthPercent < 65 ? Consumable.GetBestFood(false) : null;
        if (item == null && me.ManaPercent < 50) item = Consumable.GetBestDrink(false);
        if (item is not { IsValid: true, Usable: true } || item.CooldownTimeLeft > TimeSpan.Zero) return false;
        item.UseContainerItem();
        _refreshmentUntil = _scene.Now + 2;
        Status($"recovering with item {item.Entry} (health {me.HealthPercent:0}%, mana {me.ManaPercent:0}%)");
        return true;
    }

    private bool TryWearUpgrade(bool allowTurnIn = false)
    {
        var me = _scene.Me;
        var equipped = me.Inventory?.Equipped;
        if (equipped == null) return false;
        if (_pendingEquip is { } pending)
        {
            bool equippedNow = ReadEquipmentSlot(equipped, pending.Slot)?.Guid == pending.Guid;
            if (_scene.Now < pending.Expires && !equippedNow) return true;
            Status(equippedNow ? $"equipped upgrade item {pending.Entry} in {pending.Slot}" :
                $"client did not confirm equipping item {pending.Entry}");
            _pendingEquip = null;
        }
        if (_scene.Now < _nextGearScan || (BotPoi.Current.Type != PoiType.None &&
            !(allowTurnIn && BotPoi.Current.Type == PoiType.QuestTurnIn)) || me.IsMoving || me.IsCasting || me.IsFalling) return false;
        _nextGearScan = _scene.Now + 8;
        if (QuestFrame.Instance.IsVisible || TrainerFrame.Instance.IsVisible || MerchantFrame.Instance.IsVisible ||
            GossipFrame.Instance.IsVisible) return false;
        var position = HardcoreTelemetry.XY(me.Location);
        if (!Clear([new(position, 0), new(position, 1)], NoTarget)) return false;

        var weights = LevelingGear;
        var upgrades = from item in me.BagItems
                       where IsWearable(item, me)
                       from slot in InventoryManager.GetInventorySlotsByEquipSlot(item.ItemInfo.InventoryType)
                       where IsSafeSlot(item, slot, equipped)
                       let gain = weights.EvaluateItem(item.ItemInfo) -
                           weights.EvaluateItem(ReadEquipmentSlot(equipped, slot)?.ItemInfo)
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

    private static WoWItem? ReadEquipmentSlot(WoWPaperDoll equipped, InventorySlot slot) =>
        equipped.GetItemBySlot((uint)slot - 1);

    private List<WoWItem> InferiorClothes()
    {
        var me = _scene.Me;
        var equipped = me.Inventory?.Equipped;
        var result = new List<WoWItem>();
        if (equipped == null) return result;
        var protectedIds = ProtectedItemsManager.GetAllItemIds().ToHashSet();
        var protectedNames = ProtectedItemsManager.GetAllItemNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in me.BagItems)
        {
            if (!IsWearable(item, me) || protectedIds.Contains(item.Entry) || protectedNames.Contains(item.Name) ||
                item.ItemInfo is not { ItemClass: WoWItemClass.Armor, SellPrice: > 0, ItemSetId: 0 } info ||
                item.Quality > WoWItemQuality.Uncommon || (!item.IsSoulbound && item.Quality > WoWItemQuality.Common) ||
                item.ItemSpells.Count > 0 || item.GetEnchantment(0) is { Id: > 0 } ||
                (info.SocketColor?.Any(socket => (uint)socket != 0) ?? true) ||
                info.InventoryType is not (InventoryType.Head or InventoryType.Shoulder or InventoryType.Chest or
                    InventoryType.Robe or InventoryType.Waist or InventoryType.Legs or InventoryType.Feet or
                    InventoryType.Wrist or InventoryType.Hand or InventoryType.Cloak)) continue;
            var slots = InventoryManager.GetInventorySlotsByEquipSlot(info.InventoryType);
            if (slots.Count != 1 || ReadEquipmentSlot(equipped, slots[0])?.ItemInfo is not { } current) continue;
            if (BalanceLevelingGear.EvaluateItem(current) <= BalanceLevelingGear.EvaluateItem(info) + .25f) continue;
            if (_options.EnableSoloFeralMelee &&
                FeralLevelingGear.EvaluateItem(current) <= FeralLevelingGear.EvaluateItem(info) + .25f) continue;
            result.Add(item);
        }
        return result;
    }

    private void SellInferiorClothes()
    {
        foreach (var item in InferiorClothes())
        {
            if (item.BagSlot < 0) continue;
            Lua.DoString("local link=GetContainerItemLink({0},{1}); if MerchantFrame and MerchantFrame:IsVisible() and " +
                "link and tonumber(link:match('item:(%d+)'))=={2} and not GetContainerItemQuestInfo({0},{1}) " +
                "then UseContainerItem({0},{1}) end", item.BagIndex + 1, item.BagSlot + 1, item.Entry);
        }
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
