using System.Diagnostics;
using System.IO;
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
    private Controls controls=new();
    private Observation observation=new();
    private Process? worker;
    private Task<Answer>? inflight;
    private Snapshot? sent,lastSeen;
    private long seq;
    private ulong owner;
    private string? characterKey;
    private int pid;
    private double until, nextReport, nextScan, nextTicket,returnAt;
    private bool returning,starting,interrupted;
    private volatile bool paused;
    private DecisionTrace? decisions;
    private string mode="observe";
    private string trace="";
    private string previous="";
    private string lastReason="observation";
    private double? snapshotBlocked;
    private static readonly string HostPath=Path.GetFullPath(Environment.ProcessPath??"CopilotBuddy.exe");
    private static readonly long HostStarted=Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
    private double Now=>clock.Elapsed.TotalSeconds;
    private static bool Druid(LocalPlayer me)=>me.Class.ToString()=="Druid" && me.Level>=1 &&
        !me.Dead && !me.IsGhost && Pilot.Supported((int)me.MapId,(int)me.ZoneId);

    public override void Start()
    {
        if(Styx.Plugins.PluginManager.Plugins?.Any(p=>p.Enabled)==true ||
            !StyxWoW.IsInWorld || StyxWoW.Me is not {IsValid:true} me || !Druid(me))
            throw new HonorbuddyUnableToStartException("BuddyLab needs a living druid in a profiled zone and no plugins.");
        Directory.CreateDirectory(Data);
        owner=me.Guid;
        var realm=me.RealmName;
        characterKey=owner==0 || string.IsNullOrWhiteSpace(realm)?null:
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes($"field-v1|{realm.Trim()}|{me.Class}|{owner}")));
        lastSeen=null;
        session=Guid.NewGuid().ToString("N");
        originalHz=CharacterSettings.Instance.TicksPerSecond;
        pid=ObjectManager.WoWProcess!.Id;
        clock.Restart();
        observation=new();
        controls=new();
        paused=false;
        nextTicket=nextReport=nextScan=nextCurrent=nextHealth=checkedAt=0;
        health=null;
        trace=Path.Combine(Data,$"field-{DateTime.UtcNow:yyyyMMdd-HHmmss}.jsonl");
        Logging.Write("[BuddyLab] Observing only. Stop or Pause cancels a run.");
    }

    private void Begin(string name,int seconds)
    {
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
        info.Environment.Remove("BUDDYLAB_OWNER");
        if(name=="auto" && characterKey!=null) info.Environment["BUDDYLAB_OWNER"]=characterKey;
        info.Environment["BUDDYLAB_MAPS"]=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"terrain.txt")).Trim();
        if(characterKey==null) throw new InvalidOperationException("Missing executor identity.");
        decisions=new(Path.Combine(Data,$"decisions-{session}.jsonl"),session,owner,characterKey);
        worker=Process.Start(info) ?? throw new IOException("Player unavailable");
        CharacterSettings.Instance.TicksPerSecond=40;
        mode=name;
        lastReason="";
        starting=true;
        interrupted=false;
        until=name is "auto" or "guard"?double.PositiveInfinity:Now+seconds;
        returning=name is "home" or "guard";
        returnAt=name=="level" ? until-Math.Min(100,seconds*.35) : double.PositiveInfinity;
        nextReport=0;
        if(double.IsPositiveInfinity(until)) Logging.Write("[BuddyLab] {0}, continuous.",mode);
        else Logging.Write("[BuddyLab] {0}, up to {1}s.",mode,seconds);
    }

    private void End(string reason,string status="stopped")
    {
        lastReason=reason;
        var audit=Interlocked.Exchange(ref decisions,null);
        if(audit!=null)
        {
            try {audit.End(status,Now,inflight==null?null:sent?.Seq);}
            catch(Exception e) {Logging.Write("[BuddyLab] Decision stream closed with error: {0}",e.Message);}
        }
        controls.Release();
        if(worker!=null)
        {
            CharacterSettings.Instance.TicksPerSecond=originalHz;
            try {worker.StandardInput.Close();} catch(IOException) {}
            worker.Dispose();
            Logging.Write("[BuddyLab] Back to observation. {0}",reason);
        }
        worker=null;
        sent=null;
        inflight=null;
        mode="observe";
        nextReport=0;
        previous="";
        controls=new();
    }
    private bool Healthy()
    {
        if(health is { IsCompleted:true })
        {
            if(!health.IsCompletedSuccessfully || !health.Result) return false;
            checkedAt=Now;
            health=null;
        }
        if(health==null && Now>=nextHealth)
        {
            nextHealth=Now+1;
            int id=pid;
            health=Task.Run(()=>{using var process=Process.GetProcessById(id);return process.Responding;});
        }
        return Now-checkedAt<3;
    }
    public override void OnPaused(){ paused=true; End("pause"); }
    public override void OnResumed(){ paused=false; }
    public override void Stop(){ paused=true; End("stop"); clock.Stop(); }

    private ControlTicket? ReadTicket(bool stopOnly)
    {
        var file=Path.Combine(Data,"request.txt");
        if(!File.Exists(file)) return null;
        var ticket=ControlTicket.Parse(File.ReadAllText(file),session,pid,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if(stopOnly && ticket?.Name!="stop") return null;
        File.Move(file,Path.Combine(Data,"last-request.txt"),true);
        return ticket;
    }
    private void Ticket(Snapshot s)
    {
        if(Now<nextTicket) return;
        nextTicket=Now+.2;
        if(ReadTicket(false) is not { } ticket) return;
        var (name,seconds)=ticket;
        if(name=="close")
        {
            if(!s.Calm || s.Moving || s.Casting || s.Hp<90) return;
            string expected=Path.Combine(Lab,"builds","agent-client","CopilotBuddy.exe");
            if(!string.Equals(HostPath,expected,StringComparison.OrdinalIgnoreCase)) return;
            var app=System.Windows.Application.Current;
            if(app==null) return;
            paused=true;
            End("close requested");
            app.Dispatcher.InvokeAsync(()=>app.MainWindow?.Close());
            return;
        }
        if(name=="stop") {End("stop requested");return;}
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
            if(DecisionV2.Gate((Now-s.Time)*1000,true,stopped:paused)!="ready") return;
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
        target.StandardInput.WriteLine(JsonSerializer.Serialize(frame));
        target.StandardInput.Flush();
        string line=target.StandardOutput.ReadLine() ?? throw new EndOfStreamException("Worker exited");
        return JsonSerializer.Deserialize<Answer>(line)??throw new InvalidDataException("Empty reply");
    }

    private void Report(Snapshot f,Answer? answer,double? age,string effect,double readMs,string? sourceMode=null)
    {
        string key=$"{mode}/{answer?.Agenda?.Quest}/{answer?.Action.Quest}/{answer?.Action.Op}/{answer?.Action.Reason}/{f.Combat}/{f.Rite}/{f.Belts}/{f.Ui.Pane}/{f.Hp}/{f.Mana}/{effect}";
        bool quiet=mode=="guard" && (effect=="guard-ui" || !f.Combat && !f.Moving && !returning && answer?.Action.Op==Op.Wait);
        if(Now<nextReport && key==previous && (worker==null || quiet)) return;
        if(mode=="auto" && key==previous && Now<nextReport && effect is "idle" or "following" or "guard-ui") return;
        bool record=!quiet || key!=previous || Now>=nextStandbyLog;
        if(record) nextStandbyLog=Now+30;
        previous=key;
        nextReport=Now+(worker==null || quiet?1:f.Combat?.12:.45);
        var row=JsonSerializer.Serialize(new {utc=DateTimeOffset.UtcNow,session,pid,mode=sourceMode??mode,book=observation.Book,
            log=Path.GetFileName(trace),hostPid=Environment.ProcessId,hostStarted=HostStarted,hostPath=HostPath,
            lastReason,frame=f,answer,ageMs=age,readMs,effect});
        if(record) File.AppendAllText(trace,row+Environment.NewLine);
        if(worker!=null && Now<nextCurrent) return;
        nextCurrent=Now+.2;
        var tmp=Path.Combine(Data,"current.tmp");
        File.WriteAllText(tmp,row);
        try
        {
            File.Move(tmp,Path.Combine(Data,"current.json"),true);
            snapshotBlocked=null;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {
            // Readers without FileShare.Delete may briefly hold the previous snapshot.
            // The append-only trace is already complete. Publish the next frame without
            // stalling combat. Persistent publication failure still ends control.
            if(snapshotBlocked==null) Logging.Write("[BuddyLab] Snapshot busy, retrying on next frame.");
            snapshotBlocked??=Now;
            nextCurrent=Now+.05;
            nextReport=0;
            if(Now-snapshotBlocked>4 && worker!=null) End("snapshot publication unavailable");
        }
    }

    private void Terminal(Snapshot snapshot,double readMs)
    {
        // Release control immediately. Preserve the mode that produced this terminal
        // frame so the history reader can distinguish play from manual observation.
        var sourceMode=mode;
        End("персонаж погиб");
        paused=true;
        try { Report(snapshot,null,null,readMs>0?"dead":"dead-last-known",readMs,sourceMode); }
        finally { TreeRoot.Stop("BuddyLab: character dead"); }
    }

    public override void Pulse()
    {
        if(paused) return;
        try
        {
            if(worker!=null && ReadTicket(true)!=null){End("stop requested");return;}
            if(Now<nextScan) return;
            if(Now<controls.ReturningUntil && !StyxWoW.IsInWorld) return;
            if(!Healthy() || !StyxWoW.IsInWorld || StyxWoW.Me is not { IsValid:true } me ||
                me.Guid!=owner || pid!=ObjectManager.WoWProcess?.Id || !Druid(me) && !me.Dead && !me.IsGhost)
            {
                End("character or world changed","disconnected");
                paused=true;
                TreeRoot.Stop("BuddyLab: lost the test druid");
                return;
            }
            double start=Now;
            if(me.Dead || me.IsGhost)
            {
                // The identity check rejects another character. For the same dead character
                // the remaining inventory and coordinates are the last known observation.
                if(lastSeen is { } previousFrame)
                    Terminal(previousFrame with {Time=start,Seq=++seq,Hp=0,Dead=true,Combat=false,Last=null},0);
                else { End("character unavailable"); paused=true; TreeRoot.Stop("BuddyLab: character unavailable"); }
                return;
            }
            observation.CheckKitchen=mode is "village" or "auto";
            var s=observation.Read(me,++seq,start);
            s=s with {Motion=controls.Motion.Observe(s)};
            double readMs=(Now-start)*1000;
            if(s.Dead){Terminal(s,readMs);return;}
            if(decisions!=null) s=decisions.Observe(s);
            lastSeen=s;
            Ticket(s);
            if(paused) return;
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
            if((mode is "guard" or "auto" && s.Blocked) || (mode=="guard" && !s.Combat && !returning && s.Ui.Pane is not (Pane.None or Pane.Loot)))
            {
                if(worker.HasExited) {End("guard worker exited","disconnected");return;}
                controls.Release();
                interrupted=true;
                nextScan=start+.15;
                Report(s with {Guarding=true,Returning=returning},null,null,"guard-ui",readMs);
                return;
            }
            if(mode=="guard" && !s.Calm) returning=true;
            s=s with {Returning=returning,Guarding=mode=="guard"};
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
                    if(age>(starting?7000:1500) && Now>controls.ReturningUntil) End("worker timeout","disconnected");
                    return;
                }
                var answer=inflight.GetAwaiter().GetResult();
                starting=false;
                var a=answer.Action;
                if(paused || decisions is not { } audit) return;
                bool stale=interrupted;
                if(mode is not ("village" or "auto") && a.Op is Op.OpenKitchen or Op.CloseKitchen or Op.Cook or Op.EatBuff) stale=true;
                if(mode is not ("village" or "auto") && (a.Training?.Trade>0 || a.Op==Op.VisitTrainer &&
                    s.Camp?.Shops.Any(u=>u.Id==a.Id && u.Trade>0)==true)) stale=true;
                interrupted=false;
                inflight=null;
                var receipt=audit.Dispatch(sent,s,answer,age,stale,
                    action=>controls.Execute(action,s,me,observation,mode=="scout"),()=>Now,mode=="preview",
                    ()=>paused || ReadTicket(true)!=null);
                if(paused) return;
                if(receipt.Effect=="stopped"){End("stop requested");return;}
                stale=receipt.Effect=="stale";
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
            End("error",e is IOException?"disconnected":"unknown");
            paused=true;
            Logging.Write("[BuddyLab] {0}",e.ToString());
            TreeRoot.Stop("BuddyLab stopped");
        }
    }
}
