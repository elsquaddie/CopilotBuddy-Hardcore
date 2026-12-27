// A fixed, small design matrix. All location/scale and support estimates are training-only.
internal sealed record DurationRidge(double Lambda,double Intercept,double[] Center,double[] Scale,double[] Weight)
{
    internal bool Valid()
    {
        int n=DurationFeatures.Names.Length;
        return Lambda is .1 or 1 or 10 or 100 && Intercept is >0 and <=600 &&
            Center.Length==n && Scale.Length==n && Weight.Length==n &&
            Center.All(double.IsFinite) && Scale.All(x=>double.IsFinite(x) && x>=0) && Weight.All(double.IsFinite);
    }

    internal double Estimate(double[] x)
    {
        double prediction=Intercept;
        for(int j=0;j<x.Length;j++)
            if(Scale[j]>0) prediction+=Weight[j]*(x[j]-Center[j])/Scale[j];
        return prediction;
    }

    internal static DurationRidge Fit(DurationRow[] training,double lambda)
    {
        double[][] raw=training.Select(r=>DurationFeatures.Vector(r.Input)).ToArray();
        double[] y=training.Select(r=>r.Result.Seconds!.Value).ToArray();
        int n=DurationFeatures.Names.Length;
        double mean=y.Average();
        double[] center=new double[n],scale=new double[n];
        for(int j=0;j<n;j++)
        {
            center[j]=raw.Average(x=>x[j]);
            double dev=Math.Sqrt(raw.Average(x=>Math.Pow(x[j]-center[j],2)));
            scale[j]=dev>1e-8?dev:0;
            foreach(var x in raw) x[j]=scale[j]==0?0:(x[j]-center[j])/scale[j];
        }
        var a=new double[n,n];
        var b=new double[n];
        for(int j=0;j<n;j++)
        {
            a[j,j]=lambda;
            for(int r=0;r<raw.Length;r++)
            {
                double f=raw[r][j];
                for(int k=0;k<n;k++) a[j,k]+=f*raw[r][k];
                b[j]+=f*(y[r]-mean);
            }
        }
        // Positive regularization makes X'X + lambda I positive definite, also for constant columns.
        return new(lambda,mean,center,scale,Solve(a,b));
    }

    private static double[] Solve(double[,] a,double[] rhs)
    {
        int n=rhs.Length;
        var w=new double[n];
        for(int j=0;j<n;j++)
        {
            if(!double.IsFinite(a[j,j]) || a[j,j]<=0) throw new InvalidDataException("invalid normal matrix");
            for(int i=j+1;i<n;i++)
            {
                double factor=a[i,j]/a[j,j];
                for(int k=j;k<n;k++) a[i,k]-=factor*a[j,k];
                rhs[i]-=factor*rhs[j];
            }
        }
        for(int i=n-1;i>=0;i--)
        {
            double r=rhs[i];
            for(int j=i+1;j<n;j++) r-=a[i,j]*w[j];
            w[i]=r/a[i,i];
        }
        return w;
    }
}
