using Styx;
using Styx.Logic.Combat;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private bool InSoloFeralForm => _options.EnableSoloFeralMelee &&
        _scene.Me.Shapeshift is ShapeshiftForm.Bear or ShapeshiftForm.DireBear or ShapeshiftForm.Cat;

    private bool LeaveSoloFeralForm()
    {
        if (!InSoloFeralForm &&
            !(_options.EnableSoloFeralMelee && _scene.Me.Shapeshift == ShapeshiftForm.Travel)) return false;
        if (_scene.Now >= _nextCast && !_scene.Me.IsCasting)
        {
            Lua.DoString("CancelShapeshiftForm()");
            _nextCast = _scene.Now + CastReadiness.AcknowledgementSeconds(StyxWoW.WoWClient.Latency);
        }
        return true;
    }

    private bool FightSoloFeral(WoWUnit enemy, IReadOnlySet<ulong> engaged, int healReserve)
    {
        if (!_options.EnableSoloFeralMelee) return false;
        var me = _scene.Me;
        if (!InSoloFeralForm) return TryEnterSoloFeral(enemy, healReserve);
        if (!enemy.IsWithinMeleeRange)
        {
            ApproachEngagedEnemy(enemy, engaged);
            return true;
        }
        if (!TryMelee(enemy)) return true;

        if (!SpellManager.GlobalCooldown)
        {
            if (me.Shapeshift == ShapeshiftForm.Cat) UseCatSkills(enemy);
            else UseBearSkills(enemy);
        }
        Status($"fighting NPC {enemy.Entry} in {me.Shapeshift} form");
        return true;
    }

    private bool TryEnterSoloFeral(WoWUnit enemy, int healReserve)
    {
        var me = _scene.Me;
        if (!enemy.IsWithinMeleeRange || me.Shapeshift != ShapeshiftForm.Normal) return false;
        var bear = Known(SoloFeralRotation.BearForm);
        var cat = Known(SoloFeralRotation.CatForm);
        var form = SoloFeralRotation.Form(me.Level, bear != null, cat != null) switch
        {
            SoloFeralRotation.BearForm => bear,
            SoloFeralRotation.CatForm => cat,
            _ => null
        };
        if (form == null) return false;
        int formCost = form.PowerCost > 0 ? form.PowerCost :
            (int)Math.Ceiling(me.BaseMana * form.ManaCostPercent / 100.0);
        // Budget a heal even when full health prevents FightPolicy from selecting one this tick.
        int healCost = healReserve > 0 ? healReserve : (Known(5185) ?? Known(774))?.PowerCost ?? 0;
        return SoloFeralRotation.CanShift(me.HealthPercent, me.CurrentMana, formCost, healCost) && Cast(form, me);
    }

    private void UseCatSkills(WoWUnit enemy)
    {
        var me = _scene.Me;
        int comboPoints = me.ComboPoints;
        int energy = me.CurrentEnergy;
        if (comboPoints < 4 && enemy.HealthPercent >= 50 && Known(5217) is { } fury &&
            !me.HasAura(fury.Name) && energy >= fury.PowerCost && Cast(fury, me)) return;

        var auras = enemy.GetAllAuras();
        bool HasBleed(int id) => Known(id) is { } spell &&
            auras.Any(aura => aura.CreatorGuid == me.Guid && aura.Name == spell.Name);
        foreach (int id in SoloFeralRotation.CatSkills(comboPoints, enemy.HealthPercent,
            !enemy.IsElemental && !enemy.IsMechanical, HasBleed(1822), HasBleed(1079)))
            if (Known(id) is { } spell && energy >= spell.PowerCost && Cast(spell, enemy)) break;
    }

    private void UseBearSkills(WoWUnit enemy)
    {
        var me = _scene.Me;
        if ((enemy.IsCasting || enemy.IsChanneling) && me.CurrentRage >= 10 && Cast(5211, enemy)) return;
        if (me.CurrentRage >= 16 && Known(6807) is { } maul &&
            !Lua.GetReturnVal<bool>($"return IsCurrentSpell((GetSpellInfo({maul.Id})))", 0))
            Cast(maul, enemy);
    }
}
