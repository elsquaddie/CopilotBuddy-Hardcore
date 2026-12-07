using System.Text.Json;
using Styx;
using Styx.Database;
using Styx.Helpers;
using Styx.Logic;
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
        var vendor = grey > 0 ? ObjectManager.CachedUnits.Where(IsLocalVendor).MinBy(unit => unit.Distance) : null;
        var bagState = (Free: me.FreeBagSlots, Normal: me.FreeNormalBagSlots, Grey: grey, Level: me.Level,
            Training: me.Level / 2 > _trainerBracket, VendorYards: vendor == null ? (int?)null : (int)Math.Round(vendor.Distance));
        if (_lastBags == bagState && _scene.Now < _inventoryReportAt) return;
        _lastBags = bagState;
        _inventoryReportAt = _scene.Now + 8;
        Logging.WriteDebug("[HardcoreInventory] " + JsonSerializer.Serialize(new
        {
            free = bagState.Free, freeNormal = bagState.Normal, grey = bagState.Grey, level = bagState.Level,
            trainingDue = bagState.Training, vendorYards = bagState.VendorYards, map = me.MapId, zone = me.ZoneId,
            inTown = TravelStep.IsCapital(me.ZoneId) || me.IsResting
        }));
    }

    private void ResetCapitalSale()
    {
        _visitedCapital = 0;
        _capitalVendor = 0;
        _bagVendor = null;
        _bagBlockReason = null;
        _copperBeforeSale = null;
        _vendorCheckAt = _vendorDeadline = _saleVerifyAt = 0;
        _capitalSaleAttempted = _openedVendor = false;
    }

    private bool TryCapitalSale()
    {
        if (!_options.SellGreyOnCapitalVisit) return false;
        var me = _scene.Me;
        uint city = me.ZoneId;
        bool bagsFull = me.FreeNormalBagSlots < 2;
        bool inTown = TravelStep.IsCapital(city) || me.IsResting;
        bool nearVendor = _lastBags?.VendorYards is <= 14 || _capitalVendor != 0;
        if (!inTown && !nearVendor && !bagsFull && _copperBeforeSale == null)
        {
            if (_visitedCapital != 0) ResetCapitalSale();
            return false;
        }
        if (_visitedCapital != city)
        {
            ResetCapitalSale();
            _visitedCapital = city;
        }
        if (_scene.Busy || me.IsCasting || me.IsFalling || me.HealthPercent < 65 || me.Level >= _options.StopLevel ||
            ProfileManager.CurrentProfile?.SellGrey != true || (!bagsFull && QuestFrame.Instance.IsVisible)) return false;
        if (!bagsFull && _capitalVendor == 0 && BotPoi.Current.Type == PoiType.QuestTurnIn) return false;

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
            if (merchant.IsVisible && merchant.Merchant?.Guid == _capitalVendor) merchant.Close();
            _copperBeforeSale = null;
            _capitalVendor = 0;
            return true;
        }
        if (_capitalSaleAttempted) return HoldForBags("bags still full after selling junk and inferior clothes");

        if (_bagVendor is { } destination)
        {
            var loadedVendor = ObjectManager.CachedUnits.FirstOrDefault(unit => unit.Entry == destination.Entry && IsLocalVendor(unit));
            if (loadedVendor != null)
            {
                _capitalVendor = loadedVendor.Guid;
                _vendorDeadline = _scene.Now + 20;
                _bagVendor = null;
            }
            else if (_scene.Now < _vendorDeadline && me.Location.Distance(destination.Location) > 4)
            {
                RequestMove(destination.Location, 3);
                return true;
            }
            else
            {
                _bagVendor = null;
                _vendorCheckAt = _scene.Now + 20;
                return HoldForBags("bags full; the database merchant is unavailable");
            }
        }

        if (_capitalVendor == 0)
        {
            if (merchant.IsVisible) return false;
            if (_scene.Now < _vendorCheckAt) return _bagBlockReason != null && HoldForBags(_bagBlockReason);
            if (GossipFrame.Instance.IsVisible && !bagsFull) return false;
            _vendorCheckAt = _scene.Now + 8;
            if (!me.BagItems.Any(GreyVendorCandidate) && InferiorClothes().Count == 0)
                return HoldForBags("bags full; no junk or inferior clothes available to sell");
            var nearby = ObjectManager.GetObjectsOfType<WoWUnit>().Where(IsLocalVendor)
                .OrderBy(unit => unit.Distance).FirstOrDefault();
            if (nearby == null)
            {
                if (!bagsFull || me.FactionTemplate is not { } faction) return false;
                var merchantLocation = NpcQueries.GetNearestNpc(faction, me.MapId, me.Location, UnitNPCFlags.Vendor);
                if (merchantLocation == null || merchantLocation.Location.Distance(me.Location) > 250 ||
                    !TryStep(merchantLocation.Location, NoTarget, out _))
                    return HoldForBags("bags full; no nearby merchant with a verified approach");
                if (QuestFrame.Instance.IsVisible) QuestFrame.Instance.Close();
                if (GossipFrame.Instance.IsVisible) GossipFrame.Instance.Close();
                _bagVendor = merchantLocation;
                _bagBlockReason = null;
                _vendorDeadline = _scene.Now + 60;
                _openedVendor = false;
                Status($"bags full; diverting to vendor NPC {merchantLocation.Entry} before resuming the quest");
                RequestMove(merchantLocation.Location, 3);
                return true;
            }
            if (!bagsFull && me.FreeNormalBagSlots > 4 && nearby.Distance > 12) return false;
            if (bagsFull && QuestFrame.Instance.IsVisible) QuestFrame.Instance.Close();
            if (bagsFull && GossipFrame.Instance.IsVisible) GossipFrame.Instance.Close();
            _capitalVendor = nearby.Guid;
            _bagBlockReason = null;
            _vendorDeadline = _scene.Now + 20;
            _vendorCheckAt = 0;
            _openedVendor = false;
        }

        var vendor = ObjectManager.GetObjectByGuid<WoWUnit>(_capitalVendor);
        if (vendor == null || !IsLocalVendor(vendor) || _scene.Now >= _vendorDeadline ||
            !Clear([new(here, 0), new(here, 1)], NoTarget))
        {
            _capitalVendor = 0;
            _vendorCheckAt = _scene.Now + 20;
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
            RequestMove(vendor.Location, 3);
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

    private static bool IsLocalVendor(WoWUnit unit) =>
        unit.IsValid && unit.IsVendor && unit.IsFriendly && !unit.Dead && unit.Distance <= 35;
}
