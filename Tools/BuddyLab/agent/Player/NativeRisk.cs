using System.Security.Cryptography;
using System.Text.Json;

internal sealed record Frozen(string Name,string Digest,double[] Mean,double[] Scale,double[][][] Weights,
    double[][] Bias,double[][] Nodes,int[] Roots,double[] Logits)
{
    private static double[] Distribution(double[] x)
    {
        double peak=x.Max(),sum=0;
        for(int i=0;i<x.Length;i++) sum+=x[i]=Math.Exp(x[i]-peak);
        for(int i=0;i<x.Length;i++) x[i]/=sum;
        return x;
    }

    internal double[] Predict(double[] x)
    {
        var values=new double[Mean.Length];
        for(int i=0;i<values.Length;i++) values[i]=(x[i]-Mean[i])/Scale[i];
        for(int k=0;k<Weights.Length;k++)
        {
            var next=(double[])Bias[k].Clone();
            for(int i=0;i<values.Length;i++)
                for(int j=0;j<next.Length;j++) next[j]+=values[i]*Weights[k][i][j];
            if(k+1<Weights.Length)
                for(int j=0;j<next.Length;j++) next[j]=Math.Max(0,next[j]);
            values=next;
        }
        return Distribution(values);
    }

    internal double[] Boost(double[] x)
    {
        var logits=(double[])Logits.Clone();
        int k=0;
        foreach(int root in Roots)
        {
            var node=Nodes[root];
            while(node[0]>=0) node=Nodes[(int)node[(float)x[(int)node[0]]<=node[3]?1:2]];
            logits[k++%3]+=node[3];
        }
        return Distribution(logits);
    }
}

// Server opening features. A field probe uses the already loaded navigation mesh.
// Missing mesh, unsupported hero level or unobservable opponents produce no estimate.
internal sealed record NativeRisk(double Risk,double Win,double ContextRisk,double ContextWin)
{
    private static readonly Lazy<Frozen[]> Models=new(Load);
    private static Frozen[] Load()
    {
        using var stream=typeof(NativeRisk).Assembly.GetManifestResourceStream("BuddyLab.NativeRisk")!;
        if(Convert.ToHexStringLower(SHA256.HashData(stream))!="4064fe1e6ff91f459e29a328b622123b7977457fdc4711a1ee2ca6dffea35b44")
            throw new InvalidDataException("Unknown frozen network");
        stream.Position=0;
        return JsonSerializer.Deserialize<Frozen[]>(stream)!;
    }
    internal static double[] Evaluate(double[] x)
    {
        if(x.Length!=37 || x.Any(v=>!double.IsFinite(v))) throw new InvalidDataException("Network input");
        var nets=Models.Value;
        var a=nets[0].Predict(x);
        var b=nets[0].Boost(x);
        int k=33;
        foreach(double p in new[]{a[0],a[2],b[0],b[2]}) x[k++]=Math.Floor(p*1e6+.5)/1e6;
        return [..a,..b,..nets[1].Predict(x),..nets[1].Boost(x)];
    }

    private static (int open,int clear,double gain) Probe(Snapshot s,Terrain terrain,Actor[] enemies)
    {
        int open=0,clear=0;
        double gain=0;
        double Nearest(Point p)=>enemies.Min(u=>p.Distance(u.Pos));
        var bystanders=s.Units.Where(u=>u.Hostile && !u.Dead && !enemies.Contains(u) && u.Pos.Flat(s.Pos)<55).ToArray();
        for(int i=0;i<8;i++)
        {
            Point at=s.Pos;
            float angle=i*MathF.PI/4;
            bool safe=true;
            int j=0;
            for(;j<6;j++)
            {
                var aim=at with {X=at.X+2*MathF.Cos(angle),Y=at.Y+2*MathF.Sin(angle)};
                if(EscapeRoute.Walkable(terrain,at,aim) is not { } step) break;
                if(bystanders.Any(u=>Passage.Clearance(u.Pos,at,step)<Passage.Buffer(u))) safe=false;
                at=step;
            }
            if(j!=6) continue;
            open++;
            if(!safe) continue;
            double change=Nearest(at)-Nearest(s.Pos);
            gain=Math.Max(gain,change);
            if(change>=3) clear++;
        }
        return (open,clear,gain);
    }

    internal static NativeRisk? At(Snapshot s,Actor target,Terrain? ground)
    {
        if(OpeningInputs(s,target,ground) is not {} x) return null;
        var y=Evaluate(x);
        return new(y[0],y[2],y[6],y[8]);
    }

    // One source for production and offline replay. Evaluate fills slots 33–36.
    internal static double[]? OpeningInputs(Snapshot s,Actor target,Terrain? ground)
    {
        if(s.Level is <6 or >30 || s.Vitals is not {MaxHealth:>0,Max:>0} v ||
            ground==null || s.Blocked || s.Dead || target.Dead) return null;
        Actor[] allies=s.Units.Where(u=>!u.Dead && u.Attacker).ToArray();
        // Possible helpers influence the opening projection but are not
        // attackers yet. They do not authorize control or defensive casts.
        Actor[] enemies=allies.Length==0?[target,..s.Helpers(target).Take(3)]:allies;
        if(enemies.Length>3 || enemies.Any(u=>u.Health<=0 || u.Hp<=0 || u.Level<=0)) return null;
        var heal=v.Skills.FirstOrDefault(a=>a.Base==774);
        bool free=!s.Casting && !v.Stunned && !v.Silenced && !v.Gcd;
        var exits=Probe(s,ground,enemies);
        int hp=enemies.Sum(u=>u.Health);
        double cap=enemies.Sum(u=>u.Health*100d/u.Hp);
        double Cm(float x)=>Math.Round(x*100f,MidpointRounding.AwayFromZero);
        double D(Point at)=>Math.Sqrt(Math.Pow(Cm(at.X)-Cm(s.Pos.X),2)+Math.Pow(Cm(at.Y)-Cm(s.Pos.Y),2)+
            Math.Pow(Cm(at.Z)-Cm(s.Pos.Z),2))/100;
        // Evaluate the usual arm at first contact only. No hostile cast or potion
        // telemetry is available in the field. Zero means no observed use.
        return [0,0,0,s.Level,s.Hp/100d,v.Mana/(double)v.Max,v.MaxHealth,enemies.Length,
            enemies.Max(u=>u.Level)-s.Level,hp/cap,hp/(double)v.MaxHealth,Math.Min(40,enemies.Min(u=>D(u.Pos))),
            0,s.Form==1?1:0,s.Form==3?1:0,s.Form is 5 or 8?1:0,enemies.Count(u=>u.Sight),allies.Length,
            free && !v.Hot && heal is {Ready:true} && heal.Cost<=v.Mana?1:0,
            heal==null?0:Math.Min(20,v.Mana/(double)Math.Max(1,heal.Cost)),
            free && v.Skills.Any(a=>a.Base==339 && a.Ready && v.Mana>=a.Cost &&
                allies.Any(u=>!u.Ranged && !u.RootImmune && u.Sight && !u.Rooted && !u.Dotted &&
                    a.InRange(u.Pos.Distance(s.Pos))))?1:0,
            s.CanStomp?1:0,0,0,enemies.Count(u=>u.Rooted),v.Hot?1:0,0,0,exits.open,exits.clear,exits.gain,
            s.Units.Count(u=>u.Hostile && !u.Dead && u.Pos.Flat(s.Pos)<55 && !enemies.Contains(u)),
            enemies.Min(u=>u.Hp)/100d,0,0,0,0];
    }
}
