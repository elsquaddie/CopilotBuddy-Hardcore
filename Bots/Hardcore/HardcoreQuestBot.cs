using System.Collections.Concurrent;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using Styx;
using Styx.Helpers;
using Styx.Combat.CombatRoutine;
using Styx.Logic;
using Styx.Logic.AreaManagement;
using Styx.Logic.BehaviorTree;
using Styx.Logic.Combat;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.Merchant;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.Inventory.Frames.Trainer;
using Styx.Logic.Pathing;
using Styx.Logic.POI;
using Styx.Logic.Profiles;
using Styx.Plugins;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;
using TreeSharp;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot : Bots.Quest.QuestBot
{
    internal static HardcoreQuestBot? Active { get; private set; }
    private readonly ConcurrentQueue<string> _whispers = new();
    private readonly HashSet<string> _replied = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WoWPoint> _breadcrumbs = [];
    private readonly PullBackoff _pullBackoff = new();
    private readonly Dictionary<ulong, LootCandidate> _recentLoot = new();
    private ulong _prioritizedLoot;
    private double _lootUntil;
    private readonly TravelProgress _pullProgress = new();
    private readonly CastingPositionHold _castingPositionHold = new();
    private static readonly HashSet<ulong> NoTarget = [];
    private readonly Dictionary<string, double> _replyUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ulong, double> _herbTriedUntil = [];
    private double _nextReply;
    private double _nextExperienceScan;
    private HardcoreSettings _options = null!;
    private RadiusBook _book = null!;
    private HardcoreTelemetry _scene = new();
    private FightPolicy _combat = new();
    private Composite? _root;
    private Profile? _outerProfile;
    private WoWPoint[] _profileHotspots = [];
    private GrindWaypoint[] _grindWaypoints = [];
    private WoWPoint? _experienceGoal;
    private readonly HashSet<WoWPoint> _visitedExperienceHotspots = [];
    private (uint Zone, int Level) _experienceBracket;
    private readonly Dictionary<WoWPoint, double> _blockedExperienceHotspots = new();
    private double _nextExperienceWaypointScan;
    private double _nextCast, _lastCastEndsBy, _lastReport, _blockedSince;
    private string _lastStatus = "", _movementBlock = "";
    private string _movementBlockKind = "path";
    private uint _movementBlockEntry;
    private ulong _movementBlockGuid;
    private ulong _rootTarget, _pendingPull, _repositionTarget, _openerTarget;
    private double _pullExpires, _openerDeadline, _stompUntil, _nextTravelJump;
    private int _rootTries;
    private bool _directApproved, _fresh, _paused;
    private int _gameReadFailures;
    private double _worldLoadDeadline;
    private bool _reloadWorldProfile;
    private readonly HardcoreModeSwitch _mode = new();
    private sealed record LootCandidate(double Expires, double? FirstSeenDead = null);

    public override string Name => "Hardcore - Balance Questing";
    protected override bool StopWhenQuestOrderCompletes => false;
    protected virtual bool StartsInExperienceMode => false;
    internal virtual HardcoreMode InitialMode => StartsInExperienceMode ? HardcoreMode.NeutralExperience : HardcoreMode.Questing;
    private bool ExperienceOnly => _mode.Current == HardcoreMode.NeutralExperience;
    private bool UsePlayerbotsQuestPlanner => _mode.Current == HardcoreMode.PlayerbotsQuesting;
    private int LevelLimit => UsePlayerbotsQuestPlanner ? _options.PlayerbotsStopLevel : _options.StopLevel;
    private bool AllowsExperienceGrind => UsePlayerbotsQuestPlanner
        ? _options.EnablePlayerbotsGrinding : _options.EnableNeutralExperience && _options.AllowNeutralPulls;
    public override Composite Root => _root ??= new PreemptiveRoot(TickGuarded, new PrioritySelector(
        new Decorator(_ => ExperienceOnly, new PrioritySelector(Grind.LevelBot.CreateLootBehavior(), Grind.LevelBot.CreateVendorBehavior(AllowStockSelling))),
        new Decorator(_ => !ExperienceOnly, CreateHardcoreQuestActions(AllowStockSelling))));

    private bool AllowStockSelling() => !_bagSaleBudget.Deferred;

    internal void QueueMode(HardcoreQuestBot selection)
    {
        _mode.Request(selection.InitialMode);
        Logging.Write("[Hardcore] Queued {0} after the current action", selection.Name);
    }

    public override void Start()
    {
        if (!StyxWoW.IsInWorld || StyxWoW.Me is not { Class: WoWClass.Druid } player ||
            ((player.Dead || player.IsGhost) && InitialMode != HardcoreMode.PlayerbotsQuesting))
            throw new HonorbuddyUnableToStartException("Start in the world on a Druid. Corpse recovery requires Playerbots Questing.");
        if (PluginManager.Plugins?.Any(p => p.Enabled) == true)
            throw new HonorbuddyUnableToStartException("Disable all other plugins before starting Hardcore mode.");
        _outerProfile = ProfileManager.CurrentOuterProfile;
        _mode.Reset(InitialMode);
        _profileHotspots = HardcoreSettings.CheckProfile(_outerProfile?.FilePath, StyxWoW.Me.MapId, out var catalog, out _grindWaypoints);
        _experienceGoal = null;
        _visitedExperienceHotspots.Clear();
        _blockedExperienceHotspots.Clear();
        _nextExperienceWaypointScan = 0;
        _options = HardcoreSettings.Load();
        LoadManualRoad();
        ResetTravel();
        _questRouteRetry = null;
        _nextRouteReport = 0;
        ResetCapitalSale();
        _unavailableDatabaseMerchants.Clear();
        _merchantRouteBackoff.Clear();
        _lastBags = null;
        _nextBagSnapshot = 0;
        _detourExchange = _options.EnableDecisionsDetours ? new(System.IO.Path.Combine(Logging.ApplicationPath, "Hardcore")) : null;
        _book = _options.LoadBook();
        _combat = new FightPolicy(_options.StopLevel);
        _scene = new();
        _corpseRecovery = null;
        ClearWorldTravel();
        _worldTravelBackoff.Clear();
        _taxiBoardBy = _nextTaxiAttempt = 0;
        _wasOnTaxi = false;
        _jumpTrial = null;
        _slopeTrial = null;
        _nextSlopeTrial = 0;
        _lastBodyCheck = null;
        TrackCombatHealth(false);
        _hotspotArea = null;
        _breadcrumbs.Clear(); _pullBackoff.Clear(); _whispers.Clear(); _replied.Clear(); _replyUntil.Clear(); _herbTriedUntil.Clear();
        _nextReply = _nextExperienceScan = 0;
        _rootTarget = _pendingPull = _repositionTarget = _openerTarget = 0; _rootTries = 0;
        _pullProgress.Reset();
        _castingPositionHold.Reset();
        _nextCast = _lastReport = _blockedSince = _pullExpires = _stompUntil = 0;
        _nextTravelJump = _scene.Now + 45;
        _lastStatus = ""; _paused = _fresh = _directApproved = false;
        _gameReadFailures = 0;
        _worldLoadDeadline = 0;
        _reloadWorldProfile = false;
        ResetTownTraining();
        ResetEquipmentCheck();
        ResetReadyTurnIn();
        _recentLoot.Clear();
        _prioritizedLoot = 0;
        base.Start();
        LoadQuestCatalog(catalog);
        if (_options.EnableLevelingDecisions && !UsePlayerbotsQuestPlanner) StartLevelingAdvisor();
        WoWChat.Whisper += OnWhisper;
        Targeting.Instance.WeighTargetsFilter += RemoveUnavailableTargets;
        Active = this;
        try
        {
            using var assembly = File.OpenRead(typeof(HardcoreQuestBot).Assembly.Location);
            Logging.Write("[HardcoreBuild] SHA256 {0}", Convert.ToHexString(SHA256.HashData(assembly)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Logging.WriteDebug("[HardcoreBuild] unable to read assembly: {0}", ex.GetType().Name); }
        Logging.Write("[Hardcore] Starting with {0} measured contacts. No death recovery. Outside quests only.", _book.Samples.Count);
    }

    public override void Stop()
    {
        StopLevelingAdvisor();
        WoWChat.Whisper -= OnWhisper;
        Targeting.Instance.WeighTargetsFilter -= RemoveUnavailableTargets;
        try { if (StyxWoW.IsInWorld) WoWMovement.MoveStop(); }
        finally { if (Active == this) Active = null; base.Stop(); }
    }

    public override void Pulse() => Navigator.PathPrecision = 2;

    public override void OnPaused() { ResetTravel(); _paused = true; _fresh = false; if (StyxWoW.IsInWorld) WoWMovement.MoveStop(); }
    public override void OnResumed() { _paused = false; _breadcrumbs.Clear(); _pullBackoff.Clear(); _hotspotArea = null; _repositionTarget = _openerTarget = 0; }

    private void OnWhisper(WoWChat.ChatWhisperEventArgs message)
    {
        // Only expose the sender in the bot log; the message body stays in game.
        if (!string.IsNullOrWhiteSpace(message.Author)) _whispers.Enqueue(message.Author);
    }

    private void HandleWhisper()
    {
        for (int n = 0; n < 4 && _whispers.TryDequeue(out var sender); n++)
        {
            Logging.Write("[Hardcore] PM from {0}; see in-game chat.", sender);
            if (!_replied.Contains(sender) && _options.WhisperAutoReplyTo.Contains(sender, StringComparer.OrdinalIgnoreCase))
                _replyUntil[sender] = _scene.Now + 90;
        }
        if (_scene.Busy || _scene.Me.IsCasting || _scene.Now < _nextReply || _options.WhisperText.Length is < 1 or > 200) return;
        foreach (var (sender, expires) in _replyUntil.ToArray())
        {
            _replyUntil.Remove(sender);
            if (expires < _scene.Now || !_replied.Add(sender)) continue;
            WoWChat.SendChatMessage(_options.WhisperText, ChatType.WhisperTo, sender);
            _nextReply = _scene.Now + 15;
            break;
        }
    }

    private RunStatus TickGuarded()
    {
        try
        {
            var result = TickHardcore();
            if (_fresh) _gameReadFailures = 0;
            return result;
        }
        catch (Exception ex)
        {
            Logging.WriteException(ex);
            return RecheckAfterGameError(ex.GetType().Name);
        }
    }

    private RunStatus RecheckAfterGameError(string detail)
    {
        _fresh = false;
        if (++_gameReadFailures >= 3) return Halt($"game state unavailable after three reads ({detail})");
        try { if (StyxWoW.IsInWorld) WoWMovement.MoveStop(); }
        catch (Exception ex) { Logging.WriteException(ex); }
        Status($"temporary game state error ({detail}); rechecking ({_gameReadFailures}/3)");
        return RunStatus.Success;
    }

    private RunStatus TickHardcore()
    {
        _fresh = false;
        if (_paused) return RunStatus.Success;
        if (UsePlayerbotsQuestPlanner && !StyxWoW.IsInWorld)
        {
            if (_worldLoadDeadline == 0) _worldLoadDeadline = _scene.Now + 45;
            if (_scene.Now >= _worldLoadDeadline) return Halt("game world did not return after loading");
            Status("waiting for the game world to load");
            return RunStatus.Success;
        }
        if (!_scene.Read()) return RecheckAfterGameError("game state unreadable");
        var me = _scene.Me;
        _fresh = true;
        _worldLoadDeadline = 0;
        if (_scene.ChangedMap && _outerProfile?.ContinentId == -1) _reloadWorldProfile = true;
        if (_scene.ChangedMap) { ResetTravel(); ResetCapitalSale(); _unavailableDatabaseMerchants.Clear(); _merchantRouteBackoff.Clear(); _breadcrumbs.Clear(); _pullBackoff.Clear(); _recentLoot.Clear(); _hotspotArea = null; _jumpTrial = null; _slopeTrial = null; _lastBodyCheck = null; _pendingPull = _repositionTarget = _openerTarget = _prioritizedLoot = 0; }
        if (me.Dead || me.IsGhost)
        {
            ClearWorldTravel();
            return UsePlayerbotsQuestPlanner ? RecoverAtCorpse() : Halt("death: no release or resurrection");
        }
        if (_corpseRecovery != null)
        {
            _corpseRecovery = null;
            ResetTravel();
            _combat = new FightPolicy(_options.StopLevel);
            Status("resurrected at corpse; resuming leveling");
            return RunStatus.Success;
        }
        if (UsePlayerbotsQuestPlanner && ObserveLevelingTaxi())
        {
            if (_worldTravel is { } travel) travel.ProgressAt = _scene.Now;
            return RunStatus.Success;
        }
        if (UsePlayerbotsQuestPlanner && TickMammothDelivery() is { } mammothStatus) return mammothStatus;
        if (me.IsInInstance || me.IsSwimming) return Halt("unsupported terrain/transport");
        if (_worldTravel != null && (me.IsOnTransport || me.MapId != _worldTravel.Route.SourceMap))
            return TickWorldTravel();
        if (me.IsOnTransport || me.IsFlying)
            return Halt("unsupported terrain/transport");
        if (!ReferenceEquals(_outerProfile, ProfileManager.CurrentOuterProfile) || _reloadWorldProfile)
        {
            try
            {
                _profileHotspots = HardcoreSettings.CheckProfile(ProfileManager.CurrentOuterProfile?.FilePath, me.MapId, out var catalog, out _grindWaypoints);
                ResetReadyTurnIn();
                LoadQuestCatalog(catalog);
                _reloadWorldProfile = false;
            }
            catch (Exception e) { return Halt(e.Message); }
            _outerProfile = ProfileManager.CurrentOuterProfile;
            _experienceGoal = null;
            _visitedExperienceHotspots.Clear();
            _blockedExperienceHotspots.Clear();
            _nextExperienceWaypointScan = 0;
        }
        HandleWhisper();
        bool busy = _scene.Busy;
        if (ApplyQueuedMode(busy))
        {
            if (!UsePlayerbotsQuestPlanner) ClearWorldTravel();
            return RunStatus.Success;
        }
        ObserveJumpLanding();
        ObserveSlopeStep();
        if (!busy) ConfirmTownTraining();
        LogInventory();
        TrackCombatHealth(busy);
        if (busy) { ResetTravel(); _blockedSince = 0; _repositionTarget = _openerTarget = 0; }
        else _castingPositionHold.Reset();
        if (!busy && !me.IsFalling && Clear([new(HardcoreTelemetry.XY(me.Location), 0)], NoTarget))
        {
            if (_breadcrumbs.Count == 0 || _breadcrumbs[^1].Distance(me.Location) >= 4)
            {
                _breadcrumbs.Add(me.Location);
                if (_breadcrumbs.Count > 20) _breadcrumbs.RemoveAt(0);
            }
        }
        if (_pendingPull == 0 && _scene.TryObserve() is { } sample && _book.Add(sample))
        {
            try { _options.Save(_book); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            { Logging.WriteException(ex); }
            Logging.Write("[Hardcore] passive sample NPC {0}, level delta {1}: {2:0.0} -> {3:0.0} yd",
                sample.Entry, sample.LevelDelta, sample.Clear, sample.Alert);
        }
        if (_pendingPull != 0 && (_scene.Engaged.Any(u => u.Guid == _pendingPull) || GetUnit(_pendingPull) is { Dead: true })) _pendingPull = 0;
        if (!busy && LeaveSoloFeralForm()) return RunStatus.Success;
        if (!busy && _pendingPull != 0)
        {
            if (me.IsCasting) return RunStatus.Success;
            if (_scene.Now < _pullExpires)
            {
                if (GetUnit(_pendingPull) is { IsValid: true, Dead: false } followup && AssessPull(followup) == null)
                    Attack(followup, busy: false, followup: true);
                return RunStatus.Success;
            }
            var missed = _pendingPull;
            _pendingPull = 0;
            DeferPull(missed, "opening cast did not start combat");
            return RunStatus.Success;
        }
        if (!busy && TryEquipCarriedBag()) return RunStatus.Success;
        if (!busy && (_scene.Me.FreeNormalBagSlots < 2 || _capitalVendor != 0 || _bagVendor != null))
        {
            if (me.FreeNormalBagSlots < 2 && TryWearUpgrade(allowTurnIn: true)) return RunStatus.Success;
            if (TryCapitalSale()) return RunStatus.Success;
        }
        bool waitingForBagSpace = _bagSaleBudget.WaitForSpace;
        if (!busy && !waitingForBagSpace && PrioritizeLoot() is { } lootStatus) return lootStatus;
        var target = !busy && !waitingForBagSpace && BotPoi.Current.Type == PoiType.Kill ? BotPoi.Current.AsObject as WoWUnit : null;
        if (!busy && !waitingForBagSpace && BotPoi.Current.Type == PoiType.Kill && (target is not { IsValid: true } || target.Dead))
        {
            BotPoi.Clear("Hardcore: objective target is no longer available");
            target = null;
        }
        var pullBlock = target == null ? null : AssessPull(target);
        var threats = _scene.Engaged.Select(Inspect).ToArray();
        double health = me.HealthPercent;
        WoWSpell? heal = null;
        if (threats is [{ Unsafe: false }])
        {
            heal = AffordableSpell(8936) ?? AffordableSpell(5185);
            if (heal == null && AffordableSpell(774) is { } hot && !me.HasAura(hot.Name)) heal = hot;
        }
        WoWPoint? emergencyExit = heal == null && health <= FightOutlook.DangerHealth && threats is [{ Unsafe: false } single]
            ? EscapePoint(new HashSet<ulong> { single.Guid })
            : null;
        var frame = new FightFrame(true, me.Level, busy, health, me.ManaPercent, threats,
            target?.Guid, target != null && pullBlock == null, _scene.Now, threats.Length == 2 && AffordableSpell(339) != null,
            heal != null && health < 100, _pendingPull != 0 && _scene.Now < _pullExpires + .9 &&
            GetUnit(_pendingPull) is { IsValid: true, Dead: false },
            _healthLossPerSecond, heal?.CastTime ?? 0, StyxWoW.WoWClient.Latency,
            _scene.Engaged.Length == 0 ? null : _scene.Engaged.Min(unit => unit.Distance), emergencyExit.HasValue);
        var choice = _combat.Decide(frame, LevelLimit);
        LogCombatSnapshot(frame, choice);
        switch (choice.Action)
        {
            case CombatAction.YieldToQuest:
                if (waitingForBagSpace) return RunStatus.Success;
                if (_taxiBoardBy > 0 && BotPoi.Current.Type == PoiType.Fly) return RunStatus.Failure;
                if (_worldTravel != null) return TickWorldTravel();
                if (Buff()) return RunStatus.Success;
                if (!ExperienceOnly && TryDeferCatalogGoal()) return RunStatus.Success;
                if (!ExperienceOnly && !_zoneRoute && Quest.QuestState.Instance.Order.CurrentNode == null && TryPrepareReadyTurnIn()) return RunStatus.Success;
                if (TryWearUpgrade()) return RunStatus.Success;
                if (CurrentDecisionsPriority() == "check_class_training" && TryQueueTownTraining()) return RunStatus.Success;
                if (me.FreeNormalBagSlots >= 2 && TryCapitalSale()) return RunStatus.Success;
                if (TryQueueTownTraining()) return RunStatus.Success;
                if (ExperienceOnly && ContinueExperienceAfterProfile()) return RunStatus.Success;
                if (!ExperienceOnly && Quest.QuestState.Instance.Order.CurrentNode == null && BotPoi.Current.Type == PoiType.None)
                {
                    if (TryPrepareCatalogQuest()) return RunStatus.Success;
                    Status(_catalog.Length > 0 ? "waiting for a suitable active or offered catalog quest" :
                        "quest profile complete; watching for verified quest turn-ins");
                }
                _rootTries = 0;
                if (!me.IsMoving && !me.IsCasting && TryHerb()) return RunStatus.Success;
                return RunStatus.Failure;
            case CombatAction.RepositionOrReselect:
                if (target != null && pullBlock != null) RepositionOrReselect(target, pullBlock);
                return RunStatus.Success;
            case CombatAction.AwaitContact:
                if (me.IsMoving) WoWMovement.MoveStop();
                Status(choice.Reason);
                return RunStatus.Success;
            case CombatAction.Recover:
                WoWMovement.MoveStop();
                if (TryRefreshment()) return RunStatus.Success;
                if (TryDruidRecovery()) return RunStatus.Success;
                if (!me.IsCasting && me.HealthPercent < 90 && me.ManaPercent >= 25)
                    Cast(5185, me);
                Status("recovering health/mana");
                break;
            case CombatAction.Attack:
                if (GetUnit(choice.Target) is { } focus) Attack(focus, busy, healReserve: heal?.PowerCost ?? 0);
                break;
            case CombatAction.Heal:
                if (heal != null && GetUnit(choice.Target) is { } enemy) HealInCombat(enemy, heal);
                break;
            case CombatAction.Finish:
                if (GetUnit(choice.Target) is { } wounded) Attack(wounded, busy, finish: true);
                break;
            case CombatAction.Root:
                if (!LeaveSoloFeralForm() && GetUnit(choice.Target) is { } add) RootAdd(add);
                break;
            case CombatAction.Retreat:
                ExecuteRetreat(choice.Reason, emergencyExit);
                break;
            case CombatAction.Defend:
                Status(choice.Reason);
                DefendInPlace();
                break;
            case CombatAction.Stop:
                return Halt(choice.Reason);
        }
        return RunStatus.Success;
    }

    private bool ApplyQueuedMode(bool busy)
    {
        bool usedPlayerbotsPlanner = UsePlayerbotsQuestPlanner;
        if (!_mode.Pending || busy || _pendingPull != 0 || _capitalVendor != 0 || _bagVendor != null ||
            _scene.Me.IsCasting || _scene.Me.IsFalling ||
            BotPoi.Current.Type is PoiType.Loot or PoiType.Sell or PoiType.Train or PoiType.Fly ||
            QuestFrame.Instance.IsVisible || GossipFrame.Instance.IsVisible || MerchantFrame.Instance.IsVisible ||
            TrainerFrame.Instance.IsVisible || !_mode.Apply(ready: true)) return false;
        WoWMovement.MoveStop();
        BotPoi.Clear("Hardcore: changing active mode");
        ResetTravel();
        _questRouteRetry = null;
        _slopeTrial = null;
        ResetReadyTurnIn();
        _experienceGoal = null;
        _repositionTarget = _openerTarget = 0;
        _blockedSince = 0;
        if (_options.EnableLevelingDecisions && usedPlayerbotsPlanner != UsePlayerbotsQuestPlanner)
        {
            if (UsePlayerbotsQuestPlanner) StopLevelingAdvisor();
            else StartLevelingAdvisor();
        }
        Status(_mode.Current switch
        {
            HardcoreMode.PlayerbotsQuesting => "switched to Playerbots Questing",
            HardcoreMode.NeutralExperience => "switched to Neutral Experience",
            _ => "switched to Balance Questing"
        });
        return true;
    }

    private WoWUnit? GetUnit(ulong? guid) => guid.HasValue ? ObjectManager.GetObjectByGuid<WoWUnit>(guid.Value) : null;
    private bool SafeTarget(WoWUnit unit) => unit is not WoWPlayer && unit.Level is > 0 &&
        unit.Level <= _scene.Me.Level + 1 && unit.Attackable && !unit.Elite && !unit.IsFriendly &&
        !_options.NeverPullEntries.Contains(unit.Entry);

    private bool TrySelectExperienceTarget()
    {
        if (!AllowsExperienceGrind || !_fresh || _paused || _scene.Busy ||
            BotPoi.Current.Type != PoiType.None || _scene.Now < _nextExperienceScan) return false;
        var me = _scene.Me;
        if (me.Level >= LevelLimit || me.HealthPercent < 90 || me.ManaPercent < 65 || me.IsCasting ||
            me.IsFalling || me.IsResting || TravelStep.IsCapital(me.ZoneId) || LootTargeting.Instance.FirstObject != null) return false;
        _nextExperienceScan = _scene.Now + 1;
        var maxDistance = UsePlayerbotsQuestPlanner ? 60 : 29;
        var candidates = _scene.PotentialAssistants.Where(unit => unit.Distance >= 6 && unit.Distance <= maxDistance &&
            (unit.IsNeutral ? _options.AllowNeutralPulls && !unit.IsHostile : UsePlayerbotsQuestPlanner && unit.IsHostile) &&
            !unit.Elite && !unit.IsPet && !unit.IsCritter &&
            !unit.IsQuestGiver && !unit.IsVendor && !unit.IsTrainer &&
            unit.CreatureType is not (WoWCreatureType.Totem or WoWCreatureType.NonCombatPet or WoWCreatureType.GasCloud) &&
            ExperienceTarget.Eligible(me.Level, me.MaxHealth, unit.Level, unit.MaxHealth, _mode.Current));
        var target = candidates.OrderBy(unit => unit.Distance > 29).ThenBy(unit => unit.IsHostile)
            .ThenBy(unit => unit.Level).ThenBy(unit => unit.Distance).Take(8)
            .FirstOrDefault(unit => AssessPull(unit) switch
            {
                null => true,
                { Movement: PullMovement.Approach } when UsePlayerbotsQuestPlanner => TryStep(CastingApproachPoint(unit), NoTarget, out _),
                _ => false
            });
        if (target == null) return false;
        BotPoi.Current = new BotPoi(target, PoiType.Kill);
        Status($"selecting {(target.IsNeutral ? "neutral" : "hostile")} experience target NPC {target.Entry}, level {target.Level}, {target.Distance:0.0} yd");
        return true;
    }

    private bool ContinueExperienceAfterProfile(bool waitWhenEmpty = true)
    {
        if (!AllowsExperienceGrind || BotPoi.Current.Type != PoiType.None) return false;
        if (TrySelectExperienceTarget()) return true;
        var me = _scene.Me;
        if (_outerProfile?.ContinentId != -1 && _outerProfile?.ContinentId != me.MapId) return false;
        if (_grindWaypoints.Length != 0 && _experienceBracket != (me.ZoneId, me.Level))
        {
            _experienceBracket = (me.ZoneId, me.Level);
            _experienceGoal = null;
            _visitedExperienceHotspots.Clear();
        }
        var here = me.Location;
        if (_experienceGoal is { } reached && here.Distance(reached) <= 4)
        {
            _visitedExperienceHotspots.Add(reached);
            _experienceGoal = null;
        }
        if (_experienceGoal == null)
        {
            bool rescan = TryApplyDecisionsRecovery("rescan_neutral_xp");
            if (!rescan && _scene.Now < _nextExperienceWaypointScan) return waitWhenEmpty;
            _nextExperienceWaypointScan = _scene.Now + 2;
            var preferred = _grindWaypoints.Where(w => w.Zone == me.ZoneId && w.MinLevel <= me.Level && me.Level <= w.MaxLevel)
                .Select(w => w.Point).ToHashSet();
            var nearby = preferred.Concat(_profileHotspots).Distinct().Where(point =>
                _blockedExperienceHotspots.GetValueOrDefault(point) <= _scene.Now && here.Distance(point) is > 4 and <= 280).ToArray();
            if (nearby.Length > 0 && nearby.All(_visitedExperienceHotspots.Contains))
                _visitedExperienceHotspots.ExceptWith(nearby);
            foreach (var point in nearby.Where(p => !_visitedExperienceHotspots.Contains(p))
                         .OrderByDescending(preferred.Contains).ThenBy(here.DistanceSqr).Take(rescan ? 9 : 5))
            {
                if (!TryStep(point, NoTarget, out _)) continue;
                _experienceGoal = point;
                Status($"moving to a verified neutral experience hotspot at {point}");
                break;
            }
        }
        if (_experienceGoal is not { } goal)
        {
            if (!waitWhenEmpty) return false;
            WoWMovement.MoveStop();
            Status("no verified neutral experience target or hotspot; checking the area again");
            return true;
        }
        RequestMove(goal, 4);
        return true;
    }

    private Threat Inspect(WoWUnit unit)
    {
        var auras = unit.GetAllAuras();
        double rootsLeft = auras.Where(a => a.CreatorGuid == _scene.Me.Guid &&
            a.Spell?.SpellEffects.Any(e => e?.AuraType == WoWApplyAuraType.ModRoot) == true)
            .Select(a => a.TimeLeft.TotalSeconds).DefaultIfEmpty().Max();
        bool dotted = auras.Any(a => a.IsHarmful && (a.Spell == null || a.Spell.SpellEffects.Any(e => e?.AuraType is
            WoWApplyAuraType.PeriodicDamage or WoWApplyAuraType.PeriodicDamagePercent or WoWApplyAuraType.PeriodicLeech)));
        bool finishingRange = unit.Level <= _scene.Me.Level && unit.HealthPercent <= 15 &&
            unit.Distance <= 29 && unit.InLineOfSpellSight;
        return new(unit.Guid, !dotted && _options.RootableMeleeEntries.Contains(unit.Entry), rootsLeft,
            !SafeTarget(unit), unit.HealthPercent, finishingRange, unit.IsWithinMeleeRange, _scene.WasHostile(unit));
    }

    private void RootAdd(WoWUnit add)
    {
        if (_rootTarget != add.Guid) { _rootTarget = add.Guid; _rootTries = 0; }
        Status($"controlling add {add.Entry}");
        if (_scene.Me.IsAutoAttacking) Lua.DoString("StopAttack()");
        if (_scene.Me.IsCasting)
        {
            if (_scene.Me.Casting != Known(339)?.Id)
            {
                Lua.DoString("SpellStopCasting(); StopAttack()");
                _nextCast = _scene.Now;
            }
            return;
        }
        if (_scene.Now < _nextCast) return;
        WoWMovement.MoveStop();
        if (_rootTries >= 2 || Known(339) == null || add.Distance > 29 || !add.InLineOfSpellSight)
        { Retreat("cannot confirm roots on the add"); return; }
        if (Cast(339, add)) _rootTries++;
    }

    private void RemoveUnavailableTargets(List<Targeting.TargetPriority> units)
    {
        bool hunting = _scene.Me != null && !_scene.Busy;
        units.RemoveAll(target => target.Object is not WoWUnit { IsValid: true, Dead: false } unit ||
            (hunting ? !CanChooseQuestMob(unit) : _pullBackoff.Contains(unit.Guid, _scene.Now)));
    }

    internal bool CanChooseQuestMob(WoWUnit unit) => _scene.Me is { } me &&
        unit is { IsValid: true, Dead: false } && !unit.TaggedByOther && SafeTarget(unit) &&
        (_options.AllowNeutralPulls || !unit.IsNeutral) &&
        _pullBackoff.CanHunt(unit.Guid, _scene.Now, me.Level, me.MaxHealth, unit.Level, unit.MaxHealth, _mode.Current);

    private RunStatus? PrioritizeLoot()
    {
        var me = _scene.Me;
        if (!LootTargeting.LootMobs || me.Level >= LevelLimit || me.IsCasting || me.IsFalling || me.HealthPercent < 65) return null;
        var position = HardcoreTelemetry.XY(me.Location);
        if (_prioritizedLoot != 0)
        {
            if (BotPoi.Current.Type == PoiType.Loot && BotPoi.Current.Guid == _prioritizedLoot && _scene.Now < _lootUntil &&
                Clear([new(position, 0), new(position, 1)], NoTarget)) return RunStatus.Failure;
            _recentLoot.Remove(_prioritizedLoot);
            _prioritizedLoot = 0;
        }

        bool Eligible(WoWUnit corpse) => corpse is { IsValid: true, Dead: true, CanLoot: true } &&
            (corpse.KilledByMe || (_recentLoot.ContainsKey(corpse.Guid) && !corpse.TaggedByOther)) &&
            corpse.Distance <= LootTargeting.LootRadius && !Blacklist.Contains(corpse.Guid);
        var corpse = FindRecentCorpse(position, out bool waiting) ?? BotPoi.Current.AsObject as WoWUnit;
        if (waiting) return RunStatus.Success;
        if (corpse == null || !Eligible(corpse)) corpse = LootTargeting.Instance.LootingList.OfType<WoWUnit>().FirstOrDefault(Eligible);
        if (corpse == null) return null;
        if (!Grind.LevelBot.CanLoot())
        {
            Status($"cannot pick up NPC {corpse.Entry} loot: {me.FreeNormalBagSlots} free bag slots");
            return null;
        }
        bool reachable = corpse.WithinInteractRange ? Clear([new(position, 0), new(position, 1)], NoTarget) :
            TryStep(corpse.Location, NoTarget, out _);
        if (!reachable)
        {
            Status($"deferring NPC {corpse.Entry} loot until the approach is clear");
            return null;
        }
        if (BotPoi.Current.Type != PoiType.Loot || BotPoi.Current.Guid != corpse.Guid)
        {
            BotPoi.Current = new BotPoi(corpse, PoiType.Loot);
            _prioritizedLoot = corpse.Guid;
            _lootUntil = _scene.Now + 8;
            Status($"prioritizing owned loot from NPC {corpse.Entry}");
        }
        return RunStatus.Failure;
    }

    private WoWUnit? FindRecentCorpse(Vector2 position, out bool waiting)
    {
        waiting = false;
        double now = _scene.Now;
        foreach (var (guid, candidate) in _recentLoot.ToArray())
        {
            if (now >= candidate.Expires) { _recentLoot.Remove(guid); continue; }
            if (GetUnit(guid) is not { IsValid: true, Dead: true } corpse || corpse.Distance > LootTargeting.LootRadius) continue;
            if (corpse.TaggedByOther && !corpse.KilledByMe)
            {
                _recentLoot.Remove(guid);
                Status($"NPC {corpse.Entry} corpse is tagged by another player");
                continue;
            }
            if (corpse.CanLoot) { waiting = false; return corpse; }
            double firstSeen = candidate.FirstSeenDead ?? now;
            if (!candidate.FirstSeenDead.HasValue) _recentLoot[guid] = candidate with { FirstSeenDead = firstSeen };
            if (now - firstSeen >= 1.25)
            {
                _recentLoot.Remove(guid);
                Status($"NPC {corpse.Entry} corpse has no available loot (owned tag: {corpse.KilledByMe})");
                continue;
            }
            waiting |= Clear([new(position, 0), new(position, 1.25)], NoTarget);
        }
        if (waiting) WoWMovement.MoveStop();
        return null;
    }

    private void DeferPull(ulong guid, string reason)
    {
        _pullBackoff.Defer(guid, _scene.Now);
        if (_pendingPull == guid) _pendingPull = 0;
        WoWMovement.MoveStop();
        if (BotPoi.Current.Type == PoiType.Kill && BotPoi.Current.Guid == guid)
            BotPoi.Clear("Hardcore: selecting another quest target");
        _repositionTarget = _openerTarget = 0;
        _blockedSince = 0;
        Status($"skipping pull for 25s: {reason}; selecting another quest target or hotspot");
    }

    private enum PullMovement { None, Approach, FallBack }
    private sealed record PullVeto(string Reason, PullMovement Movement = PullMovement.None);

    private PullVeto? AssessPull(WoWUnit unit)
    {
        if (_pullBackoff.Contains(unit.Guid, _scene.Now)) return new("target is deferred");
        if (!_options.AllowNeutralPulls && unit.IsNeutral) return new("neutral pulls are disabled");
        if (!SafeTarget(unit)) return new("target is unsafe, prohibited, or too high-level");
        var me = _scene.Me;
        var mode = _mode.Current;
        if (!PullPolicy.AllowsTarget(mode, me.Level, me.MaxHealth, unit.Level, unit.MaxHealth))
            return new($"NPC {unit.Entry} is outside the target limits for {mode} (level {unit.Level}, max HP {unit.MaxHealth})");
        if (!unit.GetCachedInfo(out var creature) || creature.Rank != (int)WoWUnitClassificationType.Normal)
            return new("target has no confirmed normal creature rank");
        if (unit.TaggedByOther) return new("target is tagged by someone else");
        if (!Navigator.IsNavigatorLoaded) return new("navigation is unavailable");
        if (_scene.Engaged.Length > 0) return new("another enemy is already engaged");
        if (unit.Distance < 6 && PullPolicy.RequiresRetreatStep(mode))
            return new($"target is too close ({unit.Distance:0.0} yd)", PullMovement.FallBack);
        if (SocialAggro.Find(HardcoreTelemetry.ReadSocialMob(unit), _scene.SocialMobs,
                me.MapId, _options.ConfirmedAssistLinks) is { } risk)
        {
            var chain = string.Join(" -> ", risk.Path.Take(6));
            if (risk.Path.Count > 6) chain += " -> ...";
            return new($"possible social aggro (+{risk.Additional}): {chain}");
        }
        if (unit.Distance > 29) return new("out of range", PullMovement.Approach);
        if (!unit.InLineOfSpellSight) return new("target is outside spell line of sight");
        var ignored = new HashSet<ulong> { unit.Guid };
        var pos = HardcoreTelemetry.XY(me.Location);
        var blocker = Corridor.Blocker([new(pos, 0), new(pos, 2)], _scene.Tracks,
            _book, me.MapId, me.Level, ignored, _options.UnknownRadius);
        if (PullPolicy.AllowsCastingPosition(mode, blocker.HasValue, () => EscapePoint(ignored, unit).HasValue)) return null;
        if (blocker is { } guid)
        {
            var mob = _scene.Tracks.First(t => t.Guid == guid);
            return new($"patrol NPC {mob.Entry} threatens the casting position");
        }
        return new("no verified local retreat step");
    }

    private void RepositionOrReselect(WoWUnit target, PullVeto veto)
    {
        _openerTarget = 0;
        var reason = veto.Reason;
        if (veto.Movement != PullMovement.None)
        {
            if (_scene.Me.IsCasting || _scene.Me.IsFalling) { _pullProgress.Reset(); return; }
            if (_repositionTarget != target.Guid)
            {
                _repositionTarget = target.Guid;
                _pullProgress.Reset();
            }
            var start = _scene.Me.Location;
            if (_pullProgress.Stalled(new(start.X, start.Y, start.Z), _scene.Now))
                reason += "; repositioning stalled";
            else if (veto.Movement == PullMovement.Approach && TryApproach(target))
            {
                Status($"approaching casting range for NPC {target.Entry}");
                return;
            }
            else if (veto.Movement == PullMovement.FallBack && EscapePoint(new HashSet<ulong> { target.Guid }, target) is { } step &&
                MoveVerifiedStep(step, allowJump: false))
            {
                Status($"stepping back from NPC {target.Entry} to regain casting range");
                return;
            }
            else reason += veto.Movement == PullMovement.Approach ? $"; approach rejected: {_movementBlock}" : "; no verified step back";
        }
        DeferPull(target.Guid, $"NPC {target.Entry}: {reason}");
    }

    private WoWPoint CastingApproachPoint(WoWUnit target)
    {
        var loc = _scene.Me.Location;
        var delta = loc - target.Location;
        return target.Location + delta * (27f / (float)target.Distance);
    }

    private bool TryApproach(WoWUnit target)
    {
        if (!StepTo(CastingApproachPoint(target), NoTarget, trace: true, allowJump: false)) return false;
        _blockedSince = 0;
        return true;
    }

    private WoWSpell? Known(int spell)
    {
        string name = WoWSpell.FromId(spell).Name;
        return _scene.Me.KnownSpells.Where(s => s.Id == spell || (!string.IsNullOrEmpty(name) && s.Name == name))
            .OrderByDescending(s => s.Level).ThenByDescending(s => s.Id).FirstOrDefault();
    }

    private WoWSpell? AffordableSpell(int baseSpell) => Known(baseSpell) is { } spell &&
        (spell.PowerCost <= _scene.Me.CurrentMana || (_scene.Me.IsCasting && _scene.Me.Casting == spell.Id)) &&
        CanCompleteCast(spell) ? spell : null;

    private bool Cast(int baseSpell, WoWUnit target) => Known(baseSpell) is { } spell && Cast(spell, target);

    private bool Cast(WoWSpell spell, WoWUnit target)
    {
        var me = _scene.Me;
        if (_scene.Now < _nextCast || me.IsCasting || SpellManager.GlobalCooldown) return false;
        if (_scene.Busy && !CanCompleteCast(spell)) return false;
        if (!CastReadiness.CanBegin(spell.CastTime, me.IsMoving, me.IsFalling, WoWMovement.ClickToMoveInfo.IsClickMoving))
        {
            WoWMovement.MoveStop();
            return false;
        }
        if (!SpellManager.CanCast(spell, target, target.Guid != me.Guid, true, false)) return false;
        if (target.Guid != me.Guid) target.Face();
        if (!SpellManager.Cast(spell, target)) return false;
        _nextCast = _scene.Now + CastReadiness.AcknowledgementSeconds(StyxWoW.WoWClient.Latency);
        _lastCastEndsBy = _nextCast + spell.CastTime / 1000.0;
        return true;
    }

    private void HealInCombat(WoWUnit enemy, WoWSpell heal)
    {
        var me = _scene.Me;
        if (me.IsCasting) return;
        if (LeaveSoloFeralForm()) return;
        TryMelee(enemy);
        if (_scene.Now < _nextCast || SpellManager.GlobalCooldown) return;
        if (!CastReadiness.CanBegin(heal.CastTime, me.IsMoving, me.IsFalling, WoWMovement.ClickToMoveInfo.IsClickMoving))
        {
            WoWMovement.MoveStop();
            return;
        }
        if (Cast(heal, me)) Status($"healing in single combat with {heal.Name} (health {me.HealthPercent:0}%, mana {me.ManaPercent:0}%)");
        else Attack(enemy, busy: true, healReserve: heal.PowerCost);
    }

    private bool Buff()
    {
        if (QuestFrame.Instance.IsVisible || GossipFrame.Instance.IsVisible || MerchantFrame.Instance.IsVisible ||
            TrainerFrame.Instance.IsVisible || !CanUseDruidSupport()) return false;
        var auras = _scene.Me.GetAllAuras();
        if (auras.Any(aura => Styx.Logic.Inventory.Consumable.IsRefreshmentEffect(aura.Name))) return false;
        return TryDruidDispel(auras) ||
               !auras.Any(aura => aura.SpellId is 21849 or 21850) && TryDruidSupportSpell(MarkOfTheWild, auras) ||
               TryDruidSupportSpell(Thorns, auras);
    }

    private bool TryHerb()
    {
        var player = _scene.Me;
        if (!_options.EnableHerbalism || BotPoi.Current.Type != PoiType.None || player.GetSkill(182) is not { CurrentValue: > 0 } skill)
            return false;
        var herb = ObjectManager.GetObjectsOfType<WoWGameObject>().FirstOrDefault(o => o.IsValid && o.Distance < 4 &&
            o.InLineOfSight && (!_herbTriedUntil.TryGetValue(o.Guid, out var until) || until <= _scene.Now) &&
            Bots.Gatherbuddy.GatherableNodes.Herbs.Any(h => h.Entry == o.Entry && h.RequiredSkill <= skill.CurrentValue));
        var pos = HardcoreTelemetry.XY(player.Location);
        if (herb == null || !Clear([new(pos, 0), new(pos, 3)], NoTarget)) return false;
        _herbTriedUntil[herb.Guid] = _scene.Now + 30;
        herb.Interact();
        return true;
    }

    private void Attack(WoWUnit enemy, bool busy, bool finish = false, bool followup = false, int healReserve = 0)
    {
        var me = _scene.Me;
        if (_scene.Now < _nextCast || me.IsCasting || !enemy.IsValid || enemy.Dead) return;
        bool two = _scene.Engaged.Length >= 2;
        if (two) _rootTries = 0;
        var ignored = busy ? _scene.Engaged.Select(u => u.Guid).ToHashSet() : new HashSet<ulong> { enemy.Guid };
        var position = HardcoreTelemetry.XY(me.Location);
        if ((!busy || two) && !Clear([new(position, 0), new(position, 2)], ignored))
        {
            if (busy) Retreat("patrol about to reach fight");
            else DeferPull(enemy.Guid, $"NPC {enemy.Entry}: patrol near opener");
            return;
        }
        if (busy && (enemy.Distance > Math.Max(29, Known(5176)?.MaxRange ?? 29) || !enemy.InLineOfSpellSight))
        {
            if (_castingPositionHold.Continue(enemy.Guid, _scene.Now, enemy.Distance,
                    safe: !finish && !two && me.HealthPercent >= 65))
            {
                WoWMovement.MoveStop();
                Status($"holding casting position while NPC {enemy.Entry} approaches");
                return;
            }
            if (two) Retreat($"attack range did not recover (distance {enemy.Distance:0.0}, LOS {enemy.InLineOfSpellSight})");
            else ApproachEngagedEnemy(enemy, ignored);
            return;
        }
        _castingPositionHold.Reset();
        if (busy && !two && !enemy.IsWithinMeleeRange &&
            AffordableSpell(5176) == null && AffordableSpell(8921) == null && AffordableSpell(2912) == null)
        {
            ApproachEngagedEnemy(enemy, ignored);
            return;
        }
        if (!busy && !followup)
        {
            if (_openerTarget != enemy.Guid)
            {
                _openerTarget = enemy.Guid;
                _openerDeadline = _scene.Now + 4;
            }
            if (_scene.Now >= _openerDeadline)
            {
                DeferPull(enemy.Guid, $"NPC {enemy.Entry}: could not start a cast within four seconds");
                return;
            }
        }
        if (finish)
        {
            if (LeaveSoloFeralForm()) return;
            if (Cast(8921, enemy) || Cast(5176, enemy)) _recentLoot[enemy.Guid] = new(_scene.Now + 20);
            Status($"finishing wounded NPC {enemy.Entry} before the second enemy");
            return;
        }
        if (busy && !two && me.HealthPercent < 78 && Known(774) is { } hot && !me.HasAura(hot.Name) &&
            ((InSoloFeralForm && AffordableSpell(774) != null && LeaveSoloFeralForm()) || Cast(hot, me))) return;
        if (busy && !two && FightSoloFeral(enemy, ignored, healReserve)) return;
        if (LeaveSoloFeralForm()) return;
        bool melee = busy && !two && TryMelee(enemy);
        // Keep the next heal affordable when a melee attack can substitute for a spell.
        bool CastDamage(WoWSpell? spell) => spell != null &&
            BalanceRotation.CanSpendOnDamage(me.CurrentMana, spell.PowerCost, healReserve, melee) && Cast(spell, enemy);
        bool fired = false;
        if (busy && BalanceRotation.UseDamageOverTime(enemy.HealthPercent, me.ManaPercent))
        {
            var auras = enemy.GetAllAuras();
            foreach (int dot in new[] {8921, 5570})
                if (Known(dot) is { } spell && !auras.Any(a => a.CreatorGuid == me.Guid && a.Name == spell.Name) &&
                    CastDamage(spell)) { fired = true; break; }
        }
        if (!fired && BalanceRotation.UseStarfire(busy, enemy.Distance, me.ManaPercent,
                enemy.HealthPercent >= 100 && enemy.CurrentTargetGuid != me.Guid)) fired = CastDamage(Known(2912));
        if (!fired) fired = CastDamage(Known(5176));
        if (!fired && busy && !two && AffordableSpell(5176) == null) fired = CastDamage(Known(8921));
        if (fired) _recentLoot[enemy.Guid] = new(_scene.Now + 20);
        if (!busy && fired)
        {
            if (followup)
            {
                Status($"follow-up cast on NPC {enemy.Entry} while the opening hit is pending");
                return;
            }
            _pendingPull = enemy.Guid;
            _pullExpires = _lastCastEndsBy + 2;
        }
        if (!fired && melee)
        {
            Status($"fighting {enemy.Entry}; melee attack available");
            return;
        }
        Status(busy ? $"fighting {enemy.Entry}; {_scene.Engaged.Length} active" : $"opening on {enemy.Entry}");
    }

    private void ApproachEngagedEnemy(WoWUnit enemy, IReadOnlySet<ulong> engaged)
    {
        if (StepTo(enemy.Location, engaged, trace: true, allowJump: false))
            Status($"closing range on engaged NPC {enemy.Entry}");
        else
        {
            Status($"NPC {enemy.Entry} approach blocked; defending here: {_movementBlock}");
            DefendInPlace();
        }
    }

    private bool TryMelee(WoWUnit enemy)
    {
        if (!enemy.IsWithinMeleeRange || !enemy.InLineOfSpellSight) return false;
        var me = _scene.Me;
        if (me.IsAutoAttacking && me.CurrentTargetGuid == enemy.Guid)
        {
            _recentLoot[enemy.Guid] = new(_scene.Now + 20);
            return true;
        }
        WoWMovement.MoveStop();
        enemy.Target();
        if (me.CurrentTargetGuid != enemy.Guid) return false;
        enemy.Face();
        Lua.DoString("StartAttack()");
        _recentLoot[enemy.Guid] = new(_scene.Now + 20);
        return true;
    }

    private void Retreat(string reason)
    {
        if (_combat.Retreat(reason) is { Action: CombatAction.Defend } defend)
        {
            Status(defend.Reason);
            DefendInPlace();
            return;
        }
        ExecuteRetreat(reason);
    }

    private void ExecuteRetreat(string reason, WoWPoint? verifiedExit = null)
    {
        var me = _scene.Me;
        var engaged = _scene.Engaged.Select(u => u.Guid).ToHashSet();
        bool canStomp = _scene.Busy && me.Race == WoWRace.Tauren && me.HealthPercent > 45 &&
            _scene.Engaged.Any(u => u.Distance <= 7) &&
            !_scene.PotentialAssistants.Any(u => !engaged.Contains(u.Guid) && u.Distance <= 11);
        if (_scene.Now < _stompUntil) return;
        var escape = verifiedExit ?? EscapePoint(engaged);
        if (escape.HasValue && me.IsCasting) { Lua.DoString("SpellStopCasting(); StopAttack()"); _nextCast = _scene.Now; }
        else if (escape.HasValue && me.IsAutoAttacking) Lua.DoString("StopAttack()");
        if (canStomp && !me.IsMoving && Cast(20549, me))
        {
            _stompUntil = _lastCastEndsBy;
            Status("War Stomp: covering retreat");
            return;
        }
        if (escape is not { } point)
        {
            Status(reason + "; no verified exit, defending in place and checking again");
            DefendInPlace();
            return;
        }
        Status(reason + "; following verified retreat step");
        if (_options.EnableSoloFeralMelee && me.HasAura(768) && !me.HasAura(1850) && Cast(1850, me)) return;
        if (_scene.Busy && Known(16689) is { } grasp && !me.HasAura(grasp.Name) && Cast(16689, me)) return;
        if (_scene.Busy && me.IsOutdoors && !me.HasAura(783) && Cast(783, me)) return;
        if (_scene.Busy && me.HasAura(768) && Known(1850) is { } dash && !me.HasAura(dash.Name) && Cast(1850, me)) return;
        if (_options.EnableShadowmeldEscape && me.Race == WoWRace.NightElf && _scene.Engaged.Length > 0 &&
            _scene.Engaged.All(u => u.Distance > 35) && !_scene.Nearby.Any(u => u.Distance < 25) && !me.IsMoving && Cast(58984, me)) return;
        MoveVerifiedStep(point, allowJump: false);
    }

    private void DefendInPlace()
    {
        var me = _scene.Me;
        WoWMovement.MoveStop();
        if (me.IsCasting || _scene.Now < _nextCast) return;
        if (me.HealthPercent < 80 && !me.HasAura(22812) && Cast(22812, me)) return;
        if (Known(16689) is { } grasp && !me.HasAura(grasp.Name) && Cast(16689, me)) return;
        if (InSoloFeralForm && me.HealthPercent < 75 &&
            (AffordableSpell(774) is { } recovery && !me.HasAura(recovery.Name) ||
             me.HealthPercent < 55 && (AffordableSpell(8936) != null || AffordableSpell(5185) != null)) &&
            LeaveSoloFeralForm()) return;
        if (me.HealthPercent < 75 && Known(774) is { } hot && !me.HasAura(hot.Name) && Cast(774, me)) return;
        if (me.HealthPercent < 55 && (Cast(8936, me) || Cast(5185, me))) return;
        var enemy = _scene.Engaged.Where(unit => unit is not WoWPlayer && unit.Distance <= 29 && unit.InLineOfSpellSight)
            .Where(unit => Inspect(unit).RootLeft <= 0)
            .MinBy(unit => unit.HealthPercent);
        if (enemy != null && !(enemy.HealthPercent <= 15 && Cast(8921, enemy)) && !Cast(5176, enemy)) TryMelee(enemy);
    }

    private WoWPoint? EscapePoint(IReadOnlySet<ulong> ignore, WoWUnit? threat = null)
    {
        var start = _scene.Me.Location;
        var threats = threat == null ? _scene.Engaged : new[] { threat };
        var positions = threats.Select(unit => HardcoreTelemetry.XY(unit.Location)).ToArray();
        var origin = HardcoreTelemetry.XY(start);
        bool GainsDistance(WoWPoint step) => positions.Length == 0 ||
            TravelStep.GainsDistance(origin, HardcoreTelemetry.XY(step), positions);
        foreach (var point in _breadcrumbs.Where(p => p.Distance(start) is >= 6 and <= 30)
                     .OrderByDescending(p => positions.Select(position => Vector2.Distance(position, HardcoreTelemetry.XY(p)))
                         .DefaultIfEmpty(0).Min()).Take(5))
            if (TryStep(point, ignore, out var step) && GainsDistance(step)) return step;
        threat ??= threats.MinBy(unit => unit.Distance2D);
        if (threat == null) return null;
        var enemy = threat.Location;
        var fallback = TravelStep.PlanEscape(new(start.X, start.Y, start.Z), new(enemy.X, enemy.Y, enemy.Z), candidate =>
        {
            var destination = new WoWPoint(candidate.X, candidate.Y, candidate.Z);
            return TryStep(destination, ignore, out var step) && GainsDistance(step) ? new Vector3(step.X, step.Y, step.Z) : null;
        });
        return fallback is { } safe ? new WoWPoint(safe.X, safe.Y, safe.Z) : null;
    }

    private bool Clear(IReadOnlyList<TravelPoint> path, IReadOnlySet<ulong> ignore) =>
        Corridor.Blocker(path, _scene.Tracks, _book, _scene.Me.MapId, _scene.Me.Level, ignore, _options.UnknownRadius) == null;

    private bool TryStep(WoWPoint destination, IReadOnlySet<ulong> ignore, out WoWPoint next, bool trace = false)
    {
        next = WoWPoint.Zero;
        var me = _scene.Me;
        var start = me.Location;
        var path = Navigator.GeneratePath(start, destination);
        bool ReachesGoal() => path.Length > 0 && path[^1].Distance(destination) <= 4 && path[0].Distance(start) <= 4;
        if (!ReachesGoal() && GroundedMeshAnchor(start) is { } anchor)
            path = Navigator.GeneratePath(anchor, destination);
        if (!ReachesGoal())
        {
            string kind = path.Length > 0 && path[^1].Distance2D(start) < 1.2 ? "navmesh_origin" : "path";
            return RejectTravel(trace, $"path {start} -> {destination}: {path.Length} points, endpoints {path.FirstOrDefault()} -> {path.LastOrDefault()}", kind);
        }
        var candidates = TravelStep.CandidateSteps(new(start.X, start.Y, start.Z),
            path.Skip(1).Where(HardcoreTelemetry.Valid).Select(point => new Vector3(point.X, point.Y, point.Z))).Take(3).ToArray();
        if (candidates.Length == 0) return RejectTravel(trace, $"no usable step from {start} to {destination}");
        foreach (var step in candidates)
            if (VerifyStep(start, destination, step, ignore, out next, trace)) return true;
        return false;
    }

    private bool VerifyStep(WoWPoint start, WoWPoint destination, Vector3 step, IReadOnlySet<ulong> ignore, out WoWPoint next, bool trace)
    {
        var me = _scene.Me;
        step = TravelStep.LimitAscent(new(start.X, start.Y, start.Z), step);
        next = new WoWPoint(step.X, step.Y, step.Z);
        if (Math.Abs(next.Z - start.Z) > 3)
            return RejectTravel(trace, $"step geometry rejected: {start} -> {next}", "geometry");
        if (!Navigator.TryRaycast(start, next, out var hit, out bool blocked))
            return RejectTravel(trace, $"navmesh could not verify step {start} -> {next}", "navmesh");
        bool originBlocked = blocked && hit.Distance2D(start) <= .12;
        if (originBlocked && GroundedMeshAnchor(start) is { } anchor &&
            Navigator.TryRaycast(anchor, next, out _, out bool anchorBlocked) && !anchorBlocked)
            blocked = false;
        if (blocked)
        {
            var origin = new Vector3(start.X, start.Y, start.Z);
            var boundary = new Vector3(hit.X, hit.Y, hit.Z);
            var inset = TravelStep.BeforeBoundary(origin, step, boundary) ?? TravelStep.ShortApproach(origin, step, boundary);
            if (inset is not { } inside || !Navigator.TryRaycast(start, new(inside.X, inside.Y, inside.Z), out _, out bool stillBlocked) || stillBlocked)
                return RejectTravel(trace, $"navmesh boundary at {hit}, step {start} -> {next}, goal {destination}",
                    originBlocked ? "navmesh_origin" : "navmesh");
            next = new(inside.X, inside.Y, inside.Z);
        }
        var speed = Math.Clamp(me.MovementInfo.RunSpeed, 3, 12);
        var blocker = Corridor.Blocker([new(HardcoreTelemetry.XY(start), 0),
            new(HardcoreTelemetry.XY(next), Math.Min(3, start.Distance(next) / speed + .25))],
            _scene.Tracks, _book, me.MapId, me.Level, ignore, _options.UnknownRadius);
        if (blocker is not { } guid)
        {
            if (!BodyClearance(start, next))
                return RejectTravel(trace, $"body clearance blocked: {start} -> {next}", "body");
            if (trace) (_movementBlock, _movementBlockKind, _movementBlockEntry, _movementBlockGuid) = ("", "path", 0, 0);
            return true;
        }
        if (!trace) return false;
        var mob = _scene.Tracks.First(t => t.Guid == guid);
        var envelope = _book.ForTrack(mob, me.MapId, me.Level, _options.UnknownRadius);
        return RejectTravel(trace,
            $"aggro NPC {mob.Entry} at {mob.Position}, distance {Vector2.Distance(HardcoreTelemetry.XY(start), mob.Position):0.0}, radius {envelope.Radius:0.0} ({envelope.Source}), step {start} -> {next}",
            "aggro", mob.Entry, guid);
    }

    private bool RejectTravel(bool trace, string detail, string kind = "path", uint entry = 0, ulong guid = 0)
    {
        if (trace) (_movementBlock, _movementBlockKind, _movementBlockEntry, _movementBlockGuid) = (detail, kind, entry, guid);
        return false;
    }

    private bool StepTo(WoWPoint destination, IReadOnlySet<ulong> ignore, bool trace = false, bool allowJump = true,
        bool keepTravelWaypoint = false)
    {
        var me = _scene.Me;
        if (keepTravelWaypoint && _travelWaypoint is { } waypoint)
        {
            var click = WoWMovement.ClickToMoveInfo;
            if (click.IsClickMoving && waypoint.IsActive(me.MapId, ToVector(destination), ToVector(me.Location),
                    ToVector(click.ClickPos), _scene.Now))
            {
                if (VerifyStep(me.Location, destination, waypoint.Point, ignore, out var checkedStep, trace) &&
                    Vector3.DistanceSquared(ToVector(checkedStep), waypoint.Point) <= .04f) return true;
                WoWMovement.MoveStop();
            }
            _travelWaypoint = null;
        }
        if (TryStep(destination, ignore, out var next, trace))
        {
            if (!MoveVerifiedStep(next, trace, allowJump)) return false;
            if (keepTravelWaypoint) _travelWaypoint = new(me.MapId, ToVector(destination), ToVector(next), _scene.Now + 2);
            return true;
        }
        return trace && allowJump && _movementBlockKind == "body" && TryMeasuredObstacleJump(next);
    }

    private static Vector3 ToVector(WoWPoint point) => new(point.X, point.Y, point.Z);

    private bool MoveVerifiedStep(WoWPoint next, bool trace = false, bool allowJump = true)
    {
        if (_scene.Me.IsCasting || _scene.Me.IsFalling) return RejectTravel(trace, "waiting for cast or landing");
        _directApproved = true;
        try { WoWMovement.ClickToMove(next); } finally { _directApproved = false; }
        WatchSlopeStep(next);
        if (allowJump) TryTravelJump(next);
        return true;
    }

    private void TryTravelJump(WoWPoint next)
    {
        if (!_options.EnableTravelJumps || _scene.Busy || _scene.Now < _nextTravelJump) return;
        var me = _scene.Me;
        if (!me.IsMoving || me.IsCasting || me.IsFalling || me.IsMounted || me.IsResting ||
            !WoWMovement.ClickToMoveInfo.IsClickMoving || !TravelStep.CanJumpInZone(me.ZoneId)) return;
        var here = me.Location;
        if (Math.Abs(next.Z - here.Z) > .4f || here.Distance2D(next) < 6 || !me.IsOutdoors) return;
        if (!BodyClearance(here.Add(0, 0, .65f), next.Add(0, 0, .65f))) return;
        JumpFrom(here);
        Logging.WriteDebug("[Hardcore] Jumped on a clear outdoor travel segment");
    }

    internal MoveResult RequestMove(WoWPoint destination, float precision, GrindArea? hotspotArea = null, int? merchantEntry = null)
    {
        if (!_fresh || _paused || !_scene.Me.IsValid || _scene.Busy || _scene.Me.Level >= LevelLimit)
            return MoveResult.Failed;
        if (!HardcoreTelemetry.Valid(destination)) return MoveResult.Failed;
        if (_questRouteRetry is { } retry && retry.Goal.Distance(destination) <= 2 && _scene.Now < retry.Until)
            return MoveResult.Moved;
        if (_scene.Me.Location.Distance(destination) < Math.Clamp(precision, 1, 4))
        {
            ResetTravel();
            return MoveResult.ReachedDestination;
        }
        if (_scene.Me.IsCasting || _scene.Me.IsFalling)
        {
            _travelProgress.Reset();
            _pendingDetour = null;
            return MoveResult.Moved;
        }
        bool questObjective = hotspotArea != null || IsQuestCollectionApproach(destination);
        string task = merchantEntry != null ? "Sell" : _visit?.Pickup.GiverLocation == destination || _catalogNpc != 0 ? "QuestPickUp" : questObjective ? "QuestObjective" :
            _experienceGoal == destination ? "NeutralExperience" : BotPoi.Current.Type.ToString();
        if (!RecoverTravel(destination, task, out var exhausted))
        {
            if (_travelDetour == null && TryManualRoadStep(destination, out var roadStep) &&
                MoveVerifiedStep(roadStep, allowJump: false))
            {
                LogManualRoadStep(destination, roadStep);
                _blockedSince = 0;
                return MoveResult.Moved;
            }
            if (StepTo(_travelDetour ?? destination, NoTarget, trace: true, keepTravelWaypoint: UsePlayerbotsQuestPlanner))
            {
                _blockedSince = 0;
                return MoveResult.Moved;
            }
            RecoverTravel(destination, task, out exhausted, blockedStep: true);
        }
        if (exhausted != null)
        {
            ReportQuestRouteBlock(destination, task, exhausted);
            if (!ExperienceOnly && IsQuestTravel(task) && TryClearQuestAggro(destination)) return MoveResult.Moved;
        }
        if (exhausted != null && (hotspotArea == null || !TryAlternateHotspot(hotspotArea, destination, exhausted)) &&
            !TryDeferExperienceHotspot(destination, exhausted) && !TryBacktrack(exhausted))
        {
            if (_visit is { } visit && visit.Pickup.GiverLocation == destination)
            {
                WoWMovement.MoveStop();
                _sweep.Checked(visit.Giver, _scene.Now + 600);
                _visit = null;
                ResetTravel();
                _blockedSince = 0;
                Status($"catalog giver {visit.Giver.Entry} deferred: {exhausted}");
            }
            else if (merchantEntry is { } entry) DeferMerchantApproach(entry, exhausted);
            else Wait(exhausted, preserveQuest: IsQuestTravel(task));
        }
        return MoveResult.Moved;
    }

    private bool TryDeferExperienceHotspot(WoWPoint destination, string reason)
    {
        if (_experienceGoal != destination) return false;
        _blockedExperienceHotspots[destination] = _scene.Now + 60;
        _experienceGoal = null;
        _nextExperienceWaypointScan = 0;
        ResetTravel();
        _blockedSince = 0;
        WoWMovement.MoveStop();
        Status($"deferring blocked experience hotspot {destination} for 60s: {reason}");
        return true;
    }

    internal bool AllowDirect(WoWMovement.ClickToMoveType type, ulong guid)
    {
        if (type is WoWMovement.ClickToMoveType.Face or WoWMovement.ClickToMoveType.FaceOther or
            WoWMovement.ClickToMoveType.ConstantFace or WoWMovement.ClickToMoveType.None) return true;
        if (type == WoWMovement.ClickToMoveType.Move) return _directApproved;
        if (type == WoWMovement.ClickToMoveType.Skin) return false;
        return _fresh && !_paused && !_scene.Busy && _scene.Me.Level < LevelLimit &&
            type is (WoWMovement.ClickToMoveType.NpcInteract or WoWMovement.ClickToMoveType.ObjInteract or WoWMovement.ClickToMoveType.Loot) &&
            ObjectManager.GetObjectByGuid<WoWObject>(guid) is { IsValid: true } obj && obj.WithinInteractRange;
    }

    internal bool AllowInteract(WoWObject obj) => _fresh && !_paused && !_scene.Busy && !_scene.Me.IsCasting &&
        _scene.Me.Level < LevelLimit && obj.IsValid && obj.WithinInteractRange;

    private RunStatus Wait(string reason, bool preserveQuest = false)
    {
        WoWMovement.MoveStop();
        if (_blockedSince == 0 || _scene.Now - _lastReport >= 10) Status(reason);
        if (_blockedSince == 0) _blockedSince = _scene.Now;
        if (_scene.Now - _blockedSince > 25)
        {
            if (preserveQuest && _catalogGoal != 0)
            {
                _catalogStall ??= reason;
                return RunStatus.Success;
            }
            if ((preserveQuest || BotPoi.Current.Type is (PoiType.QuestPickUp or PoiType.QuestTurnIn)) && _travelGoal is { } goal)
            {
                _questRouteRetry = (goal, _scene.Now + 5);
                ResetTravel();
                _blockedSince = 0;
                Status($"quest approach stalled; keeping the objective and rechecking the route in 5s: {reason}");
                return RunStatus.Success;
            }
            return Halt(reason + "; held for 25s, review observer data/quest");
        }
        return RunStatus.Success;
    }

    private void Status(string text)
    {
        TreeRoot.StatusText = "Hardcore: " + text;
        if (text == _lastStatus && _scene.Now - _lastReport < 10) return;
        _lastStatus = text; _lastReport = _scene.Now;
        Logging.Write("[Hardcore] {0}", text);
    }

    private RunStatus Halt(string reason)
    {
        _fresh = false;
        try
        {
            if (StyxWoW.IsInWorld) { WoWMovement.MoveStop(); Lua.DoString("SpellStopCasting();StopAttack()"); }
        }
        catch (Exception ex) { Logging.WriteException(ex); }
        finally
        {
            Status(reason);
            TreeRoot.Stop("Hardcore: " + reason);
        }
        return RunStatus.Success;
    }
}

public sealed class HardcoreNeutralExperienceBot : HardcoreQuestBot
{
    public override string Name => "Hardcore - Neutral Experience";
    protected override bool StartsInExperienceMode => true;
}

public sealed class HardcorePlayerbotsQuestBot : HardcoreQuestBot
{
    public override string Name => "Hardcore - Playerbots Questing";
    internal override HardcoreMode InitialMode => HardcoreMode.PlayerbotsQuesting;
}
