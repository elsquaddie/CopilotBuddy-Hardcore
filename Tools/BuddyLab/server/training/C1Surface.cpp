// Offline C1 support for a straight segment. Only read the lab's installed Detour tiles.
#include "C1Surface.h"

namespace
{
using namespace Surface;

std::string inspect(int map, Vec a, Vec b)
{
    if (map<0 || map>999 || std::hypot(a[0]-b[0],a[2]-b[2])>100)
        return "out_of_range";
    Region region;
    auto status = region.prepare(map,a,b);
    if (status != "ready")
        return status;
    dtPolyRef start{}, end{};
    if (!ground(region.query,region.filter,a,start) || !ground(region.query,region.filter,b,end))
        return "no_ground";
    return region.ray(a,b,start);
}
}
using Surface::Vec;

int main()
{
    int map;
    Vec a,b;
    while (std::cin >> map)
    {
        if (!(std::cin >> a[2] >> a[0] >> a[1] >> b[2] >> b[0] >> b[1]))
            return 2;
        for (auto const& p : {a,b})
            for (float v : p)
                if (!std::isfinite(v) || std::abs(v)>100000)
                    return 2;
        std::cout << inspect(map,a,b) << '\n';
    }
    return std::cin.eof() ? 0 : 2;
}
