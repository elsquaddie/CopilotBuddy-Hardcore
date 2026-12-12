using System.Text.Json;
using Styx;
using Styx.Database;
using Styx.Helpers;
using Styx.Logic;
using Styx.Logic.Inventory;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.Merchant;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.Pathing;
using Styx.Logic.POI;
using Styx.Logic.Profiles;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private uint _visitedCapital;
    private ulong _capitalVendor;
    private (ulong Copper, uint FreeSlots)? _beforeSale;
    private double _vendorCheckAt, _vendorDeadline, _saleVerifyAt;
    private bool _openedVendor;
    private NpcResult? _bagVendor;
    private readonly BagSaleBudget _bagSaleBudget = new();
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
        _beforeSale = null;
        _vendorCheckAt = _vendorDeadline = _saleVerifyAt = 0;
        _openedVendor = false;
        _bagSaleBudget.Reset();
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
        bool servicingVendor = _capitalVendor != 0 || _bagVendor != null || _beforeSale.HasValue;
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
        bool wasDeferred = _bagSaleBudget.Deferred;
        _bagSaleBudget.Observe(me.FreeNormalBagSlots, city);
        if (wasDeferred && !_bagSaleBudget.Deferred) _vendorCheckAt = 0;
        if (_scene.Busy || me.IsCasting || me.IsFalling || me.HealthPercent < 65 || me.Level >= LevelLimit ||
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
        if (_beforeSale is { } before)
        {
            if (_scene.Now < _saleVerifyAt) return true;
            Status(me.Coinage > before.Copper ? $"vendor sold items (+{me.Coinage - before.Copper} copper, {me.FreeNormalBagSlots} free slots)" :
                "town vendor sale produced no confirmed proceeds");
            _beforeSale = null;
            if (merchant.IsVisible && merchant.Merchant is { } currentVendor && currentVendor.Guid == _capitalVendor)
            {
                int repairCost = TryRepairAtOpenMerchant(currentVendor);
                RestockAtOpenMerchant(merchant, repairCost);
                merchant.Close();
            }
            if (bagsFull && me.FreeNormalBagSlots <= before.FreeSlots && GetUnit(_capitalVendor) is { Entry: > 0 } seller)
            {
                DeferMerchantApproach((int)seller.Entry, "sale freed no normal bag slots");
                return true;
            }
            _vendorCheckAt = _scene.Now + 20;
            _capitalVendor = 0;
            return true;
        }

        WoWUnit? newVendor = null;
        if (_bagSaleBudget.Deferred)
        {
            if (_scene.Now >= _vendorCheckAt)
            {
                _vendorCheckAt = _scene.Now + 8;
                newVendor = FindReachableVendor(65);
            }
            if (!_bagSaleBudget.TryResume(_scene.Now, newVendor != null))
                return _bagSaleBudget.WaitForSpace && HoldForBags("waiting for bag space; scheduled another merchant route check");
            if (newVendor == null) Status("bags full; retrying merchant routes from the current position");
            _vendorCheckAt = 0;
        }
        if (bagsFull && !servicingVendor && !_bagSaleBudget.CanContinue(_scene.Now))
            return DeferBagSale("vendor service timed out without freeing bag space");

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
            if (bagsFull && !_bagSaleBudget.TryBeginSearch(_scene.Now))
                return DeferBagSale(_bagBlockReason ?? "merchant search budget exhausted");
            if (!me.BagItems.Any(GreyVendorCandidate) && InferiorClothes().Count == 0)
                return bagsFull && DeferBagSale("no junk or inferior clothes available to sell");
            bool widerScan = me.FreeNormalBagSlots == 0 ||
                bagsFull && _lastMissingMerchant != 0 && !(recover && priority == "check_vendor_database");
            var nearby = newVendor ?? FindReachableVendor(widerScan ? 65 : 35);
            if (nearby == null)
            {
                if (!bagsFull) return false;
                var merchantLocation = FindBagServiceDestination();
                if (merchantLocation == null) return HoldForBags("bags full; no verified merchant route");
                double distance = me.Location.Distance(merchantLocation.Location);
                if (QuestFrame.Instance.IsVisible) QuestFrame.Instance.Close();
                if (GossipFrame.Instance.IsVisible) GossipFrame.Instance.Close();
                _bagVendor = merchantLocation;
                _bagBlockReason = null;
                _vendorDeadline = _scene.Now + BagSaleBudget.VisitTimeout(distance);
                _openedVendor = false;
                Status($"bags full; diverting to vendor NPC {merchantLocation.Entry} at {distance:0} yd before resuming work");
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
            _beforeSale = (me.Coinage, me.FreeNormalBagSlots);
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

    private NpcResult? FindBagServiceDestination()
    {
        var me = _scene.Me;
        if (me.FactionTemplate is not { } faction) return null;
        var origin = me.Location;
        int radius = BagSaleBudget.SearchRadius(me.FreeNormalBagSlots);
        int checks = me.FreeNormalBagSlots == 0 ? 8 : 3;
        var exclusions = new HashSet<int>(_unavailableDatabaseMerchants);
        exclusions.UnionWith(_merchantRouteBackoff.Where(pair => pair.Value > _scene.Now).Select(pair => pair.Key));
        for (int check = 0; check < checks; check++)
        {
            // Verify from the current position instead of reusing the NPC navigation cache.
            var candidate = NpcQueries.GetNearestNpc(faction, me.MapId, origin, UnitNPCFlags.Vendor, exclusions, requireNavigable: false);
            if (candidate == null || candidate.Location.Distance(origin) > radius) break;
            if (TryStep(candidate.Location, NoTarget, out _)) return candidate;
            exclusions.Add(candidate.Entry);
        }
        return null;
    }

    private bool DeferBagSale(string reason)
    {
        if (_capitalVendor != 0 || _bagVendor != null)
        {
            if (_openedVendor && MerchantFrame.Instance is { IsVisible: true } merchant && merchant.Merchant?.Guid == _capitalVendor)
                merchant.Close();
            WoWMovement.MoveStop();
            ResetTravel();
        }
        _capitalVendor = 0;
        _bagVendor = null;
        _openedVendor = false;
        _bagBlockReason = null;
        _bagSaleBudget.Defer(_scene.Now);
        _vendorCheckAt = _scene.Now + 8;
        if (BotPoi.Current.Type == PoiType.Sell)
            BotPoi.Clear("Hardcore: bag service deferred");
        if (BotPoi.Current.Type == PoiType.Loot && !Grind.LevelBot.CanLoot())
            BotPoi.Clear("Hardcore: loot requires more bag space");
        if (_bagSaleBudget.WaitForSpace && _scene.Me.IsMoving) WoWMovement.MoveStop();
        Status($"bag service deferred: {reason}; {(_bagSaleBudget.WaitForSpace ? "waiting for bag space" : "resuming quest work")}");
        return _bagSaleBudget.WaitForSpace;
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
