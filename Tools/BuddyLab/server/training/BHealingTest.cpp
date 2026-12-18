#include "BHealingPolicy.h"
#include <cassert>
#include <iostream>
int main()
{
    using namespace BHealing;
    assert(Prepull(1,false,true,true)==None);
    assert(Prepull(1,true,true,false)==Hot);
    assert(Prepull(2,false,true,true)==Hot);
    assert(Prepull(2,true,false,true)==Regrowth);
    assert(Prepull(3,false,true,true)==Double);
    assert(Prepull(3,false,false,false)==None);
    assert(Choose(100,2,false,false,true,true,true,false)==None);
    assert(Choose(65,2,false,false,true,true,true,false)==Regrowth);
    assert(Choose(43,6,true,true,true,false,false,false)==Touch);
    assert(Choose(72,3,false,false,false,false,true,false)==Hot);
    assert(Choose(76,1,true,false,true,true,false,false)==None);
    assert(Choose(66,1,false,false,true,true,true,true)==Touch);
    assert(Safe(70,4,2500,3050,false,false));
    assert(!Safe(70,4,2500,3049,true,false));
    assert(!Safe(21,8,2000,0,false,false));
    assert(!Safe(63,1,2500,4200,true,true));
    assert(Safe(36,4,0,0,true,false));
    int hero = 1, other = 2;
    assert(Self(&hero, &hero));
    assert(!Self(&hero, &other));
    assert(!Self(&other, &hero));
    assert(Debit(155, 105, 50));
    assert(!Debit(155, 110, 50));
    assert(!Debit(105, 155, 50));
    Charge debit;
    for (auto rank : {1430u, 1058u})
    {
        debit = {rank, 600, true};
        debit.Cancel(rank);
        assert(!debit.Matches(rank, false));
        debit = {rank, 500, true};
        assert(!debit.Matches(rank, false));
        assert(debit.Matches(rank, true));
        debit = {rank, 400, false};
        assert(!debit.Matches(rank+1, false));
        assert(debit.Matches(rank, false));
    }
    std::cout<<"B2 policy 33/33\n";
}
