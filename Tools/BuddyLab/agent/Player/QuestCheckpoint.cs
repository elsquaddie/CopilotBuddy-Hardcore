using System.Text.Json;

internal sealed partial class QuestAgenda
{
    private sealed record Legacy(int Version,int Quest,Deferral[] Delays,Stage Phase=Stage.Unknown,int Remaining=-1);
    private sealed record Saved(int Version,string Owner,int Map,double SavedAt,int Quest,Stage Phase,
        int Remaining,Deferral[] Delays,BudgetState[] Accounts,int Suspended);
    private const int MaxBytes=131072;
    private static readonly JsonSerializerOptions Strict=new()
    {
        RespectRequiredConstructorParameters=true,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private readonly string? file;
    private readonly string owner;
    private readonly Func<double,double> clock;
    private Saved? restore;
    private StrategicProgress? progress;
    private int map=-1;
    private double retryWrite,nextBudgetWrite;
    private (int quest,long revision,int started,bool exhausted) lastBudget;

    public QuestAgenda(string? owner=null):this(owner is {Length:64} && owner.All(Uri.IsHexDigit)
        ? new FileInfo(Path.Combine(Paths.Root,"datasets","agent","goals",owner+".json")) : null,
        owner??"",_=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000d) { }
    internal static QuestAgenda Isolated(FileInfo file,string? owner=null,Func<double,double>? clock=null)=>
        new(file,owner??Path.GetFileNameWithoutExtension(file.Name),clock??(time=>time));

    private QuestAgenda(FileInfo? stateFile,string scope,Func<double,double> wallClock)
    {
        file=stateFile?.FullName;
        owner=scope;
        clock=wallClock;
        if(stateFile==null || string.IsNullOrWhiteSpace(owner)) return;
        try
        {
            stateFile.Refresh();
            if(!stateFile.Exists || stateFile.Length is <=0 or >MaxBytes) return;
            var bytes=File.ReadAllBytes(file!);
            if(bytes.Length>MaxBytes) return;
            using var doc=JsonDocument.Parse(bytes);
            if(doc.RootElement.ValueKind!=JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("Version",out var v) || v.ValueKind!=JsonValueKind.Number ||
                !v.TryGetInt32(out int version)) return;
            Saved? state=version switch
            {
                1 or 2 when Path.GetFileNameWithoutExtension(file)==owner &&
                    !doc.RootElement.TryGetProperty("Owner",out _) && doc.Deserialize<Legacy>() is {} old=>
                    new(version,owner,-1,0,old.Quest,old.Phase,old.Remaining,old.Delays,[],0),
                3=>doc.Deserialize<Saved>(Strict),
                _=>null
            };
            if(state==null || !Valid(state)) return;
            restore=state;
            reason="сверяю сохранённое намерение с журналом";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException)
        {Console.Error.WriteLine("Quest state unavailable: "+e.GetType().Name);}
    }

    private bool Valid(Saved state)=>
        state.Owner==owner && state.Map>=(state.Version==3?0:-1) && state.SavedAt>=0 &&
        double.IsFinite(state.SavedAt) && state.Quest>=0 && state.Remaining>=-1 && Enum.IsDefined(state.Phase) &&
        state.Delays is {Length:<=Deferrals.Limit} && state.Delays.All(ValidDelay) &&
        state.Accounts is {Length:<=25} && state.Accounts.All(b=>b!=null && b.Valid()) &&
        state.Accounts.DistinctBy(b=>b.Quest).Count()==state.Accounts.Length &&
        (state.Suspended==0 || state.Quest==0 && state.Accounts.Any(b=>b.Quest==state.Suspended));

    private static bool ValidDelay(Deferral d)=>d is {Quest:>0,Reason.Length:>0 and <=240,
        Key.Length:<=160,Map:>=-1,Level:>=0} && double.IsFinite(d.Until) && d.Until>=0 &&
        Enum.IsDefined(d.Scope) && Enum.IsDefined(d.Release);

    // Binding is per Director. A checkpoint is inert until its new executor
    // observes the journal and world after the camera/transport startup gates.
    internal void Resume(Snapshot s,StrategicProgress budget)
    {
        progress=budget;
        if(budget.Parent is {} task && Removed(task.Primary)) budget.Withdraw(task.Primary);
        RestoreIfReady(s);
    }

    private void RestoreIfReady(Snapshot s)
    {
        map=s.Map;
        if(restore is not {} state || !FreshJournal(s) || s.Work==null || s.Sources==null ||
            s.Map<0 || s.Seq<=0 || !double.IsFinite(s.Time) || s.Time<0 || s.Casting ||
            s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead)) return;
        int id=state.Quest;
        var step=IntentJournal.Read(s,id);
        if(id>0 && step==null)
        {
            // A partial Work row is neither a withdrawal nor successful work.
            unsupported??=s.Time;
            if(s.Time-unsupported<5) return;
        }
        restore=null;
        unsupported=null;
        double now=clock(s.Time),offline=Math.Max(0,now-state.SavedAt);
        foreach(var d in state.Delays)
        {
            if(d.Specific && d.Map!=s.Map || s.Status(d.Quest) is not (Stage.Active or Stage.Ready)) continue;
            var pending=StrategicDelay(d);
            double seconds=d.Until-(state.Version<3?now:offline);
            if(pending==null || seconds<=0) continue;
            int limit=d.Ready?FieldProgress.DeliveryRetry:d.Release==ReopenOn.SafeGather?GuardRetry:180;
            Delays.Set(pending with {Until=s.Time+Math.Min(limit,seconds)});
        }
        Delays.Observe(s);
        if(step?.Phase is Stage.Active or Stage.Ready)
            Commit(s,id,state.Map==s.Map?"задание подтверждено журналом":"задание подтверждено на новой карте");
        else if(step?.Phase==Stage.Absent) withdrawn.Add(id);
        progress?.Resume(s,state.Accounts,Primary,state.Suspended,offline);
        dirty=true;
    }

    // Keep only the source *entry* of a receiver veto. Other route keys can
    // include coordinates or a live GUID, neither of which is a durable task.
    private static Deferral? StrategicDelay(Deferral d)
    {
        if(d.Ready && d.Specific && (ReceiverKey(d.Key,"handnpc") || ReceiverKey(d.Key,"handobject"))) return d;
        if(!d.Suspend) return null;
        return d with {Key=Deferral.TaskKey(d.Quest,d.Ready),Scope=d.Ready?DeferralScope.Delivery:DeferralScope.Work,
            Release=d.Key.Length!=0?d.Release:d.Ready?ReopenOn.ReceiverAvailable:ReopenOn.SourceAvailable};
    }
    private static bool ReceiverKey(string key,string prefix)=>key.StartsWith(prefix,StringComparison.Ordinal) &&
        int.TryParse(key.AsSpan(prefix.Length),out int entry) && entry>0;

    public void Save(double time,bool flush=false)
    {
        if(file==null || restore!=null || map<0 || !double.IsFinite(time) || !flush && time<retryWrite) return;
        var b=progress?.Parent;
        var marker=(b?.Primary??0,b?.Revision??0,b?.Starts??0,b?.Exhausted??false);
        if(!dirty && !Delays.Dirty && marker==lastBudget && (b==null || !flush && time<nextBudgetWrite)) return;
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            var delays=Delays.Scheduled.Where(d=>d.Until>time).Select(StrategicDelay).OfType<Deferral>()
                .Select(d=>d with {Until=d.Until-time}).ToArray();
            var accounts=progress?.Capture(time)??[];
            int suspended=Primary==0 && b!=null && accounts.Any(a=>a.Quest==b.Primary)?b.Primary:0;
            var state=new Saved(3,owner,map,clock(time),Primary,confirmed,remaining,delays,accounts,suspended);
            if(!Valid(state)) throw new InvalidDataException("Invalid quest checkpoint");
            var bytes=JsonSerializer.SerializeToUtf8Bytes(state);
            if(bytes.Length>MaxBytes) throw new InvalidDataException("Oversized quest checkpoint");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            File.Move(temp,file,true);
            lastBudget=marker;
            nextBudgetWrite=time+5;
            dirty=Delays.Dirty=false;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException)
        {
            retryWrite=time+10;
            Console.Error.WriteLine("Quest state not saved: "+e.GetType().Name);
            try {File.Delete(temp);}
            catch(Exception cleanup) when(cleanup is IOException or UnauthorizedAccessException) { }
        }
    }
}
