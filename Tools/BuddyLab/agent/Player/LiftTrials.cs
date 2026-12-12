using System.Text.Json;

// Local geometry experiment only. A platform pose is not proof of a live
// passenger attachment, which would need confirmation from the game client.
internal static partial class WorldCompiler
{
    public static IEnumerable<(int map,int id,Point pos)> Elevators()
    {
        var transports=Rows("gameobject_template").Where(r=>r.Int("type")==11 &&
            !r.Get("name").Contains("Pulley",StringComparison.OrdinalIgnoreCase)).Select(r=>r.Int("entry")).ToHashSet();
        foreach(var row in Rows("gameobject"))
            if(row.Standard && row.Int("map") is 0 or 1 or 530 or 571 && transports.Contains(row.Int("id")))
                yield return (row.Int("map"),row.Int("id"),row.Position());
    }
}

internal static class LiftTrials
{
    private readonly record struct Key(int Time,float X,float Y,float Z);
    private static Dictionary<int,List<Key>> Read(string file)
    {
        using var reader=new BinaryReader(File.OpenRead(file));
        if(reader.ReadUInt32()!=0x43424457) throw new InvalidDataException("Expected WDBC");
        int rows=reader.ReadInt32();
        if(rows is <=0 or >1_000_000 || reader.ReadInt32()!=7 || reader.ReadInt32()!=28 ||
            reader.ReadInt32()+20L+rows*28L!=reader.BaseStream.Length)
            throw new InvalidDataException("Unexpected transport animation layout");
        Dictionary<int,List<Key>> curves=[];
        for(int i=0;i<rows;i++)
        {
            reader.ReadInt32();
            int entry=reader.ReadInt32();
            var k=new Key(reader.ReadInt32(),reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
            reader.ReadInt32();
            if(!curves.TryGetValue(entry,out var keys)) curves[entry]=keys=[];
            keys.Add(k);
        }
        return curves;
    }

    // AzerothCore Player::HandleFall, standing character, normal rate, no
    // auras or safe-fall reductions. No packet corrections in this experiment.
    private static int Damage(float yards,int maxHp)=>yards<13.48f?0:
        Math.Clamp((int)((.018f*yards-.2426f)*maxHp),0,maxHp);
    private static double FallTime(double yards)
    {
        const double g=19.29110527038574,v=60.148003;
        double terminal=v*v/(2*g);
        return yards<terminal?Math.Sqrt(2*yards/g):v/g+(yards-terminal)/v;
    }

    internal sealed record Curve(int Map,int Entry,Point Origin,int Period,float Bottom,float Top,
        Func<int,float> Height,Func<float,int,int,bool> Stable);

    private static IEnumerable<Curve> Schedules(string file,List<object> noDocks)
    {
        var curves=Read(file);
        foreach(var (map,id,pos) in WorldCompiler.Elevators())
        {
            if(!curves.TryGetValue(id,out var keys)) continue;
            var points=keys.OrderBy(p=>p.Time).ToArray();
            int period=points[^1].Time;
            if(period<=0 || period>180000 || points.Length<3 || points[0].Time!=0 ||
               points.Any(k=>!float.IsFinite(k.X+k.Y+k.Z) || Math.Abs(k.X)+Math.Abs(k.Y)>.05f)) continue;
            if(points.Max(k=>k.Z)-points.Min(k=>k.Z)<14) continue;
            float Height(int ms)
            {
                int t=ms%period;
                int j=Array.FindIndex(points,p=>p.Time>t);
                var a=points[j-1];var b=points[j];
                return pos.Z+a.Z+(b.Z-a.Z)*(t-a.Time)/(b.Time-a.Time);
            }
            // Moving lifts can overshoot the dock or bounce. Find sustained
            // stops rather than assuming the two extrema are boardable.
            bool Stable(float z,int t,int duration)
            {
                if(!Footing.Supports(z,true,Height(t))) return false;
                for(int dt=0;dt<=duration;dt+=50) if(Math.Abs(Height(t+dt)-z)>.06f) return false;
                return true;
            }
            var docks=points.Where(p=>Stable(p.Z+pos.Z,p.Time,700))
                .Select(p=>p.Z+pos.Z).ToArray();
            if(docks.Length<2 || docks.Max()-docks.Min()<14)
            {
                noDocks.Add(new {map,id,pos,reason="no pair of verified vertical stops"});
                continue;
            }
            yield return new(map,id,pos,period,docks.Min(),docks.Max(),Height,Stable);
        }
    }

    private static readonly Lazy<Curve[]> routes=new(()=>Schedules(
        Path.Combine(Paths.Root,"datasets","agent","TransportAnimation.dbc"),[]).ToArray());
    internal static Curve Nearest(int map,int entry,Point near)=>routes.Value
        .Where(c=>c.Map==map && c.Entry==entry && c.Origin.Flat(near)<1200)
        .OrderBy(c=>c.Origin.Flat(near)).FirstOrDefault()??
        throw new InvalidDataException($"No verified vertical transport {map}/{entry} near the route");

    public static int Run(string file)
    {
        var results=new List<object>();
        int journeys=0,blocked=0,failures=0,lethal=0;
        var falls=new List<object>();
        var noDocks=new List<object>();
        const int hp=1000;
        foreach(var (map,id,pos,period,bottom,top,Height,stable) in Schedules(file,noDocks))
        {
            float drop=top-bottom;
            bool Stopped(float z,int t)=>stable(z,t,600);
            // Try both directions at many different phases. Crossing takes
            // 600 ms in this idealised model. Once boarded, ride with the floor.
            int rides=0,waits=0;
            foreach(bool down in new[]{true,false})
            for(int start=0;start<period;start+=250)
            {
                float from=down?top:bottom,to=down?bottom:top;
                if(!Footing.Supports(from,true,Height(start))) blocked++;
                int t=start;
                while(t<start+period && !Stopped(from,t)) t+=50;
                if(t>start) waits++;
                if(t>=start+period){failures++;continue;}
                t+=600;
                float last=Height(t);
                while(t<start+2*period && !Stopped(to,t))
                {
                    t+=10;
                    float next=Height(t);
                    if(!Footing.Supports(last,true,next)) {failures++;break;}
                    last=next;
                }
                if(t>=start+2*period || !Stopped(to,t)) failures++;
                else {journeys++;rides++;}
            }
            int damage=Damage(drop,hp);
            if(damage==hp) lethal++;
            if(Footing.Supports(top,false,top) || Footing.Supports(top,true,bottom)) failures++;
            // Negative control. Lose passenger attachment over the shaft,
            // with the platform departing, and integrate until the floor below.
            // Recovery from a partial drop must depend on the actual health.
            foreach(float released in new[]{top,top-drop*.5f})
            {
                double height=released,speed=0,time=0;
                while(height>bottom && time<30)
                {
                    const double dt=.01;
                    double nextSpeed=Math.Min(60.148003,speed+19.29110527038574*dt);
                    height=Math.Max(bottom,height-(speed+nextSpeed)*dt/2);
                    speed=nextSpeed;
                    time+=dt;
                }
                float fallen=released-(float)height;
                if(height>bottom || Math.Abs(time-FallTime(fallen))>.02) failures++;
                int hit=Damage(fallen,hp);
                falls.Add(new {map,id,pos,fallen=Math.Round(fallen,2),seconds=Math.Round(time,2),
                    hit,hpLeft=hp-hit,dead=hit>=hp,deadAtHalfHealth=hit>=hp/2});
            }
            results.Add(new {map,id,pos,period,drop=Math.Round(drop,2),rides,waits,
                unprotectedFallSeconds=Math.Round(FallTime(drop),2),unprotectedDamage=damage});
        }
        if(Damage(12,hp)!=0 || Damage(30,hp)!=297 || Damage(100,hp)!=hp ||
            Footing.Supports(10,true,float.NaN) || !Footing.Supports(10,true,10)) failures++;
        string path=Path.Combine(Paths.Root,"builds","expeditions","lifts-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,JsonSerializer.Serialize(new {mode="simulation",hp,journeys,blocked,failures,lethal,results,falls,noDocks}));
        Console.WriteLine(JsonSerializer.Serialize(new {mode="simulation",platforms=results.Count,journeys,blocked,failures,lethal,unsupported=noDocks.Count,path}));
        return journeys>0 && blocked>0 && lethal>0 && failures==0?0:1;
    }
}
