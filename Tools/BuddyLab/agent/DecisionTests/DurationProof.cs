using System.Diagnostics;
using System.Text.Json;
internal static partial class DurationProof
{
    private static void Require(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("M08 duration "+why);
    }

    private static DurationRow Known(int id)
    {
        var x=new DurationInput(218,9,1,215,0,"druid",100,200,200,100,300,300,0,0,new int[18],
            [new(5176,5177,20,1700,true),new(5185,5186,25,2000,true)],false,false,false,
            8,100,45+id%10,false,false,true,true,false,false,10+id%10,false,false,false,0,[],3.7,[]);
        double seconds=2+.1*(id%10);
        return new($"s{id:D4}","t-test","trial-test","trial",1,id,x,
            new("kill",seconds,seconds,96,86,0,false,null),$"e{id:D4}");
    }
    internal static void Contract()
    {
        var train=Enumerable.Range(1,60).Select(Known).ToArray();
        var tune=Enumerable.Range(61,20).Select(Known).ToArray();
        var before=Known(84);
        var changed=before with {Result=new("abort",null,1,1,1,3,true,"manual",null,0),
            Session="separate",Episode="different",Seq=900,Time=3};
        Require(DurationFeatures.Vector(before.Input).SequenceEqual(DurationFeatures.Vector(changed.Input)),
            "leaked outcome");
        var bench=DurationBench.Learn(train,tune);
        var reference=bench.Predict(before);
        Require(reference is >2.35 and <2.45 && bench.Simple(before)==2.7 &&
            bench.Predict(changed)==reference,"missing or incorrect positive estimate");
        var a=before.Input;
        var variations=new DurationInput[]{a with {Entry=431},a with {Form=3},a with {Skills=null},
            a with {Missing=["mana"]},a with {Range=double.NaN},a with {Gear=null},a with {MaxPower=null},
            a with {Gear=[444]},a with {Map=0},a with {Zone=37},a with {Level=20},a with {TargetLevel=20},
            a with {HeroClass=null},a with {InCombat=true},a with {Neighbors=1},a with {Elite=true},
            a with {RuleSeconds=double.PositiveInfinity},a with {Skills=[a.Skills![0] with {Rank=810}]}};
        foreach(var x in variations) Require(bench.Predict(before with {Input=x})==null,"domain bypass");
        foreach(var row in new[]{before with {ActorGroup="other"},before with {Version="other"},
            before with {Population="archive"}}) Require(bench.Predict(row)==null,"identity bypass");
        Console.WriteLine($"M08 contract expected=2.4 actual={reference:F5} simple={bench.Simple(before):F1} " +
            $"leak=0 fallback={variations.Length+3}/{variations.Length+3}");
    }
}
