using System.Text.Json;
using Styx;
using Styx.Database;
using Styx.Helpers;
using Styx.Logic;
using Styx.Logic.Inventory;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.Merchant;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.POI;
using Styx.Logic.Profiles;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private uint _visitedCapital;
    private ulong _capitalVendor;
    private ulong? _copperBeforeSale;
    private double _vendorCheckAt, _vendorDeadline, _saleVerifyAt;
    private bool _capitalSaleAttempted, _openedVendor;
    private NpcResult? _bagVendor;
    private readonly HashSet<int> _unavailableDatabaseMerchants = [];
    private readonly Dictionary<int, double> _merchantRouteBackoff = new();
    private int _lastMissingMerchant;
    private double _nextBagSnapshot, _inventoryReportAt;
    private (uint Free, uint Normal, int Grey, int Level, bool Training, int? VendorYards)? _lastBags;
    private string? _bagBlockReason;

    private static bool GreyVendorCandidate(WoWItem item) => item.IsValid && item.Quality == WoWItemQuality.Poor &&
        item.ItemInfo is { SellPrice: > 0, BeginQuestId: 0 } info && info.Bond != WoWItemBondType.Quest;

    private void LogInventory()
    {
        if (_scene.Now < _nextBagSnapshot) return;
        _nextBagSnapshot = _scene.Now + 2;
        var me = _scene.Me;
        int grey = me.BagItems.Count(GreyVendorCandidate);
        var vendor = grey > 0 ? ObjectManager.CachedUnits.Where(unit => IsFriendlyVendor(unit) && unit.Distance <= 35)
            .MinBy(unit => unit.Distance) : null;
        var bagState = (Free: me.FreeBagSlots, Normal: me.FreeNormalBagSlots, Grey: grey, Level: me.Level,
            Training: me.Level / 2 > _trainerBracket, VendorYards: vendor == null ? (int?)null : (int)Math.Round(vendor.Distance));
        if (_lastBags == bagState && _scene.Now < _inventoryReportAt) return;
        _lastBags = bagState;
        _inventoryReportAt = _scene.Now + 8;
        Logging.WriteDebug("[HardcoreInventory] " + JsonSerializer.Serialize(new
        {
            free = bagState.Free, freeNormal = bagState.Normal, grey = bagState.Grey, level = bagState.Level,
            trainingDue = bagState.Training, vendorYards = bagState.VendorYards, map = me.MapId, zone = me.ZoneId,
            inTown = TravelStep.IsCapital(me.ZoneId) || me.IsResting, mode = _mode.Current.ToString(),
            task = _bagVendor != null || _capitalVendor != 0 ? "Sell" :
                BotPoi.Current.Type == PoiType.None && _travelGoal != null ? "Travel" : BotPoi.Current.Type.ToString(),
            goalYards = _travelGoal is { } goal ? Math.Round(me.Location.Distance(goal), 1) : (double?)null,
            missingVendor = _lastMissingMerchant, radius = Math.Round(me.BoundingRadius, 2), height = Math.Round(me.BoundingHeight, 2),
            actors = NearbyServiceNpcs().Select(unit => new { id = unit.Entry, distance = Math.Round(unit.Distance, 1),
                kind = unit.IsVendor ? "vendor" : unit.IsClassTrainer ? "trainer" : "quest_giver", visible = unit.InLineOfSight }).ToArray()
        }));
    }

    private IEnumerable<WoWUnit> NearbyServiceNpcs() => ObjectManager.CachedUnits.Where(unit => unit.IsValid &&
        !unit.Dead && unit.Distance <= 65 && (unit.IsVendor || unit.IsClassTrainer || unit.IsQuestGiver) && unit.IsFriendly)
        .OrderBy(unit => unit.Distance).Take(10);

    private void ResetCapitalSale()
    {
        _visitedCapital = 0;
        _capitalVendor = 0;
        _bagVendor = null;
        _lastMissingMerchant = 0;
        _bagBlockReason = null;
        _copperBeforeSale = null;
        _vendorCheckAt = _vendorDeadline = _saleVerifyAt = 0;
        _capitalSaleAttempted = _openedVendor = false;
    }

    private int TryRepairAtOpenMerchant(WoWUnit vendor)
    {
        if (_scene.Busy || Vendors.RepairDisabled || !AllowInteract(vendor) ||
            ProfileManager.CurrentProfile is not { } profile ||
            _scene.Me.LowestDurabilityPercent > profile.MinDurability) return 0;

        // Read the live quote and check personal funds in the same call that requests the repair.
        int cost = Lua.GetReturnVal<int>("""
            if UnitAffectingCombat("player") or not MerchantFrame or not MerchantFrame:IsVisible()
                or not CanMerchantRepair() then return 0 end
            local price, canRepair = GetRepairAllCost()
            if not canRepair or not price or price <= 0 or price > GetMoney() then return 0 end
            RepairAllItems()
            return price
            """, 0);
        if (cost > 0)
            Logging.Write("[Hardcore] requested equipment repair at NPC {0} for {1} copper", vendor.Entry, cost);
        return cost;
    }

    private void RestockAtOpenMerchant(MerchantFrame merchant, int repairCost)
    {
        if (!_options.RestockAtVendor || _scene.Busy) return;
        var me = _scene.Me;
        int slots = (int)me.FreeNormalBagSlots;
        // Leave two slots for quest loot and at least three quarters of the remaining money for training.
        ulong budget = me.Coinage > (ulong)repairCost ? (me.Coinage - (ulong)repairCost) / 4 : 0;
        foreach (bool drink in new[] { true, false })
        {
            if (slots <= 2 || budget <= 0) break;
            if ((drink ? Consumable.GetBestDrink(false) : Consumable.GetBestFood(false)) != null) continue;
            int index = drink ? merchant.GetBestDrinkFromVendor() : merchant.GetBestFoodFromVendor();
            if (merchant.GetMerchantItemByIndex(index) is not { ExtendedCostId: 0, BuyPrice: > 0 } item ||
                item.NumAvailable == 0 || item.BuyPrice > budget || !merchant.BuyItem(index, 1)) continue;
            budget -= item.BuyPrice;
            slots--;
            Logging.WriteDebug($"[HardcoreInventory] requested one pack of {item.Name} for {item.BuyPrice} copper");
        }
    }

    private bool TryCapitalSale()
    {
        if (!_options.SellGreyOnCapitalVisit) return false;
        var me = _scene.Me;
        uint city = me.ZoneId;
        bool bagsFull = me.FreeNormalBagSlots < 2;
        bool inTown = TravelStep.IsCapital(city) || me.IsResting;
        string? priority = CurrentDecisionsPriority();
        bool servicingVendor = _capitalVendor != 0 || _bagVendor != null || _copperBeforeSale.HasValue;
        bool nearVendor = _lastBags?.VendorYards is <= 14 || _capitalVendor != 0 ||
            (priority == "visit_vendor_now" && _lastBags?.VendorYards is <= 35);
        if (!inTown && !nearVendor && !bagsFull && !servicingVendor)
        {
            if (_visitedCapital != 0) ResetCapitalSale();
            return false;
        }
        if (_visitedCapital != city)
        {
            if (!servicingVendor) ResetCapitalSale();
            _visitedCapital = city;
        }
        if (_scene.Busy || me.IsCasting || me.IsFalling || me.HealthPercent < 65 || me.Level >= _options.StopLevel ||
            ProfileManager.CurrentProfile?.SellGrey != true || (!bagsFull && QuestFrame.Instance.IsVisible)) return false;
        if (!bagsFull && _capitalVendor == 0 && BotPoi.Current.Type == PoiType.QuestTurnIn) return false;
        if (!bagsFull && !servicingVendor && priority == "defer_vendor_visit") return false;

        var merchant = MerchantFrame.Instance;
        var here = HardcoreTelemetry.XY(me.Location);
        bool HoldForBags(string reason)
        {
            if (!bagsFull || !Clear([new(here, 0), new(here, 1)], NoTarget)) return false;
            _bagBlockReason = reason;
            WoWMovement.MoveStop();
            Status(reason);
            return true;
        }
        if (_copperBeforeSale is { } before)
        {
            if (_scene.Now < _saleVerifyAt) return true;
            Status(me.Coinage > before ? $"vendor sold items (+{me.Coinage - before} copper, {me.FreeNormalBagSlots} free slots)" :
                "town vendor sale produced no confirmed proceeds");
            if (merchant.IsVisible && merchant.Merchant is { } currentVendor && currentVendor.Guid == _capitalVendor)
            {
                int repairCost = TryRepairAtOpenMerchant(currentVendor);
                RestockAtOpenMerchant(merchant, repairCost);
                merchant.Close();
            }
            _capitalSaleAttempted = bagsFull;
            _vendorCheckAt = _scene.Now + 20;
            _copperBeforeSale = null;
            _capitalVendor = 0;
            return true;
        }
        if (_capitalSaleAttempted && bagsFull) return HoldForBags("bags still full after selling junk and inferior clothes");
        _capitalSaleAttempted = false;

        if (_bagVendor is { } destination)
        {
            var loadedVendor = ObjectManager.CachedUnits.FirstOrDefault(unit => unit.Entry == destination.Entry &&
                IsFriendlyVendor(unit) && unit.Distance <= 35);
            if (loadedVendor == null && (me.Location.Distance(destination.Location) <= 12 || priority == "scan_local_vendors"))
                loadedVendor = FindReachableVendor(65);
            if (loadedVendor != null)
            {
                _capitalVendor = loadedVendor.Guid;
                _vendorDeadline = _scene.Now + 20;
                _bagVendor = null;
                _lastMissingMerchant = 0;
                Status($"found live merchant NPC {loadedVendor.Entry} while checking the database destination");
            }
            else if (_scene.Now < _vendorDeadline && me.Location.Distance(destination.Location) > 4)
            {
                RequestMove(destination.Location, 3, merchantEntry: destination.Entry);
                return true;
            }
            else
            {
                _unavailableDatabaseMerchants.Add(destination.Entry);
                _lastMissingMerchant = destination.Entry;
                _bagVendor = null;
                _vendorCheckAt = _scene.Now + 1;
                _nextBagSnapshot = _inventoryReportAt = 0;
                ResetTravel();
                return HoldForBags($"bags full; merchant NPC {destination.Entry} unavailable, checking another route");
            }
        }

        if (_capitalVendor == 0)
        {
            if (merchant.IsVisible) return false;
            if (GossipFrame.Instance.IsVisible && !bagsFull) return false;
            bool recover = bagsFull && _lastMissingMerchant != 0 &&
                priority is "scan_local_vendors" or "check_vendor_database" && TryApplyDecisionsRecovery(priority);
            if (_scene.Now < _vendorCheckAt && !recover) return _bagBlockReason != null && HoldForBags(_bagBlockReason);
            _vendorCheckAt = _scene.Now + 8;
            if (!me.BagItems.Any(GreyVendorCandidate) && InferiorClothes().Count == 0)
                return HoldForBags("bags full; no junk or inferior clothes available to sell");
            bool widerScan = bagsFull && _lastMissingMerchant != 0 && !(recover && priority == "check_vendor_database");
            var nearby = FindReachableVendor(widerScan ? 65 : 35);
            if (nearby == null)
            {
                if (!bagsFull || me.FactionTemplate is not { } faction) return false;
                var exclusions = new HashSet<int>(_unavailableDatabaseMerchants);
                exclusions.UnionWith(_merchantRouteBackoff.Where(pair => pair.Value > _scene.Now).Select(pair => pair.Key));
                NpcResult? merchantLocation = null;
                for (int check = 0; check < 3; check++)
                {
                    var candidate = NpcQueries.GetNearestNpc(faction, me.MapId, me.Location, UnitNPCFlags.Vendor, exclusions);
                    if (candidate == null || candidate.Location.Distance(me.Location) > 250) break;
                    if (TryStep(candidate.Location, NoTarget, out _))
                    {
                        merchantLocation = candidate;
                        break;
                    }
                    exclusions.Add(candidate.Entry);
                }
                if (merchantLocation == null)
                    return HoldForBags("bags full; no nearby merchant with a verified approach");
                if (QuestFrame.Instance.IsVisible) QuestFrame.Instance.Close();
                if (GossipFrame.Instance.IsVisible) GossipFrame.Instance.Close();
                _bagVendor = merchantLocation;
                _bagBlockReason = null;
                _vendorDeadline = _scene.Now + 60;
                _openedVendor = false;
                Status($"bags full; diverting to vendor NPC {merchantLocation.Entry} before resuming the quest");
                RequestMove(merchantLocation.Location, 3, merchantEntry: merchantLocation.Entry);
                return true;
            }
            if (!bagsFull && me.FreeNormalBagSlots > 4 && nearby.Distance > 12 && priority != "visit_vendor_now") return false;
            if (bagsFull && QuestFrame.Instance.IsVisible) QuestFrame.Instance.Close();
            if (bagsFull && GossipFrame.Instance.IsVisible) GossipFrame.Instance.Close();
            _capitalVendor = nearby.Guid;
            _lastMissingMerchant = 0;
            _bagBlockReason = null;
            _vendorDeadline = _scene.Now + 20;
            _vendorCheckAt = 0;
            _openedVendor = false;
            Status($"routing to vendor NPC {nearby.Entry}{(priority == "visit_vendor_now" && !bagsFull ? " (Decisions priority)" : "")}");
        }

        var vendor = ObjectManager.GetObjectByGuid<WoWUnit>(_capitalVendor);
        if (vendor is not { IsValid: true, IsVendor: true, IsFriendly: true, Dead: false } || vendor.Distance > 65 || _scene.Now >= _vendorDeadline ||
            !Clear([new(here, 0), new(here, 1)], NoTarget))
        {
            if (vendor is { Entry: > 0 } && _scene.Now >= _vendorDeadline)
            {
                DeferMerchantApproach((int)vendor.Entry, "visit timed out");
                return true;
            }
            _capitalVendor = 0;
            _vendorCheckAt = _scene.Now + 20;
            ResetTravel();
            _blockedSince = 0;
            return false;
        }

        if (merchant.IsVisible)
        {
            if (!_openedVendor || merchant.Merchant?.Guid != vendor.Guid || !AllowInteract(vendor)) return false;
            _capitalSaleAttempted = true;
            _copperBeforeSale = me.Coinage;
            _saleVerifyAt = _scene.Now + 1.5;
            Vendors.SellGreyItems();
            SellInferiorClothes();
            return true;
        }
        if (GossipFrame.Instance.IsVisible)
        {
            if (!_openedVendor || me.CurrentTargetGuid != vendor.Guid) return false;
            if (_scene.Now < _vendorCheckAt) return true;
            var options = GossipFrame.Instance.GossipOptionEntries;
            int seller = options.FindIndex(option => option.Type == GossipEntry.GossipEntryType.Vendor);
            if (seller < 0)
            {
                _capitalVendor = 0;
                _vendorCheckAt = _scene.Now + 20;
                return false;
            }
            GossipFrame.Instance.SelectGossipOption(options[seller].Index);
            _vendorCheckAt = _scene.Now + 2;
            return true;
        }
        if (!vendor.WithinInteractRange)
        {
            RequestMove(vendor.Location, 3, merchantEntry: (int)vendor.Entry);
            return true;
        }

        WoWMovement.MoveStop();
        if (me.IsMoving || _scene.Now < _vendorCheckAt) return true;
        vendor.Target();
        vendor.Interact();
        _openedVendor = true;
        _vendorCheckAt = _scene.Now + 2;
        return true;
    }

    private WoWUnit? FindReachableVendor(int radius) => ObjectManager.CachedUnits
        .Where(unit => IsFriendlyVendor(unit) && unit.Distance <= radius &&
            _merchantRouteBackoff.GetValueOrDefault((int)unit.Entry) <= _scene.Now)
        .OrderBy(unit => unit.Distance).Take(8)
        .FirstOrDefault(unit => unit.WithinInteractRange || TryStep(unit.Location, NoTarget, out _));

    private static bool IsFriendlyVendor(WoWUnit unit) => unit.IsValid && unit.IsVendor && unit.IsFriendly && !unit.Dead;

    private void DeferMerchantApproach(int entry, string reason)
    {
        _merchantRouteBackoff[entry] = _scene.Now + 45;
        _lastMissingMerchant = entry;
        _capitalVendor = 0;
        _bagVendor = null;
        _vendorCheckAt = _scene.Now + 1;
        _nextBagSnapshot = _inventoryReportAt = 0;
        ResetTravel();
        _blockedSince = 0;
        WoWMovement.MoveStop();
        string prefix = _scene.Me.FreeNormalBagSlots < 2 ? "bags full; " : "";
        _bagBlockReason = $"{prefix}merchant NPC {entry} route blocked, checking another route: {reason}";
        Status(_bagBlockReason);
    }
}
