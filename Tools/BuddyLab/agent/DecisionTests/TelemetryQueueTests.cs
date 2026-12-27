using System.Diagnostics;
using System.Text.Json;

// Same producer, serializer, writer and execution gate as the adapter. No client objects.
internal static class TelemetryQueueTests
{
    private const string Session="queue-fixture";
    private static void Check(bool condition,string reason)
    {
        if(!condition) throw new InvalidDataException(reason);
    }
    private static Snapshot Threat(long seq)=>new(seq,1,new(1,1,0),Stage.Active,Stage.Unknown,
        [new(800,7,new(2,1,0),Attacker:true,Hostile:true,Melee:true)],new(),Combat:true,Hp:60);
    private static Answer Defense(long seq)=>new(seq,new(Op.Melee,"defend",Id:800),.2,
        Run:Session,PlayerBuild:FieldBuild.Here);
    private static TelemetryShutdown Final(RunShutdown run)=>new(Session,"anonymous",FieldBuild.Here.Module,
        FieldBuild.Here.Module,3,run.Record());

    private static void Overload()
    {
        using var writing=new ManualResetEventSlim();
        using var resume=new ManualResetEventSlim();
        var rows=new List<TelemetryEvent>();
        int producer=Environment.CurrentManagedThreadId,writer=0;
        var queue=new TelemetryQueue(item=>
        {
            writer=Environment.CurrentManagedThreadId;
            writing.Set();
            if(!resume.Wait(5000)) throw new TimeoutException("producer waited for disk");
            rows.Add(item);
        },3);
        var run=new RunShutdown(()=>1.1);
        int defenses=0,stops=0;
        var key=Guid.NewGuid().ToString("N");
        try
        {
            Check(queue.TryPost(new(TelemetryKind.Field,0)) && writing.Wait(2500),"writer did not start");
            for(int i=1;i<=303;i++)
                Check(queue.TryPost(new((TelemetryKind)(i%3),i))==(i<=3),"unexpected overflow policy");
            Check(queue.Stats is {Pending:4,Peak:3,Dropped:300,DroppedField:100,DroppedDecision:100,DroppedEffect:100},
                "backlog accounting");
            using(var lane=new ExecutionLane(key,Session))
            {
                var receipt=lane.Run(Threat(1),Threat(2),Defense(1),50,false,_=>{defenses++;return "melee";});
                Check(receipt.Issued && defenses==1 && run.BeginInput(OwnedInput.Attack),"defense stalled");
                run.Request("manual_ticket");
                lane.Cancel();
                Check(run.TryEnd("stopped",false),"missing stop");
                try {run.Release(OwnedInput.Attack,()=>{stops++;throw new ThreadInterruptedException();});}
                catch(ThreadInterruptedException) {}
                run.Release(OwnedInput.Attack,()=>stops++);
                var blocked=lane.Run(Threat(3),Threat(4),Defense(3),50,false,_=>{defenses++;return "melee";});
                Check(blocked.Effect=="stopped" && defenses==1 && stops==1 && !run.CanSend(),"post-stop output");
            }
            using var released=new ExecutionLane(key,"other");
            Check(!queue.Close(Final(run),new(TelemetryKind.Terminal,304,Current:true),true,20),
                "blocked disk reported a full drain");
            Check(!queue.TryPost(new(TelemetryKind.Field,305)) && rows.Count==0 &&
                queue.Stats is {TimedOut:true,Pending:5,ShutdownWritten:false},"missing or fictitious completion");
        }
        finally {resume.Set();}
        Check(queue.Wait(3000) && writer!=producer,"writer did not finish off producer");
        Check(rows.Count==6 && rows.Take(5).Select(row=>(int)row.Row).SequenceEqual([0,1,2,3,304]) &&
            rows[4].Kind==TelemetryKind.Terminal && rows[5].Kind==TelemetryKind.Shutdown,
            "out-of-order or lost terminal");
        var end=JsonSerializer.SerializeToElement(rows[5].Row);
        Check(end.GetProperty("shutdown").GetProperty("ReleaseError").GetString()==nameof(ThreadInterruptedException) &&
            end.GetProperty("shutdown").GetProperty("Source").GetString()=="manual_ticket" &&
            end.GetProperty("telemetry").GetProperty("Dropped").GetInt32()==300 &&
            end.GetProperty("lost_signals").GetInt32()==3,"cause, drops or release failure lost");
        Check(queue.Close() && queue.Stats is {Attempted:305,Written:5,Pending:0,Failed:0,ShutdownWritten:true,MarkerWritten:false}
            && rows.Count==6,"completion was not idempotent");
        Console.WriteLine("M02-06 stalled writer capacity=3 FIFO=0,1,2,3,304,shutdown defense=1 stop=1 postStop=0 "+
            JsonSerializer.Serialize(queue.Stats));
    }

    private static void Failures()
    {
        foreach(bool fatal in new[]{false,true})
        {
            var rows=new List<TelemetryKind>();
            var queue=new TelemetryQueue(item=>
            {
                if(fatal || item.Kind==TelemetryKind.Decision) throw new IOException("disk failure");
                rows.Add(item.Kind);
            },8);
            var run=new RunShutdown();
            run.TryEnd("disconnected",false);
            Check(queue.TryPost(new(TelemetryKind.Decision,1)) && queue.TryPost(new(TelemetryKind.Effect,2)),
                "fault escaped to producer");
            Check(queue.Close(Final(run),markEnded:true,timeoutMs:3000),"queue failed to finish");
            var s=queue.Stats;
            Check(s.Error==nameof(IOException) && s.Failed==(fatal?2:1) && s.Pending==0 && s.Written+s.Failed==2 &&
                s.ShutdownWritten==!fatal && !s.MarkerWritten,"fault hidden or incomplete trace marked ended");
            Check(fatal?rows.Count==0:rows.SequenceEqual([TelemetryKind.Effect,TelemetryKind.Shutdown]),
                "writer incorrectly abandoned later rows");
            Console.WriteLine($"M02-04 disk fatal={fatal} "+JsonSerializer.Serialize(s));
        }
    }

    private static void SignalOverflow()
    {
        var buffer=new SignalBuffer();
        for(int i=1;i<=67;i++) buffer.Add(new(i,0,"heal"));
        var kept=buffer.Take();
        Check(kept.Select(s=>s.Rank).SequenceEqual(Enumerable.Range(4,64)) && buffer.Lost==3 &&
            buffer.Take().Length==0 && buffer.Lost==3,"signal loss was not cumulative");
        var threat=Threat(1);
        var calm=threat with {Combat=false,Units=[]};
        Check(!TelemetryQueue.PublicationStop(5,threat) &&
            !TelemetryQueue.PublicationStop(5,threat with {Combat=false}) &&
            !TelemetryQueue.PublicationStop(4,calm) && TelemetryQueue.PublicationStop(4.01,calm),
            "publication failure interrupted defense or allowed a blind expedition");
        Console.WriteLine("M02-04 combat signals=67 retained=64 lost=3 next=0 cumulative=3");
    }

    private static void Percentiles(string mode,string kind,double[] us)
    {
        Array.Sort(us);
        double P(double p)=>us[(int)Math.Ceiling(us.Length*p)-1];
        Console.WriteLine(FormattableString.Invariant(
            $"M02-06 {mode} {kind} n={us.Length} us p50={P(.5):F2} p95={P(.95):F2} p99={P(.99):F2}"));
    }

    // Same effect, dispatch, decision and sampled frame for all three paths.
    // Synchronization to isolate load is outside the timed producer intervals.
    private static void Measure(string directory,string mode)
    {
        const int n=320,warmup=32;
        string trace=Path.Combine(directory,mode+"-field.jsonl"),decisions=Path.Combine(directory,mode+"-decision.jsonl");
        bool saturated=mode=="full";
        var files=new TelemetryFiles(trace,decisions);
        using var sync=mode=="sync"?new StreamWriter(decisions,true,new System.Text.UTF8Encoding(false)):null;
        using var ready=new ManualResetEventSlim();
        using var proceed=new ManualResetEventSlim(!saturated);
        var queue=sync!=null?null:new TelemetryQueue(item=>
        {
            if(saturated)
            {
                ready.Set();
                if(!proceed.Wait(10000)) throw new TimeoutException();
            }
            else files.Write(item);
        });
        void Emit(TelemetryEvent item)
        {
            if(queue!=null)
            {
                Check(queue.TryPost(item)!=saturated,"unexpected admission in "+mode);
                return;
            }
            if(item.Kind==TelemetryKind.Field) {files.Write(item);return;}
            // M01 wrote on the caller and flushed issued commands immediately.
            var value=item.Row is TelemetryDecision decision?decision.Describe():item.Row;
            sync!.WriteLine(JsonSerializer.Serialize(value));
            if(item.Kind==TelemetryKind.Decision) sync.Flush();
        }
        using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"),Session);
        var effect=new double[n];
        var defend=new double[n];
        var decision=new double[n];
        var field=new double[n];
        int sent=0;
        try
        {
            if(saturated)
            {
                Check(queue!.TryPost(new(TelemetryKind.Field,0)) && ready.Wait(3000),"full fixture failed");
                for(int i=0;i<128;i++) Check(queue.TryPost(new(TelemetryKind.Field,i)),"capacity < 128");
            }
            for(int i=-warmup;i<n;i++)
            {
                int slot=Math.Max(0,i);
                var s=Threat(2*(warmup+i)+1);
                var live=s with {Seq=s.Seq+1,Time=1.025};
                var reply=Defense(s.Seq);
                long observation=Stopwatch.GetTimestamp();
                Emit(new(TelemetryKind.Effect,new {schema_version=DecisionV2.Schema,source="bridge",run=Session,
                    seq=live.Seq,@event="effect",command_id=DecisionV2.Id(s.Seq-1),result="confirmed",evidence="halted"}));
                effect[slot]=Stopwatch.GetElapsedTime(observation).TotalMicroseconds;
                var receipt=lane.Run(s,live,reply,25,false,_=>
                {
                    defend[slot]=Stopwatch.GetElapsedTime(observation).TotalMicroseconds;
                    sent++;
                    return "melee";
                });
                Check(receipt.Issued,"defense rejected");
                long start=Stopwatch.GetTimestamp();
                Emit(new(TelemetryKind.Decision,new TelemetryDecision(s,receipt,Session,"anonymous",25,reply,FieldBuild.Here)));
                decision[slot]=Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                start=Stopwatch.GetTimestamp();
                Emit(new(TelemetryKind.Field,new {utc=DateTimeOffset.UtcNow,session=Session,frame=live,
                    answer=reply,effect=receipt.Effect,bridgeBuild=FieldBuild.Here},Current:i%8==0));
                field[slot]=Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                if(queue!=null && !saturated)
                    Check(SpinWait.SpinUntil(()=>queue.Stats.Pending==0,3000),"normal writer stalled");
            }
        }
        finally
        {
            proceed.Set();
            if(queue!=null) Check(queue.Close(timeoutMs:5000),"timed queue did not drain");
        }
        Check(sent==n+warmup && (queue==null || queue.Stats.Failed==0 &&
            queue.Stats.Dropped==(saturated?3*(n+warmup):0)),"invalid benchmark");
        Percentiles(mode,"effect",effect);
        Percentiles(mode,"defense-Melee",defend);
        Percentiles(mode,"decision",decision);
        Percentiles(mode,"field",field);
        Console.WriteLine($"M02-06 {mode} defenses={sent} warmup={warmup} "+JsonSerializer.Serialize(queue?.Stats));
    }

    private static void FileOutput(string directory)
    {
        string trace=Path.Combine(directory,"field.jsonl"),decisions=Path.Combine(directory,"decision.jsonl"),
            current=Path.Combine(directory,"current.json");
        var files=new TelemetryFiles(trace,decisions);
        var run=new RunShutdown();
        run.Request("manual_ticket");
        run.TryEnd("stopped",false);
        var queue=new TelemetryQueue(files.Write);
        Check(queue.TryPost(new(TelemetryKind.Field,new {seq=1},Current:true)) &&
            queue.TryPost(new(TelemetryKind.Decision,new {command_id="10000000000000001"})) &&
            queue.TryPost(new(TelemetryKind.Effect,new {seq=2})) &&
            queue.Close(Final(run),new(TelemetryKind.Terminal,new {seq=3},Current:true),true,3000),
            "complete session failed to drain");
        string[] rows=File.ReadAllLines(trace),effects=File.ReadAllLines(decisions);
        Check(rows.Length==2 && rows[0]=="{\"seq\":1}" && rows[1]=="{\"seq\":3}" &&
            File.ReadAllText(current)==rows[1] && effects.Length==3 &&
            effects[0]=="{\"command_id\":\"10000000000000001\"}" && effects[1]=="{\"seq\":2}" &&
            File.ReadAllText(trace+".ended")==Session && queue.Stats is {Written:4,ShutdownWritten:true,MarkerWritten:true},
            "wire order, precision, final frame or completion marker lost");
        using var end=JsonDocument.Parse(effects[2]);
        Check(end.RootElement.GetProperty("telemetry").GetProperty("Pending").GetInt32()==0 &&
            end.RootElement.GetProperty("event").GetString()=="shutdown","missing footer");
        var blocked=new TelemetryQueue(files.Write);
        using(var locked=File.Open(current,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            Check(blocked.TryPost(new(TelemetryKind.Field,new {seq=4},Current:true)) && blocked.Close(timeoutMs:3000)
                && blocked.Stats is {Failed:1,PublicationFailures:1} && blocked.BlockedSeconds>0,
                "locked reader was not reported");
        }
        Check(File.ReadAllLines(trace).Length==3 && File.ReadAllText(current)==rows[1],
            "retry replaced current or lost the appended frame");
        var next=new TelemetryFiles(trace,decisions);
        next.Write(new(TelemetryKind.Field,new {seq=5},Append:false,Current:true));
        var stale=new TelemetryQueue(files.Write);
        Check(stale.TryPost(new(TelemetryKind.Field,new {seq=4},Append:false,Current:true)) &&
            stale.Close(timeoutMs:3000) && stale.Stats.Failed==1 && File.ReadAllText(current)=="{\"seq\":5}",
            "late writer overwrote a later session");
        Console.WriteLine("M02-04 terminal published=1 shutdown=1 marker=1 lockedReader=1 staleOverwrite=0");
    }

    private static void UnknownDelivery()
    {
        const long seq=10000000000000001;
        var sent=Threat(seq);
        var player=new FieldBuild("test",Guid.NewGuid(),12);
        var answer=Defense(seq) with {PlayerBuild=player};
        var row=new TelemetryDecision(sent,new(seq,answer.Action,"adapter_exception",1.03,30),
            Session,"anonymous",30,answer,FieldBuild.Here);
        var json=JsonSerializer.SerializeToElement(row.Describe());
        Check(json.GetProperty("command_id").GetString()=="10000000000000001" &&
            json.GetProperty("snapshot_id").GetString()=="10000000000000001" &&
            json.GetProperty("player_mvid").GetGuid()==player.Module &&
            json.GetProperty("bridge_mvid").GetGuid()==FieldBuild.Here.Module &&
            json.GetProperty("result").GetString()=="unknown" &&
            json.GetProperty("sent").ValueKind==JsonValueKind.Null && json.GetProperty("accepted").ValueKind==JsonValueKind.Null,
            "fault before adapter reply became a known dispatch or lost its command");
        Console.WriteLine("M02-04 adapter exception sent=null accepted=null result=unknown string_id=exact distinct_mvid=2");
    }

    private static void DiskTests()
    {
        string root=Environment.GetEnvironmentVariable("BUDDYLAB_ROOT")??throw new InvalidOperationException("BUDDYLAB_ROOT");
        string scratch=Path.Combine(root,"builds","offline","queue-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            FileOutput(scratch);
            foreach(string mode in new[]{"sync","async","full"}) Measure(scratch,mode);
        }
        finally
        {
            foreach(string path in Directory.GetFiles(scratch)) File.Delete(path);
            Directory.Delete(scratch);
        }
    }

    public static void Run()
    {
        int tries=0;
        TelemetryFiles.ReplaceSnapshot(()=>{if(++tries<=2) throw new UnauthorizedAccessException();});
        Check(tries==3,"transient replacement lock not retried");
        tries=0;
        try {TelemetryFiles.ReplaceSnapshot(()=>{tries++;throw new UnauthorizedAccessException();});}
        catch(UnauthorizedAccessException) when(tries==4){tries=0;}
        Check(tries==0,"permanent publication failure hidden");
        UnknownDelivery();
        Overload();
        Failures();
        SignalOverflow();
        DiskTests();
    }
}
