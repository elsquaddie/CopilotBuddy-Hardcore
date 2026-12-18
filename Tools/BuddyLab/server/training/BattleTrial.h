#pragma once
namespace B5
{
struct Trial
{
    bool active = false;
    uint32 nominee = 0;
};

inline Trial const& Current()
{
    static Trial const trial = [] {
        std::ifstream file(std::string(Root) + "field-b5-run");
        std::string run;
        uint32 nominee;
        if (!(file >> run >> nominee) || !BattleMode::Enabled() || run != TraceV2::Run() || nominee > 8)
            return Trial{};
        return Trial{true, nominee};
    }();
    return trial;
}
inline bool Active() { return Current().active; }
}

namespace BattleMode
{
inline bool Enabled()
{
    static bool const enabled = [] {
        std::string paired, battle;
        std::ifstream(std::string(Root) + "field-battle-run") >> battle;
        std::ifstream(std::string(Root) + "field-paired-run") >> paired;
        return !battle.empty() && battle == paired && battle == TraceV2::Run()
            && FieldTrials() && FieldMatch::DeferredDecision();
    }();
    return enabled;
}

inline uint32 Candidate()
{
    static uint32 const value = [] {
        std::string id, key, source;
        std::ifstream input(std::string(Root) + "field-battle-run");
        if (!(input >> id >> key >> source) || id != TraceV2::Run() || id == source || source == "none")
            return 0u;
        return key == "1-0" ? 10u : key == "2-0" ? 20u : key == "3-1" ? 31u : key == "3-2" ? 32u : 0u;
    }();
    return value;
}
inline void Assign(Member const& member, MassPractice const& state)
{
    auto& a = Local<Assignment>(member);
    a = {};
    if (!Enabled()) return;
    a.serial = state.serial;
    uint32 block = MassHash((state.order - 1) / 3 ^ MassHash(member.index + 0xab71u));
    // Keep one unchanged control. Allocate the nominated component or
    // combined policy in its own slot and continue testing the other slot.
    uint32 candidate = Candidate();
    uint32 slot = MassArm(member, state.order);
    if (B5::Active())
    {
        a.search = B5::Variant(slot, (state.order - 1) / 3, member.index, B5::Current().nominee);
        if (a.search)
        {
            a.arm = 3;
            a.variant = B5::Sustain(a.search) ? 2 : 1;
        }
        return;
    }
    if (candidate && slot == (candidate < 30 ? 2u : 3u))
    {
        a.arm = candidate / 10;
        a.variant = candidate % 10;
        return;
    }
    switch (slot)
    {
        case 2: a.arm = 1 + (block & 1u); break;
        case 3: a.arm = 3; a.variant = 1 + ((block >> 1) & 1u); break;
        default: break;
    }
}
inline bool Positioning(Member const& member, MassPractice const& state)
{
    auto const& a = Local<Assignment>(member);
    return a.serial == state.serial && (a.arm & 1u);
}
inline bool Healing(Member const& member, MassPractice const& state)
{
    return Local<Assignment>(member).serial == state.serial && Healing(member);
}
}
