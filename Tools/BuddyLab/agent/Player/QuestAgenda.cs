using System.Text.Json;

// A quest outlives its path, its current mob and temporary trips to a vendor.
internal sealed class QuestAgenda
{
    private sealed record Delay(int Quest,string Reason,long Until,bool Ready);
    private sealed record Saved(int Version,int Quest,Delay[] Delays,Stage Phase,int Remaining);
    private Stage confirmed;
    private int remaining=-1;
    private readonly Dictionary<int,(double until,string reason,bool ready)> deferred=[];
    private readonly string? file;
    private Delay[]? restore;
    private double? missing,unsupported;
    private double retryWrite;
    private bool dirty;
    private string reason="выбор задания";
    public int Primary {get;private set;}
    public bool Deliver {get;private set;}
    public bool Checking=>missing.HasValue || unsupported.HasValue;
    public bool Cooling(int quest,double time)=>deferred.TryGetValue(quest,out var pause) && pause.until>time;

    public ActionPlan? WaitForRetry(Snapshot s)
    {
        if(!s.Calm || Primary!=0 || deferred.Count==0) return null;
        var retry=deferred.Where(p=>p.Value.until>s.Time && s.Status(p.Key) is Stage.Active or Stage.Ready)
            .OrderBy(p=>p.Value.until).FirstOrDefault();
        if(retry.Key==0) return null;
        var left=Math.Ceiling(retry.Value.until-s.Time);
        return new(s.Moving?Op.Halt:Op.Wait,$"повторная оценка через {left} с · {retry.Value.reason}",retry.Key);
    }

    public QuestAgenda(string? owner=null):this(owner is {Length:64} && owner.All(Uri.IsHexDigit)
        ? new FileInfo(Path.Combine(Paths.Root,"datasets","agent","goals",owner+".json")) : null) { }
    private bool simulated;
    internal static QuestAgenda Isolated(FileInfo file)=>new(file){simulated=true};
    private long Clock(double time)=>simulated?(long)time:DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private QuestAgenda(FileInfo? stateFile)
    {
        file=stateFile?.FullName;
        if(file==null) return;
        try
        {
            if(!File.Exists(file) || new FileInfo(file).Length is <=0 or >32768) return;
            var state=JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(file));
            if(state is not {Version:1,Quest:>=0,Delays.Length:<=25}) return;
            Primary=state.Quest;
            confirmed=state.Phase;
            remaining=state.Remaining;
            restore=state.Delays;
            reason="восстановлено, сверяю журнал";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException)
        {Console.Error.WriteLine("Quest state unavailable: "+e.GetType().Name);}
    }

    // Persist only transitions. A save never contains an instruction to start Auto.
    public void Save(double time)
    {
        if(!dirty || file==null || time<retryWrite) return;
        string temp=file+"."+Environment.ProcessId+".tmp";
        try
        {
            long now=Clock(time);
            var delays=deferred.Where(p=>p.Value.until>time)
                .Select(p=>new Delay(p.Key,p.Value.reason,now+(long)Math.Ceiling(p.Value.until-time),p.Value.ready)).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(new Saved(1,Primary,delays,confirmed,remaining)));
            File.Move(temp,file,true);
            dirty=false;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            retryWrite=time+10;
            Console.Error.WriteLine("Quest state not saved: "+e.GetType().Name);
        }
    }

    private void Change(int next,string why)
    {
        if(next==Primary) return;
        Primary=next;
        confirmed=Stage.Unknown;
        remaining=-1;
        missing=unsupported=null;
        Deliver=false;
        reason=why;
        dirty=true;
    }

    public void Defer(Snapshot s,string why,int seconds)
    {
        if(Primary==0) return;
        deferred[Primary]=(s.Time+seconds,why,s.CanTurnIn(Primary));
        Change(0,why);
    }

    public void Observe(Snapshot s)
    {
        if(restore!=null)
        {
            long now=Clock(s.Time);
            foreach(var d in restore)
                if(d is {Quest:>0,Reason.Length:>0 and <=240} && d.Until>now)
                    deferred[d.Quest]=(s.Time+Math.Min(180,d.Until-now),d.Reason,d.Ready);
            restore=null;
        }
        if(deferred.Count>0)
            foreach(var id in deferred.Keys.Where(q=>!Cooling(q,s.Time) ||
                s.Status(q) is Stage.Rewarded or Stage.Failed || !deferred[q].ready && s.CanTurnIn(q)).ToArray())
            {deferred.Remove(id);dirty=true;}
        if(Primary==0) return;
        var phase=s.Status(Primary);
        if(phase==Stage.Rewarded){Change(0,"награда подтверждена");return;}
        if(phase==Stage.Failed){Change(0,"задание провалено");return;}
        if(phase is Stage.Absent or Stage.Unknown)
        {
            missing??=s.Time;
            if(s.Time-missing>=12) Change(0,"задание исчезло без подтверждённой награды");
            return;
        }
        missing=null;
        if(Refresh(s))
            unsupported=null;
        else
        {
            unsupported??=s.Time;
            if(s.Time-unsupported>=5) Defer(s,"в журнале нет доступного этапа",60);
        }
    }

    private bool Refresh(Snapshot s)
    {
        Deliver=s.CanTurnIn(Primary);
        int left=0;
        if(!Deliver)
        {
            foreach(var part in s.Work!)
                if(part.Quest==Primary) left+=Math.Max(0,part.Need-part.Current);
            if(left==0) return false; // No visible counter is not confirmation of completion.
        }
        var phase=s.Status(Primary);
        if(phase!=confirmed || left!=remaining) dirty=true;
        remaining=left;
        confirmed=phase;
        return true;
    }

    public void Commit(Snapshot s,int id,string why)
    {
        if(Primary!=0 || id<=0 || Cooling(id,s.Time)) return;
        if(!s.CanTurnIn(id) && !s.Work!.Any(t=>t.Quest==id && t.Current<t.Need && s.Status(id)==Stage.Active)) return;
        Change(id,why);
        Refresh(s);
    }

    public QuestDecision Describe(Snapshot s,ActionPlan action)
    {
        var why=Primary==0 ? reason :
            s.Combat || s.Units.Any(x=>x.Attacker && !x.Dead) ? "защита, задание сохранено" :
            Checking ? "сверяю этап с журналом" :
            Deliver ? "до подтверждения награды" :
            action.Quest!=Primary ? "задание сохранено · "+action.Reason : reason;
        return new(Primary,Primary>0?s.Status(Primary):Stage.Unknown,Primary==0?0:remaining,why,
            deferred.Select(p=>new QuestDelay(p.Key,p.Value.reason,Math.Max(0,Math.Ceiling(p.Value.until-s.Time)))).ToArray());
    }
}
