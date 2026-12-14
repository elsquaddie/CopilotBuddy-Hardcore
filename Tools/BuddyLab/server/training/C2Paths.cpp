// Offline C2 corridor candidates. Every returned chord has support in this direction.
#include "C1Surface.h"
#include <iomanip>
#include <limits>

namespace
{
using namespace Surface;
using Way = std::vector<Vec>;
constexpr int Limit = 512;

bool complete(dtStatus s)
{
    return dtStatusSucceed(s) && !(s & (DT_BUFFER_TOO_SMALL|DT_PARTIAL_RESULT|DT_OUT_OF_NODES));
}

bool portal(Region const& r, dtPolyRef from, dtPolyRef to, Vec& point)
{
    float edges[6*64];
    dtPolyRef neighbours[64];
    int count = 0;
    if (!complete(r.query.getPolyWallSegments(from,&r.filter,edges,neighbours,&count,64)))
        return false;
    for (int i=0; i<count; ++i)
        if (neighbours[i]==to)
        {
            for (int j=0; j<3; ++j)
                point[j] = .5f*(edges[i*6+j]+edges[i*6+j+3]);
            return true;
        }
    return false;
}

// Portal vertices may be exactly on walls. Use interior samples on each polygon.
bool corridor(Region const& r, Vec a, Vec b, dtPolyRef start, dtPolyRef end, Way& samples)
{
    dtPolyRef path[Limit];
    int n = 0;
    if (!complete(r.query.findPath(start,end,a.data(),b.data(),&r.filter,path,&n,Limit)) ||
        !n || path[n-1]!=end)
        return false;
    Vec last = a;
    for (int i=0; i<n; ++i)
    {
        Vec next = b, p{};
        if (i+1<n && !portal(r,path[i],path[i+1],next))
            return false;
        for (int k=0; k<3; ++k)
            p[k] = .5f*(last[k]+next[k]);
        if (!complete(r.query.getPolyHeight(path[i],p.data(),&p[1])))
            return false;
        samples.push_back(p);
        last = next;
    }
    samples.push_back(b);
    return true;
}

bool anchored(Region const& r, Vec& p)
{
    // Search only around optional intermediate hints, never relocate endpoints.
    Vec ext{1.f,4.f,1.f}, snapped{};
    dtPolyRef ref{};
    if (!complete(r.query.findNearestPoly(p.data(),ext.data(),&r.filter,&ref,snapped.data())) ||
        !ref || std::abs(snapped[1]-p[1]) > 4.f)
        return false;
    p = snapped;
    return true;
}

bool supported(Region const& r, Vec a, Vec b)
{
    dtPolyRef start{}, end{};
    return ground(r.query,r.filter,a,start) && ground(r.query,r.filter,b,end) &&
           r.ray(a,b,start)=="connected";
}

bool densify(Region const& r, Vec a, Vec b, Way& output)
{
    // Detour's planar ray alone cannot estimate the height along a sloping bridge.
    // Verify every short step against the polygon chain of the original ray.
    dtPolyRef visited[Limit], start{};
    Vec normal{}, last=a;
    int n=0;
    float t=0;
    if (!ground(r.query,r.filter,a,start) ||
        !complete(r.query.raycast(start,a.data(),b.data(),&r.filter,&t,normal.data(),visited,&n,Limit)) ||
        !n || t<1)
        return false;
    int count = std::max(1,int(std::ceil(std::hypot(a[0]-b[0],a[2]-b[2])/3.f)));
    int poly = 0;
    for (int i=1; i<=count; ++i)
    {
        Vec point = b;
        if (i<count)
        {
            for (int k=0; k<3; ++k)
                point[k] = a[k]+(b[k]-a[k])*i/count;
            while (poly<n && !complete(r.query.getPolyHeight(visited[poly],point.data(),&point[1])))
                ++poly;
            if (poly==n)
                return false;
        }
        if (!supported(r,last,point) || std::abs(point[1]-last[1])>4.f)
            return false;
        output.push_back(point);
        last=point;
    }
    return true;
}

bool append(Region const& r, Vec a, Vec b, Way& output)
{
    dtPolyRef start{}, end{};
    if (!ground(r.query,r.filter,a,start) || !ground(r.query,r.filter,b,end))
        return false;
    Way samples;
    if (r.ray(a,b,start)=="connected")
        samples.push_back(b);
    else if (!corridor(r,a,b,start,end,samples))
        return false;
    // Simplify only within a visible corridor and keep a measured floor at each turn.
    size_t current=0;
    while (current<samples.size())
    {
        size_t next = std::min(samples.size(),current+32);
        while (next>current && !supported(r,a,samples[next-1]))
            --next;
        if (next==current || !densify(r,a,samples[next-1],output))
            return false;
        a=samples[next-1];
        current=next;
    }
    return true;
}

std::string route(int map, Way hints, Way& output)
{
    Vec a=hints.front(), b=hints.back();
    if (map<0 || map>999 || std::hypot(a[0]-b[0],a[2]-b[2])>300.f)
        return "out_of_range";
    Region region;
    auto state = region.prepare(map,a,b,100);
    if (state!="ready")
        return state;
    dtPolyRef start{},end{};
    if (!ground(region.query,region.filter,a,start) || !ground(region.query,region.filter,b,end))
        return "no_ground";
    auto direct = region.ray(a,b,start);
    for (size_t i=1; i+1<hints.size(); ++i)
        if (!anchored(region,hints[i]))
            return "no_anchor";
    Way path{hints.front()};
    for (size_t i=1; i<hints.size(); ++i)
        if (!append(region,hints[i-1],hints[i],path))
            return direct=="connected" ? "incomplete" : direct;
    if (path.size()>4096)
        return "out_of_range";
    path.back()=hints.back();
    output.swap(path);
    return direct;
}
}

int main()
{
    int map,count;
    std::cout << std::setprecision(std::numeric_limits<float>::max_digits10);
    while (std::cin >> map)
    {
        if (!(std::cin>>count) || count<2 || count>4)
            return 2;
        Way hints(count), path;
        for (auto& p : hints)
        {
            if (!(std::cin >> p[2] >> p[0] >> p[1]))
                return 2;
            for (float v : p)
                if (!std::isfinite(v) || std::abs(v)>100000)
                    return 2;
        }
        auto status=route(map,hints,path);
        std::cout << status << ' ' << path.size();
        for (auto const& p : path)
            std::cout << ' ' << p[2] << ' ' << p[0] << ' ' << p[1];
        std::cout << '\n';
    }
    return std::cin.eof()?0:2;
}
