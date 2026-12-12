using System.IO;
using Styx;
using Styx.Helpers;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.POI;
using Styx.Logic.Profiles;
using Styx.Logic.Profiles.Quest;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;
using JournalQuest = Styx.Logic.Questing.Quest;
using PlayerQuest = Styx.Logic.Questing.PlayerQuest;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private sealed record CatalogPlan(PickUpNode Pickup, ObjectiveNode[] Objectives, TurnInNode TurnIn, CatalogRule Rule)
    {
        public CatalogGiver Giver => new(Pickup.GiverId, Pickup.GiverType == QuestObjectType.GameObject, Rule.Zone);
    }
    private CatalogSweep _sweep = new();
    private CatalogPlan? _visit;
    private bool _zoneRoute;
    private CatalogPlan[] _catalog = [];
    private CatalogPlan[] _catalogOffers = [];
    private readonly Dictionary<uint, double> _deferredCatalogQuests = new();
    private ulong _catalogNpc;
    private uint _catalogGoal;
    private double _nextCatalogScan, _catalogDeadline, _catalogInteractAt;
    private double _catalogPickupDeadline, _catalogTurnInDeadline, _unownedQuestFrameSince;
    private string? _catalogStall;
    private uint _objectiveBatch;
    private readonly HashSet<uint> _checkedUnmarkedGivers = [];
    private (int Level, int Completed) _unmarkedEpoch;

    private void LoadQuestCatalog(Dictionary<uint, CatalogRule>? levels)
    {
        ResetCatalogInspection();
        _nextCatalogScan = 0;
        _unownedQuestFrameSince = 0;
        _catalogGoal = 0;
        _catalogTurnInDeadline = 0;
        ResetCatalogMechanics();
        _mammothDelivery = null;
        _objectiveBatch = 0;
        _catalogStall = null;
        _deferredCatalogQuests.Clear();
        _checkedUnmarkedGivers.Clear();
        _unmarkedEpoch = default;
        _catalog = [];
        _sweep = new();
        _visit = null;
        _zoneRoute = levels?.Values.Any(rule => rule.Zone != 0) == true;
        if (levels == null) return;
        var order = ProfileManager.CurrentProfile.QuestOrder;
        var pickups = order.OfType<PickUpNode>().ToDictionary(node => node.QuestId);
        var turnIns = order.OfType<TurnInNode>().ToDictionary(node => node.QuestId);
        var objectives = order.OfType<ObjectiveNode>().ToLookup(node => node.QuestId);
        var plans = new List<CatalogPlan>(levels.Count);
        foreach (var (id, minimumLevel) in levels)
        {
            if (!pickups.TryGetValue(id, out var pickup) || !turnIns.TryGetValue(id, out var turnIn))
                throw new InvalidDataException($"Catalog quest {id} needs a pickup and turn-in.");
            plans.Add(new(pickup, objectives[id].ToArray(), turnIn, minimumLevel));
        }
        if (plans.Count == 0) throw new InvalidDataException("The Hardcore quest catalog is empty.");
        var active = Quest.QuestState.Instance.Order;
        active.Nodes.Clear();
        active.CurrentBehavior = null;
        _catalog = plans.ToArray();
        ResetLevelingGoal(ProfileManager.CurrentOuterProfile?.FilePath);
        Logging.Write("[Hardcore] Loaded {0} quests from the local catalog", _catalog.Length);
    }

    private void ResetCatalogInspection()
    {
        _catalogNpc = 0;
        _catalogOffers = [];
        _catalogDeadline = _catalogInteractAt = 0;
    }

    private bool TryPrepareCatalogQuest()
    {
        var me = _scene.Me;
        if (_catalog.Length == 0 || (_outerProfile?.ContinentId != -1 && _outerProfile?.ContinentId != me.MapId) || me.IsCasting || me.IsFalling)
            return false;
        if (TickCatalogMechanic()) return true;
        if (_catalogNpc != 0) return TryInspectCatalogPickup();
        if (_readyQuestNpc != 0 && TryPrepareReadyTurnIn()) return true;
        if (GossipFrame.Instance.IsVisible || QuestFrame.Instance.IsVisible)
        {
            if (!UsePlayerbotsQuestPlanner || _readyQuestNpc != 0) return false;
            if (_unownedQuestFrameSince == 0) _unownedQuestFrameSince = _scene.Now;
            if (_scene.Now - _unownedQuestFrameSince < 3) return true;
            CloseCatalogFrames();
            _unownedQuestFrameSince = 0;
            Status("closed an unowned quest dialog and resumed catalog work");
            return true;
        }
        _unownedQuestFrameSince = 0;
        bool rescan = TryApplyDecisionsRecovery("scan_catalog_quests");
        if (!rescan && _scene.Now < _nextCatalogScan) return _zoneRoute;
        _nextCatalogScan = _scene.Now + 1;
        if (_zoneRoute && TryPrepareReadyTurnIn())
        {
            _visit = null;
            return true;
        }
        var inLog = me.QuestLog.GetAllQuests().ToDictionary(quest => quest.Id);
        if (UsePlayerbotsQuestPlanner && TryTeleportForCatalogTurnIn(inLog)) return true;
        if (_objectiveBatch != 0)
        {
            if (inLog.TryGetValue(_objectiveBatch, out var previous) && !previous.IsCompleted)
                _deferredCatalogQuests[_objectiveBatch] = _scene.Now + 60;
            _objectiveBatch = 0;
        }
        var completed = me.QuestLog.GetCompletedQuests().ToHashSet();
        if (_unmarkedEpoch != (me.Level, completed.Count))
        {
            _unmarkedEpoch = (me.Level, completed.Count);
            _checkedUnmarkedGivers.Clear();
        }
        _sweep.Refresh(me.Level, completed.Count);
        uint currentZone = _outerProfile?.ContinentId != -1 && me.ZoneId == 1638 ? 215u : me.ZoneId;
        bool localRoute = _zoneRoute && currentZone != 0;
        var pending = _catalog.Where(plan => plan.Rule.Map == me.MapId && plan.Rule.RequiredLevel <= me.Level &&
            CanAcceptCatalogQuest(plan.Pickup.QuestId) &&
            (plan.Rule.Previous == 0 || completed.Contains(plan.Rule.Previous)) && !inLog.ContainsKey(plan.Pickup.QuestId) &&
            !completed.Contains(plan.Pickup.QuestId) && CatalogQuestAvailable(plan.Pickup.QuestId)).ToArray();
        var byGiver = pending.Where(p => !p.Giver.Object && (!_zoneRoute || p.Rule.Zone == currentZone)).ToLookup(plan => plan.Pickup.GiverId);
        var npc = inLog.Count >= 25 ? null : _scene.ScannedUnits.Where(unit => unit.IsFriendly && unit.IsQuestGiver &&
                unit.Distance <= (rescan ? 90 : CatalogQuestSelection.LocalRange) &&
                (unit.QuestGiverStatus is (QuestGiverStatus.Available or QuestGiverStatus.LowLevelAvailable) ||
                 LevelingGoal.CheckUnmarkedGiver(byGiver.Contains(unit.Entry), unit.QuestGiverStatus == QuestGiverStatus.None,
                     unit.Distance, _checkedUnmarkedGivers.Contains(unit.Entry))) &&
                _questGiverBackoff.GetValueOrDefault(unit.Guid) <= _scene.Now && (localRoute || byGiver.Contains(unit.Entry)))
                .OrderBy(unit => byGiver[unit.Entry].Select(p => p.Rule.PickupOrder).DefaultIfEmpty(int.MaxValue).Min())
                 .ThenBy(unit => unit.Distance).Take(CatalogSweep.ApproachChecks)
                 .FirstOrDefault(unit => unit.WithinInteractRange || TryStep(unit.Location, NoTarget, out _));

        var candidates = from candidate in _catalog
                         where inLog.ContainsKey(candidate.Pickup.QuestId)
                         let quest = inLog[candidate.Pickup.QuestId]
                         let ready = quest.IsCompleted || UsePlayerbotsQuestPlanner && HasCatalogDelivery(quest)
                         where !quest.IsFailed && (!_zoneRoute || candidate.Rule.IsLocal(me.MapId, currentZone, ready) ||
                             UsePlayerbotsQuestPlanner && !ready && CatalogMechanicWorksInZone(quest.Id, me.MapId, currentZone))
                         select new CatalogQuestCandidate(quest.Id, ready, UsePlayerbotsQuestPlanner
                                 ? quest.Id == MammothQuest || CatalogCanWork(quest.Id, candidate.Objectives.Length > 0 && SimpleQuest(quest))
                                 : candidate.Objectives.Length > 0 && SimpleQuest(quest),
                             candidate.Rule.MinimumLevel, quest.Level, candidate.Rule.TurnInMap == me.MapId ?
                                 me.Location.Distance(candidate.TurnIn.TurnInLocation) : double.PositiveInfinity, candidate.Rule.WorkOrder);
        if (_zoneRoute)
        {
            var extra = inLog.Values.Where(q => !q.IsFailed && !q.IsCompleted &&
                !_catalog.Any(p => p.Pickup.QuestId == q.Id) && SimpleQuest(q) &&
                (!UsePlayerbotsQuestPlanner || !CatalogNeedsUnsupportedMechanic(q.Id)));
            candidates = candidates.Concat(extra.Select(q =>
                new CatalogQuestCandidate(q.Id, false, true, q.RequiredLevel, q.Level, double.PositiveInfinity)));
        }
        var liveCandidates = candidates.ToArray();
        ValidateLevelingGoal(me.MapId, currentZone, (int)me.Class, liveCandidates);
        var availableCandidates = liveCandidates.Where(q => CatalogQuestAvailable(q.Id)).ToArray();
        if (UsePlayerbotsQuestPlanner && _outerProfile?.ContinentId == -1 &&
            PlayerbotsQuestPlanner.NextExpansionMap(me.MapId, me.Level,
                availableCandidates.Any(q => q.Ready && q.Distance <= CatalogQuestSelection.LocalRange)) is { } expansion &&
            TryQueueIntercontinentalTravel(expansion)) return true;
        uint? selected;
        if (UsePlayerbotsQuestPlanner)
        {
            var visit = _visit;
            bool canContinueVisit = visit != null && inLog.Count < 25 &&
                pending.Any(p => p.Giver == visit.Giver && p.Rule.MinimumLevel <= me.Level);
            var choice = PlayerbotsQuestPlanner.Choose(me.Level, availableCandidates, _levelingGoal?.QuestId, canContinueVisit, npc != null);
            if (choice.Action == PlayerbotsQuestAction.ContinueVisit && visit != null)
            {
                if (VisitCatalogGiver(pending, visit.Rule.Zone, inLog.Count)) return true;
                _visit = null;
                choice = PlayerbotsQuestPlanner.Choose(me.Level, availableCandidates, _levelingGoal?.QuestId, false, npc != null);
            }
            selected = choice.QuestId;
        }
        else
        {
            if (npc == null && localRoute && !availableCandidates.Any(q => q.Ready) &&
                _levelingGoal is { } anchor && availableCandidates.FirstOrDefault(q => q.Id == anchor.QuestId) is var anchored &&
                anchored.Id != 0 && anchored.CanWork && !EasyContent.QuestAllowed(me.Level, anchored.QuestLevel) &&
                ContinueExperienceAfterProfile(waitWhenEmpty: false)) return true;
            selected = npc != null ? CatalogQuestSelection.Choose(me.Level, availableCandidates, localOffer: true) :
                ChooseLevelingQuest(me.Level, me.MapId, currentZone, (int)me.Class, availableCandidates);
            if (npc == null && _waitingForLevelingDecision) return true;
            if (npc == null && _experienceDecisionQuest is { } experienceQuest &&
                ContinueExperienceAfterProfile(waitWhenEmpty: false))
            {
                SetLevelingGoal(experienceQuest, me.MapId, currentZone, (int)me.Class);
                Status($"leveling goal quest {experienceQuest}: collecting experience until eligible");
                return true;
            }
        }
        if (selected is not { } id)
        {
            if (npc != null)
            {
                if (npc.QuestGiverStatus == QuestGiverStatus.None)
                {
                    _checkedUnmarkedGivers.Add(npc.Entry);
                    Status($"catalog checking unmarked giver {npc.Entry} for quests {string.Join(",", byGiver[npc.Entry].Select(p => p.Pickup.QuestId))}");
                }
                _visit = null;
                _catalogNpc = npc.Guid;
                _catalogOffers = byGiver[npc.Entry].ToArray();
                _catalogDeadline = _scene.Now + 18;
                return TryInspectCatalogPickup();
            }
            if (!_zoneRoute) return false;
            if (localRoute && CatalogQuestSelection.TryExperienceBeforeGiver(me.Level, availableCandidates, false,
                    () => ContinueExperienceAfterProfile(waitWhenEmpty: false)) is { } deferred)
            {
                SetLevelingGoal(deferred.Id, me.MapId, currentZone, (int)me.Class);
                Status($"catalog quest {deferred.Id} delayed: player level {me.Level}, quest level {deferred.QuestLevel}; collecting experience");
                return true;
            }
            if (localRoute && VisitCatalogGiver(pending, currentZone, inLog.Count)) return true;
            if (UsePlayerbotsQuestPlanner && _outerProfile?.ContinentId == -1)
            {
                var zones = PlayerbotsQuestPlanner.NextZones(pending.Select(DescribeVisit), currentZone, me.Level,
                    giver => _sweep.CanVisit(giver, _scene.Now));
                foreach (uint zone in zones.Take(2))
                    if (VisitCatalogGiver(pending, zone, inLog.Count, checkApproach: true)) return true;
                if (TryTravelForCatalogQuest(inLog, completed, liveCandidates)) return true;
                return ContinueExperienceAfterProfile();
            }
            uint nextZone = CatalogQuestSelection.NextZone(me.MapId, currentZone, me.Level);
            if (nextZone != 0 && VisitCatalogGiver(pending, nextZone, inLog.Count)) return true;
            if (localRoute && _outerProfile?.ContinentId == -1 &&
                VisitCatalogGiver(pending.Where(p => p.Rule.Zone != currentZone && p.Rule.MinimumLevel <= me.Level).ToArray(),
                    null, inLog.Count)) return true;
            return ContinueExperienceAfterProfile();
        }
        bool readyToTurnIn = availableCandidates.Any(q => q.Id == id && q.Ready);
        if (!readyToTurnIn) SetLevelingGoal(id, me.MapId, currentZone, (int)me.Class);
        _visit = null;
        var plan = _catalog.FirstOrDefault(candidate => candidate.Pickup.QuestId == id);
        if (UsePlayerbotsQuestPlanner && !readyToTurnIn &&
            (TryStartMammothDelivery(id) || TryStartCatalogMechanic(inLog[id]))) return true;
        if (plan == null || !readyToTurnIn) return QueueCatalogObjectives(inLog[id], plan?.Objectives);
        Quest.QuestState.Instance.Order.Nodes.Add(plan.TurnIn);
        _catalogGoal = id;
        _catalogPickupDeadline = 0;
        Status($"catalog turn-in: quest {id} {plan.Pickup.QuestName}");
        return true;
    }

    private bool TryTravelForCatalogQuest(IReadOnlyDictionary<uint, PlayerQuest> inLog, IReadOnlySet<uint> completed,
        IReadOnlyCollection<CatalogQuestCandidate> localJournal)
    {
        var me = _scene.Me;
        var turnIn = _catalog.FirstOrDefault(plan => plan.Rule.TurnInMap != me.MapId &&
            inLog.TryGetValue(plan.Pickup.QuestId, out var quest) && quest.IsCompleted && !quest.IsFailed &&
            CatalogQuestAvailable(quest.Id) && CanQueueIntercontinentalTravel(plan.Rule.TurnInMap));
        if (turnIn != null && TryQueueIntercontinentalTravel(turnIn.Rule.TurnInMap, turnIn.TurnIn.TurnInLocation)) return true;

        if (inLog.Count >= 25 || PlayerbotsQuestPlanner.NextClassicMap(me.MapId, me.Level, localJournal) is not { } otherMap ||
            !CanQueueIntercontinentalTravel(otherMap)) return false;
        var offer = _catalog.Where(plan => plan.Rule.Map == otherMap && CatalogQuestAvailable(plan.Pickup.QuestId) &&
                CanAcceptCatalogQuest(plan.Pickup.QuestId) &&
                (plan.Rule.Previous == 0 || completed.Contains(plan.Rule.Previous)) && plan.Rule.RequiredLevel <= me.Level &&
                plan.Rule.MinimumLevel <= me.Level && !completed.Contains(plan.Pickup.QuestId) && !inLog.ContainsKey(plan.Pickup.QuestId))
            .MaxBy(plan => plan.Rule.MinimumLevel);
        return offer != null && TryQueueIntercontinentalTravel(otherMap, offer.Pickup.GiverLocation);
    }

    private bool HasCatalogDelivery(PlayerQuest quest)
    {
        var item = PlayerbotsQuestPlanner.DeliveryItem(quest.Id);
        if (item == 0 || !SimpleQuest(quest)) return false;
        var objectives = quest.GetObjectives().Where(o => o.Count > 0).ToArray();
        return objectives is [{ Type: JournalQuest.QuestObjectiveType.CollectItem } objective] &&
            objective.ID == (int)item && _scene.Me.BagItems.Where(i => i.IsValid && i.Entry == item)
                .Sum(i => (long)i.StackCount) >= objective.Count;
    }

    private static bool SimpleQuest(PlayerQuest quest) =>
        quest.SuggestedPlayers <= 1 && quest.InternalInfo.InfoId == Styx.WoWInternals.WoWCache.WoWCache.QuestInfoTagType.None &&
        !quest.FlagsPVP && !quest.IsStayAliveQuest && quest.RequiredPlayersKilled == 0;

    private bool QueueCatalogObjectives(PlayerQuest quest, ObjectiveNode[]? expected)
    {
        var nodes = Quest.QuestState.Instance.Order.Nodes;
        foreach (var objective in quest.GetObjectives())
        {
            var type = objective.Type switch
            {
                JournalQuest.QuestObjectiveType.CollectItem => ObjectiveType.CollectItem,
                JournalQuest.QuestObjectiveType.KillMob => ObjectiveType.KillMob,
                JournalQuest.QuestObjectiveType.UseGameObject => ObjectiveType.UseObject,
                _ => ObjectiveType.None
            };
            if (type == ObjectiveType.None || objective.ID <= 0 || objective.Count <= 0) continue;
            if (expected != null && !expected.Any(n => n.ObjectiveType == type && n.ObjectiveId == objective.ID)) continue;
            nodes.Add(new ObjectiveNode(quest.Id, type, (uint)objective.ID, quest.Name, objective.Count, objective.Index));
        }
        if (nodes.Count == 0)
        {
            _deferredCatalogQuests[quest.Id] = _scene.Now + 60;
            Status($"catalog quest {quest.Id}: no supported active objective; rechecking later");
            return false;
        }
        _catalogGoal = _objectiveBatch = quest.Id;
        _catalogPickupDeadline = 0;
        Status($"catalog objective: quest {quest.Id} {quest.Name}, quest level {quest.Level}, player level {_scene.Me.Level}");
        return true;
    }
    private CatalogVisit DescribeVisit(CatalogPlan plan) => new(plan.Giver, plan.Rule.Zone, plan.Rule.RequiredLevel,
        _scene.Me.Location.Distance(plan.Pickup.GiverLocation), plan.Rule.MinimumLevel, plan.Rule.PickupOrder);

    private bool VisitCatalogGiver(CatalogPlan[] pending, uint? zone, int journalCount, bool checkApproach = false)
    {
        var me = _scene.Me;
        CatalogPlan PlanFor(CatalogGiver giver) => _visit is { } active && active.Giver == giver
            ? active
            : pending.Where(p => p.Giver == giver && p.Rule.MinimumLevel <= me.Level)
                .MinBy(p => me.Location.Distance(p.Pickup.GiverLocation))!;
        bool CanApproach(CatalogGiver giver) => TryStep(PlanFor(giver).Pickup.GiverLocation, NoTarget, out _);
        var key = _sweep.Next(pending.Where(p => !zone.HasValue || p.Rule.Zone == zone).Select(DescribeVisit),
            zone, me.Level, journalCount, _scene.Now, _visit?.Giver, canApproach: zone.HasValue && !checkApproach ? null : CanApproach);
        if (key == null) return false;
        var plan = PlanFor(key.Value);
        if (_visit?.Giver != key)
        {
            _visit = plan;
            Status($"catalog collecting zone {plan.Rule.Zone}: visiting giver {key.Value.Entry}");
        }
        var point = plan.Pickup.GiverLocation;
        if (me.Location.Distance(point) > 12)
        {
            if (plan.Rule.Zone != me.ZoneId && TryQueueLevelingTaxi(point)) return true;
            RequestMove(point, 4);
            return true;
        }
        WoWObject? source = key.Value.Object
            ? ObjectManager.GetObjectsOfType<WoWGameObject>().FirstOrDefault(o => o.IsValid && o.Entry == key.Value.Entry && o.Distance < 35)
            : _scene.ScannedUnits.FirstOrDefault(u => u.IsFriendly && !u.Dead && u.IsQuestGiver && u.Entry == key.Value.Entry && u.Distance < 35);
        _visit = null;
        if (source == null)
        {
            _sweep.Checked(key.Value, _scene.Now + 600);
            return true;
        }
        _catalogNpc = source.Guid;
        _catalogOffers = pending.Where(p => p.Giver == key).ToArray();
        _catalogDeadline = _scene.Now + 18;
        return TryInspectCatalogPickup();
    }

    private bool TryInspectCatalogPickup()
    {
        var npc = ObjectManager.GetObjectByGuid<WoWObject>(_catalogNpc);
        if (npc is not { IsValid: true } || npc is WoWUnit { IsFriendly: false } or WoWUnit { Dead: true } || _scene.Now >= _catalogDeadline)
        {
            if (_catalogOffers.FirstOrDefault() is { } attempted) _sweep.Checked(attempted.Giver, _scene.Now + 600);
            if (npc != null) Status($"catalog giver {npc.Entry}: inspection timed out or unavailable");
            _questGiverBackoff[_catalogNpc] = _scene.Now + 30;
            ResetCatalogInspection();
            return false;
        }
        var me = _scene.Me;
        if (!npc.WithinInteractRange)
        {
            RequestMove(npc.Location, 3);
            return true;
        }
        var here = HardcoreTelemetry.XY(me.Location);
        if (!Clear([new(here, 0), new(here, 1)], NoTarget)) return false;
        WoWMovement.MoveStop();
        if (me.IsMoving) return true;
        var dialogue = GossipFrame.Instance;
        var questFrame = QuestFrame.Instance;
        if (dialogue.IsVisible || questFrame.IsVisible)
        {
            if (_catalogInteractAt == 0 || npc is WoWUnit && me.CurrentTargetGuid != npc.Guid) return false;
            var available = dialogue.IsVisible ? dialogue.AvailableQuests : null;
            var offered = _catalogOffers.FirstOrDefault(plan =>
                !me.QuestLog.ContainsQuest(plan.Pickup.QuestId) &&
                (questFrame.IsVisible && questFrame.CurrentShownQuestId == plan.Pickup.QuestId ||
                 available?.Any(entry => entry.IsValid && entry.Id == (int)plan.Pickup.QuestId) == true));
            uint questId = offered?.Pickup.QuestId ?? 0;
            string questName = offered?.Pickup.QuestName ?? "";
            if (questId == 0 && _zoneRoute && npc is WoWUnit)
            {
                var extra = available?.FirstOrDefault(q => q.IsValid && q.Id > 0 && CatalogQuestAvailable((uint)q.Id) &&
                    CanAcceptCatalogQuest((uint)q.Id) &&
                    !me.QuestLog.ContainsQuest((uint)q.Id));
                if (extra != null) (questId, questName) = ((uint)extra.Id, extra.Name);
                else if (questFrame.IsVisible && questFrame.CurrentShownQuestId is > 0 and var shown &&
                    !me.QuestLog.ContainsQuest(shown) && CatalogQuestAvailable(shown) && CanAcceptCatalogQuest(shown) &&
                    !me.QuestLog.GetCompletedQuests().Contains(shown))
                    (questId, questName) = (shown, questFrame.CurrentShownQuest?.Name ?? "");
            }
            if (questId != 0)
            {
                Quest.QuestState.Instance.Order.Nodes.Add(new PickUpNode(npc.Location, npc.Entry, npc.Name,
                    npc is WoWGameObject ? QuestObjectType.GameObject : QuestObjectType.Npc, questId, questName));
                _catalogGoal = questId;
                _catalogPickupDeadline = _scene.Now + 12;
                Status($"catalog pickup: giver {npc.Entry} offers quest {questId}");
                ResetCatalogInspection();
                return true;
            }
            CloseCatalogFrames();
            if (_catalogOffers.FirstOrDefault() is { } inspected) _sweep.Checked(inspected.Giver);
            Status($"catalog giver {npc.Entry}: no eligible offered quest");
            _questGiverBackoff[npc.Guid] = _scene.Now + 30;
            ResetCatalogInspection();
            return false;
        }
        if (_scene.Now >= _catalogInteractAt)
        {
            if (npc is WoWUnit unit) unit.Target();
            npc.Interact();
            _catalogInteractAt = _scene.Now + 2;
        }
        return true;
    }

    private bool CatalogQuestAvailable(uint id) => _deferredCatalogQuests.GetValueOrDefault(id) <= _scene.Now;

    private static void CloseCatalogFrames()
    {
        if (GossipFrame.Instance.IsVisible) GossipFrame.Instance.Close();
        if (QuestFrame.Instance.IsVisible) QuestFrame.Instance.Close();
    }

    private bool CanAcceptCatalogQuest(uint id) => !UsePlayerbotsQuestPlanner || !CatalogNeedsUnsupportedMechanic(id);

    private bool TryDeferCatalogGoal()
    {
        if (_catalogGoal == 0) return false;
        var order = Quest.QuestState.Instance.Order;
        uint current = order.CurrentNode switch
        {
            PickUpNode pickup => pickup.QuestId,
            ObjectiveNode objective => objective.QuestId,
            TurnInNode turnIn => turnIn.QuestId,
            _ => 0
        };
        if (current != _catalogGoal)
        {
            if (_catalogPickupDeadline > 0 && _scene.Me.QuestLog.ContainsQuest(_catalogGoal))
                Status($"catalog pickup confirmed in journal: quest {_catalogGoal}");
            _catalogPickupDeadline = 0;
            _catalogTurnInDeadline = 0;
            _catalogGoal = 0;
            _catalogStall = null;
            return false;
        }
        if (order.CurrentNode is PickUpNode && _catalogPickupDeadline > 0 && _scene.Now >= _catalogPickupDeadline)
            _catalogStall ??= "pickup was not confirmed";
        if (UsePlayerbotsQuestPlanner && order.CurrentNode is TurnInNode && BotPoi.Current.Type == PoiType.QuestTurnIn &&
            BotPoi.Current.AsObject is { WithinInteractRange: true })
        {
            if (_catalogTurnInDeadline == 0) _catalogTurnInDeadline = _scene.Now + 15;
            if (_scene.Now >= _catalogTurnInDeadline) _catalogStall ??= "turn-in was not confirmed";
        }
        else _catalogTurnInDeadline = 0;
        if (_catalogStall is not { } reason) return false;
        if (UsePlayerbotsQuestPlanner && order.CurrentNode is PickUpNode or TurnInNode) CloseCatalogFrames();
        _deferredCatalogQuests[current] = _scene.Now + 60;
        _catalogGoal = 0;
        _catalogTurnInDeadline = 0;
        _catalogStall = null;
        _nextCatalogScan = _nextReadyQuestScan = 0;
        order.CurrentBehavior?.Dispose();
        order.Nodes.Clear();
        order.CurrentBehavior = null;
        WoWMovement.MoveStop();
        BotPoi.Clear("Hardcore: catalog quest deferred");
        ResetTravel();
        _blockedSince = 0;
        Status($"catalog quest {current} deferred for 60s: {reason}");
        return true;
    }
}
