using Styx;
using Styx.Logic.Pathing;
using Styx.WoWInternals;
using TreeSharp;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private const uint MammothQuest = 12607, MammothEntry = 28379, Harness = 38627, HandlerEntry = 28374;
    private static readonly WoWPoint HandlerCamp = new(6448.37f, 5094.66f, -63.98f);
    private static readonly WoWPoint[] MammothSearch =
        [new(6384.50f, 5171.40f, -71.61f), new(6492.41f, 5208.01f, -56.49f), new(6326.25f, 5050.08f, -85.55f)];
    private MammothDelivery? _mammothDelivery;
    private int _mammothSearchIndex;
    private double _nextMammothCommand;

    private bool TryStartMammothDelivery(uint id)
    {
        if (!UsePlayerbotsQuestPlanner || id != MammothQuest) return false;
        _mammothDelivery = new(_scene.Now);
        _mammothSearchIndex = 0;
        _nextMammothCommand = 0;
        Status("starting quest 12607 mammoth delivery");
        return true;
    }

    private RunStatus? TickMammothDelivery()
    {
        if (_mammothDelivery is not { } attempt) return null;
        var me = _scene.Me;
        var quest = me.QuestLog.GetQuestById(MammothQuest);
        bool inVehicle = me.InVehicle;
        if (!inVehicle && (me.MapId != 571 || quest is not { IsFailed: false }))
        {
            FinishMammothDelivery(false, "quest or objective map unavailable");
            return RunStatus.Success;
        }
        if (!inVehicle && _scene.Busy && (_scene.Engaged.Length != 1 || _scene.Engaged[0].Entry != MammothEntry)) return null;

        ulong mover = inVehicle && WoWMovement.ActiveMover is { IsValid: true, Entry: MammothEntry } controlled &&
            Lua.GetReturnVal<bool>("return UnitControllingVehicle('player')", 0) ? controlled.Guid : 0;
        bool confirmed = quest != null && (quest.IsCompleted || quest.GetData(out var data) &&
            data.ObjectivesDone is { Length: > 0 } && data.ObjectivesDone[0] > 0);
        var handler = mover == 0 ? null : _scene.ScannedUnits.FirstOrDefault(unit => unit.Entry == HandlerEntry && unit.IsFriendly);
        bool nearHandler = handler != null && handler.Distance <= 8 && handler.InLineOfSight;

        switch (attempt.Choose(_scene.Now, confirmed, inVehicle, mover, nearHandler))
        {
            case MammothDeliveryAction.Capture:
                CaptureMammoth(attempt);
                break;
            case MammothDeliveryAction.Travel:
                if (!_scene.Busy) RequestMove(handler?.Location ?? HandlerCamp, 5);
                break;
            case MammothDeliveryAction.HandOver:
                if (!_scene.Busy) TryHandOverMammoth();
                break;
            case MammothDeliveryAction.Exit:
                if (!_scene.Busy && _scene.Now >= _nextMammothCommand)
                {
                    _nextMammothCommand = _scene.Now + 5;
                    Lua.DoString("if UnitControllingVehicle('player') and CanExitVehicle() then VehicleExit() end");
                }
                break;
            case MammothDeliveryAction.Complete:
                FinishMammothDelivery(true, "journal credit observed after delivery");
                break;
            case MammothDeliveryAction.Defer:
                FinishMammothDelivery(false, "capture, ownership or delivery was not confirmed");
                if (inVehicle) return Halt("mammoth delivery could not verify or leave the vehicle");
                break;
        }
        return RunStatus.Success;
    }

    private void CaptureMammoth(MammothDelivery attempt)
    {
        var me = _scene.Me;
        var mammoth = _scene.ScannedUnits.Where(unit => unit.Entry == MammothEntry && !unit.IsPet && !unit.TaggedByOther)
            .MinBy(unit => unit.Distance);
        if (mammoth != null)
        {
            bool canMountByClick = (mammoth.NpcFlags & (uint)UnitNPCFlags.SpellClick) != 0;
            if (!(canMountByClick ? mammoth.WithinInteractRange : mammoth.Distance <= 5) || !mammoth.InLineOfSpellSight)
                RequestMove(mammoth.Location, 4);
            else if (!me.IsCasting && !me.IsFalling && me.HealthPercent >= 65)
            {
                var location = HardcoreTelemetry.XY(me.Location);
                if (!Clear([new(location, 0), new(location, 1)], new HashSet<ulong> { mammoth.Guid })) return;
                if (me.IsMoving) { WoWMovement.MoveStop(); return; }
                var harness = canMountByClick ? null : me.BagItems.FirstOrDefault(item => item.Entry == Harness && item.IsValid && item.Usable);
                if (!canMountByClick && (harness == null || harness.CooldownTimeLeft > TimeSpan.Zero)) return;
                attempt.CaptureRequested(mammoth.Guid, _scene.Now);
                if (canMountByClick) mammoth.Interact();
                else harness!.Use(mammoth.Guid, false);
                Status("requesting capture of a live Shattertusk Mammoth");
            }
            return;
        }
        if (me.Location.Distance(MammothSearch[_mammothSearchIndex]) <= 6)
            _mammothSearchIndex = (_mammothSearchIndex + 1) % MammothSearch.Length;
        RequestMove(MammothSearch[_mammothSearchIndex], 5);
    }

    private void TryHandOverMammoth()
    {
        if (_scene.Now < _nextMammothCommand || _scene.Me.IsCasting || _scene.Me.IsFalling) return;
        if (_scene.Me.IsMoving) { WoWMovement.MoveStop(); return; }
        _nextMammothCommand = _scene.Now + 3;
        var issued = Lua.GetReturnVal<bool>("""
            if not UnitControllingVehicle('player') then return false end
            for index = 1, 6 do
                local button = _G['VehicleMenuBarActionButton' .. index]
                local slot = button and ActionButton_CalculateAction(button)
                if slot then
                    local kind, id, subtype, spell = GetActionInfo(slot)
                    if kind == 'spell' and spell == 51660 then
                        local start, duration = GetActionCooldown(slot)
                        if duration == 0 or start + duration <= GetTime() then
                            UseAction(slot)
                            return true
                        end
                    end
                end
            end
            return false
            """, 0);
        if (issued) Status("requested Hand Over Mammoth from the controlled vehicle bar");
    }

    private void FinishMammothDelivery(bool complete, string reason)
    {
        _mammothDelivery = null;
        _nextCatalogScan = _nextReadyQuestScan = 0;
        if (!complete) _deferredCatalogQuests[MammothQuest] = _scene.Now + 120;
        WoWMovement.MoveStop();
        ResetTravel();
        Status($"mammoth delivery {(complete ? "confirmed" : "deferred")}: {reason}");
    }
}
