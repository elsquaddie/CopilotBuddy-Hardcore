#pragma once

#include <DetourNavMesh.h>
#include <DetourNavMeshQuery.h>
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdio>
#include <fstream>
#include <iostream>
#include <string>
#include <vector>

namespace Surface
{
using Vec = std::array<float,3>; // Detour Y,Z,X
constexpr char Root[] = "/opt/buddylab/baseline/assets/mmaps/";

template<class T>
bool read(std::ifstream& input, T& object)
{
    return bool(input.read(reinterpret_cast<char*>(&object),sizeof(T)));
}

inline int tile(float x)
{
    return int(std::floor(32.-x*3./1600.));
}

inline bool load(dtNavMesh& mesh, int map, int x, int y)
{
    char name[64];
    std::snprintf(name,sizeof(name),"%03d%02d%02d.mmtile",map,x,y);
    std::ifstream stream(std::string(Root)+name,std::ios::binary);
    std::array<unsigned,14> header{};
    if (!read(stream,header) || header[0]!=0x4d4d4150 || header[1]!=DT_NAVMESH_VERSION ||
        header[2]!=20 || header[3]<sizeof(dtMeshHeader) || header[3]>8u*1024*1024)
        return false;
    auto* bytes = static_cast<unsigned char*>(dtAlloc(header[3],DT_ALLOC_PERM));
    if (!bytes)
        return false;
    if (stream.read(reinterpret_cast<char*>(bytes),header[3]) && stream.peek()==EOF &&
        dtStatusSucceed(mesh.addTile(bytes,int(header[3]),DT_TILE_FREE_DATA,0,nullptr)))
        return true;
    dtFree(bytes);
    return false;
}

inline bool ground(dtNavMeshQuery const& query, dtQueryFilter const& filter, Vec& point, dtPolyRef& ref)
{
    Vec bounds{.08f,2.f,.08f}, nearest{};
    if (!dtStatusSucceed(query.findNearestPoly(point.data(),bounds.data(),&filter,&ref,nearest.data())) ||
        !ref || std::hypot(point[0]-nearest[0],point[2]-nearest[2]) > .08f ||
        std::abs(point[1]-nearest[1]) > 2.f)
        return false;
    point = nearest;
    return true;
}


struct Region
{
    dtNavMesh mesh;
    dtNavMeshQuery query;
    dtQueryFilter filter;

    std::string prepare(int map, Vec a, Vec b, float margin=0)
    {
        char name[32];
        std::snprintf(name,sizeof(name),"%03d.mmap",map);
        std::ifstream file(std::string(Root)+name,std::ios::binary);
        dtNavMeshParams params{};
        if (!read(file,params) || !dtStatusSucceed(mesh.init(&params)))
            return "missing_map";
        for (int x=tile(std::max(a[2],b[2])); x<=tile(std::min(a[2],b[2])); ++x)
            for (int y=tile(std::max(a[0],b[0])); y<=tile(std::min(a[0],b[0])); ++y)
                if (!load(mesh,map,x,y))
                    return "missing_tile";
        if (margin>0.f)
        {
            for (int x=tile(std::max(a[2],b[2])+margin); x<=tile(std::min(a[2],b[2])-margin); ++x)
                for (int y=tile(std::max(a[0],b[0])+margin); y<=tile(std::min(a[0],b[0])-margin); ++y)
                    if (x<tile(std::max(a[2],b[2])) || x>tile(std::min(a[2],b[2])) ||
                        y<tile(std::max(a[0],b[0])) || y>tile(std::min(a[0],b[0])))
                        load(mesh,map,x,y);
        }
        filter.setIncludeFlags(1);
        filter.setExcludeFlags(0xfffe);
        if (!dtStatusSucceed(query.init(&mesh,1024)))
            return "no_query";
        return "ready";
    }

    std::string ray(Vec a, Vec b, dtPolyRef start) const
    {
        dtPolyRef path[256];
        int n = 0;
        Vec normal{};
        float t = 0;
        auto status = query.raycast(start,a.data(),b.data(),&filter,&t,normal.data(),path,&n,256);
        if (!dtStatusSucceed(status) || dtStatusDetail(status,DT_BUFFER_TOO_SMALL) || !n)
            return "incomplete";
        if (t<1.f)
            return "wall";
        // Detour raycast is planar. Check the arrival floor on the final visited polygon.
        float height{};
        if (!dtStatusSucceed(query.getPolyHeight(path[n-1],b.data(),&height)))
            return "unknown_floor";
        return std::abs(height-b[1]) <= .5f ? "connected" : "different_floor";
    }
};
}
