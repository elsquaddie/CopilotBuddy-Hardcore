#include <initializer_list>
#include "B5Policy.h"
using namespace B5;
static_assert(Variant(1,0,0,0)==0);
static_assert(Variant(1,3,2,5)==0);
static_assert(Variant(2,3,2,5)==5);
static_assert(Variant(3,3,2,5)!=5);
static_assert(Variant(3,0,0,1)!=1);
static_assert(Variant(2,0,0,0)!=Variant(3,0,0,0));
static_assert(!Fast(0) && !Fast(1) && Fast(2));
static_assert(!Sustain(0) && Sustain(3) && Sustain(8));
static_assert(!Conserve(0) && Conserve(5) && !Conserve(4));
static_assert(!CastFirst(0,90,0,1,true));
static_assert(CastFirst(2,90,1,1,true));
static_assert(!CastFirst(2,90,1,2,true));
static_assert(!CastFirst(2,74,1,1,true));
static_assert(!CastFirst(2,90,1,1,false));
static_assert(!CastFirst(2,80,4,1,true));
constexpr bool Balanced()
{
    for (unsigned i=0; i<25; ++i)
    {
        unsigned mask = 0;
        for (unsigned c=0; c<8; c+=2)
            for (unsigned slot : {2u,3u})
                mask |= 1u << Variant(slot,c,i,0);
        if (mask != 510) return false;
    }
    return true;
}
static_assert(Balanced());
static_assert(Fast(Variant(2,0,0,0)) != Fast(Variant(3,0,0,0)));
static_assert(RescueMelee(7,34,2,2));
static_assert(!RescueMelee(0,34,2,2));
static_assert(!RescueMelee(7,44,1,2));
static_assert(!RescueMelee(7,22,5,0));
