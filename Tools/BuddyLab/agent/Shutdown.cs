// One run per executor lease. The host event is raised on a different thread,
// before TreeRoot interrupts its worker. It must neither wait for dispatch nor touch the game.
[Flags]
internal enum OwnedInput { Click=1,Forward=2,Attack=4 }

// Nested inventory and service handlers have both bool and string results.
// Propagate a last-moment veto without misreporting it as an item/price failure.
internal sealed class EffectVeto(string reason) : Exception(reason)
{
    internal static void Require(RunShutdown run,Func<bool>? cancelled)
    {
        if(!run.CanSend(cancelled)) throw new EffectVeto(run.Denial);
    }
}

internal sealed record ShutdownRecord(
    string? Source,double? RequestAtMs,string Status,double? ClosingAtMs,string? Error,
    string? ReleaseInput,double? ReleaseAtMs,double? ReleaseFinishedMs,string? ReleaseError,
    int Releases,int Unreleased,bool Parked,string MovementAfter);

internal sealed class RunShutdown(Func<double>? now=null)
{
    private sealed record StopRequest(string Source,double At);
    private StopRequest? request;
    private int closing,owned;
    private bool parked;
    private string status="active";
    private string? error,releaseError,releaseInput;
    private int releases;
    private double? closingAt,releaseAt,releaseFinished;
    private double? plannedAt;
    private bool strict,expired;
    private double Ms=>(now?.Invoke()??0)*1000;

    internal bool Requested=>Volatile.Read(ref request)!=null;
    internal bool Stopped=>Volatile.Read(ref closing)!=0 || Requested;

    internal void Request(string source)
    {
        if(!Stopped) Interlocked.CompareExchange(ref request,new(source,Ms),null);
    }

    internal bool TryEnd(string result,bool safe,Exception? failure=null)
    {
        if(Interlocked.Exchange(ref closing,1)!=0) return false;
        closingAt=Ms;
        status=result;
        parked=safe;
        error=failure?.GetType().Name;
        return true;
    }

    internal bool Current(string session,long seq,Answer answer)=>
        !Stopped && session.Length>0 && answer.Run==session && answer.Seq==seq;

    internal void BeginCommand(double sentAt,bool telemetryDefense)
    {
        plannedAt=sentAt;
        strict=telemetryDefense;
        expired=false;
    }
    internal string Denial=>Stopped || !expired?"stopped":"stale";

    // A final API read (including a collision probe) may itself outlive this command.
    internal bool CanSend(Func<bool>? cancelled=null)
    {
        expired=false;
        if(Stopped || cancelled?.Invoke()==true) return false;
        if(plannedAt is double start)
        {
            double current=now?.Invoke()??double.NaN;
            expired=!double.IsFinite(current) || !double.IsFinite(start) || current<start ||
                (strict?current>=start+.25:current>start+.25);
        }
        return !expired && !Stopped;
    }
    internal bool Owns(OwnedInput input)=>(Volatile.Read(ref owned)&(int)input)!=0;
    internal void Arrived()=>Interlocked.And(ref owned,~(int)OwnedInput.Click);

    internal bool BeginInput(OwnedInput input,Func<bool>? cancelled=null)
    {
        if(!CanSend(cancelled)) return false;
        var mask=(int)input;
        var previous=Interlocked.Or(ref owned,mask);
        if(!Stopped) return true;
        if((previous&mask)==0) Interlocked.And(ref owned,~mask);
        return false;
    }

    // Consume ownership BEFORE a client call. An interrupted wait does not tell
    // us whether the client acted, so retrying on cleanup could stop user input.
    internal void Release(OwnedInput input,Action cancel)
    {
        int mask=(int)input;
        if((Interlocked.And(ref owned,~mask)&mask)==0) return;
        releases++;
        if(releaseError==null)
        {
            releaseInput=input.ToString();
            releaseAt=Ms;
        }
        try {cancel();}
        catch(Exception e)
        {
            ReleaseFailure(e);
            throw;
        }
        finally {if(releaseFinished==null || releaseError==null) releaseFinished=Ms;}
    }

    internal void ReleaseFailure(Exception ex)
    {
        if(releaseError!=null) return;
        releaseError=ex.GetType().Name;
        releaseFinished=Ms;
    }

    internal ShutdownRecord Record()
    {
        var stop=Volatile.Read(ref request);
        return new(stop?.Source,stop?.At,status,closingAt,error,releaseInput,releaseAt,releaseFinished,
            releaseError,releases,Volatile.Read(ref owned),parked,"unknown");
    }
}
