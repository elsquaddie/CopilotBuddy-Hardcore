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

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private sealed record CatalogPlan(PickUpNode Pickup, ObjectiveNode[] Objectives, TurnInNode TurnIn, int MinimumLevel);
    private CatalogPlan[] _catalog = [];
    private CatalogPlan[] _catalogOffers = [];
    private readonly Dictionary<uint, double> _deferredCatalogQuests = new();
    private ulong _catalogNpc;
    private uint _catalogGoal;
    private double _nextCatalogScan, _catalogDeadline, _catalogInteractAt;
    private double _catalogPickupDeadline;
    private string? _catalogStall;

    private void LoadQuestCatalog(Dictionary<uint, int>? levels)
    {
        ResetCatalogInspection();
        _nextCatalogScan = 0;
        _catalogGoal = 0;
        _catalogStall = null;
        _deferredCatalogQuests.Clear();
        _catalog = [];
        if (levels == null) return;
        var order = ProfileManager.CurrentProfile.QuestOrder;
        var plans = new List<CatalogPlan>(levels.Count);
        foreach (var (id, minimumLevel) in levels)
        {
            var pickup = order.OfType<PickUpNode>().SingleOrDefault(node => node.QuestId == id);
            var turnIn = order.OfType<TurnInNode>().SingleOrDefault(node => node.QuestId == id);
            if (pickup == null || turnIn == null)
                throw new InvalidDataException($"Catalog quest {id} needs a pickup and turn-in.");
            plans.Add(new(pickup, order.OfType<ObjectiveNode>().Where(node => node.QuestId == id).ToArray(), turnIn, minimumLevel));
        }
        if (plans.Count == 0) throw new InvalidDataException("The Hardcore quest catalog is empty.");
        var active = Quest.QuestState.Instance.Order;
        active.Nodes.Clear();
        active.CurrentBehavior = null;
        _catalog = plans.ToArray();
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
        if (_catalog.Length == 0 || _outerProfile?.ContinentId != me.MapId || me.IsCasting || me.IsFalling)
            return false;
        if (_catalogNpc != 0) return TryInspectCatalogPickup();
        if (GossipFrame.Instance.IsVisible || QuestFrame.Instance.IsVisible) return false;
        bool rescan = TryApplyDecisionsRecovery("scan_catalog_quests");
        if (!rescan && _scene.Now < _nextCatalogScan) return false;
        _nextCatalogScan = _scene.Now + 1;
        var inLog = me.QuestLog.GetAllQuests().ToDictionary(quest => quest.Id);
        if (inLog.Count < 25)
        {
            var completed = me.QuestLog.GetCompletedQuests().ToHashSet();
            var byGiver = _catalog.Where(plan => !inLog.ContainsKey(plan.Pickup.QuestId) &&
                    !completed.Contains(plan.Pickup.QuestId) && CatalogQuestAvailable(plan.Pickup.QuestId))
                .ToLookup(plan => plan.Pickup.GiverId);
            var npc = _scene.ScannedUnits.Where(unit => unit.IsFriendly && unit.IsQuestGiver && unit.Distance <= (rescan ? 90 : 65) &&
                unit.QuestGiverStatus is (QuestGiverStatus.Available or QuestGiverStatus.LowLevelAvailable) &&
                _questGiverBackoff.GetValueOrDefault(unit.Guid) <= _scene.Now && byGiver.Contains(unit.Entry))
                .OrderBy(unit => unit.Distance).FirstOrDefault();
            if (npc != null)
            {
                _catalogNpc = npc.Guid;
                _catalogOffers = byGiver[npc.Entry].ToArray();
                _catalogDeadline = _scene.Now + 18;
                return TryInspectCatalogPickup();
            }
        }

        var candidates = from candidate in _catalog
                         where inLog.ContainsKey(candidate.Pickup.QuestId) && CatalogQuestAvailable(candidate.Pickup.QuestId)
                         let quest = inLog[candidate.Pickup.QuestId]
                         where !quest.IsFailed
                         select new CatalogQuestCandidate(quest.Id, quest.IsCompleted, candidate.Objectives.Length > 0,
                             candidate.MinimumLevel, me.Location.Distance(candidate.TurnIn.TurnInLocation));
        if (CatalogQuestSelection.Choose(me.Level, candidates) is not { } id) return false;
        var plan = _catalog.First(candidate => candidate.Pickup.QuestId == id);
        var nodes = Quest.QuestState.Instance.Order.Nodes;
        if (!inLog[plan.Pickup.QuestId].IsCompleted) nodes.AddRange(plan.Objectives);
        nodes.Add(plan.TurnIn);
        _catalogGoal = id;
        _catalogPickupDeadline = 0;
        Status($"catalog objective: quest {plan.Pickup.QuestId} {plan.Pickup.QuestName}");
        return true;
    }

    private bool TryInspectCatalogPickup()
    {
        var npc = GetUnit(_catalogNpc);
        if (npc is not { IsValid: true, IsFriendly: true, Dead: false } || _scene.Now >= _catalogDeadline)
        {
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
            if (_catalogInteractAt == 0 || me.CurrentTargetGuid != npc.Guid) return false;
            var available = dialogue.IsVisible ? dialogue.AvailableQuests : null;
            var offered = _catalogOffers.FirstOrDefault(plan =>
                !me.QuestLog.ContainsQuest(plan.Pickup.QuestId) &&
                (questFrame.IsVisible && questFrame.CurrentShownQuestId == plan.Pickup.QuestId ||
                 available?.Any(entry => entry.IsValid && entry.Id == (int)plan.Pickup.QuestId) == true));
            if (offered != null)
            {
                var pickup = offered.Pickup;
                Quest.QuestState.Instance.Order.Nodes.Add(new PickUpNode(npc.Location, npc.Entry, npc.Name,
                    QuestObjectType.Npc, pickup.QuestId, pickup.QuestName));
                _catalogGoal = pickup.QuestId;
                _catalogPickupDeadline = _scene.Now + 12;
                Status($"catalog pickup: NPC {npc.Entry} offers quest {pickup.QuestId}");
                ResetCatalogInspection();
                return true;
            }
            if (dialogue.IsVisible) dialogue.Close();
            if (questFrame.IsVisible) questFrame.Close();
            _questGiverBackoff[npc.Guid] = _scene.Now + 30;
            ResetCatalogInspection();
            return false;
        }
        if (_scene.Now >= _catalogInteractAt)
        {
            npc.Target();
            npc.Interact();
            _catalogInteractAt = _scene.Now + 2;
        }
        return true;
    }

    private bool CatalogQuestAvailable(uint id) => _deferredCatalogQuests.GetValueOrDefault(id) <= _scene.Now;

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
            _catalogGoal = 0;
            _catalogStall = null;
            return false;
        }
        if (order.CurrentNode is PickUpNode && _catalogPickupDeadline > 0 && _scene.Now >= _catalogPickupDeadline)
            _catalogStall ??= "pickup was not confirmed";
        if (_catalogStall is not { } reason) return false;
        _deferredCatalogQuests[current] = _scene.Now + 60;
        _catalogGoal = 0;
        _catalogStall = null;
        _nextCatalogScan = _nextReadyQuestScan = 0;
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
