#pragma once

// Included by PairedTrial.h within BuddyHardcore. Starts use the original
// pre-treatment snapshot. Only the allocated preparation precedes contact.
namespace PairedTrial
{
enum Plan : uint32 { Standard, Split, Rejuvenate, Regrow, Both, SplitHot, Legacy };

struct Hot
{
    uint32 spell = 0, tick = 0;
    std::time_t applied = 0;
};

struct Opening
{
    uint32 serial = 0, prep = 0, next = 0, pending = 0, count = 0, delay = 0;
    uint32 rooted = 0, lastRoot = 0, rootSpell = 0;
    std::array<Hot, 2> hots{};
    Plan plan = Standard;
    bool delayMeasured = false;
    bool staged = false, tryRoot = false, moved = false, outside = false;
    bool safeAttack = false, inReach = false, dot = false;
};

inline bool Enabled()
{
    static bool const enabled = [] {
        std::string requested, current;
        std::ifstream(std::string(Root) + "field-paired-run") >> requested;
        std::ifstream(std::string(Root) + "../.training-run") >> current;
        return !requested.empty() && current == requested && FieldMatch::DeferredDecision();
    }();
    return enabled;
}

inline bool Challenge()
{
    static bool const enabled = [] {
        std::string requested;
        std::ifstream(std::string(Root) + "field-challenge-run") >> requested;
        return Enabled() && !requested.empty() && requested == TraceV2::Run();
    }();
    return enabled;
}

// Assign before sealing the initial measurements. Change a resource, not its regen or cost.
inline void InitialMana(Player* p, Member const& member, MassPractice const& state)
{
    if (!Challenge()) return;
    auto cohort = (state.order - 1) / 3;
    auto percent = MassHash(cohort ^ MassHash(member.index + 1)) % 2 ? 25u : 100u;
    p->SetPower(POWER_MANA, p->GetMaxPower(POWER_MANA) * percent / 100u);
}

inline bool LegacyCohort(Member const& member, uint32 order)
{
    return ((order - 1) / 3 + member.index) % 3 == 0;
}

inline uint32 Arm(Member const& member, uint32 order)
{
    return !Enabled() || LegacyCohort(member, order) ? MassArm(member, order) : 2u;
}

inline Plan Allocate(Member const& member, MassPractice const& state)
{
    if (LegacyCohort(member, state.order))
        return Legacy;
    auto place = MassArm(member, state.order);
    bool ordinary = state.planned == 1 && state.layout < 7;
    if (place == 1 || ordinary)
        return Standard;
    auto block = ((state.order - 1) / 3 + member.index) % 6;
    if (state.planned == 2 && (block == 1 || block == 4))
        return place == 2 ? Split : SplitHot;
    if (block <= 2)
        return place == 2 ? Rejuvenate : Regrow;
    return place == 2 ? Both : Rejuvenate;
}

// before = plan/spell, after = ms since treatment assignment, hostiles = value.
inline void Event(Player* p, MassPractice const& state, Opening const& trial, char const* name,
                  uint32 code, uint32 value = 0, uint32 target = 0)
{
    Record(p, name, state.serial, code, trial.prep + state.elapsed,
           target ? target : p->GetGUID().GetCounter(), value, nullptr, "a3");
}

inline void Healing(Player* p, Member& member, uint32 gain)
{
    if (!Enabled())
        return;
    auto& state = Local<MassPractice>(member);
    auto& trial = Local<Opening>(member);
    if (!state.active || !trial.serial || trial.serial != state.serial)
        return;
    // OnHeal reports effective gain but no spell. Only associate a self
    // heal when one of our original effects has just advanced its counter.
    uint32 source = 0, count = 0;
    for (auto const* effect : p->GetAuraEffectsByType(SPELL_AURA_PERIODIC_HEAL))
        for (auto& hot : trial.hots)
        {
            auto* aura = effect->GetBase();
            if (!hot.spell || hot.spell != aura->GetId() || hot.applied != aura->GetApplyTime()
                || aura->GetCasterGUID() != p->GetGUID() || effect->GetTickNumber() <= hot.tick)
                continue;
            hot.tick = effect->GetTickNumber();
            source = hot.spell;
            ++count;
        }
    if (count)
        Event(p, state, trial, count == 1 ? "a3_hot_tick" : "a3_ambiguous_heal", count == 1 ? source : 0, gain);
}

inline void ObserveHots(Player* p, MassPractice const& state, Opening& trial)
{
    for (auto& hot : trial.hots)
    {
        if (!hot.spell)
            continue;
        auto* aura = p->GetAura(hot.spell, p->GetGUID());
        if (aura && aura->GetApplyTime() == hot.applied)
            continue;
        Event(p, state, trial, "a3_hot_lost", hot.spell, hot.tick);
        hot = {};
    }
}

inline bool Prepare(Player* p, PlayerbotAI* ai, MassPractice const& state, Opening& trial)
{
    if (trial.pending)
    {
        auto* aura = p->GetAura(trial.pending, p->GetGUID());
        if (!aura)
            return true;
        Event(p, state, trial, "a3_hot_confirmed", trial.pending, p->GetPower(POWER_MANA));
        trial.hots[trial.next++] = {trial.pending, 0, aura->GetApplyTime()};
        trial.pending = 0;
    }
    bool dual = trial.plan == Both;
    if (trial.next >= (dual ? 2u : 1u))
        return false;
    if (p->GetShapeshiftForm() != FORM_NONE && p->GetShapeshiftForm() != FORM_TREE)
    {
        ai->RemoveShapeshift();
        return true;
    }
    auto first = !trial.next && (dual || trial.plan == Regrow) ? FieldDruid::Regrowth : FieldDruid::Rejuvenation;
    auto* spell = Druid::Learned(p, first);
    if (!spell || p->HasAura(spell->Id, p->GetGUID()))
    {
        Event(p, state, trial, spell ? "a3_already_active" : "a3_not_learned", first);
        return false;
    }
    if (p->GetSpellHistory()->HasGlobalCooldown(spell) || p->IsNonMeleeSpellCast(false))
        return true;
    auto* reserve = Druid::Learned(p, 5185);
    int32 cost = spell->CalcPowerCost(p, spell->GetSchoolMask());
    if (reserve)
        cost += reserve->CalcPowerCost(p, reserve->GetSchoolMask());
    if (int32(p->GetPower(POWER_MANA)) < cost)
    {
        Event(p, state, trial, "a3_reserve", spell->Id, uint32(cost));
        return false;
    }
    Event(p, state, trial, "a3_hot_request", spell->Id, unsigned(spell->GetRank()));
    if (!Druid::Ready(p, spell) || !ai->CanCastSpell(spell->Id, p) || !ai->CastSpell(spell->Id, p))
    {
        Event(p, state, trial, "a3_hot_refused", spell->Id);
        return false;
    }
    trial.pending = spell->Id;
    return true;
}
}
