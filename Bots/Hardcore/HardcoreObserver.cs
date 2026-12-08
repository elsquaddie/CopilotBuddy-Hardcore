using System.Numerics;
using System.Text.Json;
using Styx;
using Styx.Helpers;
using Styx.Logic.BehaviorTree;
using Styx.Logic.Inventory;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.LootFrame;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.Pathing;
using Styx.WoWInternals.WoWObjects;
using TreeSharp;

namespace Bots.Hardcore;

public sealed class HardcoreObserver : BotBase
{
    private HardcoreTelemetry _telemetry = new();
    private HardcoreSettings _settings = null!;
    private RadiusBook _book = null!;
    private WoWPoint? _lastRoutePoint;
    private double _nextRouteSample;
    private double _nextQuestSample;
    private string? _lastRouteState, _lastQuestState, _lastInventoryState;
    private readonly Composite _root = new TreeSharp.Action(_ => RunStatus.Success);
    public override string Name => "Hardcore - Observe Aggro";
    public override Composite Root => _root;
    public override PulseFlags PulseFlags => PulseFlags.Objects;

    public override void Start()
    {
        if (Styx.Plugins.PluginManager.Plugins?.Any(p => p.Enabled) == true)
            throw new HonorbuddyUnableToStartException("Disable all plugins before taking passive measurements.");
        _settings = HardcoreSettings.Load();
        _book = _settings.LoadBook();
        _telemetry = new();
        _lastRoutePoint = null;
        _nextRouteSample = _nextQuestSample = 0;
        _lastRouteState = _lastQuestState = _lastInventoryState = null;
        Logging.Write("[Hardcore] Passive route, combat, quest and equipment recording started");
        Logging.Write("[Hardcore] Observer: walk towards a single stationary hostile without attacking; keep walking until it notices you.");
    }

    public override void Pulse()
    {
        if (!_telemetry.Read()) return;
        if (_telemetry.Me.Dead || _telemetry.Me.IsGhost) { TreeRoot.Stop("Hardcore observer: player died"); return; }
        RecordRoutePoint();
        RecordQuestLog();
        if (_telemetry.TryObserve() is not { } sample || !_book.Add(sample)) return;
        _settings.Save(_book);
        string radius = _book.Radius(sample.Map, sample.Entry, sample.LevelDelta)?.ToString("0.0") ?? "more samples needed";
        Logging.Write("[Hardcore] sample NPC {0}, level delta {1}: {2:0.0} -> {3:0.0} yd; planning radius: {4}",
            sample.Entry, sample.LevelDelta, sample.Clear, sample.Alert, radius);
    }

    private void RecordRoutePoint()
    {
        if (_telemetry.ChangedMap) _lastRoutePoint = null;
        if (_telemetry.Now < _nextRouteSample) return;
        _nextRouteSample = _telemetry.Now + .2;
        var me = _telemetry.Me;
        var point = me.Location;
        var previous = _lastRoutePoint;
        var target = me.CurrentTarget is { IsValid: true } unit && unit is not WoWPlayer ? unit : null;
        var state = new
        {
            hp = Math.Round(me.HealthPercent, 1), mana = Math.Round(me.ManaPercent, 1), combat = _telemetry.Busy,
            casting = me.CastingSpellId, autoAttack = me.IsAutoAttacking, airborne = me.IsFalling,
            facing = Math.Round(me.RotationDegrees, 0), speed = Math.Round(me.MovementInfo.CurrentSpeed, 2),
            target = target == null ? null : new { id = target.Entry, yards = Math.Round(target.Distance, 1),
                hp = Math.Round(target.HealthPercent, 1), target.Dead, inSight = target.InLineOfSpellSight },
            questFrame = QuestFrame.Instance.IsVisible ? QuestFrame.Instance.CurrentShownQuestId : 0,
            gossip = GossipFrame.Instance.IsVisible, loot = LootFrame.Instance.IsVisible, freeSlots = me.FreeNormalBagSlots
        };
        string serializedState = JsonSerializer.Serialize(state);
        if (previous is { } last && last.Distance(point) < .15 && serializedState == _lastRouteState) return;
        _lastRouteState = serializedState;
        _lastRoutePoint = point;
        double? slope = previous is { } origin && origin.Distance2D(point) >= .15
            ? Math.Round(TravelStep.SlopeDegrees(new Vector3(origin.X, origin.Y, origin.Z), new Vector3(point.X, point.Y, point.Z)), 1)
            : null;
        Logging.WriteDebug("[HardcoreManualRoute] " + JsonSerializer.Serialize(new
        {
            elapsed = Math.Round(_telemetry.Now, 2), map = me.MapId, zone = me.ZoneId,
            x = Math.Round(point.X, 2), y = Math.Round(point.Y, 2), z = Math.Round(point.Z, 2),
            outdoors = me.IsOutdoors, slope, state
        }));
    }

    private void RecordQuestLog()
    {
        if (_telemetry.Now < _nextQuestSample) return;
        _nextQuestSample = _telemetry.Now + 1;
        var me = _telemetry.Me;
        var quests = me.QuestLog.GetAllQuests().OrderBy(quest => quest.Id)
            .Select(quest => new { id = quest.Id, complete = quest.IsCompleted, failed = quest.IsFailed });
        string state = JsonSerializer.Serialize(quests);
        if (state != _lastQuestState)
        {
            _lastQuestState = state;
            Logging.WriteDebug("[HardcoreManualQuests] " + state);
        }
        if (me.Inventory?.Equipped is not { } equipped) return;
        var gear = Enumerable.Range((int)InventorySlot.HeadSlot, (int)InventorySlot.TabardSlot)
            .Select(slot => new { slot = ((InventorySlot)slot).ToString(), id = equipped.GetItemBySlot((uint)slot - 1)?.Entry ?? 0 })
            .Where(item => item.id != 0);
        var bags = me.BagItems.Where(item => item.IsValid && item.Entry != 0)
            .GroupBy(item => item.Entry).OrderBy(group => group.Key)
            .Select(group => new { id = group.Key, count = group.Sum(item => (long)item.StackCount) });
        string inventory = JsonSerializer.Serialize(new { gear, bags });
        if (inventory == _lastInventoryState) return;
        _lastInventoryState = inventory;
        Logging.WriteDebug("[HardcoreManualInventory] " + inventory);
    }
}
