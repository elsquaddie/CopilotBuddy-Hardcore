using System.Diagnostics;
using System.IO;
using System.Text.Json;

// The CLEU subscription and the disk writer lose different kinds of evidence.
// Take transfers an independent array. Only the adapter touches this buffer.
internal sealed class SignalBuffer
{
    private readonly Queue<SpellSignal> signals=new(64);
    internal long Lost {get;private set;}
    internal void Add(SpellSignal signal)
    {
        if(signals.Count==64) {signals.Dequeue();Lost++;}
        signals.Enqueue(signal);
    }
    internal SpellSignal[] Take()
    {
        var result=signals.ToArray();
        signals.Clear();
        return result;
    }
}

internal enum TelemetryKind { Field,Decision,Effect,Progress,Terminal,Shutdown,Ended }
internal sealed record TelemetryEvent(TelemetryKind Kind,object Row,bool Append=true,bool Current=false);
internal sealed record TelemetryDecision(Snapshot Sent,Receipt Receipt,string Session,string Hero,
    double Age,Answer Answer,FieldBuild Bridge)
{
    internal object Describe()=>DecisionV2.Describe(Sent,Receipt,Session,Hero,Age,Answer,Bridge);
}
internal readonly record struct TelemetryStats(long Attempted,long Written,long Failed,int Peak,
    long DroppedField,long DroppedDecision,long DroppedEffect,long DroppedProgress,long PublicationFailures,
    string? Error,bool TimedOut,bool ShutdownWritten,bool MarkerWritten)
{
    public long Dropped=>DroppedField+DroppedDecision+DroppedEffect+DroppedProgress;
    public long Pending=>Attempted-Written-Dropped-Failed;
}

internal sealed record TelemetryShutdown(string Session,string Hero,Guid Bridge,Guid? Player,
    long LostSignals,ShutdownRecord Record)
{
    // Counts cover the data rows preceding this footer, never the footer or .ended itself.
    internal object Describe(TelemetryStats stats)=>new
    {
        schema_version=DecisionV2.Schema,source="bridge",run=Session,hero_id=Hero,
        bridge_mvid=Bridge,player_mvid=Player,@event="shutdown",shutdown=Record,lost_signals=LostSignals,
        telemetry=new {stats.Attempted,stats.Written,stats.Dropped,stats.Failed,stats.Pending,stats.Peak,
            stats.DroppedField,stats.DroppedDecision,stats.DroppedEffect,stats.DroppedProgress,stats.PublicationFailures,
            stats.Error,stats.TimedOut}
    };
}

// Only the writer holds paths. A previous run can finish draining after a
// timeout, but cannot replace the newer adapter snapshot with its own.
internal sealed class TelemetryFiles(string trace,string decisions)
{
    private static readonly object publication=new();
    private static long generation,latest;
    private readonly long epoch=Interlocked.Increment(ref generation);
    private readonly string current=Path.Combine(Path.GetDirectoryName(trace)!,"current.json");
    private void Publish(string path,string text)
    {
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(tmp,text);
            // A reader can momentarily hold current.json without delete sharing.
            // Retry only the replacement, never append the field event twice.
            ReplaceSnapshot(() =>
            {
                lock(publication)
                {
                    if(epoch<latest) throw new IOException("Superseded telemetry writer");
                    File.Move(tmp,path,true);
                    latest=epoch;
                }
            });
        }
        finally {if(File.Exists(tmp)) File.Delete(tmp);}
    }

    internal static void ReplaceSnapshot(Action replace)
    {
        for(int attempt=0;;attempt++)
        {
            try {replace();return;}
            catch(Exception e) when(attempt<3 && (e is UnauthorizedAccessException ||
                e is IOException && (e.HResult&0xffff) is 32 or 33))
            {
                System.Threading.Thread.Sleep(2<<attempt);
            }
        }
    }

    internal void Write(TelemetryEvent item)
    {
        if(item.Kind==TelemetryKind.Ended) {Publish(trace+".ended",(string)item.Row);return;}
        var row=item.Row is TelemetryDecision decision?decision.Describe():item.Row;
        string line=JsonSerializer.Serialize(row);
        string path=item.Kind is TelemetryKind.Field or TelemetryKind.Terminal?trace:decisions;
        if(item.Append) File.AppendAllText(path,line+Environment.NewLine);
        if(item.Current) Publish(current,line);
    }
}

// One writer per run. Only FIFO bookkeeping is inside the monitor. No user
// code, file operations, serialization or space waits run under this lock.
internal sealed class TelemetryQueue
{
    private readonly Queue<TelemetryEvent> pending;
    private readonly SemaphoreSlim available=new(0);
    private readonly int capacity;
    private readonly Action<TelemetryEvent> publish;
    private readonly Thread writer;
    private TelemetryStats stats;
    private long? blockedAt;
    private bool closing,mark;
    private TelemetryShutdown? end;
    private TelemetryEvent? terminal;
    internal TelemetryStats Stats {get {lock(pending) return stats;}}
    internal double BlockedSeconds
    {
        get {lock(pending) return blockedAt is long from?Stopwatch.GetElapsedTime(from).TotalSeconds:0;}
    }
    internal static bool PublicationStop(double seconds,Snapshot frame)=>seconds>4 && !frame.Dead &&
        !frame.Combat && !frame.Units.Any(u=>u.Attacker && !u.Dead);

    internal TelemetryQueue(Action<TelemetryEvent> publish,int capacity=128)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        this.capacity=capacity;
        this.publish=publish;
        pending=new(capacity);
        writer=new(Drain){IsBackground=true,Name="BuddyLab telemetry"};
        writer.Start();
    }

    internal bool TryPost(TelemetryEvent item)
    {
        lock(pending)
        {
            if(closing) return false;
            stats=stats with {Attempted=stats.Attempted+1};
            if(pending.Count==capacity)
            {
                stats=item.Kind switch
                {
                    TelemetryKind.Decision=>stats with {DroppedDecision=stats.DroppedDecision+1},
                    TelemetryKind.Effect=>stats with {DroppedEffect=stats.DroppedEffect+1},
                    TelemetryKind.Progress=>stats with {DroppedProgress=stats.DroppedProgress+1},
                    _=>stats with {DroppedField=stats.DroppedField+1}
                };
                if(item.Current) blockedAt??=Stopwatch.GetTimestamp();
                return false;
            }
            pending.Enqueue(item);
            if(pending.Count>stats.Peak) stats=stats with {Peak=pending.Count};
        }
        // Waking a sleeping writer may yield a loaded CPU. Do it only after
        // releasing the FIFO so the writer does not contend with the producer.
        available.Release();
        return true;
    }

    // Seal admission immediately. The terminal frame and footer have fixed
    // reserved slots even if all ordinary slots and the writer are occupied.
    internal bool Close(TelemetryShutdown? shutdown=null,TelemetryEvent? last=null,
        bool markEnded=false,int timeoutMs=250)
    {
        lock(pending)
        {
            if(!closing)
            {
                closing=true;
                end=shutdown;
                terminal=last;
                mark=markEnded;
                if(last!=null) stats=stats with {Attempted=stats.Attempted+1};
                available.Release();
            }
        }
        return Wait(timeoutMs);
    }

    internal bool Wait(int timeoutMs)
    {
        try {if(writer.Join(timeoutMs)) return true;}
        finally
        {
            if(writer.IsAlive) lock(pending) stats=stats with {TimedOut=true};
        }
        return false;
    }

    private TelemetryEvent? Next()
    {
        // One permit per admitted row, plus exactly one for the close.
        available.Wait();
        lock(pending) return pending.TryDequeue(out var row)?row:null;
    }

    private void Drain()
    {
        while(Next() is {} row) Write(row);
        available.Dispose();
        if(terminal!=null) Write(terminal);
        if(end==null) return;
        Write(new(TelemetryKind.Shutdown,end.Describe(Stats)));
        if(mark && Stats is {ShutdownWritten:true,Failed:0,Dropped:0,TimedOut:false})
            Write(new(TelemetryKind.Ended,end.Session));
    }

    private void Write(TelemetryEvent row)
    {
        try {publish(row);}
        catch(Exception error)
        {
            lock(pending)
            {
                stats=stats with {Error=stats.Error??error.GetType().Name};
                if(row.Kind is not (TelemetryKind.Shutdown or TelemetryKind.Ended))
                    stats=stats with {Failed=stats.Failed+1};
                if(row.Current)
                {
                    blockedAt??=Stopwatch.GetTimestamp();
                    stats=stats with {PublicationFailures=stats.PublicationFailures+1};
                }
            }
            return;
        }
        lock(pending)
        {
            if(row.Current) blockedAt=null;
            stats=row.Kind switch
            {
                TelemetryKind.Shutdown=>stats with {ShutdownWritten=true},
                TelemetryKind.Ended=>stats with {MarkerWritten=true},
                _=>stats with {Written=stats.Written+1}
            };
        }
    }
}
