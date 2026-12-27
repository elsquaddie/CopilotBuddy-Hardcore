using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Styx;
using Styx.Helpers;
using Styx.Logic.BehaviorTree;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;
using TreeSharp;

namespace BuddyLab;

public sealed class Agent : BotBase
{
    public override string Name=>"BuddyLab Field";
    public override Composite Root { get; }=new TreeSharp.Action(_=>RunStatus.Success);
    public override PulseFlags PulseFlags=>PulseFlags.Objects;
    private static readonly string Lab=Path.GetFullPath("../..",AppContext.BaseDirectory);
    private static readonly string Data=Path.Combine(Lab,"datasets","agent");
    private readonly Stopwatch clock=new();
    private string session="";
    private byte originalHz;
    private double nextCurrent,nextStandbyLog;
    private double nextHealth;
    private Task<bool>? health;
    private double checkedAt;
    private FieldLink link=new();
    private bool waiting,awaitingSnapshot;
    private double nextWaitLog;
    private string realm="";
    private Controls controls=new();
    private Observation observation=new();
    private Process? worker;
    private Task<Answer>? inflight;
    private FieldPeer? expectedPeer;
    private Snapshot? sent,lastSeen;
    private long seq;
    private ulong owner;
    private string? characterKey;
    private int pid;
    private long gameStarted;
    private nint gameWindow;
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint handle,out uint process);

    private bool Minimized()=>gameWindow!=0 && IsIconic(gameWindow) &&
        GetWindowThreadProcessId(gameWindow,out var process)!=0 && process==pid;
    private double until, nextReport, nextScan, nextTicket,returnAt;
    private bool returning,starting,interrupted;
    private double shelterUntil;
    private double? parkedSince;
    private volatile bool paused;
    private volatile RunShutdown shutdown=new();
    private DecisionTrace? decisions;
    private static readonly string PermitPath=Path.Combine(Data,"f31-permit.json");
    private static readonly JsonSerializerOptions PermitFormat=new(){PropertyNameCaseInsensitive=true};
    private FieldPermit? permit;
    private FieldSafety? safety;
    private string endpoint="";
    private bool fieldOnly=>endpoint=="lab";
    private double fieldStart;
    private string mode="observe";
    private string trace="";
    private string previous="";
    private (long Seq,string State,string Outcome,int Followed) lastStrategy;
    private string lastReason="observation";
    private TelemetryQueue? output;
    private TelemetryQueue Output()=>output??=new(new TelemetryFiles(trace,
        Path.Combine(Data,$"decisions-{session}.jsonl")).Write);
    private static readonly string HostPath=Path.GetFullPath(Environment.ProcessPath??"CopilotBuddy.exe");
    private static readonly long HostStarted=Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
    private double Now=>clock.Elapsed.TotalSeconds;
    private static bool Druid(LocalPlayer me)=>me.Class.ToString()=="Druid" && me.Level>=1 &&
        !me.Dead && !me.IsGhost && Pilot.Supported((int)me.MapId,(int)me.ZoneId);

    public override void Start()
    {
        if(Styx.Plugins.PluginManager.Plugins?.Any(p=>p.Enabled)==true ||
            !StyxWoW.IsInWorld || StyxWoW.Me is not {IsValid:true} me )
            throw new HonorbuddyUnableToStartException("BuddyLab needs a living druid in a profiled zone and no plugins.");
        Directory.CreateDirectory(Data);
        pid=ObjectManager.WoWProcess!.Id;
        gameStarted=ObjectManager.WoWProcess.StartTime.ToUniversalTime().Ticks;
        using(var game=Process.GetProcessById(pid)) gameWindow=game.MainWindowHandle;
        endpoint=GameEndpoint(me);
        if(endpoint=="") throw new HonorbuddyUnableToStartException("Unexpected BuddyLab client or realm.");
        Pilot.UseLocalIndex(Lab);
        if(!Druid(me)) throw new HonorbuddyUnableToStartException("Unsupported character or area.");
        owner=me.Guid;
        realm=me.RealmName;
        if(owner==0 || string.IsNullOrWhiteSpace(realm)) throw new HonorbuddyUnableToStartException("Missing character identity.");
        link=new();
        waiting=awaitingSnapshot=false;
        characterKey=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes($"field-v1|{realm.Trim()}|{me.Class}|{owner}")));
        lastSeen=null;
        session=Guid.NewGuid().ToString("N");
        originalHz=CharacterSettings.Instance.TicksPerSecond;
        clock.Restart();
        shutdown=new(()=>Now);
        observation=new();
        controls=new();
        paused=false;
        lastReason="observation";
        nextTicket=nextReport=nextScan=nextCurrent=nextHealth=checkedAt=0;
        health=null;
        trace=Path.Combine(Data,$"field-{DateTime.UtcNow:yyyyMMdd-HHmmss}.jsonl");
        BotEvents.OnBotStopRequested-=HostStopRequested;
        BotEvents.OnBotStopRequested+=HostStopRequested;
        Logging.Write("[BuddyLab] Observing only. Stop or Pause cancels a run.");
    }

    private string GameEndpoint(LocalPlayer me)=>EndpointForRealm(me.RealmName);
    private string EndpointForRealm(string? currentRealm)
    {
        using var game=Process.GetProcessById(pid);
        return FieldSafety.Endpoint(Lab,game.MainModule?.FileName,currentRealm);
    }

    private bool FieldIdentity(LocalPlayer me)
    {
        // Name and realm are synchronous game calls. Validate both at arm.
        // Every pulse and dispatch checks the same live GUID and process.
        return permit!=null && permit.Bound(pid,permit.Character,characterKey) &&
            me.Race==WoWRace.Tauren && me.Class.ToString()=="Druid" &&
            me.Guid==owner && ObjectManager.WoWProcess?.Id==pid && (fieldOnly?File.Exists(PermitPath):endpoint=="external");
    }

    private bool ArmField(Snapshot s)
    {
        if(!FieldSafety.Eligible(s) || s.Travel?.Taxi?.Flying==true || characterKey==null ||
            StyxWoW.Me is not {IsValid:true} me || GameEndpoint(me)!=endpoint) return false;
        var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(fieldOnly)
        {
            var file=new FileInfo(PermitPath);
            if(!file.Exists || file.Length is <1 or >2048 || file.LinkTarget!=null) return false;
            permit=JsonSerializer.Deserialize<FieldPermit>(File.ReadAllText(PermitPath),PermitFormat);
        }
        else
        {
            // An external request is bound to this observer's session and PID by ControlTicket.
            // Its identity is the observed character. Never import the laboratory permit.
            permit=new(pid,me.Name,now+10,characterKey,s.Level,s.Map,s.Zone);
        }
        if(!FieldIdentity(me) || permit?.Matches(s)!=true || !permit.Valid(pid,me.Name,characterKey,now)) return false;
        fieldStart=Now;
        safety=new();
        return true;
    }

    private void Begin(string name,int seconds)
    {
        if(paused || !TreeRoot.IsRunning) return;
        expectedPeer=name=="f31" ? FieldPeer.Parse(
            File.ReadAllText(Path.Combine(Lab,"agent","FieldRelease.json")),FieldBuild.Here) : null;
        shutdown=new(()=>Now);
        controls=new(safety!=null,shutdown,OutputStopped);
        var info=new ProcessStartInfo(Path.Combine(Lab,"tools","dotnet-win-x64","dotnet.exe"))
        {
            WorkingDirectory=Lab, UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardInput=true, RedirectStandardOutput=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false)
        };
        info.ArgumentList.Add(Path.Combine(Lab,"agent","Player","bin","Release","net10.0","Player.dll"));
        info.ArgumentList.Add("serve");
        if(name!="hunt") info.ArgumentList.Add(name);
        info.Environment["BUDDYLAB_ROOT"]=Lab;
        info.Environment["BUDDYLAB_GAME"]=pid.ToString();
        info.Environment["BUDDYLAB_SESSION"]=session;
        info.Environment.Remove("BUDDYLAB_OWNER");
        if(name is "auto" or "f31" && characterKey!=null) info.Environment["BUDDYLAB_OWNER"]=characterKey;
        info.Environment["BUDDYLAB_MAPS"]=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"terrain.txt")).Trim();
        if(characterKey==null) throw new InvalidOperationException("Missing executor identity.");
        decisions=new(Output(),session,owner,characterKey,()=>Now);
        if(OutputStopped()){End("stop requested");return;}
        worker=Process.Start(info) ?? throw new IOException("Player unavailable");
        CharacterSettings.Instance.TicksPerSecond=40;
        mode=name;
        lastStrategy=default;
        lastReason="";
        starting=true;
        interrupted=false;
        until=name is "auto" or "guard" || name=="f31" && seconds==0?double.PositiveInfinity:Now+seconds;
        returning=name is "home" or "guard";
        returnAt=name=="level" ? until-Math.Min(100,seconds*.35) : double.PositiveInfinity;
        nextReport=0;
        if(double.IsPositiveInfinity(until)) Logging.Write("[BuddyLab] {0}, continuous.",mode);
        else Logging.Write("[BuddyLab] {0}, up to {1}s.",mode,seconds);
    }

    // The host raises this on its stopping thread, BEFORE interrupting Pulse.
    // It supplies no reason. A host request alone is not proof of a user click.
    private void HostStopRequested(EventArgs _)
    {
        paused=true;
        shutdown.Request("host_stop_requested");
        decisions?.Cancel();
    }

    private bool OutputStopped()=>paused || shutdown.Stopped || !TreeRoot.IsRunning || ReadTicket(true)!=null;

    private void CancelField()
    {
        // The worker never owns inputs. Stop only our pending action, while
        // the character's execution lease is still held by this adapter.
        try
        {
            if(Now-checkedAt<3 && StyxWoW.IsInWorld && ObjectManager.WoWProcess?.Id==pid &&
                StyxWoW.Me is {IsValid:true} me && me.Guid==owner) controls.CancelField();
        }
        catch(Exception e)
        {
            shutdown.ReleaseFailure(e);
            Logging.Write("[BuddyLab] Release unavailable: {0}",e.GetType().Name);
        }
    }

    private void End(string reason,string status="stopped",Snapshot? terminal=null,double readMs=0,Exception? error=null)
    {
        var run=shutdown;
        bool parked=terminal==null && status=="stopped" && error==null && shelterUntil>Now &&
            lastSeen is {} last && Now-last.Time is >=0 and <1 &&
            parkedSince is double since && Now-since>=2.5 && FieldSafety.Parked(last);
        if(!run.TryEnd(status,parked,error))
        {
            // An idle observer may have published again after a previous run.
            if(worker==null) CloseOutput(null,null);
            return;
        }
        decisions?.Cancel();
        shelterUntil=0;
        parkedSince=null;
        lastReason=reason;
        var audit=Interlocked.Exchange(ref decisions,null);
        if(audit!=null)
        {
            try {audit.End(status,Now,inflight==null?null:sent?.Seq,CancelField);}
            catch(Exception e)
            {
                run.ReleaseFailure(e);
                Logging.Write("[BuddyLab] Decision stream closed with error: {0}",e.GetType().Name);
            }
            // Fallback for disk failure. Do not include character/session identifiers.
            var record=run.Record();
            Logging.Write("[BuddyLab] Shutdown {0} request={1} error={2} releaseError={3} pending={4} parked={5}",
                record.Status,record.Source??"-",record.Error??"-",record.ReleaseError??"-",record.Unreleased,record.Parked);
        }
        // No command can be sent after the lane is closed. Publish the final
        // evidence under the original session before EOF starts offline review.
        TelemetryEvent? finalFrame=null;
        if(terminal!=null)
        {
            nextReport=nextCurrent=nextStandbyLog=0;
            try
            {
                finalFrame=Report(terminal with {LostSignals=audit?.LostSignals},null,null,
                    readMs>0?"dead":"dead-last-known",readMs,true);
            }
            catch(Exception e) {Logging.Write("[BuddyLab] Terminal observation unavailable: {0}",e.GetType().Name);}
        }
        CloseOutput(audit?.Footer(run.Record()),finalFrame,worker!=null && mode=="f31" &&
            (terminal==null || finalFrame!=null));
        if(worker!=null)
        {
            CharacterSettings.Instance.TicksPerSecond=originalHz;
            try {worker.StandardInput.Close();} catch(IOException) {}
            worker.Dispose();
            Logging.Write("[BuddyLab] Back to observation. {0}",reason);
        }
        if(safety!=null)
        {
            // A ticket queued during this run cannot restart it after Stop.
            session=Guid.NewGuid().ToString("N");
            safety=null;
            permit=null;
        }
        worker=null;
        sent=null;
        inflight=null;
        mode="observe";
        nextReport=0;
        previous="";
        controls=new();
    }
    private void CloseOutput(TelemetryShutdown? end,TelemetryEvent? terminal,bool markEnded=false)
    {
        if(Interlocked.Exchange(ref output,null) is not {} queue) return;
        // Caller has already cancelled input and released the character lease.
        // A slow disk cannot authorize a new intent or certify a complete review.
        try {queue.Close(end,terminal,markEnded);}
        catch(Exception error) {Logging.Write("[BuddyLab] Telemetry drain interrupted: {0}",error.GetType().Name);}
        var stats=queue.Stats;
        if(end!=null || stats is {Error:not null} or {Dropped:>0} or {TimedOut:true})
            Logging.Write("[BuddyLab] Telemetry written={0} dropped={1} failed={2} pending={3} error={4} timeout={5} footer={6} ended={7} lostSignals={8}",
                stats.Written,stats.Dropped,stats.Failed,stats.Pending,stats.Error??"-",stats.TimedOut,
                stats.ShutdownWritten,stats.MarkerWritten,end?.LostSignals.ToString()??"-");
    }
    private bool Healthy()
    {
        if(health is { IsCompleted:true })
        {
            var probe=health;
            health=null;
            if(!probe.IsCompletedSuccessfully || !probe.Result)
            {
                checkedAt=double.NegativeInfinity;
                nextHealth=Now+.25;
                return false;
            }
            checkedAt=Now;
        }
        if(health==null && Now>=nextHealth)
        {
            nextHealth=Now+1;
            int id=pid;
            health=Task.Run(()=>{using var process=Process.GetProcessById(id);return process.Responding;});
        }
        return Now-checkedAt<3;
    }
    public override void OnPaused()
    {
        paused=true;
        shutdown.Request("pause");
        decisions?.Cancel();
        link.Stop();
        End("pause");
        session=Guid.NewGuid().ToString("N");
    }
    public override void OnResumed(){ link=new();waiting=awaitingSnapshot=false;observation.Refresh(Now);paused=false; }
    public override void Stop()
    {
        paused=true;
        BotEvents.OnBotStopRequested-=HostStopRequested;
        shutdown.Request("host_stop_callback");
        decisions?.Cancel();
        link.Stop();
        try {End("stop");}
        finally {clock.Stop();observation.Unsubscribe();}
    }

    private ControlTicket? ReadTicket(bool stopOnly)
    {
        var file=Path.Combine(Data,"request.txt");
        if(!File.Exists(file)) return null;
        // A blocking client call may outlive the ticket TTL. Only Stop for
        // this exact process and session remains valid in that case.
        var ticket=ControlTicket.Parse(File.ReadAllText(file),session,pid,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),true);
        if(stopOnly && ticket?.Name!="stop") return null;
        if(ticket?.Name=="stop")
        {
            shutdown.Request("manual_ticket");
            decisions?.Cancel();
        }
        File.Move(file,Path.Combine(Data,"last-request.txt"),true);
        return ticket;
    }
    private void Ticket(Snapshot s)
    {
        if(Now<nextTicket) return;
        nextTicket=Now+.2;
        if(ReadTicket(false) is not { } ticket) return;
        var (name,seconds)=ticket;
        if(name is "close" or "close-camp")
        {
            if(!s.Calm || s.Moving || s.Casting || s.Hp<90) return;
            if(name=="close-camp" && (mode!="f31" || shelterUntil<=Now || parkedSince is not double since ||
                Now-since<2.5 || !FieldSafety.Parked(s))) return;
            string expected=Path.Combine(Lab,"builds","agent-client","CopilotBuddy.exe");
            if(!string.Equals(HostPath,expected,StringComparison.OrdinalIgnoreCase)) return;
            var app=System.Windows.Application.Current;
            if(app==null) return;
            paused=true;
            End("close requested");
            app.Dispatcher.InvokeAsync(()=>app.MainWindow?.Close());
            return;
        }
        if(name=="stop") {End("stop requested");session=Guid.NewGuid().ToString("N");nextReport=0;return;}
        if(!FieldSafety.AcceptTicket(fieldOnly,name)) return;
        if(name=="shelter")
        {
            if(mode=="f31" && safety!=null && worker!=null && seconds>0)
                shelterUntil=Now+seconds;
            return;
        }
        if(name is "f31" or "field-external")
        {
            if(worker!=null) return;
            if(s.Moving || s.Casting || s.Hp<80 || s.Ui.Pane!=Pane.None || s.Combat ||
                s.Units.Any(u=>u.Attacker && !u.Dead) || !ArmField(s))
            {
                lastReason="field permit or start conditions rejected";
                nextReport=0;
                return;
            }
            Begin("f31",seconds);
            return;
        }
        if(safety!=null) return;
        if(name is "home" or "guard" && worker!=null && mode is "auto" or "level" or "camp" or "village" or "home" or "guard")
        {
            mode=name;
            returning=true;
            returnAt=double.PositiveInfinity;
            until=name=="guard"?double.PositiveInfinity:Now+seconds;
            return;
        }
        if(name.StartsWith("dismiss-") && ulong.TryParse(name[8..],out var vendor) && vendor!=0 &&
            worker==null && !s.Blocked && !s.Combat && !s.Moving && !s.Casting && s.Ui.Pane==Pane.Merchant &&
            s.Camp?.Shops.Any(u=>u.Id==vendor && u.Reach && u.Vendor)==true)
        {
            if(characterKey==null) return;
            using var dismiss=new ExecutionLane(characterKey);
            if(DecisionV2.Gate((Now-s.Time)*1000,true,stopped:paused || !TreeRoot.IsRunning || ReadTicket(true)!=null)!="ready") return;
            Styx.WoWInternals.Lua.DoString("if MerchantFrame:IsVisible() and not CursorHasItem() then CloseMerchant() end");
            observation.Refresh(Now);
            return;
        }
        if(s.Blocked || s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead) || s.Moving || s.Casting || s.Hp<80 || s.Ui.Pane!=Pane.None) return;
        if(worker!=null && mode=="guard" && name is "auto" or "village" or "level" or "camp" && s.Calm && s.Journal!=null) End("resume");
        if(worker!=null) return;
        if(name is "scout" or "preview" || name is "rite" or "camp" or "village" or "home" or "guard" or "auto" or "level" && s.Journal!=null ||
            name is "hunt" or "pair" && s.Hunt is Stage.Absent or Stage.Active or Stage.Ready)
            Begin(name,seconds);
    }

    private static Answer Ask(Process target,Snapshot frame)
    {
        target.StandardInput.WriteLine(JsonSerializer.Serialize(CommandMatch.ForWorker(frame)));
        target.StandardInput.Flush();
        string line=target.StandardOutput.ReadLine() ?? throw new EndOfStreamException("Worker exited");
        return JsonSerializer.Deserialize<Answer>(line)??throw new InvalidDataException("Empty reply");
    }

    private TelemetryEvent? Report(Snapshot f,Answer? answer,double? age,string effect,double readMs,bool terminal=false)
    {
        if(answer?.Advice?.OpenAI is {Seq:>0} advice &&
            lastStrategy!=(advice.Seq,advice.State,advice.Outcome,advice.Followed))
        {
            lastStrategy=(advice.Seq,advice.State,advice.Outcome,advice.Followed);
            if(advice.State!="pending")
                Logging.Write("[Luna] {0} · {1} → {2} · {3} {4} · память {5} с · запросов {6}, замен {7}, прогресс после замен {8}",
                    advice.Domain,advice.Local,advice.Pick,advice.State,advice.Outcome,advice.WindowSeconds,
                    advice.Requests,advice.Changes,advice.RelatedProgress);
        }
        string key=$"{mode}/{answer?.Agenda?.Quest}/{answer?.Action.Quest}/{answer?.Action.Op}/{answer?.Action.Reason}/{f.Combat}/{f.Rite}/{f.Belts}/{f.Ui.Pane}/{f.Hp}/{f.Mana}/{effect}/{answer?.Capture?.Attempt}/{answer?.Capture?.State}";
        bool quiet=safety?.CameraHold==true && !FieldSafety.Defending(f) ||
            mode=="guard" && (effect=="guard-ui" || !f.Combat && !f.Moving && !returning && answer?.Action.Op==Op.Wait);
        if(!terminal && Now<nextReport && key==previous && (worker==null || quiet)) return null;
        if(!terminal && mode=="auto" && key==previous && Now<nextReport && effect is "idle" or "following" or "guard-ui") return null;
        bool record=terminal || !quiet || key!=previous || Now>=nextStandbyLog;
        if(record) nextStandbyLog=Now+30;
        previous=key;
        nextReport=Now+(worker==null || quiet?1:f.Combat?.12:.45);
        bool publish=terminal || worker==null || Now>=nextCurrent;
        if(!record && !publish) return null;
        if(publish) nextCurrent=Now+.2;
        // Capture values here. The writer never follows a live Agent, Process,
        // LocalPlayer or Observation reference, and never calls the client.
        var queue=Output();
        var row=new {utc=DateTimeOffset.UtcNow,session,pid,endpoint,heroId=characterKey,
            parked=f.Parking && parkedSince is double since && Now-since>=2.5 && FieldSafety.Parked(f),
            mode,book=observation.Book,bridgeBuild=FieldBuild.Here,playerPid=worker?.Id,telemetry=queue.Stats,
            log=Path.GetFileName(trace),hostPid=Environment.ProcessId,hostStarted=HostStarted,hostPath=HostPath,
            lastReason,startedSeq=safety?.StartedSeq??0,cameraHold=safety?.AwaitingImage??false,frame=f,answer,ageMs=age,readMs,effect};
        if(terminal) return new(TelemetryKind.Terminal,row,true,true);
        queue.TryPost(new(TelemetryKind.Field,row,record,publish));
        if(queue.BlockedSeconds is >0 and var blocked)
        {
            // Frequent field rows must not keep pushing the retry into the future.
            nextCurrent=Math.Min(nextCurrent,Now+.05);
            nextReport=0;
            if(worker!=null && TelemetryQueue.PublicationStop(blocked,f)) End("snapshot publication unavailable");
        }
        return null;
    }

    private void Terminal(Snapshot snapshot,double readMs)
    {
        paused=true;
        try { End("персонаж погиб",terminal:snapshot,readMs:readMs); }
        finally { TreeRoot.Stop("BuddyLab: character dead"); }
    }

    private void Disconnect(string reason)
    {
        paused=true;
        link.Stop();
        End(reason,"disconnected");
        TreeRoot.Stop("BuddyLab: "+reason);
    }

    private void WaitForClient(string reason,bool missing=true)
    {
        double now=Now;
        controls.Motion.ReleaseForward();
        if(paused) return;
        if(missing) link.Missing(now);
        if(!waiting)
        {
            waiting=true;
            interrupted=inflight!=null;
            safety?.Suspend(now-fieldStart);
        }
        if(!awaitingSnapshot || now>=nextWaitLog)
        {
            Logging.Write("[BuddyLab] Ожидание клиента · {0}",reason);
            nextWaitLog=now+10;
        }
        awaitingSnapshot=true;
        if(missing) observation.Refresh(now);
        nextScan=link.NextCheck(now);
    }

    private LocalPlayer? Client()
    {
        int? process=ObjectManager.WoWProcess?.Id;
        if(FieldLink.Identity(pid,owner,process,0)==LinkState.Changed)
        {
            Disconnect("сменился процесс игры");
            return null;
        }
        if(!Healthy()) {WaitForClient("процесс игры не отвечает");return null;}
        if(!StyxWoW.IsInWorld || StyxWoW.Me is not {IsValid:true} me)
        {
            WaitForClient("нет данных персонажа в мире");
            return null;
        }
        switch(FieldLink.Identity(pid,owner,process,me.Guid))
        {
            case LinkState.Changed: Disconnect("сменился персонаж");return null;
            case LinkState.Missing: WaitForClient("нет идентификатора персонажа или процесса");return null;
        }
        if(!me.Dead && !me.IsGhost && !Druid(me))
        {
            Disconnect("неподдерживаемый персонаж или карта");
            return null;
        }
        return me;
    }

    private bool ConfirmClient(LocalPlayer me,double start,bool probe=false)
    {
        if(paused) return false;
        double now=Now;
        if(FieldLink.Late(now-start,probe))
        {
            link.SlowRead(start,now,!probe && observation.FullScan);
            WaitForClient($"задержка чтения клиента {(now-start)*1000:F0} мс · "+(probe?"часы игры":observation.FullScan?"полный опрос":"оперативный опрос"),false);
            return false;
        }
        var currentRealm=waiting && link.Confirming?me.RealmName:null;
        if(waiting && (!StyxWoW.IsInWorld || !me.IsValid || link.Confirming && string.IsNullOrWhiteSpace(currentRealm)))
        {
            WaitForClient("жду подтверждения мира");
            return false;
        }
        if(!link.Sample(observation.Clock,Now))
        {
            WaitForClient("жду обновления игровых часов",false);
            return false;
        }
        if(!waiting) return true;
        using var resumed=Process.GetProcessById(pid);
        if(resumed.StartTime.ToUniversalTime().Ticks!=gameStarted ||
            me.Guid!=owner || ObjectManager.WoWProcess?.Id!=pid || currentRealm!=realm ||
            EndpointForRealm(currentRealm)!=endpoint || safety!=null && (!FieldIdentity(me) || me.Name!=permit?.Character))
        {
            Disconnect("после паузы изменился клиент, мир или персонаж");
            return false;
        }
        if(paused) return false;
        waiting=false;
        if(safety!=null) controls.Motion.CancelField();
        // Identity and motion checks can themselves block on the client.
        // Never dispatch the sample that preceded them.
        nextScan=Now;
        return false;
    }

    public override void Pulse()
    {
        if(paused) return;
        try
        {
            if(worker!=null && ReadTicket(true)!=null){End("stop requested");return;}
            if(Now<nextScan) return;
            if(Now<controls.ReturningUntil && !StyxWoW.IsInWorld) return;
            var me=Client();
            if(me==null || paused) return;
            double start=Now;
            if(me.Dead || me.IsGhost)
            {
                // The identity check rejects another character. For the same dead character
                // the remaining inventory and coordinates are the last known observation.
                if(lastSeen is { } previousFrame)
                    Terminal(previousFrame with {Time=start,Seq=++seq,Hp=0,Dead=true,Combat=false,Last=null,
                        HealthPoints=null,Xp=null,NextXp=null,CombatTotals=null,Signals=null},0);
                else { End("character unavailable"); paused=true; TreeRoot.Stop("BuddyLab: character unavailable"); }
                return;
            }
            observation.CheckKitchen=mode is "village" or "auto" or "f31";
            observation.CheckGuards=mode=="f31";
            Snapshot s;
            try
            {
                if(waiting)
                {
                    observation.CheckClock();
                    ConfirmClient(me,start,probe:true);
                    return;
                }
                s=observation.Read(me,++seq,start,link.Handoff,link.QuickCheck(start));
            }
            catch(MissingHeartbeatException e) {WaitForClient(e.Message);return;}
            catch(TimeoutException) when(mode=="f31" && worker!=null)
            {
                WaitForClient("истекло время чтения клиента");
                return;
            }
            if(!StyxWoW.IsInWorld || !me.IsValid){WaitForClient("жду подтверждения мира");return;}
            if(s.Dead){Terminal(s with {CombatTotals=decisions?.FinalTotals},(Now-start)*1000);return;}
            if(!ConfirmClient(me,start)) return;
            s=s with {
                LinkRecovering=mode=="f31" && !link.CanStartFight(Now),
                Window=link.Window(mode=="f31" && !s.Blocked && Minimized(),Now,
                    mode=="f31" && !s.Blocked && safety?.NeedsTelemetry==true)};
            s=s with {Motion=controls.Motion.Observe(s)};
            double readMs=(Now-start)*1000;
            if(worker!=null && ReadTicket(true)!=null){End("stop requested");return;}
            if(safety!=null && (!FieldIdentity(me) || !FieldSafety.Eligible(s with {Blocked=false})))
            {
                End("field identity or profile lost","disconnected");
                return;
            }
            if(decisions!=null) s=decisions.Observe(s);
            lastSeen=s;
            if(awaitingSnapshot)
            {
                awaitingSnapshot=false;
                Logging.Write("[BuddyLab] Связь восстановлена · получен свежий снимок {0}.",s.Seq);
            }
            if(shelterUntil<=Now || !FieldSafety.Parked(s)) parkedSince=null;
            else parkedSince??=Now;
            Ticket(s);
            if(paused) return;
            // Acknowledge the accepted lease before waiting for the first
            // worker reply. Acknowledgement is never a dispatch receipt.
            if(starting && worker!=null && inflight==null && sent==null && safety!=null)
                Report(s,null,null,"starting",readMs);
            nextScan=start+(worker==null?.2:mode=="guard" && !returning && !s.Combat?.095:.014);
            if(worker==null) { Report(s,null,null,"observe",readMs);return; }
            if(Now>=returnAt || Now>=until && mode is "level" or "home" or "camp" or "village")
            {
                lastReason=Now>=returnAt?"заканчивается ограниченный выезд":"время обслуживания истекло";
                mode="guard";
                returning=true;
                until=returnAt=double.PositiveInfinity;
            }
            // A menu or keyboard focus suspends all output. Never close a user's UI,
            // never dispatch the answer that was in flight when control was lost.
            if((mode is "guard" or "auto" or "f31" && s.Blocked) || (mode=="guard" && !s.Combat && !returning && s.Ui.Pane is not (Pane.None or Pane.Loot)))
            {
                if(worker.HasExited) {End("guard worker exited","disconnected");return;}
                if(safety!=null)
                {
                    if(!interrupted) CancelField();
                }
                else controls.Release();
                interrupted=true;
                nextScan=start+.15;
                Report(s with {Guarding=true,Returning=returning},null,null,"guard-ui",readMs);
                return;
            }
            if(mode=="guard" && !s.Calm) returning=true;
            bool parking=mode=="f31" && Now<shelterUntil && FieldSafety.CanPark(s);
            s=s with {Returning=returning || parking,Guarding=mode=="guard" || parking,Parking=parking};
            if(Now>=until || worker.HasExited || s.Blocked || mode=="scout" && (s.Combat || s.Hp<80 || s.Units.Any(u=>u.Attacker)))
            {
                Report(s,null,null,"end",readMs);
                End("time or safety limit",worker.HasExited?"disconnected":"stopped");
                return;
            }
            if(inflight!=null && sent!=null)
            {
                double age=(Now-sent.Time)*1000;
                if(!inflight.IsCompleted)
                {
                    if(safety!=null && age>=250) controls.Motion.CancelField();
                    if(age>(starting?7000:1500) && Now>controls.ReturningUntil) End("worker timeout","disconnected");
                    return;
                }
                var answer=inflight.GetAwaiter().GetResult();
                if(!shutdown.Current(session,sent.Seq,answer))
                {
                    // Even an old Stop is inert. Never pass a foreign reply to Reject.
                    inflight=null;
                    sent=null;
                    if(!shutdown.Stopped) Report(s,null,null,"stale-reply",readMs);
                    return;
                }
                if(mode=="f31" && expectedPeer?.Accepts(answer.PlayerBuild,worker.Id)!=true)
                {
                    End("Player version mismatch","disconnected");
                    return;
                }
                if(interrupted && FieldSafety.InterruptedStop(sent,answer) is { } interruptedReason)
                {End(interruptedReason);return;}
                bool held=safety?.CameraHold==true;
                if(!interrupted && safety is { } profile && profile.Reject(sent,answer,Now-fieldStart,age) is { } reason)
                {
                    End(reason);
                    return;
                }
                starting=false;
                var a=answer.Action;
                if(paused || decisions is not { } audit) return;
                bool stale=interrupted || safety!=null && (safety.Drop || !ExecutionLane.SameWindow(sent,s,a) || !FieldSafety.Allowed(s,a) ||
                    sent.Parking!=s.Parking && !FieldSafety.Defending(s));
                if(safety?.Drop==true || sent.Window!=s.Window) controls.Motion.CancelField();
                if(safety is { } currentSafety)
                {
                    if(held!=currentSafety.CameraHold)
                        Logging.Write(currentSafety.CameraHold?"[BuddyLab] Восстанавливаю изображение · защита по телеметрии, маршрут приостановлен.":
                            s.Window==FieldWindow.MinimizedReady?"[BuddyLab] WoW свёрнут · подтверждены данные клиента.":
                            currentSafety.NeedsTelemetry?"[BuddyLab] Данные клиента подтверждены · продолжаю без изображения, захват восстанавливается.":
                            "[BuddyLab] Изображение восстановлено · проверяю новое решение.");
                    if(currentSafety.CameraHold && !FieldSafety.Defending(s)) nextScan=start+.10;
                }
                if(mode is not ("village" or "auto" or "f31") && a.Op is Op.OpenKitchen or Op.CloseKitchen or Op.Cook or Op.EatBuff or Op.LightCampfire) stale=true;
                if(mode is not ("village" or "auto" or "f31") && (a.Training?.Trade>0 || a.Op==Op.VisitTrainer &&
                    s.Camp?.Shops.Any(u=>u.Id==a.Id && u.Trade>0)==true)) stale=true;
                interrupted=false;
                inflight=null;
                var plannedAt=sent.Time;
                var receipt=audit.Dispatch(sent,s,answer,age,stale,
                    action=>controls.Execute(action,s,me,observation,mode=="scout",plannedAt),()=>Now,mode=="preview",
                    ()=>OutputStopped() || safety!=null &&
                        (Now>=until || !FieldIdentity(me) || worker==null || worker.HasExited));
                if(paused) return;
                if(receipt.Effect=="stopped")
                {
                    if(shutdown.Requested) End("stop requested");
                    else End("executor unavailable","disconnected");
                    return;
                }
                stale=receipt.Effect=="stale";
                safety?.ConfirmStart(answer,receipt);
                if(a.Op is not (Op.Wait or Op.Halt or Op.Stop or Op.Done)) s=s with {Last=receipt};
                Report(s,answer,receipt.AgeMs,receipt.Effect,readMs);
                if(!stale && a.Op==Op.Done && mode is "auto" or "guard" or "home" or "level" or "village" or "camp")
                {
                    if(mode!="guard") lastReason=a.Reason;
                    mode="guard";
                    returning=!s.Returning || !s.Calm || s.Moving || s.Casting;
                    until=returnAt=double.PositiveInfinity;
                    s=s with {Returning=returning,Guarding=true};
                }
                else if(!stale && a.Op==Op.Stop && mode is "auto" or "level" or "village" or "camp" or "home" &&
                    s.Ui.Pane==Pane.None && answer.View is {AgeMs:<250} && s.Units.Length<=256 &&
                    Pilot.Inside(s.Map,s.Pos) && s.Journal!=null)
                {
                    lastReason=a.Reason;
                    mode="guard";
                    returning=true;
                    until=returnAt=double.PositiveInfinity;
                    s=s with {Returning=true,Guarding=true};
                }
                else if(!stale && a.Op is Op.Stop or Op.Done) {End(a.Reason);return;}
            }
            if(paused || worker==null) return;
            sent=s;
            var current=worker;
            inflight=Task.Run(()=>Ask(current,s));
        }
        catch(Exception e)
        {
            paused=true;
            if(shutdown.Requested) End("stop requested",error:e);
            else End("error",e is IOException?"disconnected":"unknown",error:e);
            Logging.Write("[BuddyLab] {0}",e.ToString());
            TreeRoot.Stop("BuddyLab stopped");
        }
    }
}
