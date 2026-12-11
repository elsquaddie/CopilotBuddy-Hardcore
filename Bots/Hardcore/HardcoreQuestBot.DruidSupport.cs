using Styx.Logic.Combat;
using Styx.WoWInternals;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private const int CurePoison = 8946;
    private const int AbolishPoison = 2893;
    private const int RemoveCurse = 2782;
    private const int Rejuvenation = 774;
    private const int Regrowth = 8936;
    private const int MarkOfTheWild = 1126;
    private const int Thorns = 467;

    private double _nextDruidDispel;

    private bool CanUseDruidSupport()
    {
        var me = _scene.Me;
        if (_scene.Busy || _pendingPull != 0 || me.IsMounted || me.IsMoving || me.IsFalling ||
            me.IsCasting || WoWMovement.ClickToMoveInfo.IsClickMoving || _scene.Now < _nextCast ||
            _scene.Now < _refreshmentUntil || SpellManager.GlobalCooldown)
            return false;
        var position = HardcoreTelemetry.XY(me.Location);
        return Clear([new(position, 0), new(position, 2)], NoTarget);
    }

    private bool TryDruidDispel(WoWAuraCollection auras)
    {
        if (_scene.Now < _nextDruidDispel) return false;
        var types = auras.Where(aura => aura.IsHarmful).Select(aura => aura.Spell?.DispelType).ToHashSet();
        bool poison = types.Contains(WoWDispelType.Poison) && !auras.Any(aura => aura.SpellId == AbolishPoison);
        if ((poison && (TryDruidSupportSpell(AbolishPoison) || TryDruidSupportSpell(CurePoison))) ||
            (types.Contains(WoWDispelType.Curse) && TryDruidSupportSpell(RemoveCurse)))
        {
            _nextDruidDispel = _scene.Now + 3;
            return true;
        }
        return false;
    }

    private bool TryDruidSupportSpell(int spellId, WoWAuraCollection? auras = null)
    {
        var me = _scene.Me;
        if (AffordableSpell(spellId) is not { } spell || auras?.Any(aura => aura.Name == spell.Name) == true ||
            !Cast(spell, me))
            return false;
        Status($"self-support with {spell.Name} (health {me.HealthPercent:0}%, mana {me.ManaPercent:0}%)");
        return true;
    }

    private bool TryDruidRecovery()
    {
        if (!CanUseDruidSupport()) return false;
        var me = _scene.Me;
        var auras = me.GetAllAuras();
        if (TryDruidDispel(auras)) return true;
        if (me.ManaPercent < 25) return false;
        if (me.HealthPercent < 65)
            return TryDruidSupportSpell(Regrowth, auras);
        if (me.HealthPercent > 85) return false;
        if (Known(Rejuvenation) is not { } hot) return false;
        return auras.Any(aura => aura.Name == hot.Name) || TryDruidSupportSpell(Rejuvenation);
    }
}
