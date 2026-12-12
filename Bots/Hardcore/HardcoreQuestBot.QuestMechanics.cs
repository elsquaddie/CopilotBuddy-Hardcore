using Styx.Logic;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.Pathing;
using Styx.Logic.POI;
using Styx.Logic.Questing;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private CatalogQuestAttempt? _catalogMechanic;
    private double _catalogTeleportBy, _catalogTeleportArrivalBy;
    private double _druidFlightBy, _druidFlightRetryAt, _druidFlightBoardBy;
    private ulong _druidFlightGossip;
    private bool _druidFlightForSampler;

    private void ResetCatalogMechanics()
    {
        _catalogMechanic = null;
        _catalogTeleportBy = _catalogTeleportArrivalBy = 0;
        _druidFlightBy = _druidFlightRetryAt = _druidFlightBoardBy = 0;
        _druidFlightGossip = 0;
        _druidFlightForSampler = false;
    }

    private bool CatalogCanWork(uint id, bool canUseStandardObjectives) =>
        !CatalogNeedsUnsupportedMechanic(id) &&
        (canUseStandardObjectives || UsePlayerbotsQuestPlanner && CatalogQuestMechanics.Find(id) != null);

    private static bool CatalogNeedsUnsupportedMechanic(uint id) => CatalogQuestMechanics.IsUnsupported(id);

    private static bool CatalogMechanicWorksInZone(uint id, uint map, uint zone) => map == 1 &&
        (id == 6127 && zone is 17 or 215 or 1638 || id == 6002 && zone == 17);

    private bool TryStartCatalogMechanic(PlayerQuest quest)
    {
        if (!UsePlayerbotsQuestPlanner || CatalogQuestMechanics.Find(quest.Id) is not { } mission) return false;
        _catalogMechanic = new(mission, _scene.Now, travelSeconds: quest.Id == 6127 ? 600 : 180);
        Status($"catalog scripted objective: quest {quest.Id} {quest.Name}");
        return TickCatalogMechanic();
    }

    private bool TickCatalogMechanic()
    {
        if (TickCatalogDruidTravel()) return true;
        if (_catalogMechanic is not { } attempt) return false;
        if (!UsePlayerbotsQuestPlanner) return FinishCatalogMechanic(attempt, "mode changed");
        var mission = attempt.Mission;
        var me = _scene.Me;
        var quest = me.QuestLog.GetQuestById(mission.Id);
        if (me.MapId != mission.Map) return FinishCatalogMechanic(attempt, "left the objective map");
        int journalProgress = quest != null && mission is QuestUseNearby && quest.GetData(out var data) &&
            data.ObjectivesDone is { Length: > 0 } ? data.ObjectivesDone[0] : 0;
        var state = attempt.Observe(quest != null, quest?.IsCompleted == true, quest?.IsFailed == true, journalProgress, _scene.Now);
        if (state == QuestAttemptState.Complete) return FinishCatalogMechanic(attempt, null);
        if (state == QuestAttemptState.Deferred)
            return FinishCatalogMechanic(attempt, "journal progress was not confirmed before the deadline, or the quest is no longer active");
        if (_scene.Busy || me.IsCasting || me.IsFalling || QuestFrame.Instance.IsVisible) return true;
        if (GossipFrame.Instance.IsVisible && me.CurrentTargetGuid != attempt.GossipGuid) return true;
        return mission switch
        {
            QuestUseAt use => UseCatalogItemAt(attempt, use.Anchor, use.Item, use.Focus, use.RequireVisibleFocus),
            QuestUseNearby use => UseCatalogItemNearby(attempt, use),
            QuestDialogue talk => TalkToCatalogNpc(attempt, talk.Anchor, talk.Npc),
            QuestSummon summon => FightCatalogSummon(attempt, summon),
            QuestEscort escort => FollowCatalogUnit(attempt, escort.Anchor, escort.Npc, defend: true),
            QuestVision vision => FollowCatalogUnit(attempt, vision.Anchor, vision.Npc, defend: false) ||
                UseCatalogItemAt(attempt, vision.Anchor, vision.Item, vision.Focus),
            _ => throw new InvalidOperationException($"Unknown catalog mechanic for quest {mission.Id}")
        };
    }

    private bool FinishCatalogMechanic(CatalogQuestAttempt attempt, string? reason)
    {
        var id = attempt.Mission.Id;
        if (attempt.GossipGuid != 0 && _scene.Me.CurrentTargetGuid == attempt.GossipGuid && GossipFrame.Instance.IsVisible)
            GossipFrame.Instance.Close();
        _catalogMechanic = null;
        _nextCatalogScan = _nextReadyQuestScan = 0;
        WoWMovement.MoveStop();
        ResetTravel();
        if (reason == null)
            Status($"catalog scripted objective confirmed in journal: quest {id}");
        else
        {
            _deferredCatalogQuests[id] = _scene.Now + 120;
            Status($"catalog scripted objective deferred: quest {id}, {reason}");
        }
        return true;
    }

    private bool UseCatalogItemAt(CatalogQuestAttempt attempt, QuestMechanicPoint anchor, uint item, uint focus, bool requireVisibleFocus = false)
    {
        var point = CatalogPoint(anchor);
        var visible = CatalogGameObjects().FirstOrDefault(obj => obj.Entry == focus && obj.Location.Distance(point) < 35);
        if (visible != null) point = visible.Location;
        if (_scene.Me.Location.Distance(point) > 4)
        {
            if (!requireVisibleFocus || !TryQueueLevelingTaxi(point)) RequestMove(point, 3);
        }
        else if (visible != null || !requireVisibleFocus)
            UseCatalogItem(attempt, item, visible?.Guid ?? 0, targeted: false, retryAfter: 8);
        return true;
    }

    private bool UseCatalogItemNearby(CatalogQuestAttempt attempt, QuestUseNearby use)
    {
        IEnumerable<WoWObject> targets = use.GameObject ? CatalogGameObjects() : CatalogUnits().Where(unit => unit.IsFriendly);
        var target = targets.Where(obj => use.Targets.Contains(obj.Entry) && attempt.CanUseTarget(obj.Guid, _scene.Now) &&
                obj.Distance <= 85).OrderBy(obj => obj.Distance).Take(4)
            .FirstOrDefault(obj => obj.Distance <= 4 || TryStep(obj.Location, NoTarget, out _));
        if (target == null)
        {
            VisitCatalogSearchPoint(attempt, use);
            return true;
        }
        if (target.Distance > 4) RequestMove(target.Location, 3);
        else UseCatalogItem(attempt, use.Item, target.Guid, use.Targeted, retryAfter: 60);
        return true;
    }

    private void VisitCatalogSearchPoint(CatalogQuestAttempt attempt, QuestUseNearby use)
    {
        var point = CatalogPoint(attempt.SearchIndex == 0 ? use.Anchor : use.SearchPoints[attempt.SearchIndex - 1]);
        if (_scene.Me.Location.Distance(point) <= 4)
        {
            attempt.SearchIndex = (attempt.SearchIndex + 1) % (use.SearchPoints.Length + 1);
            return;
        }
        RequestMove(point, 3);
    }

    private void UseCatalogItem(CatalogQuestAttempt attempt, uint entry, ulong target, bool targeted, double retryAfter)
    {
        if (!attempt.CanAct(_scene.Now) || !attempt.CanUseTarget(target, _scene.Now) || !ReadyForCatalogAction()) return;
        var item = _scene.Me.BagItems.FirstOrDefault(candidate => candidate.IsValid && candidate.Entry == entry);
        if (item == null || item.CooldownTimeLeft > TimeSpan.Zero) return;
        attempt.RecordAction(target, _scene.Now, retryAfter);
        item.Use(targeted ? target : 0);
    }

    private bool TalkToCatalogNpc(CatalogQuestAttempt attempt, QuestMechanicPoint anchor, uint entry)
    {
        var npc = CatalogUnits().Where(unit => unit.Entry == entry && unit.IsFriendly).MinBy(unit => unit.Distance);
        if (npc is not { WithinInteractRange: true })
        {
            RequestMove(npc?.Location ?? CatalogPoint(anchor), 3);
            return true;
        }
        if (!attempt.CanAct(_scene.Now) || !ReadyForCatalogAction() || !AllowInteract(npc)) return true;
        if (GossipFrame.Instance.IsVisible)
        {
            var options = GossipFrame.Instance.GossipOptionEntries;
            if (attempt.GossipGuid == npc.Guid && options is { Count: 1 } && options[0].Type == GossipEntry.GossipEntryType.Gossip)
            {
                attempt.RecordAction(0, _scene.Now);
                GossipFrame.Instance.SelectGossipOption(options[0].Index);
            }
            return true;
        }
        npc.Target();
        npc.Interact();
        attempt.GossipGuid = npc.Guid;
        attempt.RecordAction(0, _scene.Now);
        return true;
    }

    private bool FightCatalogSummon(CatalogQuestAttempt attempt, QuestSummon summon)
    {
        var point = CatalogPoint(summon.Anchor);
        var units = CatalogUnits().Where(unit => unit.Location.Distance(point) <= 50).ToArray();
        if (units.Any(unit => unit.Entry == summon.Spirit && unit.IsFriendly))
            return TalkToCatalogNpc(attempt, summon.Anchor, summon.Spirit);
        if (units.Where(unit => unit.Entry == summon.Enemy && !unit.IsFriendly && unit.Attackable)
                .MinBy(unit => unit.Distance) is not { } enemy)
            return UseCatalogItemAt(attempt, summon.Anchor, summon.Item, summon.Focus);
        if (AssessPull(enemy) == null) BotPoi.Current = new BotPoi(enemy, PoiType.Kill);
        return true;
    }

    private bool FollowCatalogUnit(CatalogQuestAttempt attempt, QuestMechanicPoint anchor, uint entry, bool defend)
    {
        var npc = CatalogUnits().Where(unit => unit.Entry == entry && unit.IsFriendly &&
            (attempt.EscortGuid == 0 || attempt.EscortGuid == unit.Guid)).MinBy(unit => unit.Distance);
        if (npc == null)
        {
            if (!defend && attempt.EscortGuid == 0) return false;
            var start = CatalogPoint(anchor);
            if (attempt.EscortGuid == 0 && _scene.Me.Location.Distance(start) > 4) RequestMove(start, 3);
            return true;
        }
        attempt.EscortGuid = npc.Guid;
        if (npc.IsMoving) attempt.ObserveEscortMovement(_scene.Now);
        if (defend && TryDefendCatalogEscort(npc)) return true;
        if (npc.Distance > 7) RequestMove(npc.Location, 4);
        else if (_scene.Me.IsMoving) WoWMovement.MoveStop();
        return true;
    }

    private bool TryDefendCatalogEscort(WoWUnit escort)
    {
        var attacker = CatalogUnits().Where(unit => unit.CurrentTargetGuid == escort.Guid && !unit.IsFriendly &&
                unit.Attackable && unit.Distance <= 35)
            .OrderBy(unit => unit.Distance).Take(3).FirstOrDefault(unit => AssessPull(unit) == null);
        if (attacker == null) return false;
        BotPoi.Current = new BotPoi(attacker, PoiType.Kill);
        return true;
    }

    private bool TryTeleportForCatalogTurnIn(IReadOnlyDictionary<uint, PlayerQuest> inLog)
    {
        const int teleportMoonglade = 18960;
        var me = _scene.Me;
        if (!UsePlayerbotsQuestPlanner || me.MapId != 1) return false;
        if (me.ZoneId == 493) return TryStartCatalogDruidFlight(inLog);
        if (_scene.Now < _catalogTeleportBy ||
            !(inLog.GetValueOrDefault(5922u)?.IsCompleted == true || inLog.GetValueOrDefault(6126u)?.IsCompleted == true ||
              inLog.GetValueOrDefault(6129u)?.IsCompleted == true)) return false;
        if (Known(teleportMoonglade) == null) return false;
        if (!ReadyForCatalogAction()) return false;
        _catalogTeleportBy = _scene.Now + 120;
        if (!Cast(teleportMoonglade, me)) return false;
        _catalogTeleportArrivalBy = _scene.Now + 30;
        Status("catalog travel: casting Teleport: Moonglade for the druid quest turn-in");
        return true;
    }

    private bool TickCatalogDruidTravel()
    {
        if (_catalogTeleportArrivalBy > 0)
        {
            bool arrived = _scene.Me.MapId == 1 && _scene.Me.ZoneId == 493;
            if (!arrived && _scene.Now < _catalogTeleportArrivalBy) return true;
            _catalogTeleportArrivalBy = 0;
            Status(arrived ? "catalog travel: arrived in Moonglade" : "catalog travel: Moonglade teleport was not confirmed");
        }
        if (_druidFlightBy == 0) return false;
        if (_scene.Me.ZoneId == 493 && UsePlayerbotsQuestPlanner && _scene.Now < _druidFlightBy &&
            (_druidFlightBoardBy == 0 || _scene.Now < _druidFlightBoardBy)) return TickCatalogDruidFlight();
        FinishCatalogDruidFlight();
        return false;
    }

    private bool TryStartCatalogDruidFlight(IReadOnlyDictionary<uint, PlayerQuest> inLog)
    {
        if (_scene.Now < _druidFlightRetryAt) return false;
        if (inLog.GetValueOrDefault(5932u)?.IsCompleted != true && inLog.GetValueOrDefault(6130u)?.IsCompleted != true &&
            inLog.GetValueOrDefault(6127u) is not { IsFailed: false }) return false;
        _druidFlightForSampler = inLog.GetValueOrDefault(6127u) is { IsFailed: false, IsCompleted: false };
        _druidFlightBy = _scene.Now + 180;
        Status("catalog travel: seeking Bunthen Plainswind's flight to Thunder Bluff");
        return TickCatalogDruidFlight();
    }

    private bool TickCatalogDruidFlight()
    {
        if (_druidFlightBoardBy != 0 || QuestFrame.Instance.IsVisible) return true;
        var npc = CatalogUnits().Where(unit => unit.Entry == 11798 && unit.IsFriendly).MinBy(unit => unit.Distance);
        if (npc is not { WithinInteractRange: true })
        {
            RequestMove(npc?.Location ?? new WoWPoint(7785.46f, -2403.46f, 489.626f), 3);
            return true;
        }
        if (!ReadyForCatalogAction() || !AllowInteract(npc)) return true;
        var gossip = GossipFrame.Instance;
        if (!gossip.IsVisible)
        {
            npc.Target();
            npc.Interact();
            _druidFlightGossip = npc.Guid;
            return true;
        }
        if (_druidFlightGossip != npc.Guid || _scene.Me.CurrentTargetGuid != npc.Guid) return true;
        var options = gossip.GossipOptionEntries;
        if (options is { Count: 1 } && options[0].Type == GossipEntry.GossipEntryType.Gossip)
        {
            _druidFlightBoardBy = _scene.Now + 15;
            gossip.SelectGossipOption(options[0].Index);
        }
        return true;
    }

    private void FinishCatalogDruidFlight()
    {
        if (_druidFlightGossip != 0 && _scene.Me.CurrentTargetGuid == _druidFlightGossip && GossipFrame.Instance.IsVisible)
            GossipFrame.Instance.Close();
        bool returnObserved = _druidFlightBoardBy != 0 && _scene.Me.ZoneId is 1638 or 215;
        _druidFlightGossip = 0;
        _druidFlightBy = _druidFlightBoardBy = 0;
        _druidFlightRetryAt = _scene.Now + 120;
        ResetTravel();
        Status(returnObserved ? "catalog travel: returned to the Thunder Bluff area" : "catalog travel: Thunder Bluff arrival was not confirmed");
        if (returnObserved && _druidFlightForSampler && CatalogQuestMechanics.Find(6127) is { } sampler)
            _catalogMechanic = new(sampler, _scene.Now, travelSeconds: 600);
        _druidFlightForSampler = false;
    }

    private bool ReadyForCatalogAction()
    {
        var me = _scene.Me;
        if (me.IsMounted)
        {
            Mount.Dismount("catalog scripted objective");
            return false;
        }
        if (me.IsMoving)
        {
            WoWMovement.MoveStop();
            return false;
        }
        var here = HardcoreTelemetry.XY(me.Location);
        return Clear([new(here, 0), new(here, 1)], NoTarget);
    }

    private static WoWPoint CatalogPoint(QuestMechanicPoint point) => new(point.X, point.Y, point.Z);

    private IEnumerable<WoWUnit> CatalogUnits() => _scene.ScannedUnits.Where(unit => unit.IsValid && !unit.Dead);

    private static IEnumerable<WoWGameObject> CatalogGameObjects() =>
        ObjectManager.ObjectList.OfType<WoWGameObject>().Where(obj => obj.IsValid);
}
