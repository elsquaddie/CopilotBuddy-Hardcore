internal static class AssistanceTests
{
    static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("Assistance: "+why);
    }
    public static void Run()
    {
        WorldCompiler.BuildAssistance();
        Pilot.UseLocalIndex();
        var file=Path.Combine(Paths.Root,"datasets","agent","field-20261219-202445.jsonl");
        var frame=FieldReview.Lines(file).Where(l=>l.Contains("\"Seq\":27612,")).Select(FieldRow.Read)
            .First(r=>r.Frame.Seq==27612).Frame;
        var wolf=frame.Units.Where(a=>a.Entry==2959 && !a.Dead && a.Free).MinBy(a=>a.Pos.Distance(frame.Pos))!;
        var other=frame.Units.Where(a=>a.Entry==2958 && a.Hostile && !a.Dead).MinBy(a=>a.Pos.Flat(wolf.Pos))!;
        Console.WriteLine($"27612: wolf {wolf.Pos.Distance(frame.Pos):F1}, neighbor {other.Pos.Flat(wolf.Pos):F1} from wolf, {other.Pos.Flat(frame.Pos):F1} from player, risks {frame.Neighbors(wolf)}");
        Check(other.Pos.Flat(wolf.Pos) is >22 and <23,"recording");
        Check(frame.Neighbors(wolf)==0,"recorded wolf veto");
        var target=wolf with {Pos=frame.Pos with {X=frame.Pos.X+29}};
        Actor At(float d)=>other with {Pos=target.Pos with {X=target.Pos.X+d},Aggro=15};
        int Risk(Actor caller,Actor helper)=>(frame with {Units=[caller,helper],ForecastPositions=null}).Neighbors(caller);
        Check(Risk(target,At(22.7f))==0,"distant wolf");
        Check(Risk(target,At(10))==1,"same faction even across species entries");
        var animal=target with {Beast=true};
        Check(Risk(animal,At(5) with {Beast=true})==0,"ordinary beasts do not imply a pack");
        Check(Risk(animal,At(-20) with {Beast=true})==1,"beast already within personal aggro");
        Check(Risk(animal,At(5) with {Beast=true,Attacker=true})==1,"actual second attacker");
        Check(Risk(animal with {Entry=330},At(45) with {Entry=390,Beast=true,Hostile=false})==1,"linked beasts");
        Check(Risk(target,At(8) with {Entry=2949})==0,"unrelated hostile");
        Check(Risk(target with {Entry=2949},At(8) with {Entry=2949})==1,"humanoids");
        Check(Risk(target,At(18) with {Entry=999999})==1,"unknown");
        Check(Risk(target,At(8) with {Dead=true})==0,"dead");
        Check(Risk(target,At(-20) with {Entry=2949})==1,"personal aggro");
        Check(Risk(target,At(24) with {Attacker=true})==1,"actual attacker");
        Check(Risk(target with {Entry=2956},At(8) with {Entry=2956})==0,"response flag absent");
        Check(Risk(target with {Entry=330},At(45) with {Entry=390,Hostile=false})==1,"formation");
        Check(Risk(target,At(8) with {Entry=2949,Aggro=22})==0,"outside actual patrol range");
        var unrelated=At(8) with {Entry=2949,Aggro=22};
        var enters=frame with {Units=[target,unrelated],ForecastPositions=new Dictionary<ulong,Point>{
            [unrelated.Id]=frame.Pos with {X=frame.Pos.X+29.9f}}};
        Check(Assistance.Radius(target,unrelated)==0 && enters.Neighbors(target)==1 &&
            (enters with {Work=[]}).Neighbors(target)==1,"unrelated patrol entering personal buffer");
        Check(Risk(target,At(-6) with {Entry=2949,Aggro=22})==1,"player radius independent of faction");
        Check(Risk(target,At(8) with {Pos=At(8).Pos with {Z=target.Pos.Z+18}})==0,"height");
        var patrol=frame with {Units=[target,At(17)],ForecastPositions=new Dictionary<ulong,Point>{[other.Id]=At(7).Pos}};
        Check(patrol.Neighbors(target)==1,"patrol enters range");
        Console.WriteLine("Assistance risk passed");
    }
}
