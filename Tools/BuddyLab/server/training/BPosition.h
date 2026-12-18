#pragma once
#include "BPositionPolicy.h"

// Local B only. The chosen formation slot belongs to this serial, never the next pull.
namespace BPosition
{
struct Hold
{
    uint32 serial = 0, spell = 0, until = 0, remaining = 0, retry = 0, arrived = 0;
    uint32 attempts = 0, steps = 0;
    ObjectGuid protectedId, focus;
    bool outside = false, unsafe = false, dot = false, cover = false, hidden = false, pulled = false;
    Position anchor;
};

inline void Log(Player* p, MassPractice const& state, char const* name, Hold const& h, uint32 value = 0)
{
    Record(p, name, state.serial, h.spell, state.elapsed,
           h.protectedId ? h.protectedId.GetCounter() : p->GetGUID().GetCounter(), value, nullptr, "b1");
}

inline bool ForeignDamage(Creature* npc, uint32 own)
{
    for (auto type : {SPELL_AURA_PERIODIC_DAMAGE, SPELL_AURA_PERIODIC_DAMAGE_PERCENT, SPELL_AURA_PERIODIC_LEECH})
        for (auto const* effect : npc->GetAuraEffectsByType(type))
            if (effect->GetBase()->GetId() != own)
                return true;
    return false;
}

inline bool Holding(Player* p, Member& member)
{
    if (!BattleMode::Enabled()) return false;
    auto const& h = Local<Hold>(member);
    auto const& state = Local<MassPractice>(member);
    if (!state.active || !h.spell || state.serial != h.serial) return false;
    auto* add = p->GetMap()->GetCreature(h.protectedId);
    return add && add->IsAlive() && (add->HasAura(h.spell, p->GetGUID()) || h.until > state.elapsed);
}

inline bool Pending(Player* p, Member& member)
{
    return Holding(p, member) && !Local<Hold>(member).remaining;
}

inline bool Allowed(Player* p, Member& member, Unit* target, uint32 spell)
{
    if (!target || !target->IsAlive()) return false;
    auto const& h = Local<Hold>(member);
    bool own = Holding(p, member);
    bool external = false;
    auto const& state = Local<MassPractice>(member);
    if (BattleMode::Enabled() && state.active)
        for (auto const& row : state.opponents)
            if (auto* u = row.guid && !row.killed ? p->GetMap()->GetCreature(row.guid) : nullptr)
                external |= u->HasBreakableByDamageCrowdControlAura() || u->HasAuraType(SPELL_AURA_MOD_ROOT);
    if (!own && !external) return !target->HasBreakableByDamageCrowdControlAura();
    auto const* info = spell ? sSpellMgr->GetSpellInfo(spell) : nullptr;
    if (spell && !info) return false;
    auto base = info && info->GetFirstRankSpell() ? info->GetFirstRankSpell()->Id : spell;
    // Forbid every rank of Swipe and queued Maul, including a possible
    // second target from its glyph. A glyph lookup is not needed to fail closed.
    return (!own || !h.unsafe) && SafeHit((own && target->GetGUID() == h.protectedId) || target->HasBreakableByDamageCrowdControlAura(),
        base == 779 || (info && info->IsAffectingArea()), base == 6807);
}

inline Creature* Select(Player* p, MassPractice const& state, ObjectGuid excluded)
{
    Creature* best = nullptr;
    int priority = -1;
    for (auto const& row : state.opponents)
    {
        if (row.killed || !row.guid || row.guid == excluded) continue;
        auto* npc = p->GetMap()->GetCreature(row.guid);
        if (!npc || !npc->IsAlive() || npc->HasBreakableByDamageCrowdControlAura()) continue;
        int rank = (Druid::HostileCast(p, npc) ? 8 : 0) + (row.model.kind == 2 ? 4 : 0)
            + (p->IsWithinLOSInMap(npc) ? 2 : 0) + (p->IsWithinMeleeRange(npc) ? 1 : 0);
        if (rank > priority)
        {
            priority = rank;
            best = npc;
        }
    }
    return best;
}

inline Creature* Focus(Player* p, Member& member, MassPractice const& state)
{
    auto& h = Local<Hold>(member);
    auto* focus = Select(p, state, Holding(p, member) ? h.protectedId : ObjectGuid{});
    return focus && Allowed(p, member, focus, 0) ? focus : nullptr;
}

inline SpellInfo const* Option(Player* p, Creature* npc)
{
    auto ready = [&](uint32 base) {
        auto* info = Druid::Learned(p, base);
        return info && p->GetSpellHistory()->IsReady(info) && !npc->IsImmunedToSpell(info)
            && p->IsWithinDistInMap(npc, p->GetSpellMaxRangeForTarget(npc, info));
    };
    auto type = npc->GetCreatureType();
    auto choice = Choose(type == CREATURE_TYPE_BEAST || type == CREATURE_TYPE_DRAGONKIN, ready(Sleep),
        p->IsOutdoors() && ready(Roots), FieldDruid::RangedThreat(npc), ForeignDamage(npc, 0));
    return choice == None ? nullptr : Druid::Learned(p, choice);
}

inline bool Plan(Player* p, MassPractice const& state, Hold& h)
{
    auto* focus = Select(p, state, {});
    if (!focus) return false;
    for (auto const& row : state.opponents)
    {
        if (!row.guid || row.killed || row.guid == focus->GetGUID()) continue;
        auto* npc = p->GetMap()->GetCreature(row.guid);
        if (!npc || !npc->IsAlive() || !p->IsWithinLOSInMap(npc) || npc->HasBreakableByDamageCrowdControlAura())
            continue;
        auto* spell = Option(p, npc);
        if (!spell) continue;
        h.focus = focus->GetGUID();
        h.protectedId = row.guid;
        h.spell = spell->Id;
        Log(p, state, "b1_plan", h, h.focus.GetCounter());
        return true;
    }
    return false;
}

inline void Pull(Player* p, PlayerbotAI* ai, Member& member, MassPractice const& state, Creature* first)
{
    if (!BattleMode::Enabled() || !BattleMode::Positioning(member, state) || state.planned < 2)
    {
        PracticeAttack(ai).Pull(first);
        return;
    }
    auto& h = Local<Hold>(member);
    h = {};
    h.serial = state.serial;
    if (!Plan(p, state, h))
    {
        Log(p, state, "b1_no_control", h);
        auto* priority = Select(p, state, {});
        PracticeAttack(ai).Pull(priority ? priority : first);
    }
}

inline bool Cast(Player* p, PlayerbotAI* ai, MassPractice const& state, Hold& h, Creature* add)
{
    auto* info = Option(p, add);
    if (!info || info->Id != h.spell || add->GetVictim() != p || !p->IsWithinLOSInMap(add))
        return false;
    auto* reserve = Druid::Learned(p, FieldDruid::Rejuvenation);
    int32 cost = info->CalcPowerCost(p, info->GetSchoolMask());
    if (reserve) cost += reserve->CalcPowerCost(p, reserve->GetSchoolMask());
    if (int32(p->GetPower(POWER_MANA)) < cost) return false;
    if (p->isMoving()) p->StopMoving();
    if (p->GetVictim() == add) p->AttackStop();
    if (p->GetCurrentSpell(CURRENT_MELEE_SPELL)) p->InterruptSpell(CURRENT_MELEE_SPELL);
    if (p->GetShapeshiftForm() != FORM_NONE) ai->RemoveShapeshift();
    if (!Druid::Ready(p, info) || !ai->CanCastSpell(h.spell, add) || !ai->CastSpell(h.spell, add))
        return false;
    h.until = state.elapsed + uint32(std::max(0, int32(info->CalcCastTime(p)))) + 1200;
    h.unsafe = true;
    Log(p, state, "b1_sent", h, h.until);
    return true;
}

#include "BPositionRoute.h"

inline bool Control(Player* p, PlayerbotAI* ai, Member& member, MassPractice const& state, uint32 elapsed)
{
    auto& h = Local<Hold>(member);
    if (!h.spell || state.serial != h.serial) return false;
    auto* add = p->GetMap()->GetCreature(h.protectedId);
    auto* focus = Select(p, state, h.protectedId);
    if (!add || !add->IsAlive() || !focus)
    {
        Log(p, state, "b1_target_change", h);
        h = {};
        return false;
    }
    bool danger = p->GetHealthPct() < 54.f || Local<Trail>(member).retreating || p->getAttackers().size() > 2;
    if (auto* aura = add->GetAura(h.spell, p->GetGUID()))
    {
        if (!h.remaining) Log(p, state, "b1_confirmed", h, aura->GetDuration());
        h.remaining = uint32(std::max(0, aura->GetDuration()));
        h.until = 0;
        if (!h.dot && ForeignDamage(add, h.spell))
        {
            h.dot = true;
            Log(p, state, "b1_other_dot", h);
        }
        return PositionFor(p, member, state, h, add, focus, danger);
    }
    if (h.until || h.remaining)
    {
        if (h.until > state.elapsed && !danger) return true;
        bool early = h.remaining > elapsed + 250;
        Log(p, state, !h.remaining ? "b1_unconfirmed" : early ? "b1_broken" : "b1_expired", h, h.remaining);
        auto tried = h.attempts;
        h = {};
        if (!early || danger || tried || !Plan(p, state, h)) return false;
        h.serial = state.serial;
        h.attempts = 1;
        return false;
    }
    auto* info = sSpellMgr->GetSpellInfo(h.spell);
    if (!danger && state.elapsed < 1800 && info && p->GetSpellHistory()->HasGlobalCooldown(info))
        return true;
    if (!danger && Cast(p, ai, state, h, add)) return true;
    Log(p, state, "b1_rejected", h);
    h = {};
    return false;
}
}
