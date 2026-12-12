// UI layout is relative to the client. Capture can also contain the title bar.
internal sealed class MinimapReader
{
    private readonly List<(int x,int y,int count,int minX,int maxX,int minY,int maxY)> clusters=[];
    public Pin[] Read(ReadOnlySpan<byte> bgra,int stride,int w,int h,Minimap? map)
    {
        if(map==null) return [];
        int r=(int)(map.Radius*w);
        int x0=(int)((1-map.Left)*w),y0=h-(int)((1-map.Top)*w/map.Aspect);
        if(r<12 || r>h/2 || x0-r<0 || y0-r<0 || x0+r>=w || y0+r>=h) return [];
        clusters.Clear();
        int step=Math.Max(1,r/120),merge=Math.Max(4,r/14);
        for(int y=-r;y<=r;y+=step)
        for(int x=-r;x<=r;x+=step)
        {
            int d=x*x+y*y;
            if(d>r*r*.92 || d<r*r*.002) continue;
            int i=(y0+y)*stride+(x0+x)*4;
            int red=bgra[i+2],green=bgra[i+1],blue=bgra[i];
            if(red<224 || green<166 || green>red+8 || blue>78) continue;
            int k=0;
            for(;k<clusters.Count;k++)
            {
                var c=clusters[k];
                if(Math.Abs(x-c.x/c.count)>merge || Math.Abs(y-c.y/c.count)>merge) continue;
                clusters[k]=(c.x+x,c.y+y,c.count+1,Math.Min(c.minX,x),Math.Max(c.maxX,x),
                    Math.Min(c.minY,y),Math.Max(c.maxY,y));
                break;
            }
            if(k==clusters.Count && clusters.Count<64) clusters.Add((x,y,1,x,x,y,y));
        }
        return clusters.Where(c=>c.count>=4 && c.maxY-c.minY>=r*.023 &&
            c.maxY-c.minY>=(c.maxX-c.minX)*.8 && c.maxX-c.minX<r*.125)
            .Select(c=>new Pin((float)c.x/c.count/r,-(float)c.y/c.count/r)).Take(16).ToArray();
    }

    public static Point[] Locations(Snapshot s)
    {
        if(s.Radar is not {Zoom:>=0 and <=5} map || s.View is not {AgeMs:>=0 and <=180,Pins:{Length:>0} pins}) return [];
        float radius=(map.Indoors?150f:233.3333f)-map.Zoom*(map.Indoors?16.66667f:33.33333f);
        float a=map.Rotates?s.Facing:0;
        float cos=MathF.Cos(a)*radius,sin=MathF.Sin(a)*radius;
        return pins.Select(p=>new Point(s.Pos.X+p.North*cos+p.East*sin,
            s.Pos.Y+p.North*sin-p.East*cos,s.Pos.Z)).ToArray();
    }
}
