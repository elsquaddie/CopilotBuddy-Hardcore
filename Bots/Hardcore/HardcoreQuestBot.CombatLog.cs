using System.Text.Json;
using Styx;
using Styx.Helpers;
using Styx.Logic.Combat;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private static readonly (int Id, string Role)[] LoggedSpells =
    [
        (5176, "damage"), (8921, "damage"), (2912, "damage"), (339, "control"),
        (5185, "heal"), (774, "heal"), (8936, "heal"), (20549, "control"),
        (16689, "control"), (22812, "defense"), (783, "movement")
    ];
    private readonly Queue<(double Time, double Health)> _healthSamples = new();
    private double _lastCombatSnapshot;
    private double _healthLossPerSecond;
    private CombatAction? _lastCombatAction;

    private void TrackCombatHealth(bool busy)
    {
        if (!busy)
        {
            _healthSamples.Clear();
            _healthLossPerSecond = 0;
            _lastCombatAction = null;
            return;
        }
        var now = _scene.Now;
        var health = _scene.Me.HealthPercent;
        while (_healthSamples.TryPeek(out var sample) && now - sample.Time > 2)
            _healthSamples.Dequeue();
        _healthLossPerSecond = _healthSamples.TryPeek(out var first) && now - first.Time >= .5 ?
            Math.Max(0, (first.Health - health) / (now - first.Time)) : 0;
        _healthSamples.Enqueue((now, health));
    }

    private bool CanCompleteCast(WoWSpell spell)
    {
        var me = _scene.Me;
        var duration = me.IsCasting && me.Casting == spell.Id ? me.CurrentCastTimeLeft.TotalMilliseconds : spell.CastTime;
        double reserve = _scene.Engaged is [var enemy] && SafeTarget(enemy) ? 5 : 45;
        return CombatCastWindow.CanComplete(me.HealthPercent, _healthLossPerSecond, duration, StyxWoW.WoWClient.Latency, reserve);
    }

    private void LogCombatSnapshot(FightFrame frame, FightDecision choice)
    {
        if (!frame.InCombat || (_lastCombatAction == choice.Action && frame.Now - _lastCombatSnapshot < 2)) return;
        _lastCombatAction = choice.Action;
        _lastCombatSnapshot = frame.Now;
        try { WriteCombatSnapshot(frame, choice); }
        catch (Exception ex) { Logging.WriteDebug("[HardcoreCombat] snapshot unavailable: {0}", ex.GetType().Name); }
    }

    private void WriteCombatSnapshot(FightFrame frame, FightDecision choice)
    {
        var me = _scene.Me;
        var spells = LoggedSpells.Select(entry => (entry.Id, entry.Role, Spell: Known(entry.Id))).Where(pair => pair.Spell != null)
            .Select(pair =>
            {
                var spell = pair.Spell!;
                var effects = spell.SpellEffects.OfType<SpellEffect>().Select(effect => new
                {
                    kind = effect.EffectType == WoWSpellEffectType.Heal ? "heal" :
                        effect.EffectType == WoWSpellEffectType.SchoolDamage ? "damage" :
                        effect.AuraType == WoWApplyAuraType.PeriodicHeal ? "periodic_heal" :
                        effect.AuraType == WoWApplyAuraType.PeriodicDamage ? "periodic_damage" : "other",
                    dbcBase = Math.Max(0, effect.BasePoints + 1), tickMs = effect.Amplitude
                }).Where(effect => effect.kind != "other").ToArray();
                return new { baseId = pair.Id, id = spell.Id, role = pair.Role, castMs = spell.CastTime, cost = spell.PowerCost,
                    durationMs = spell.InternalInfo.DurationIndex == 0 ? 0 : Math.Max(0, spell.BaseDuration),
                    cooldownMs = (int)Math.Clamp(spell.CooldownTimeLeft.TotalMilliseconds, 0, 3600000), safe = CanCompleteCast(spell), effects };
            }).ToArray();
        var consumables = me.BagItems.Where(item => item.ItemInfo is { ItemClass: WoWItemClass.Consumable } info &&
                info.ContainerClass is WoWItemContainerClass.Potion or WoWItemContainerClass.Flask)
            .GroupBy(item => item.Entry).Take(12).Select(group =>
            {
                var item = group.First();
                return new { id = item.Entry, kind = item.ItemInfo.ContainerClass.ToString(), count = group.Sum(part => (int)part.StackCount),
                    usable = item.Usable, cooldownMs = (int)Math.Clamp(item.CooldownTimeLeft.TotalMilliseconds, 0, 3600000) };
            }).ToArray();
        var snapshot = new
        {
            action = choice.Action.ToString(), reason = choice.Reason, outlook = _combat.Outlook.ToString(), level = me.Level, hp = Math.Round(frame.Health, 1), mana = Math.Round(frame.Mana, 1),
            manaPoints = me.CurrentMana, hpLossPerSecond = Math.Round(_healthLossPerSecond, 1), latencyMs = StyxWoW.WoWClient.Latency,
            castId = me.IsCasting ? me.Casting : 0, castLeftMs = (int)Math.Clamp(me.CurrentCastTimeLeft.TotalMilliseconds, 0, 60000),
            moving = me.IsMoving, globalCooldown = SpellManager.GlobalCooldown,
            hpPoints = me.CurrentHealth, maxHpPoints = me.MaxHealth,
            auras = me.GetAllAuras().Take(18).Select(aura => new
                { id = aura.SpellId, remainingMs = aura.TimeLeftMs, stacks = aura.StackCount, harmful = aura.IsHarmful }).ToArray(),
            enemies = _scene.Engaged.Zip(frame.Engaged).Take(6).Select(pair => new
            {
                id = pair.First.Entry, hp = Math.Round(pair.Second.Health, 1), distance = Math.Round(pair.First.Distance, 1),
                level = pair.First.Level, unsafeEnemy = pair.Second.Unsafe, rootable = pair.Second.CanRoot,
                melee = pair.Second.MeleeRange, aggressive = pair.Second.Aggressive, hpPoints = pair.First.CurrentHealth,
                maxHpPoints = pair.First.MaxHealth
            }).ToArray(), spells, consumables
        };
        Logging.WriteDebug("[HardcoreCombat] " + JsonSerializer.Serialize(snapshot));
    }
}
