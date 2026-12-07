using Styx;
using Styx.Logic;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.Merchant;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.Profiles;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace Bots.Hardcore;

public sealed partial class HardcoreQuestBot
{
    private uint _visitedCapital;
    private ulong _capitalVendor;
    private ulong? _copperBeforeSale;
    private double _vendorCheckAt, _vendorDeadline, _saleVerifyAt;
    private bool _capitalSaleAttempted, _openedVendor;

    private void ResetCapitalSale()
    {
        _visitedCapital = 0;
        _capitalVendor = 0;
        _copperBeforeSale = null;
        _vendorCheckAt = _vendorDeadline = _saleVerifyAt = 0;
        _capitalSaleAttempted = _openedVendor = false;
    }

    private bool TryCapitalSale()
    {
        if (!_options.SellGreyOnCapitalVisit) return false;
        var me = _scene.Me;
        uint city = me.ZoneId;
        if (!TravelStep.IsCapital(city) && !me.IsResting)
        {
            if (_visitedCapital != 0) ResetCapitalSale();
            return false;
        }
        if (_visitedCapital != city)
        {
            ResetCapitalSale();
            _visitedCapital = city;
        }
        if (_scene.Busy || me.IsCasting || me.IsFalling ||
            ProfileManager.CurrentProfile?.SellGrey != true || QuestFrame.Instance.IsVisible) return false;

        var merchant = MerchantFrame.Instance;
        if (_copperBeforeSale is { } before)
        {
            if (_scene.Now < _saleVerifyAt) return true;
            Status(me.Coinage > before ? $"town vendor sold grey junk (+{me.Coinage - before} copper)" :
                "town vendor sale produced no confirmed proceeds");
            if (merchant.IsVisible && merchant.Merchant?.Guid == _capitalVendor) merchant.Close();
            _copperBeforeSale = null;
            _capitalVendor = 0;
            return true;
        }
        if (_capitalSaleAttempted) return false;

        if (_capitalVendor == 0)
        {
            if (_scene.Now < _vendorCheckAt || merchant.IsVisible || GossipFrame.Instance.IsVisible) return false;
            _vendorCheckAt = _scene.Now + 8;
            if (!me.BagItems.Any(item => item.Quality == WoWItemQuality.Poor)) return false;
            var nearby = ObjectManager.GetObjectsOfType<WoWUnit>().Where(IsLocalVendor)
                .OrderBy(unit => unit.Distance).FirstOrDefault();
            if (nearby == null) return false;
            _capitalVendor = nearby.Guid;
            _vendorDeadline = _scene.Now + 20;
            _vendorCheckAt = 0;
            _openedVendor = false;
        }

        var vendor = ObjectManager.GetObjectByGuid<WoWUnit>(_capitalVendor);
        var here = HardcoreTelemetry.XY(me.Location);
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
