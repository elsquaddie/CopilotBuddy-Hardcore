using Styx;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.POI;
using Styx.Logic.Profiles.Quest;
using Styx.Logic.Questing;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private readonly Dictionary<ulong, double> _questGiverBackoff = new();
    private PlayerQuest[] _readyQuests = [];
    private ulong _readyQuestNpc;
    private double _nextReadyQuestScan, _questGiverDeadline, _questInspectAt;

    private void ResetReadyTurnIn()
    {
        _readyQuestNpc = 0;
        _readyQuests = [];
        _nextReadyQuestScan = _questInspectAt = 0;
        _questGiverBackoff.Clear();
        ResetCatalogInspection();
    }

    private bool TryPrepareReadyTurnIn()
    {
        if (BotPoi.Current.Type != PoiType.None || _scene.Me.IsCasting || _scene.Me.IsFalling) return false;
        var me = _scene.Me;
        var questFrame = QuestFrame.Instance;
        var gossip = GossipFrame.Instance;
        bool rescan = _readyQuestNpc == 0 && TryApplyDecisionsRecovery("scan_ready_turnin");
        if (rescan || _scene.Now >= _nextReadyQuestScan)
        {
            _nextReadyQuestScan = _scene.Now + 2;
            _readyQuests = me.QuestLog.GetAllQuests().Where(quest => !quest.IsFailed && quest.IsCompleted &&
                CatalogQuestAvailable(quest.Id)).ToArray();
        }
        if (_readyQuests.Length == 0) { _readyQuestNpc = 0; return false; }

        var npc = GetUnit(_readyQuestNpc);
        if (_readyQuestNpc != 0 && (npc is not { IsValid: true, IsFriendly: true, Dead: false } || _scene.Now >= _questGiverDeadline))
        {
            _questGiverBackoff[_readyQuestNpc] = _scene.Now + 30;
            _readyQuestNpc = 0;
            npc = null;
        }
        if (npc == null)
        {
            if (questFrame.IsVisible || gossip.IsVisible) return false;
            npc = ObjectManager.CachedUnits.Where(unit => unit.IsValid && !unit.Dead && unit.IsFriendly && unit.IsQuestGiver &&
                    unit.QuestGiverStatus is QuestGiverStatus.TurnIn or QuestGiverStatus.TurnInInvisible &&
                    unit.Distance <= (rescan ? 90 : 65) &&
                    _questGiverBackoff.GetValueOrDefault(unit.Guid) <= _scene.Now)
                .OrderBy(unit => unit.Distance).FirstOrDefault();
            if (npc == null) return false;
            _readyQuestNpc = npc.Guid;
            _questGiverDeadline = _scene.Now + 15;
            _questInspectAt = 0;
            Status($"checking nearby turn-in NPC {npc.Entry} for a completed quest");
        }

        var position = HardcoreTelemetry.XY(me.Location);
        if (!npc.WithinInteractRange)
        {
            RequestMove(npc.Location, 3);
            return true;
        }
        if (!Clear([new(position, 0), new(position, 1)], NoTarget)) return false;
        WoWMovement.MoveStop();
        if (me.IsMoving) return true;
        if ((questFrame.IsVisible || gossip.IsVisible) && me.CurrentTargetGuid == npc.Guid)
        {
            var active = gossip.IsVisible ? gossip.ActiveQuests : null;
            var ready = _readyQuests.FirstOrDefault(quest => questFrame.IsVisible && questFrame.CurrentShownQuestId == quest.Id ||
                active?.Any(entry => entry.IsValid && entry.Id == (int)quest.Id) == true);
            if (ready != null)
            {
                Quest.QuestState.Instance.Order.Nodes.Add(new TurnInNode(npc.Location, npc.Entry, npc.Name,
                    QuestObjectType.Npc, ready.Id, ready.Name));
                if (_catalog.Any(plan => plan.Pickup.QuestId == ready.Id))
                {
                    _catalogGoal = ready.Id;
                    _catalogPickupDeadline = 0;
                }
                _readyQuestNpc = 0;
                Status($"prioritizing completed quest {ready.Id} at NPC {npc.Entry}");
                return true;
            }
            if (questFrame.IsVisible) questFrame.Close();
            if (gossip.IsVisible) gossip.Close();
            _questGiverBackoff[npc.Guid] = _scene.Now + 30;
            _readyQuestNpc = 0;
            return false;
        }
        if (_scene.Now >= _questInspectAt)
        {
            npc.Target();
            npc.Interact();
            _questInspectAt = _scene.Now + 2;
        }
        return true;
    }
}
