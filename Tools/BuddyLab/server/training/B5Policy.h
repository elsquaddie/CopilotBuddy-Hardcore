#pragma once

namespace B5
{
// Eight cohorts cover all combinations separately for solo and replay. Slot 1 is always the
// existing control. The other two slots never duplicate a nominated trial.
constexpr unsigned Variant(unsigned slot, unsigned cohort, unsigned index, unsigned nominee)
{
    if (slot == 1) return 0;
    unsigned bits = ((index * 3) % 8) ^ ((cohort / 2) % 4) ^ ((cohort % 2) * 4) ^ (((cohort / 8) % 2) * 7);
    unsigned first = 1 + bits;
    unsigned second = 1 + (bits ^ 7);
    if (!nominee || nominee > 8) return slot == 2 ? first : second;
    return slot == 2 ? nominee : (second == nominee ? first : second);
}

constexpr bool Fast(unsigned id) { return id && ((id - 1) & 1); }
constexpr bool Sustain(unsigned id) { return id && ((id - 1) & 2); }
constexpr bool Conserve(unsigned id) { return id && ((id - 1) & 4); }

constexpr bool RescueMelee(unsigned id, float hp, float loss, unsigned inReach)
{
    return id && inReach && hp - 2.f * loss <= 36.f;
}

constexpr bool CastFirst(unsigned id, float hp, float loss, unsigned threats, bool safe)
{
    return Fast(id) && threats == 1 && safe && hp >= 75.f && hp - 3.f * loss >= 70.f;
}
}
