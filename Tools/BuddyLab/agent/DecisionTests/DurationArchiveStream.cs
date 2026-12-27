using System.Text.Json;

internal static partial class DurationArchive
{
    // Only a bounded look-back for the planner's input. The answer in the
    // receipt row refers to an earlier Seq. Never substitute the dispatch frame.
    private sealed class Capture(string session,string owner,Dictionary<(Guid,Guid),string> builds,
        HashSet<(double,long,double,ulong)> lives)
    {
        internal const string Columns="Session,ActorGroup,Version,StartUtc,EndUtc,EndMarker,Streams,Frames,F31,"+
            "MissingSeq,LongGaps,RepeatedFrame,CastProposals,Unissued,Unmatched,Issued,FollowUp,InCombat,"+
            "Pair,NoSource,NoTarget,NotSolo,Openings,Labels,Censored,Deaths,EscapeIssued,ManualStop,WithAdds,"+
            "MissingClass,MissingForm,MissingGear,MissingVitals,MissingHealthPoints,MissingRanged,FullInput,"+
            "F31Streams,UnknownOwnerOpenings,OwnBodyAtLinkGap";
        internal readonly List<DurationRow> Rows=[];
        internal readonly HashSet<string> Identities=[];
        internal DateTimeOffset FirstUtc { get; private set; }
        private readonly Dictionary<long,string> pending=[];
        private readonly Queue<long> order=[];
        private readonly HashSet<ulong> locked=[];
        private readonly HashSet<string> versions=[];
        internal DateTimeOffset LastUtc { get; private set; }
        private readonly HashSet<string> fieldStreams=[];
        private string? firstStream;
        private int bodyAtLinkGap;
        private string? stream,mode,previousLine;
        private long previousSeq,missing;
        private double previousTime;
        private int frames,f31,gaps,copies,proposals,unissued,unmatched,issued,follow,forced,pairs,
            noSource,noTarget,notSolo;
        private Life? active;

        internal void Add(string line)
        {
            using var doc=JsonDocument.Parse(line);
            var item=doc.RootElement;
            var frame=item.GetProperty("frame");
            var utc=item.GetProperty("utc").GetDateTimeOffset().ToUniversalTime();
            string id=item.GetProperty("session").GetString()!;
            string lane=item.GetProperty("mode").GetString()!;
            var seq=frame.GetProperty("Seq").GetInt64();
            var time=frame.GetProperty("Time").GetDouble();
            if(previousLine==line) { copies++; return; }
            Check(!string.IsNullOrWhiteSpace(id) && seq>0 && time>=0 && double.IsFinite(time),
                session+" bad observation");
            if(frames++==0) { FirstUtc=utc; firstStream=id; }
            LastUtc=utc;
            Identities.Add(id);
            if(stream!=id || mode!=lane || seq<=previousSeq || time<previousTime)
            {
                Close(Manual(item)?"manual-stop":stream!=id?"session-change":mode!=lane?"mode-change":"clock-reset");
                pending.Clear(); order.Clear();
                if(stream!=id) locked.Clear();
            }
            else if(lane=="f31")
            {
                missing+=seq-previousSeq-1;
                if(time-previousTime>1)
                {
                    gaps++;
                    Close("time-gap");
                    pending.Clear(); order.Clear();
                }
            }
            previousSeq=seq; previousTime=time; stream=id; mode=lane; previousLine=line;
            if(lane!="f31") return;
            f31++;
            fieldStreams.Add(id);
            var answer=item.GetProperty("answer");
            string version=Version(item,answer);
            if(version!="unknown") versions.Add(version);
            if(active!=null)
            {
                var outcome=active.Step(frame,answer,item,version);
                if(outcome=="link-gap" && active.OwnBody(frame)) bodyAtLinkGap++;
                if(outcome!=null) Close(outcome);
            }
            if(locked.Count>0)
                foreach(var unit in frame.GetProperty("Units").EnumerateArray())
                    if(unit.GetProperty("Dead").GetBoolean()) locked.Remove(unit.GetProperty("Id").GetUInt64());
            if(answer.ValueKind==JsonValueKind.Object &&
                answer.GetProperty("Action").GetProperty("Op").ValueEquals("Cast"))
                Cast(item,line,version);
            if(order.Count>=64) pending.Remove(order.Dequeue());
            order.Enqueue(seq);
            pending.Add(seq,line);
        }

        private static bool Manual(JsonElement row)=>row.TryGetProperty("lastReason",out var reason) &&
            reason.GetString() is "stop requested" or "pause" or "manual_ticket";

        private string Version(JsonElement row,JsonElement answer)
        {
            if(answer.ValueKind!=JsonValueKind.Object || !answer.TryGetProperty("PlayerBuild",out var p) ||
                !row.TryGetProperty("bridgeBuild",out var b)) return "unknown";
            var pair=(b.GetProperty("Module").GetGuid(),p.GetProperty("Module").GetGuid());
            if(pair.Item1==Guid.Empty || pair.Item2==Guid.Empty) return "unknown";
            if(!builds.TryGetValue(pair,out string? version))
                builds.Add(pair,version=$"v{builds.Count+1:D3}");
            return version;
        }

        private static bool Fighting(Snapshot f)=>f.Combat || f.Dead || f.Hp<=0 ||
            f.Units.Any(a=>a.Attacker && !a.Dead);

        private void Cast(JsonElement item,string line,string version)
        {
            proposals++;
            if(!item.GetProperty("effect").ValueEquals("cast")) { unissued++; return; }
            var sent=FieldRow.Read(line);
            if(!FieldReplay.Linked(sent) || sent.Frame.Last is not
                {Issued:true,Command:{Op:Op.Cast,Id:>0}} shot) { unmatched++; return; }
            issued++;
            ulong id=shot.Command.Id;
            if(!locked.Add(id)) { follow++; return; }
            if(Fighting(sent.Frame)) { forced++; return; }
            if(shot.Command.Forecast?.Plan!=null) { pairs++; return; }
            if(!pending.TryGetValue(shot.Seq,out string? raw)) { noSource++; return; }
            var source=FieldRow.Read(raw);
            var start=source.Frame with {Last=null};
            var mob=start.Units.SingleOrDefault(a=>a.Id==id);
            var atIssue=sent.Frame.Units.SingleOrDefault(a=>a.Id==id);
            if(mob==null || atIssue==null || mob.Entry!=atIssue.Entry || mob.Dead || atIssue.Dead)
            { noTarget++; return; }
            if(Fighting(start) || start.Map!=sent.Frame.Map || start.LinkRecovering || sent.Frame.LinkRecovering ||
                !mob.Free || !atIssue.Free || start.Time>sent.Frame.Time)
            { notSolo++; return; }
            if(active!=null) Close("replacement");
            Check(lives.Add((start.Time,start.Seq,shot.At,id)),session+" duplicate life across captures");
            var input=Input(raw,source,start,mob);
            // The private crosswalk was measured on the first header only.
            // A restarted stream cannot inherit its actor from the file name.
            string actor=stream==firstStream?owner:"unknown";
            active=new Life(session,actor,version,start,input,sent.Frame,shot,$"{session}-e{Rows.Count+1:D4}");
        }

        private static DurationInput Input(string raw,FieldRow observed,Snapshot start,Actor mob)
        {
            using var doc=JsonDocument.Parse(raw);
            var frame=doc.RootElement.GetProperty("frame");
            var target=frame.GetProperty("Units").EnumerateArray().Single(a=>a.GetProperty("Id").GetUInt64()==mob.Id);
            string? role=start.Vitals?.Skills.Any(a=>a.Base==5176 && a.Rank>0)==true ? "druid-observed" : null;
            var x=DurationFeatures.Read(start,mob,role);
            List<string> missing=[..x.Missing];
            if(!observed.Battle) missing.Add("incomplete-frame");
            if(!target.TryGetProperty("Ranged",out _)) missing.Add("ranged");
            if(start.HealthPoints==null) missing.Add("health-points");
            if(start.Bag!=null)
            {
                var bag=frame.GetProperty("Bag");
                if(!bag.TryGetProperty("Weapon",out _)) { x=x with {Weapon=null}; missing.Add("weapon"); }
                if(!bag.TryGetProperty("Chest",out _)) { x=x with {Chest=null}; missing.Add("chest"); }
            }
            return x with {Missing=missing.ToArray()};
        }

        internal void Close(string reason)
        {
            if(active==null) return;
            Rows.Add(active.Finish(reason));
            active=null;
        }

        internal string Summary(bool ended)
        {
            Check(proposals==unissued+unmatched+issued &&
                issued==follow+forced+pairs+noSource+noTarget+notSolo+Rows.Count,session+" cast accounting");
            int Outcome(string end)=>Rows.Count(r=>r.Result.End==end);
            int Missing(string key)=>Rows.Count(r=>r.Input.Missing.Contains(key));
            return string.Join(',',session,owner,versions.Count switch {0=>"unknown",1=>versions.Single(),_=>"mixed"},
                FirstUtc.ToString("O"),LastUtc.ToString("O"),ended?1:0,Identities.Count,frames,f31,
                missing,gaps,copies,proposals,unissued,unmatched,issued,follow,forced,pairs,noSource,noTarget,
                notSolo,Rows.Count,Outcome("kill"),Rows.Count-Outcome("kill"),Outcome("death"),Outcome("escape"),
                Outcome("manual"),Rows.Count(r=>r.Result.Added>0),Missing("class"),Missing("form"),Missing("equipment"),
                Missing("vitals"),Missing("health-points"),Missing("ranged"),Rows.Count(r=>r.Input.Missing.Length==0),
                fieldStreams.Count,Rows.Count(r=>r.ActorGroup=="unknown"),bodyAtLinkGap);
        }
    }
}
