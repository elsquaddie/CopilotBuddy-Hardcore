using System.Collections.Concurrent;
using Styx;
using Styx.Helpers;
using Styx.Combat.CombatRoutine;
using Styx.Logic;
using Styx.Logic.BehaviorTree;
using Styx.Logic.Combat;
using Styx.Logic.Pathing;
using Styx.Logic.POI;
using Styx.Logic.Profiles;
using Styx.Plugins;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;
using TreeSharp;

namespace Bots.Hardcore;

public sealed class HardcoreQuestBot : Bots.Quest.QuestBot
{
    internal static HardcoreQuestBot? Active { get; private set; }
    private readonly ConcurrentQueue<string> _whispers = new();
    private readonly HashSet<string> _replied = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WoWPoint> _breadcrumbs = [];
    private static readonly HashSet<ulong> NoTarget = [];
    private readonly Dictionary<string, double> _replyUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ulong, double> _herbTriedUntil = [];
    private double _nextReply;
    private HardcoreSettings _options = null!;
    private RadiusBook _book = null!;
    private HardcoreTelemetry _scene = new();
    private FightPolicy _combat = new();
    private StallLadder _stall = new();
    private Composite? _root;
    private Profile? _outerProfile;
    private double _nextCast, _lastReport;
    private string _lastStatus = "";
    private ulong _rootTarget, _pendingPull;
    private ulong? _lastBlocker;
    private double _pullExpires;
    private int _rootTries;
    private bool _directApproved, _fresh, _paused;

    public override string Name => "Hardcore - Balance Questing";
    public override Composite Root => _root ??= new PreemptiveRoot(TickGuarded, CreateHardcoreQuestActions());

    public override void Start()
    {
        if (!StyxWoW.IsInWorld || StyxWoW.Me is not { Class: WoWClass.Druid, Dead: false, IsGhost: false })
            throw new HonorbuddyUnableToStartException("Hardcore requires a living Druid in the world.");
        if (PluginManager.Plugins?.Any(p => p.Enabled) == true)
            throw new HonorbuddyUnableToStartException("Disable all other plugins before starting Hardcore mode.");
        _outerProfile = ProfileManager.CurrentOuterProfile;
        HardcoreSettings.CheckProfile(_outerProfile?.FilePath);
        _options = HardcoreSettings.Load();
        _book = _options.LoadBook();
        _combat = new FightPolicy(_options.StopLevel);
        _scene = new();
        _breadcrumbs.Clear(); _whispers.Clear(); _replied.Clear(); _replyUntil.Clear(); _herbTriedUntil.Clear();
        _nextReply = 0;
        _rootTarget = _pendingPull = 0; _rootTries = 0;
        _nextCast = _lastReport = _pullExpires = 0;
        _stall = new(); _lastBlocker = null;
        _lastStatus = ""; _paused = _fresh = _directApproved = false;
        base.Start();
        WoWChat.Whisper += OnWhisper;
        Active = this;
        Logging.Write("[Hardcore] Starting with {0} measured contacts. No death recovery. Outside quests only.", _book.Samples.Count);
    }

    public override void Stop()
    {
        WoWChat.Whisper -= OnWhisper;
        try { if (StyxWoW.IsInWorld) WoWMovement.MoveStop(); }
        finally { if (Active == this) Active = null; base.Stop(); }
    }

    public override void Pulse() => Navigator.PathPrecision = 2;

    public override void OnPaused() { _paused = true; _fresh = false; if (StyxWoW.IsInWorld) WoWMovement.MoveStop(); }
    public override void OnResumed() { _paused = false; _breadcrumbs.Clear(); }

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
        try { return TickHardcore(); }
        catch (Exception ex)
        {
            Logging.WriteException(ex);
            return Halt("telemetry or game API error; take over manually");
        }
    }

    private RunStatus TickHardcore()
    {
        _fresh = false;
        if (_paused) return RunStatus.Success;
        if (!_scene.Read()) return Halt("game state unavailable; refusing to resume by itself");
        var me = _scene.Me;
        _fresh = true;
        if (_scene.ChangedMap) { _breadcrumbs.Clear(); _pendingPull = 0; }
        if (me.Dead || me.IsGhost) return Halt("death: no release or resurrection");
        if (me.IsInInstance || me.IsSwimming || me.Transport != null || me.IsFlying)
            return Halt("unsupported terrain/transport");
        if (!ReferenceEquals(_outerProfile, ProfileManager.CurrentOuterProfile))
        {
            try { HardcoreSettings.CheckProfile(ProfileManager.CurrentOuterProfile?.FilePath); }
            catch (Exception e) { return Halt(e.Message); }
            _outerProfile = ProfileManager.CurrentOuterProfile;
        }
        HandleWhisper();
        bool busy = _scene.Busy;
        if (busy) _stall.Reset();
        if (!busy && !me.IsFalling && Clear([new(HardcoreTelemetry.XY(me.Location), 0)], NoTarget))
        {
            if (_breadcrumbs.Count == 0 || _breadcrumbs[^1].Distance(me.Location) >= 4)
            {
                _breadcrumbs.Add(me.Location);
                if (_breadcrumbs.Count > 20) _breadcrumbs.RemoveAt(0);
            }
        }
        if (_pendingPull != 0 && _scene.Engaged.Any(u => u.Guid == _pendingPull)) _pendingPull = 0;
        if (!busy && _pendingPull != 0)
        {
            if (_scene.Now < _pullExpires && me.Level < _options.StopLevel) return RunStatus.Success;
            _pendingPull = 0;
            return Halt("opener not confirmed; check cast/LOS on the test character");
        }
        var target = !busy && BotPoi.Current.Type == PoiType.Kill ? BotPoi.Current.AsObject as WoWUnit : null;
        if (target is { Dead: true })
        {
            BotPoi.Clear("Hardcore: target killed");
            target = null;
        }
        var frame = new FightFrame(true, me.Level, busy, me.HealthPercent, me.ManaPercent,
            _scene.Engaged.Select(Inspect).ToArray(), target?.Guid, target != null && CheckPull(target));
        var choice = _combat.Decide(frame);
        switch (choice.Action)
        {
            case CombatAction.YieldToQuest:
                _rootTries = 0;
                if (!me.IsMoving && !me.IsCasting && (Buff() || TryHerb())) return RunStatus.Success;
                return RunStatus.Failure;
            case CombatAction.Wait:
                if (target != null && SafeTarget(target) && target.Distance > 29 && TryApproach(target))
                {
                    _stall.Reset();
                    return RunStatus.Success;
                }
                return Wait("pull not clear: range, nearby mobs, or no escape route", StallKind.Pull, target?.Guid);
            case CombatAction.Recover:
                WoWMovement.MoveStop();
                if (!me.IsCasting && me.HealthPercent < 90 && me.ManaPercent >= 25)
                    if (!(me.HealthPercent < 65 && Cast(8936, me))) Cast(5185, me);
                Status("recovering health/mana");
                break;
            case CombatAction.Attack:
                if (GetUnit(choice.Target) is { } focus) Attack(focus, busy);
                break;
            case CombatAction.Root:
                if (GetUnit(choice.Target) is { } add) RootAdd(add);
                break;
            case CombatAction.Retreat:
                Retreat(choice.Reason);
                break;
            case CombatAction.Stop:
                return Halt(choice.Reason);
        }
        return RunStatus.Success;
    }

    private WoWUnit? GetUnit(ulong? guid) => guid.HasValue ? ObjectManager.GetObjectByGuid<WoWUnit>(guid.Value) : null;
    private bool SafeTarget(WoWUnit unit) => unit is not WoWPlayer && unit.Level is > 0 &&
        unit.Level <= _scene.Me.Level + 1 && unit.Attackable && !unit.Elite && !unit.IsFriendly &&
        !_options.NeverPullEntries.Contains(unit.Entry);

    private Threat Inspect(WoWUnit unit)
    {
        var auras = unit.GetAllAuras();
        double rootsLeft = auras.Where(a => a.CreatorGuid == _scene.Me.Guid &&
            a.Spell?.SpellEffects.Any(e => e.AuraType == WoWApplyAuraType.ModRoot) == true)
            .Select(a => a.TimeLeft.TotalSeconds).DefaultIfEmpty().Max();
        bool dotted = auras.Any(a => a.IsHarmful && (a.Spell == null || a.Spell.SpellEffects.Any(e => e.AuraType is
            WoWApplyAuraType.PeriodicDamage or WoWApplyAuraType.PeriodicDamagePercent or WoWApplyAuraType.PeriodicLeech)));
        return new(unit.Guid, !dotted && _options.RootableMeleeEntries.Contains(unit.Entry), rootsLeft, !SafeTarget(unit));
    }

    private void RootAdd(WoWUnit add)
    {
        if (_rootTarget != add.Guid) { _rootTarget = add.Guid; _rootTries = 0; }
        Status($"controlling add {add.Entry}");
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

    private bool CheckPull(WoWUnit unit)
    {
        if (!SafeTarget(unit) || unit.TaggedByOther || unit.Distance is < 6 or > 29 || !unit.InLineOfSpellSight ||
            _scene.Engaged.Length > 0 || !Navigator.IsNavigatorLoaded || _breadcrumbs.Count == 0) return false;
        var me = _scene.Me;
        var ignored = new HashSet<ulong> { unit.Guid };
        var pos = HardcoreTelemetry.XY(me.Location);
        if (!Clear([new(pos, 0), new(pos, 2)], ignored)) return false;
        if (_scene.PotentialAssistants.Any(other => other.Guid != unit.Guid && unit.Location.Distance2D(other.Location) <= 25)) return false;
        return EscapePoint(ignored) != null;
    }

    private bool TryApproach(WoWUnit target)
    {
        var loc = _scene.Me.Location;
        var delta = loc - target.Location;
        var point = target.Location + delta * (27f / (float)target.Distance);
        if (!_fresh || _paused || _scene.Busy || _scene.Me.Level >= _options.StopLevel || !HardcoreTelemetry.Valid(point))
            return false;
        return StepTo(point, new HashSet<ulong> { target.Guid });
    }

    private WoWSpell? Known(int spell)
    {
        string name = WoWSpell.FromId(spell).Name;
        return _scene.Me.KnownSpells.Where(s => s.Id == spell || (!string.IsNullOrEmpty(name) && s.Name == name))
            .OrderByDescending(s => s.Level).ThenByDescending(s => s.Id).FirstOrDefault();
    }

    private bool Cast(int baseSpell, WoWUnit target)
    {
        var me = _scene.Me;
        if (_scene.Now < _nextCast || me.IsCasting || SpellManager.GlobalCooldown) return false;
        if (Known(baseSpell) is not { } spell || !SpellManager.CanCast(spell, target, target.Guid != me.Guid, true, false)) return false;
        if (target.Guid != me.Guid) target.Face();
        if (!SpellManager.Cast(spell, target)) return false;
        _nextCast = _scene.Now + Math.Max(.65, spell.CastTime / 1000.0 + .3);
        return true;
    }

    private bool Buff()
    {
        var me = _scene.Me;
        foreach (int id in new[] {1126, 467})
            if (Known(id) is { } buff && !me.HasAura(buff.Name) && Cast(id, me)) return true;
        return false;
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

    private void Attack(WoWUnit enemy, bool busy)
    {
        var me = _scene.Me;
        if (_scene.Now < _nextCast || me.IsCasting || !enemy.IsValid || enemy.Dead) return;
        bool two = _scene.Engaged.Length >= 2;
        if (two) _rootTries = 0;
        if (busy && (enemy.Distance > 29 || !enemy.InLineOfSpellSight)) { Retreat("lost line of attack"); return; }
        var ignored = busy ? _scene.Engaged.Select(u => u.Guid).ToHashSet() : new HashSet<ulong> { enemy.Guid };
        if (!Clear([new(HardcoreTelemetry.XY(me.Location), 0), new(HardcoreTelemetry.XY(me.Location), 2)], ignored))
        { if (busy) Retreat("patrol about to reach fight"); else Wait("patrol near opener", StallKind.Pull, enemy.Guid); return; }
        if (busy && !two && enemy.Distance < 7 && !_scene.Me.IsMoving && EscapePoint(ignored) is { } step &&
            step.Distance2D(enemy.Location) > enemy.Distance2D + 4 && StepTo(step, ignored)) return;
        WoWMovement.MoveStop();
        if (busy && !two && me.HealthPercent < 78 && Known(774) is { } hot && !me.HasAura(hot.Name) && Cast(774, me)) return;
        bool fired = false;
        if (busy && enemy.HealthPercent > 42)
        {
            foreach (int dot in new[] {8921, 5570})
                if (Known(dot) is { } spell && !enemy.HasAura(spell.Name) && Cast(dot, enemy)) { fired = true; break; }
        }
        if (!fired && !busy) fired = Cast(2912, enemy);
        if (!fired) fired = Cast(5176, enemy);
        if (!busy && fired) { _pendingPull = enemy.Guid; _pullExpires = _nextCast + 2; }
        Status(busy ? $"fighting {enemy.Entry}; {_scene.Engaged.Length} active" : $"opening on {enemy.Entry}");
    }

    private void Retreat(string reason)
    {
        _combat.Retreat(reason);
        Status(reason);
        var me = _scene.Me;
        if (me.IsCasting) { Lua.DoString("SpellStopCasting(); StopAttack()"); _nextCast = _scene.Now; }
        var engaged = _scene.Engaged.Select(u => u.Guid).ToHashSet();
        var escape = EscapePoint(engaged);
        if (escape is not { } point) { Halt(reason + "; no clear exit; take over manually"); return; }
        if (_scene.Busy && me.Race == WoWRace.Tauren && _scene.Engaged.Any(u => u.Distance <= 7) &&
            !_scene.PotentialAssistants.Any(u => !engaged.Contains(u.Guid) && u.Distance <= 11) && me.HealthPercent > 45 &&
            !me.IsMoving && Cast(20549, me)) return;
        if (_scene.Busy && Known(16689) is { } grasp && !me.HasAura(grasp.Name) && Cast(16689, me)) return;
        if (_scene.Busy && me.IsOutdoors && !me.HasAura(783) && Cast(783, me)) return;
        if (_scene.Busy && me.HasAura(768) && Known(1850) is { } dash && !me.HasAura(dash.Name) && Cast(1850, me)) return;
        if (_options.EnableShadowmeldEscape && me.Race == WoWRace.NightElf && _scene.Engaged.Length > 0 &&
            _scene.Engaged.All(u => u.Distance > 35) && !_scene.Nearby.Any(u => u.Distance < 25) && !me.IsMoving && Cast(58984, me)) return;
        if (!StepTo(point, engaged)) Halt(reason + "; escape no longer clear; take over manually");
    }

    private WoWPoint? EscapePoint(IReadOnlySet<ulong> ignore)
    {
        foreach (var point in _breadcrumbs.Where(p => p.Distance(_scene.Me.Location) is >= 6 and <= 30)
                     .OrderByDescending(p => _scene.Engaged.Select(u => u.Location.Distance2D(p)).DefaultIfEmpty(0).Min()).Take(5))
            if (TryStep(point, ignore, out _)) return point;
        return null;
    }

    private ulong? Blocking(IReadOnlyList<TravelPoint> path, IReadOnlySet<ulong> ignore) =>
        Corridor.Blocker(path, _scene.Tracks, _book, _scene.Me.MapId, _scene.Me.Level, ignore, _options.UnknownRadius);

    private bool Clear(IReadOnlyList<TravelPoint> path, IReadOnlySet<ulong> ignore) => Blocking(path, ignore) == null;

    private bool TryStep(WoWPoint destination, IReadOnlySet<ulong> ignore, out WoWPoint next)
    {
        next = WoWPoint.Zero;
        _lastBlocker = null;
        var me = _scene.Me;
        var start = me.Location;
        var path = Navigator.GeneratePath(start, destination);
        if (path.Length == 0 || path[^1].Distance(destination) > 4 || path[0].Distance(start) > 4) return false;
        next = path.FirstOrDefault(p => HardcoreTelemetry.Valid(p) && p.Distance(start) >= 1);
        if (!HardcoreTelemetry.Valid(next)) return false;
        double d = start.Distance(next);
        if (d > 9) next = start + (next - start) * (float)(9 / d);
        if (Math.Abs(next.Z - start.Z) > 3 || start.Distance2D(next) < .7f || Navigator.Raycast(start, next, out _)) return false;
        var speed = Math.Clamp(me.MovementInfo.RunSpeed, 3, 12);
        _lastBlocker = Blocking([new(HardcoreTelemetry.XY(start), 0),
            new(HardcoreTelemetry.XY(next), Math.Min(3, start.Distance(next) / speed + .25))], ignore);
        return _lastBlocker == null;
    }

    private bool StepTo(WoWPoint destination, IReadOnlySet<ulong> ignore)
    {
        if (!TryStep(destination, ignore, out var next)) return false;
        if (_scene.Me.IsCasting || _scene.Me.IsFalling) return false;
        _directApproved = true;
        try { WoWMovement.ClickToMove(next); } finally { _directApproved = false; }
        return true;
    }

    internal MoveResult RequestMove(WoWPoint destination, float precision)
    {
        if (!_fresh || _paused || !_scene.Me.IsValid || _scene.Busy || _scene.Me.Level >= _options.StopLevel)
            return MoveResult.Failed;
        if (!HardcoreTelemetry.Valid(destination)) return MoveResult.Failed;
        if (_scene.Me.Location.Distance(destination) < Math.Clamp(precision, 1, 4))
            return MoveResult.ReachedDestination;
        if (_scene.Me.IsCasting) return MoveResult.Moved;
        if (StepTo(destination, NoTarget)) { _stall.Reset(); return MoveResult.Moved; }
        Wait(GetUnit(_lastBlocker) is { } mob ? $"aggro corridor blocked by NPC {mob.Entry}" : "unverified ground path",
            StallKind.Travel);
        return MoveResult.Moved; // wait rather than ask the quest engine to try an unchecked fallback
    }

    internal bool AllowDirect(WoWMovement.ClickToMoveType type, ulong guid)
    {
        if (type is WoWMovement.ClickToMoveType.Face or WoWMovement.ClickToMoveType.FaceOther or
            WoWMovement.ClickToMoveType.ConstantFace or WoWMovement.ClickToMoveType.None) return true;
        if (type == WoWMovement.ClickToMoveType.Move) return _directApproved;
        if (type == WoWMovement.ClickToMoveType.Skin) return false;
        return _fresh && !_paused && !_scene.Busy && _scene.Me.Level < _options.StopLevel &&
            type is (WoWMovement.ClickToMoveType.NpcInteract or WoWMovement.ClickToMoveType.ObjInteract or WoWMovement.ClickToMoveType.Loot) &&
            ObjectManager.GetObjectByGuid<WoWObject>(guid) is { IsValid: true } obj && obj.Distance <= 4.5;
    }

    internal bool AllowInteract(WoWObject obj) => _fresh && !_paused && !_scene.Busy && !_scene.Me.IsCasting &&
        _scene.Me.Level < _options.StopLevel && obj.IsValid && obj.Distance <= 4.5;

    private RunStatus Wait(string reason, StallKind kind, ulong? target = null)
    {
        WoWMovement.MoveStop();
        var blocker = GetUnit(_lastBlocker);
        bool pullable = blocker != null && SafeTarget(blocker) && !Blacklist.Contains(blocker.Guid);
        var step = _stall.Next(_scene.Now, kind, target, blocker?.Guid, pullable);
        switch (step.Step)
        {
            case StallStep.SkipTarget when step.Target is { } skip:
                Blacklist.Add(skip, TimeSpan.FromMinutes(5));
                if (BotPoi.Current.Guid == skip) BotPoi.Clear("Hardcore: " + step.Reason);
                Status($"ladder: {step.Reason} ({reason})");
                break;
            case StallStep.ClearBlocker when GetUnit(step.Target) is { } lone:
                BotPoi.Current = new BotPoi(lone, PoiType.Kill);
                Status($"ladder: {step.Reason}, NPC {lone.Entry} ({reason})");
                break;
            case StallStep.Park:
                return Halt($"parked: {reason}; {step.Reason}");
            default:
                Status(reason);
                break;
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
