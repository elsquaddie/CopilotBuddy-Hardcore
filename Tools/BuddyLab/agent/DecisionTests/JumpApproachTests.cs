using System.Text.Json;

internal static class JumpApproachTests
{
    public static void Run(string path)
    {
        Pilot.UseLocalIndex();
        var frames=JsonSerializer.Deserialize<Snapshot[]>(File.ReadAllText(path))!;
        foreach(int seq in new[]{3108,4096,1912})
        {
            var f=frames.Single(x=>x.Seq==seq);
            var exit=f.Last!.Command.JumpExit!.Value;
            var s=f with {Motion=f.Motion! with {Runway=exit}};
            var terrain=new Terrain(Paths.Maps,s.Pos,exit);
            var leg=new Goal(Job.HandIn,772,exit,0,"deliver",3);
            var approach=new JumpApproach();
            var a=approach.Step(s,leg,terrain);
            Console.WriteLine($"{seq} impact={s.Pos.Flat(s.Motion!.Obstacles[0])} back={a?.Point} exit={exit}");
            if(seq==1912)
            {
                // The field route crosses a mesh gap inside the landing strip.
                bool gap=false;
                try{terrain.Ground(s.Motion.Obstacles[0].Toward(exit,2.8f));}
                catch(InvalidDataException){gap=true;}
                if(!gap || a!=null) throw new Exception("unsafe landing across missing surface");
                Console.WriteLine("PASS missing support beyond the lip, do not launch");
                continue;
            }
            if(a is not {Op:Op.Walk,Point:Point back,JumpExit:null} || back.Flat(exit)<=s.Pos.Flat(exit)+2 ||
                !FieldSafety.Allowed(s,a)) throw new Exception("missing run-up");
            var arrived=s with {Seq=seq+10,Pos=back,Time=s.Time+.6,Moving=false,Last=null,Motion=null};
            var b=approach.Step(arrived,leg,terrain);
            if(b?.JumpExit!=exit || !FieldSafety.Allowed(arrived,b)) throw new Exception("missing forward verification");
            if(approach.Step(arrived with {Combat=true},leg,terrain)!=null ||
                approach.Step(s with {Time=s.Time+.1},leg,terrain)!=null) throw new Exception("unsafe or repeated staging");
            foreach(var no in new[]{f,s with {LinkRecovering=true},s with {Guarding=true},s with {Hp=50},
                s with {Travel=s.Travel! with {Grounded=false}},s with {Motion=s.Motion with {Runway=exit with {Z=exit.Z+4}}}})
                if(new JumpApproach().Step(no,leg,terrain)!=null) throw new Exception("unsafe staging");
        }
    }
}
