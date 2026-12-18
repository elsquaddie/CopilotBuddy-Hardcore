#pragma once
namespace BCombat
{
struct FollowUp
{
    uint32 serial = 0, since = 0;
    bool issued = false, observed = false;
};

// The remaining target is part of the same objective. Do not turn a quiet
// interval after an isolated kill into an automatic escape or an unsafe chase.
inline bool Resume(Player* p, PlayerbotAI* ai, Member& member, MassPractice& state, bool engaged)
{
    if (!BPosition::Natural() || Local<BattleMode::Assignment>(member).arm != 3) return false;
    auto const& lure = Local<BPosition::Lure>(member);
    if (lure.serial != state.serial || !lure.verified) return false;
    auto& next = Local<FollowUp>(member);
    auto const& remaining = state.opponents[1 - lure.index];
    auto* enemy = p->GetMap()->GetCreature(remaining.guid);
    if (!enemy || remaining.killed || !enemy->IsAlive()) return false;
    auto log = [&](char const* name, uint32 info) {
        Record(p, name, state.serial, info, state.elapsed, remaining.guid.GetCounter(), p->GetHealth(), nullptr, "b");
    };
    if (next.serial == state.serial)
    {
        if (!next.issued || next.observed) return false;
        if (enemy->GetVictim() == p || state.elapsed - next.since >= 5000)
        {
            next.observed = true;
            log(enemy->GetVictim() == p ? "b3_resume_confirmed" : "b3_resume_unconfirmed", enemy->GetEntry());
            return false;
        }
        // The hero can enter combat before a projectile reaches its target.
        return !engaged;
    }
    next = {state.serial, state.elapsed};
    if (engaged || state.fieldRetreat || Local<Trail>(member).retreating || state.elapsed > 45000
        || !Local<BattleMode::Assignment>(member).extras.empty() || p->GetHealthPct() < 80.f
        || p->GetPower(POWER_MANA) * 2 < p->GetMaxPower(POWER_MANA)
        || enemy->isElite() || enemy->GetLevel() > p->GetLevel() || enemy->IsInCombat()
        || !p->IsWithinLOSInMap(enemy) || !p->IsValidAttackTarget(enemy) || !StableRoundGround(p)
        || p->isMoving() || p->IsNonMeleeSpellCast(false))
    {
        log("b3_resume_unsafe", enemy->GetEntry());
        return false;
    }
    auto near = Watch(p, 55.f);
    for (auto* mob : near)
        if (!state.Includes(mob->GetGUID()) && ForecastClearance(p, mob, LocationOf(enemy), LocationOf(p)) < Buffer(p, mob))
        {
            log("b3_resume_blocked", mob->GetEntry());
            return false;
        }
    for (auto base : {5176u, 8921u})
    {
        auto* spell = Druid::Learned(p, base);
        if (!ReadyCombatSpell(p, enemy, spell) || !BPosition::Allowed(p, member, enemy, spell->Id)
            || FieldDruid::Mana(p, spell) + FieldDruid::Reserve(p, false) > p->GetPower(POWER_MANA)
            || !ai->CanCastSpell(spell->Id, enemy)) continue;
        next.issued = ai->CastSpell(spell->Id, enemy);
        log(next.issued ? "b3_resume_sent" : "b3_resume_refused", spell->Id);
        return next.issued;
    }
    log("b3_resume_unavailable", enemy->GetEntry());
    return false;
}
}
