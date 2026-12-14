// C3: validate a swept footprint against a directed Detour corridor in the local lab.
#include "C1Surface.h"
#include <memory>

namespace
{
using namespace Surface;
constexpr float Stride = .85f;      // server/hardcore/Retreat.h Footing
constexpr float Step = 1.5f;
constexpr float MaxClearance = 3.5f; // agent/Player/TrialTour.cs lateral probe

struct Ground
{
    Vec pos;
    dtPolyRef ref = 0;
};

struct Cache
{
    // Hold only the most recent tile range. Every call repeats all geometric tests.
    std::unique_ptr<Region> region;
    std::array<int,9> key{};

    std::string prepare(int map, Vec a, Vec b)
    {
        auto x=std::minmax(a[2],b[2]), y=std::minmax(a[0],b[0]);
        // Include adjacent tiles needed by the footprint at a tile seam.
        std::array<int,9> next{map,tile(x.second),tile(x.first),tile(y.second),tile(y.first),
                               tile(x.second+MaxClearance),tile(x.first-MaxClearance),
                               tile(y.second+MaxClearance),tile(y.first-MaxClearance)};
        if (region && next==key)
            return "ready";
        region = std::make_unique<Region>();
        auto state = region->prepare(map,a,b,MaxClearance);
        if (state!="ready")
            region.reset();
        key=next;
        return state;
    }
};

std::string anchor(Region const& r, Vec expected, Ground& actual)
{
    actual.pos=expected;
    if (!ground(r.query,r.filter,actual.pos,actual.ref))
        return "no_ground";
    if (std::abs(actual.pos[1]-expected[1])>Stride)
        return "floor_drift";
    return "supported";
}

bool continuous(Region const& r, Ground const& from, Ground const& to)
{
    return std::abs(from.pos[1]-to.pos[1])<=Step &&
           r.ray(from.pos,to.pos,from.ref)=="connected";
}

struct Check
{
    Region const& r;
    float radius;
    int count=0;
    float clearance=-1;
    std::array<Ground,3> prior{};

    bool width(Ground const& point)
    {
        float distance{};
        Vec location{},normal{};
        auto state=r.query.findDistanceToWall(point.ref,point.pos.data(),MaxClearance,
                                               &r.filter,&distance,location.data(),normal.data());
        if (!dtStatusSucceed(state) || dtStatusDetail(state,DT_OUT_OF_NODES) ||
            !std::isfinite(distance) || distance<0)
            return false;
        clearance=clearance<0 ? distance : std::min(clearance,distance);
        return true;
    }

    std::string sample(Vec expected, float nx, float ny)
    {
        std::array<Ground,3> next;
        auto state=anchor(r,expected,next[0]);
        if (state!="supported")
            return state;
        if (count && !continuous(r,prior[0],next[0]))
            return "step_gap";
        if (!width(next[0]))
            return "unknown_width";
        if (clearance<radius)
            return "edge";
        for (int i=1;i<=2;++i)
        {
            auto lateral=next[0].pos;
            lateral[2]+=nx*(i==1 ? radius : -radius);
            lateral[0]+=ny*(i==1 ? radius : -radius);
            if (anchor(r,lateral,next[i])!="supported" || !continuous(r,next[0],next[i]) ||
                (count && !continuous(r,prior[i],next[i])))
                return "side_gap";
        }
        prior=next;
        ++count;
        return "supported";
    }

    std::string sweep(Vec a, Vec b, float span)
    {
        Ground start,end;
        auto first=anchor(r,a,start),last=anchor(r,b,end);
        if (first!="supported" || last!="supported")
            return first!="supported" ? first : last;
        auto state=r.ray(start.pos,end.pos,start.ref);
        if (state!="connected")
            return state;
        float dx=span>0 ? (b[2]-a[2])/span : 0;
        float dy=span>0 ? (b[0]-a[0])/span : 1;
        int steps=std::max(1,int(std::ceil(span/Stride)));
        for (int i=0;i<=steps;++i)
        {
            Vec expected;
            for (int j=0;j<3;++j)
                expected[j]=a[j]+(b[j]-a[j])*float(i)/steps;
            state=sample(expected,-dy,dx);
            if (state!="supported")
                return state;
        }
        if (span>0)
        {
            Vec beyond=prior[0].pos;
            beyond[2]+=dx*radius;
            beyond[0]+=dy*radius;
            Ground runout;
            if (anchor(r,beyond,runout)!="supported" || !continuous(r,prior[0],runout))
                return "runout_gap";
        }
        return "supported";
    }
};
}

int main()
{
    Cache cache;
    int map;
    float radius;
    Vec a,b;
    while (std::cin >> map)
    {
        if (!(std::cin >> a[2] >> a[0] >> a[1] >> b[2] >> b[0] >> b[1] >> radius))
            return 2;
        for (auto point:{a,b})
            for (float v:point)
                if (!std::isfinite(v) || std::abs(v)>100000)
                    return 2;
        if (map<0 || map>999 || !std::isfinite(radius) || radius<.4f || radius>MaxClearance)
            return 2;
        auto span=std::hypot(b[2]-a[2],b[0]-a[0]);
        auto state=span>100.f ? "out_of_range" : cache.prepare(map,a,b);
        if (state!="ready")
            std::cout << state << " 0 -1" << std::endl;
        else
        {
            Check check{*cache.region,radius};
            state=check.sweep(a,b,span);
            std::cout << state << ' ' << check.count << ' ' << check.clearance << std::endl;
        }
    }
    return std::cin.eof()?0:2;
}
