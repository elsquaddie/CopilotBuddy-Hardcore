#pragma once
#include "DecisionContract.h"

// Inside BuddyHardcore. The trace is observational and disabled outside its named run.
namespace TraceV2
{
struct State
{
    uint32 serial = 0, seq = 0, next = 0, cmd = 0, since = 0;
    Position origin;
    bool pending = false;
    std::unordered_map<uint64, uint32> damage;
};
inline std::string const& Run()
{
    static std::string const run = [] {
        std::string id, allowed;
        std::ifstream(std::string(Root) + "../.training-run") >> id;
        std::ifstream(std::string(Root) + "field-trace-run") >> allowed;
        return id == allowed ? id : std::string{};
    }();
    return run;
}

inline void XYZ(std::ostream& out, Position const& x)
{
    out << '[' << x.GetPositionX() << ',' << x.GetPositionY() << ',' << x.GetPositionZ() << ']';
}

inline void Target(std::ostream& out, ObjectGuid id)
{
    if (id)
        out << '"' << id.GetRawValue() << '"';
    else
        out << "null";
}

inline void Cast(std::ostream& out, Unit* unit)
{
    auto* spell = unit->GetCurrentSpell(CURRENT_GENERIC_SPELL);
    if (!spell)
        spell = unit->GetCurrentSpell(CURRENT_CHANNELED_SPELL);
    if (!spell)
    {
        out << ",\"rank_spell_id\":null,\"casting_ms\":null,\"cast_target\":null";
        return;
    }
    out << ",\"rank_spell_id\":" << spell->GetSpellInfo()->Id
        << ",\"casting_ms\":" << spell->GetCastTimeRemaining() << ",\"cast_target\":";
    Target(out, spell->m_targets.GetUnitTargetGUID());
}

inline void Enemy(std::ostream& out, Player* p, Unit* u, State const& s, bool planned)
{
    auto id = u->GetGUID().GetRawValue();
    auto it = s.damage.find(id);
    out << "{\"id\":\"" << id << "\",\"counter\":" << u->GetGUID().GetCounter()
        << ",\"planned\":" << planned << ",\"entry\":" << u->GetEntry() << ",\"level\":" << unsigned(u->GetLevel())
        << ",\"dx\":" << u->GetPositionX() - p->GetPositionX()
        << ",\"dy\":" << u->GetPositionY() - p->GetPositionY()
        << ",\"dz\":" << u->GetPositionZ() - p->GetPositionZ()
        << ",\"distance\":" << p->GetExactDist(u) << ",\"reach\":" << u->GetMeleeRange(p)
        << ",\"in_reach\":" << u->IsWithinMeleeRange(p) << ",\"los\":" << p->IsWithinLOSInMap(u)
        << ",\"visible\":" << p->CanSeeOrDetect(u) << ",\"hp\":" << u->GetHealth()
        << ",\"combat\":" << u->IsInCombat() << ",\"attacking\":" << (u->GetVictim() == p)
        << ",\"moving\":" << u->isMoving() << ",\"speed\":" << u->GetSpeed(MOVE_RUN)
        << ",\"root\":" << u->HasAuraType(SPELL_AURA_MOD_ROOT)
        << ",\"stun\":" << u->HasAuraType(SPELL_AURA_MOD_STUN)
        << ",\"damage\":" << (it == s.damage.end() ? 0 : it->second) << ",\"victim\":";
    Target(out, u->GetVictim() ? u->GetVictim()->GetGUID() : ObjectGuid{});
    Cast(out, u);
    out << '}';
}

inline void Write(Player* p, Member& m, MassPractice const& b, char const* event,
                  uint32 outcome = 0, Position const* destination = nullptr)
{
    if (Run().empty() || !b.active)
        return;
    auto& s = Local<State>(m);
    if (s.serial != b.serial)
        return;
    std::ostringstream out;
    out.precision(9);
    out << "{\"schema_version\":" << DecisionV2::Schema << ",\"source\":\"core\",\"run\":\"" << Run()
        << "\",\"slot\":" << m.index + 1 << ",\"encounter_id\":\"" << b.serial
        << "\",\"player_guid\":\"" << p->GetGUID().GetCounter() << "\",\"seq\":" << ++s.seq
        << ",\"ms\":" << b.elapsed << ",\"event\":\"" << event << "\",\"zone_id\":" << p->GetZoneId()
        << ",\"area_id\":" << p->GetAreaId() << ",\"pos\":";
    XYZ(out, p->GetPosition());
    out << ",\"hp\":" << p->GetHealth() << ",\"max_hp\":" << p->GetMaxHealth()
        << ",\"mana\":" << p->GetPower(POWER_MANA) << ",\"max_mana\":" << p->GetMaxPower(POWER_MANA) << ",\"rage\":" << p->GetPower(POWER_RAGE)
        << ",\"energy\":" << p->GetPower(POWER_ENERGY) << ",\"form\":" << unsigned(p->GetShapeshiftForm())
        << ",\"moving\":" << p->isMoving() << ",\"auras\":";
    FieldMatch::AurasOf(out, p);
    out << ",\"spline_active\":" << (p->movespline && p->movespline->Initialized()
        && !p->movespline->Finalized() && !p->movespline->onTransport);
    out << ",\"selected\":";
    Target(out, p->GetTarget());
    out << ",\"victim\":";
    Target(out, p->GetVictim() ? p->GetVictim()->GetGUID() : ObjectGuid{});
    Cast(out, p);
    out << ",\"arm\":" << FieldMatch::CurrentArm(b) << ",\"assigned\":" << b.arm
        << ",\"retreat\":" << b.fieldRetreat << ",\"withdrawal\":" << b.fieldWithdrawal
        << ",\"command_id\":" << s.cmd << ",\"enemies\":[";
    bool first = true;
    for (auto const& npc : b.opponents)
        if (npc.guid)
            if (auto* u = p->GetMap()->GetCreature(npc.guid))
            {
                if (!first) out << ',';
                Enemy(out, p, u, s, true);
                first = false;
            }
    for (auto* u : p->getAttackers())
        if (!b.Includes(u->GetGUID()))
        {
            if (!first) out << ',';
            Enemy(out, p, u, s, false);
            first = false;
        }
    out << ']';
    if (destination)
    {
        out << ",\"destination\":";
        XYZ(out, *destination);
        out << ",\"action\":\"withdraw\",\"reason\":\"route_selected\",\"alternatives\":[\"fight\",\"control\"],"
               "\"reconsider\":\"new_attacker_or_no_gain\",\"confidence\":null,\"age_ms\":0,"
               "\"unavailable\":[\"confidence\",\"ack\"],\"gate\":\"" << DecisionV2::Gate(0, true) << '"';
    }
    if (outcome) out << ",\"server_code\":" << outcome;
    out << "}\n";
    std::ofstream(std::string(Root) + "trace-" + std::to_string(m.index + 1) + ".jsonl", std::ios::app) << out.str();
}

inline void Begin(Player* p, Member& m, MassPractice const& b)
{
    if (Run().empty()) return;
    auto& s = Local<State>(m);
    s = {};
    s.serial = b.serial;
    s.next = 250;
    Write(p, m, b, "start");
}

inline void Sample(Player* p, Member& m, MassPractice const& b)
{
    if (Run().empty()) return;
    auto& s = Local<State>(m);
    if (s.pending && b.elapsed > s.since && p->GetExactDist(s.origin) >= 2.f)
    {
        Write(p, m, b, "displaced");
        s.pending = false;
    }
    if (b.elapsed >= s.next)
    {
        Write(p, m, b, "frame");
        s.next = (b.elapsed / 250 + 1) * 250;
    }
}

inline void Damage(Unit* attacker, Unit* victim, uint32 damage)
{
    if (Run().empty() || !attacker || !victim) return;
    if (auto* p = victim->ToPlayer())
        if (auto* m = Find(p); m && Local<MassPractice>(*m).active)
            Local<State>(*m).damage[attacker->GetGUID().GetRawValue()] += damage;
}
}

void TrainingMove(Player* p, Position const& destination, bool sent)
{
    if (TraceV2::Run().empty()) return;
    auto* m = Find(p);
    if (!m) return;
    auto& b = Local<MassPractice>(*m);
    if (!b.active) return;
    auto& s = Local<TraceV2::State>(*m);
    if (!sent)
    {
        ++s.cmd;
        s.origin = p->GetPosition();
        s.since = b.elapsed;
    }
    s.pending = sent;
    TraceV2::Write(p, *m, b, sent ? "sent" : "intent", 0, &destination);
}
