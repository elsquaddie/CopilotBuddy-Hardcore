using System.Diagnostics;
using System.Text.Json;

// The input is an unscaled sequence of packed BGRA frames in source order.
// Camera acquisition, decoding and the scene kernel have different clocks.
internal static class VisionReplay
{
    public static void Run(Stream input,int width,int height,int fps)
    {
        if(width is <128 or >8000 || height is <96 or >5000 || fps is <1 or >240)
            throw new ArgumentOutOfRangeException(nameof(input),"Invalid frame format");
        var scene=new Scene();
        byte[] data=new byte[checked(width*height*4)];
        var times=new List<double>();
        var start=Stopwatch.GetTimestamp();
        int changed=0;
        while(input.Read(data,0,1)==1)
        {
            input.ReadExactly(data.AsSpan(1));
            int n=times.Count+1;
            var began=Stopwatch.GetTimestamp();
            var view=scene.Measure(data,width*4,width,height,n/(double)fps,n);
            times.Add(Stopwatch.GetElapsedTime(began).TotalMilliseconds);
            if(view.Frames!=n || !double.IsFinite(view.Motion))
                throw new InvalidDataException("Invalid scene output");
            if(view.Motion>0) changed++;
        }
        double elapsed=Stopwatch.GetElapsedTime(start).TotalSeconds;
        int count=times.Count;
        if(count==0) throw new InvalidDataException("Empty video");
        times.Sort();
        Console.WriteLine(JsonSerializer.Serialize(new {
            width,height,sourceFps=fps,count,changed,
            pipeFramesPerSecond=count/elapsed,
            sceneMs=new {
                median=(times[(count-1)/2]+times[count/2])/2,
                p95=times[(int)Math.Ceiling(count*.95)-1],
                max=times[^1],
                over60=times.Count(ms=>ms>1000d/60),
                over30=times.Count(ms=>ms>1000d/30)
            }
        }));
    }
}
