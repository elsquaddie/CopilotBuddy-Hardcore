#pragma once

// Independent series. No AI()->AttackStart for either trial creature. The
// normal attackability, reaction radius and assistance rules decide contact.
namespace BPosition
{
struct Lure
{
    uint32 serial = 0, index = 0;
    uint32 spell = 0, start = 0, issued = 0, health = 0, resume = 0;
    bool stood = false, hit = false, decreased = false, unresolved = false;
    bool ordered = false, sent = false, engaged = false, joined = false, verified = false;
};

inline bool Natural()
{
    static bool const enabled = [] {
        std::string requested;
        std::ifstream(std::string(Root) + "field-natural-run") >> requested;
        return BattleMode::Enabled() && !requested.empty() && requested == TraceV2::Run();
    }();
    return enabled;
}

inline void LureEvent(Player* p, MassPractice const& state, Lure const& lure, char const* event, uint32 detail)
{
    auto const& target = state.opponents[lure.index];
    Record(p, event, state.serial, detail, state.elapsed, target.guid.GetCounter(),
           state.opponents[1-lure.index].guid.GetCounter(), nullptr, "b1");
}

inline float ClearanceFor(Player* p, Creature* target, Creature* neighbor)
{
    if (!p->IsWithinLOSInMap(target) || !p->IsValidAttackTarget(target))
        return -1000.f;
    float gap = ForecastClearance(p, neighbor, LocationOf(target), LocationOf(p));
    // Prefer a hostile that can be drawn along a clean line; prefer a
    // melee enemy to one that can keep casting next to the second actor.
    float priority = FieldDruid::RangedThreat(target) ? 0.f : 2.f;
    return gap + priority;
}

inline void NaturalHit(Unit* target, Unit* attacker, int32 damage, SpellInfo const* info)
{
    auto* p = attacker ? attacker->ToPlayer() : nullptr;
    if (!p || !target || !info || damage <= 0 || !Natural()) return;
    auto* m = Find(p);
    if (!m) return;
    auto& state = Local<MassPractice>(*m);
    auto& lure = Local<Lure>(*m);
    if (!state.active || lure.serial != state.serial || !lure.spell || lure.hit || lure.joined
        || info->Id != lure.spell || state.elapsed - lure.issued > 5000
        || state.opponents[lure.index].guid != target->GetGUID()) return;
    lure.hit = true;
    LureEvent(p, state, lure, "b1_pull_hit", info->Id);
}

inline bool AwaitingPull(Member& member, MassPractice const& state)
{
    if (!Natural() || state.contact) return false;
    auto const& lure = Local<Lure>(member);
    return lure.serial == state.serial && !lure.joined && !lure.engaged
        && ((!lure.ordered && state.elapsed - lure.start < 2500)
            || (lure.sent && state.elapsed - lure.issued < 5000));
}

inline void Request(Player* p, PlayerbotAI* ai, MassPractice const& state, Lure& lure)
{
    auto* target = p->GetMap()->GetCreature(state.opponents[lure.index].guid);
    if (!target || !target->IsAlive() || p->IsInCombat() || !p->getAttackers().empty()) return;
    if (state.elapsed < lure.resume) return;
    if (!p->IsStandState() && !lure.stood && state.elapsed - lure.start < 2000)
    {
        // PlayerbotAI::CastSpell spends its first action standing up and returns false.
        lure.stood = true;
        p->SetStandState(UNIT_STAND_STATE_STAND);
        lure.resume = state.elapsed + 400;
        LureEvent(p, state, lure, "b1_pull_stand", 0);
        return;
    }
    auto* owner = Find(p);
    bool fast = owner && B5::Fast(Local<BattleMode::Assignment>(*owner).search);
    auto* moon = fast ? Druid::Learned(p, 8921) : nullptr;
    if (moon && p->GetPower(POWER_MANA) < FieldDruid::Mana(p, moon) + FieldDruid::Reserve(p, true))
        fast = false;
    for (auto base : (fast ? std::array{8921u, 5176u} : std::array{5176u, 8921u}))
    {
        auto* spell = Druid::Learned(p, base);
        if (!Druid::Ready(p, spell) || !p->IsWithinLOSInMap(target)
            || (p->isMoving() && spell->CalcCastTime(p) > 0)
            || !ai->CanCastSpell(spell->Id, target)) continue;
        lure.ordered = true;
        lure.spell = spell->Id;
        lure.health = target->GetHealth();
        lure.issued = state.elapsed;
        lure.sent = ai->CastSpell(spell->Id, target);
        if (!lure.sent) lure.spell = 0;
        LureEvent(p, state, lure, lure.sent ? "b1_pull_sent" : "b1_pull_refused", spell->Id);
        return;
    }
    if (state.elapsed - lure.start >= 2500)
    {
        lure.ordered = true;
        LureEvent(p, state, lure, "b1_pull_unavailable", 0);
    }
}

inline bool NaturalPull(Player* p, PlayerbotAI* ai, Member& member, MassPractice const& state)
{
    if (!Natural() || state.planned != 2) return false;
    auto* a = p->GetMap()->GetCreature(state.opponents[0].guid);
    auto* b = p->GetMap()->GetCreature(state.opponents[1].guid);
    if (!a || !b) return true; // Ordinary missing-NPC validation owns this case.
    auto& lure = Local<Lure>(member);
    lure = {};
    lure.serial = state.serial;
    lure.start = state.elapsed;
    auto select = BattleMode::Positioning(member, state);
    if (select && ClearanceFor(p, b, a) > ClearanceFor(p, a, b)) lure.index = 1;
    LureEvent(p, state, lure, "b1_natural", select);
    Request(p, ai, state, lure);
    return true;
}

inline void NaturalWatch(Player* p, PlayerbotAI* ai, Member& member, MassPractice const& state,
                         bool engaged, uint32 elapsed)
{
    if (!Natural()) return;
    auto& lure = Local<Lure>(member);
    if (lure.serial != state.serial || lure.verified || lure.joined) return;
    auto const& target = state.opponents[lure.index];
    auto const& other = state.opponents[1-lure.index];
    auto* npc = p->GetMap()->GetCreature(target.guid);
    auto* neighbor = p->GetMap()->GetCreature(other.guid);
    if (lure.hit && npc && npc->IsAlive() && npc->GetHealth() < lure.health)
        lure.decreased = true;
    if (lure.sent && !lure.hit && !lure.unresolved && (state.elapsed - lure.issued >= 5000 || target.killed))
    {
        lure.unresolved = true;
        LureEvent(p, state, lure, "b1_pull_unconfirmed", lure.spell);
    }
    bool joined = !neighbor || !neighbor->IsAlive() || neighbor->IsInCombat() || other.killed
        || !Local<BattleMode::Assignment>(member).extras.empty()
        || std::any_of(p->getAttackers().begin(), p->getAttackers().end(),
                       [&](Unit* attacker) { return attacker->GetGUID() != target.guid; });
    if (joined)
    {
        lure.joined = true;
        LureEvent(p, state, lure, "b1_neighbor_joined", lure.engaged);
        if (BattleMode::Positioning(member, state) && npc && npc->IsAlive() && neighbor && neighbor->GetVictim() == p)
        {
            auto& h = Local<Hold>(member);
            h = {};
            h.serial = state.serial;
            Plan(p, state, h);
        }
        return;
    }
    if (!lure.engaged && npc && npc->GetVictim() == p)
    {
        lure.engaged = true;
        LureEvent(p, state, lure, "b1_single_contact", lure.sent);
    }
    if (SingleProof(lure.sent, lure.hit, lure.decreased, lure.engaged, target.killed,
                    !engaged && state.quiet + elapsed >= 1800, lure.joined))
    {
        lure.verified = true;
        LureEvent(p, state, lure, "b1_single_verified", lure.sent);
        return;
    }
    if (!lure.ordered && !lure.engaged && !engaged)
        Request(p, ai, state, lure);
}
}
