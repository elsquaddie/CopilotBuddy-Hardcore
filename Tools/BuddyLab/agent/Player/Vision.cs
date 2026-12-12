using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

[assembly: SupportedOSPlatform("windows10.0.19041.0")]

internal sealed class CameraFeed : IDisposable
{
    private readonly Task<WindowVision?>? start;
    public CameraFeed()
    {
        if(int.TryParse(Environment.GetEnvironmentVariable("BUDDYLAB_GAME"),out var pid))
            start=Task.Run<WindowVision?>(()=>
            {
                try {return new WindowVision(pid);}
                catch(Exception e){Console.Error.WriteLine(e.Message);return null;}
            });
    }
    public void Configure(Minimap? map)
    {
        if(start is { IsCompletedSuccessfully:true } && start.Result is { } view) view.Map=map;
    }
    public Vision? Current=>start is { IsCompletedSuccessfully:true }?start.Result?.Latest():null;
    public void Dispose(){ if(start is {IsCompletedSuccessfully:true}) start.Result?.Dispose(); }
}

internal sealed class Scene
{
    // Coarse ground appearance and text-colour bands, never a substitute for depth or identity.
    private const int Width=96,Height=48;
    private byte[] last=[];
    private readonly Queue<(double time,byte[] grid)> history=new();
    private double next,epoch;
    private int n;
    private double fps;
    public Vision Measure(ReadOnlySpan<byte> pixels,int stride,int width,int height,double time,long frames)
    {
        if(epoch==0) epoch=time;
        n++;
        if(time-epoch>=1){fps=n/(time-epoch);epoch=time;n=0;}
        byte[] grid=new byte[Width*Height];
        int[] ground=new int[3],total=new int[3];
        int names=0,marks=0;
        double diff=0;
        for(int y=0;y<Height;y++)
        {
            int bands=0,yellow=0;
            int row=(int)(height*(.17+y*.61/Height))*stride;
            for(int x=0;x<Width;x++)
            {
                int i=row+(int)(width*(.14+x*.72/Width))*4;
                int r=pixels[i+2],g=pixels[i+1],b=pixels[i];
                int k=y*Width+x;
                int light=(r+g*2+b)/4;
                grid[k]=(byte)light;
                if(last.Length>0) diff+=Math.Abs(light-last[k]);
                if((r>190 && r>g*1.5 && r>b*1.5) || (g>170 && g>r*1.45 && g>b*1.45)) bands++;
                if(r>205 && g>158 && b<85) yellow++;
                if(y<Height/2 || (x>=42 && x<=54)) continue;
                int side=x/32;
                total[side]++;
                bool grass=g>r*1.04 && g>b*.88 && g>27;
                bool trail=r>b*1.18 && g>b && light>40;
                if(grass || trail) ground[side]++;
            }
            if(bands>=3) names++;
            if(yellow>=2) marks++;
        }
        diff/=grid.Length;
        last=grid;
        while(history.Count>0 && time-history.Peek().time>9) history.Dequeue();
        double dissimilar=0;
        bool repeated=false;
        foreach(var sample in history)
        {
            int delta=0;
            for(int i=0;i<grid.Length;i+=8) delta+=Math.Abs(grid[i]-sample.grid[i]);
            double mean=delta*8.0/grid.Length;
            if(time-sample.time>2.5 && mean<5.5) repeated=true;
            if(time-sample.time<2.5) dissimilar=Math.Max(dissimilar,mean);
        }
        if(time>=next){history.Enqueue((time,grid));next=time+.4;}
        double Floor(int col)=>Math.Round(ground[col]/(double)total[col],2);
        return new(frames,Math.Round(fps,1),0,Math.Round(diff,2),Floor(0),Floor(1),Floor(2),names,marks,repeated && dissimilar>12);
    }
}

internal sealed class WindowVision : IDisposable
{
    [ComImport,Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface WindowFactory { nint CreateForWindow(nint hwnd,ref Guid iid); }
    [ComImport,Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface PixelBuffer { void GetBuffer(out nint data,out uint length); }
    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter,int type,nint software,uint flags,nint levels,
        uint count,uint sdk,out nint device,out int feature,out nint context);
    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device,out nint result);
    private static IDirect3DDevice CreateDevice()
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0,1,0,32,0,0,7,out var dev,out _,out var context));
        nint dxgi=0,wrapped=0;
        try
        {
            var guid=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(dev,in guid,out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out wrapped));
            return MarshalInterface<IDirect3DDevice>.FromAbi(wrapped);
        }
        finally
        {
            if(wrapped!=0) Marshal.Release(wrapped);
            if(dxgi!=0) Marshal.Release(dxgi);
            Marshal.Release(context);
            Marshal.Release(dev);
        }
    }

    private readonly Scene scene=new();
    private readonly MinimapReader minimap=new();
    public volatile Minimap? Map;
    private readonly IDirect3DDevice device;
    private readonly Direct3D11CaptureFramePool pool;
    private readonly GraphicsCaptureSession session;
    private readonly GraphicsCaptureItem window;
    private int busy;
    private volatile bool stopped;
    private long frames;
    private readonly Stopwatch timer=Stopwatch.StartNew();
    private sealed record Observed(Vision View,double When);
    private volatile Observed? latest;
    public string? Failure {get;private set;}

    public WindowVision(int pid)
    {
        using var proc=Process.GetProcessById(pid);
        proc.Refresh();
        if(!proc.ProcessName.Equals("Wow",StringComparison.OrdinalIgnoreCase) || proc.MainWindowHandle==0 ||
            !GraphicsCaptureSession.IsSupported()) throw new InvalidOperationException("No WoW window available for WGC.");
        var id=new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        var ptr=GraphicsCaptureItem.As<WindowFactory>().CreateForWindow(proc.MainWindowHandle,ref id);
        try {window=MarshalInterface<GraphicsCaptureItem>.FromAbi(ptr);}
        finally { Marshal.Release(ptr); }
        device=CreateDevice();
        pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,window.Size);
        session=pool.CreateCaptureSession(window);
        session.IsCursorCaptureEnabled=false;
        pool.FrameArrived+=Receive;
        session.StartCapture();
    }

    private async void Receive(Direct3D11CaptureFramePool sender,object arg)
    {
        if(stopped || Interlocked.Exchange(ref busy,1)!=0) return;
        try
        {
            using var frame=sender.TryGetNextFrame();
            if(frame==null || stopped) return;
            double time=timer.Elapsed.TotalSeconds;
            if(latest!=null && time-latest.When<.014) return;
            using var bitmap=await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
            int w=bitmap.PixelWidth,h=bitmap.PixelHeight;
            if(w<128 || h<96 || w>8000 || h>5000) return;
            Sample(bitmap,time);
        }
        catch(Exception e){ Failure=e.GetType().Name+": "+e.Message; }
        finally { Volatile.Write(ref busy,0); }
    }
    private unsafe void Sample(SoftwareBitmap bitmap,double time)
    {
        using var locked=bitmap.LockBuffer(BitmapBufferAccessMode.Read);
        var plane=locked.GetPlaneDescription(0);
        using var pixels=locked.CreateReference();
        pixels.As<PixelBuffer>().GetBuffer(out var raw,out var length);
        if(raw==0 || plane.Stride<plane.Width*4 || plane.StartIndex<0 ||
            plane.StartIndex+(long)plane.Stride*plane.Height>length) return;
        var bgra=new ReadOnlySpan<byte>((void*)(raw+plane.StartIndex),checked(plane.Stride*plane.Height));
        var view=scene.Measure(bgra,plane.Stride,plane.Width,plane.Height,time,++frames);
        latest=new(view with {Pins=minimap.Read(bgra,plane.Stride,plane.Width,plane.Height,Map)},time);
    }
    public Vision? Latest()
    {
        var snapshot=latest;
        if(snapshot==null) return null;
        return snapshot.View with { AgeMs=Math.Round((timer.Elapsed.TotalSeconds-snapshot.When)*1000,1) };
    }
    public void Dispose()
    {
        stopped=true;
        pool.FrameArrived-=Receive;
        session.Dispose();
        pool.Dispose();
        device.Dispose();
    }
}
