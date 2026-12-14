// Compile with clang++ -std=c++20 -fsyntax-only. No game process required.
#include "BPositionPolicy.h"
using namespace BPosition;
static_assert(Choose(true, true, true, false, false) == Sleep);
static_assert(Choose(false, true, true, false, false) == Roots);
static_assert(Choose(false, true, true, true, false) == None);
static_assert(Choose(true, false, true, false, true) == None);
static_assert(Choose(true, true, true, false, true) == None);
// 15000306: one tick outside melee range was not stable separation.
static_assert(!Separated(5.03f, 5.f, 7.f, 0.25f));
static_assert(Separated(14.68f, 5.f, 7.f, 0.25f)); // 13000194
static_assert(!Separated(9.f, 8.f, 7.f, .3f));
static_assert(!SafeHit(false, true, false)); // area
static_assert(!SafeHit(false, false, true)); // cleave
static_assert(!SafeHit(true, false, false)); // controlled
static_assert(SafeHit(false, false, false));

// 13000188 and 22000311 already had room. An exposed turn buys no cover.
static_assert(!UsefulMove(false, true, false));
static_assert(UsefulMove(false, true, true));
static_assert(UsefulMove(true, false, false));
static_assert(!UsefulMove(true, false, true));

static_assert(WaitForCover(40, 12000, 95.f, 1.f));
static_assert(!WaitForCover(2400, 12000, 95.f, 1.f));
static_assert(!WaitForCover(20, 1200, 95.f, 1.f));
static_assert(!WaitForCover(20, 12000, 60.f, 14.f));

static_assert(SingleProof(true, true, true, true, true, true, false));
static_assert(!SingleProof(false, true, true, true, true, true, false));
static_assert(!SingleProof(true, false, true, true, true, true, false));
static_assert(!SingleProof(true, true, false, true, true, true, false));
static_assert(!SingleProof(true, true, true, false, true, true, false));
static_assert(!SingleProof(true, true, true, true, false, true, false));
static_assert(!SingleProof(true, true, true, true, true, false, false));
static_assert(!SingleProof(true, true, true, true, true, true, true));
