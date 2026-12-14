#pragma once

namespace BHealing
{
template<class Unit>
constexpr bool Self(Unit const* target, Unit const* healer)
{
    return target && target == healer;
}
// A pre-pull request can never claim a later autonomous cast of the same rank.
struct Charge
{
    unsigned spell = 0, before = 0;
    bool preparation = false;
    bool Matches(unsigned rank, bool staged) const
    {
        return spell && spell == rank && preparation == staged;
    }
    void Cancel(unsigned rank)
    {
        if (spell == rank) *this = {};
    }
};

constexpr bool Debit(unsigned before, unsigned after, unsigned cost)
{
    return before >= after && before - after == cost;
}

enum Choice : unsigned { None, Touch = 5185, Hot = 774, Regrowth = 8936, Double };

constexpr Choice Prepull(unsigned near, bool strong, bool hot, bool regrowth)
{
    if (!strong && near < 2) return None;
    if ((near >= 3 || (near >= 2 && strong)) && hot && regrowth) return Double;
    if (strong && regrowth && !hot) return Regrowth;
    return hot ? Hot : regrowth ? Regrowth : None;
}

constexpr bool Safe(float hp, float loss, unsigned castMs, unsigned protection, bool moving, bool exposed)
{
    if (!castMs) return hp > loss * .25f;
    if (moving || exposed) return false;
    if (protection >= castMs + 550) return true;
    // Allow a cast through moderate pressure with room for one pushback and a reaction.
    return hp - loss * (1.1f + castMs / 1000.f) >= 38.f;
}

constexpr Choice Choose(float hp, float loss, bool hot, bool regrowth, bool directReady,
                        bool regrowthReady, bool hotReady, bool instant)
{
    if (hp > 82.f) return None;
    bool urgent = hp <= 53.f || hp - 3.f * loss <= 40.f;
    if (directReady && (urgent || instant)) return Touch;
    if (!regrowth && regrowthReady && hp <= 72.f && (loss >= 1.5f || urgent)) return Regrowth;
    if (directReady && hp <= 67.f && (hot || regrowth || !hotReady)) return Touch;
    if (!hot && hotReady && hp - 3.f * loss > 10.f && (!regrowth || loss >= 3.f)) return Hot;
    return None;
}
}
