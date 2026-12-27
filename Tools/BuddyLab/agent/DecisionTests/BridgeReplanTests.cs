using System.Text.Json;

internal static class BridgeReplanTests
{
    public static void Run(string path)
    {
        Pilot.UseLocalIndex();
        var frames=JsonSerializer.Deserialize<Snapshot[]>(File.ReadAllText(path))!;
        var recorded=frames.Single(f=>f.Seq==7867);
        var map=new Terrain(Paths.Maps,recorded.Pos,new(-2054,-345,-6));
        foreach(var f in new[]{recorded,recorded with {Pos=new(-2052.4893f,-358.84998f,-6.420806f),
            Motion=new(new(-2052.0605f,-353.3667f,-5.251021f),null,"blocked",3,null,
                [new(-2052.3184f,-356.66278f,-5.9542f)],0),Units=[]}})
        {
            var target=f.Motion!.Requested;
            var goal=new Goal(Job.Search,1,target,0,"route",1);
            var local=new LocalSpace();
            Point? Replan(Snapshot snapshot)
            {
                local.Start(map);
                var c=new Corridor(new(goal,new([f.Pos,target],f.Pos.Distance(target),1,0,0,0),0),map);
                return local.Follow(snapshot,c).step;
            }
            if(Replan(f with {Last=f.Last! with {Effect="stale"}}) is not {} clear || clear.Flat(target)>.2f)
                throw new Exception("stale treated as wall");
            var probe=Replan(f);
            if(probe==null || probe.Value.Flat(f.Pos)<1 || probe.Value.Flat(target)<1.5f)
                throw new Exception("no shorter supported probe "+probe);
            for(int i=1;i<=140;i++)
            {
                var next=Replan(f with {Time=f.Time+i*.06,Last=null});
                if(next is {} p && p.Flat(target)<1.3f) throw new Exception($"repeated blocked step on rebuild {i} at {p}");
            }
            if(Replan(f with {Time=f.Time+20,Motion=null,Last=null}) is not {} again || again.Flat(target)>.2f)
                throw new Exception("stale obstacle retained");
            Console.WriteLine($"PASS {f.Pos}: shorter step {probe}, 140 rebuilds without blocked aim, TTL and stale");
        }
    }
}
