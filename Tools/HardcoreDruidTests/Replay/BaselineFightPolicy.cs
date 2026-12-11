namespace Bots.Hardcore.Replay;

// Frozen copy of FightPolicy from the working tree on 2026-12-08 (build after SHA 6F9529FC).
// Variant A in the offline combat replay. Do not change: it is the comparison baseline.
internal sealed class BaselineFightPolicy(int stopLevel = 30)
{
    private ulong? _kill;
    private ulong? _control;
    private ulong? _finishTarget;
    private double _finishUntil;
    private double? _contactSince;
    private string? _retreatReason;
    private bool _dead;

    public FightDecision Decide(FightFrame frame)
    {
        bool busy = frame.InCombat || frame.Engaged.Count != 0;
        if (!frame.Alive) _dead = true;
        if (_dead) return new(CombatAction.Stop, null, "death: no release or restart");
        if (frame.Level >= stopLevel)
            return busy ? Retreat("level cap; leave combat") : new(CombatAction.Stop, null, "level cap reached");
        if (!busy)
        {
            _retreatReason = null;
            _kill = _control = _finishTarget = null;
            _contactSince = null;
            if (frame.Health < 90 || frame.Mana < 65) return new(CombatAction.Recover, null, "recover before moving/pulling");
            if (frame.Candidate is not { } candidate) return new(CombatAction.YieldToQuest, null, "quest task");
            if (!frame.PullClear) return new(CombatAction.RepositionOrReselect, candidate, "pull not cleared");
            _kill = candidate;
            return new(CombatAction.Attack, _kill, "isolated single pull");
        }
        if (_retreatReason != null) return new(CombatAction.Retreat, null, _retreatReason);
        if (frame.Engaged.Count == 0)
        {
            _contactSince ??= frame.Now;
            if (frame.ExpectedContact && frame.Health >= 80 && frame.Now - _contactSince.Value < .9)
                return new(CombatAction.AwaitContact, null, "waiting for the expected enemy after the opening cast");
            return new(CombatAction.Retreat, null, "combat flag without a confirmed enemy");
        }
        _contactSince = null;
        if (frame.Engaged.Count > 2) return Retreat($"unexpected enemy count ({frame.Engaged.Count})");
        if (frame.Engaged.Any(e => e.Unsafe)) return Retreat("unsafe enemy in combat");
        if (frame.Engaged.Count == 1) return FightSingle(frame, frame.Engaged[0]);
        if (frame.Engaged.All(enemy => enemy.Aggressive)) return Retreat("two aggressive enemies engaged");
        if (frame.Health <= 55) return Retreat($"two enemies with health {frame.Health:0}%");
        if (frame.Mana <= 25) return Retreat($"two enemies with mana {frame.Mana:0}%");
        var add = frame.Level >= 8 && frame.RootsKnown ? frame.Engaged.Where(x => x.CanRoot)
            .OrderByDescending(x => x.Guid == _control)
            .ThenBy(x => x.Guid == _kill)
            .FirstOrDefault() : null;
        if (add == null) return FinishOrRetreat(frame);
        _finishTarget = null;
        _control = add.Guid;
        _kill = frame.Engaged.First(x => x.Guid != _control).Guid;
        return add.RootLeft < 3.5 ? new(CombatAction.Root, _control, "root or refresh the add first") :
            new(CombatAction.Attack, _kill, "damage only the unrooted target");
    }

    private FightDecision FightSingle(FightFrame frame, Threat enemy)
    {
        _kill = enemy.Guid;
        _control = _finishTarget = null;
        // Budget one more global cooldown and the heal itself before committing to damage.
        if (frame.CanHeal && !CombatCastWindow.CanComplete(frame.Health, frame.HealthLossPerSecond,
                1500 + frame.HealCastMs, frame.LatencyMs, reserve: 65))
            return new(CombatAction.Heal, enemy.Guid, "self-heal before another attack");
        return new(CombatAction.Attack, enemy.Guid, "continue single combat");
    }

    private FightDecision FinishOrRetreat(FightFrame frame)
    {
        if (frame.Health < 85 || frame.Mana < 45) return Retreat("two enemies without control; reserve resources to escape");
        var finish = frame.Engaged.Where(enemy => enemy.FinishingRange && enemy.RootLeft <= 0 && enemy.Health is > 0 and <= 15)
            .Where(enemy => _finishTarget == null || enemy.Guid == _finishTarget)
            .MinBy(enemy => enemy.Health);
        if (finish == null) return Retreat("two enemies without reliable control or a quick kill");
        if (_finishTarget == null)
        {
            _finishTarget = finish.Guid;
            _finishUntil = frame.Now + 3;
        }
        return frame.Now < _finishUntil ? new(CombatAction.Finish, finish.Guid, "finish the wounded enemy first") :
            Retreat("quick kill window expired; resume escape");
    }

    public FightDecision Retreat(string reason)
    {
        _retreatReason = reason;
        return new(CombatAction.Retreat, null, reason);
    }
}
