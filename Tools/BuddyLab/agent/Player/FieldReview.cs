using System.Security.Cryptography;
using System.Text.Json;

// Three traversals of the same short stretch in alternating directions
// constitute an oscillation. A single U-turn can be a legitimate detour.
internal sealed class FieldReview
{
    internal sealed record Signal(long Seq,double Time,int Quest,string Reason,
        double Elapsed,double Walked,double Net,int Passes);
    internal sealed record Report(string Sha256,long Bytes,long TailBytes,int Frames,
        int Samples,int Gaps,Signal? Baseline,Signal? Candidate,int Matched=0,int WithoutQuest=0,int Delayed=0,int Duplicates=0);
    private readonly record struct Mark(Point Pos,double At,double Distance,float X,float Y,string Key,float? Left,bool Search)
    {
        private bool Nearby(Mark next)=>next.Pos.Flat(Pos)<6 && Math.Abs(next.Pos.Z-Pos.Z)<2.5;
        public bool Opposite(Mark next)=>next.Distance-Distance>=25 && Nearby(next) && X*next.X+Y*next.Y<-.6;
        public bool SameDirection(Mark next)=>Nearby(next) && X*next.X+Y*next.Y>.7;
    }
    private readonly List<Mark> marks=[];
    private string? receiver;
    private long sequence,images;
    private double last,walked;
    private Point previous;

    // Only repeat visits count. A new target along an exhausted route is
    // still an opportunity, especially a visible creature or a resource.
    internal IEnumerable<string> RepeatedSearches(double since)
    {
        var seen=new HashSet<string>();
        string? lastKey=null;
        foreach(var m in marks)
        {
            if(m.At>=since && m.Search && m.Key!=lastKey && !seen.Add(m.Key)) yield return m.Key;
            lastKey=m.Key;
        }
    }

    internal void Clear()
    {
        receiver=null;
        sequence=images=0;
        walked=0;
        marks.Clear();
    }

    internal Signal? Observe(Snapshot s,Goal goal,float? remaining)
    {
        if(s.Dead || s.Blocked || s.Combat || s.Casting ||
            s.Ui.Pane!=Pane.None || s.Units.Any(u=>u.Attacker && !u.Dead) ||
            (goal.Job==Job.HandIn ? !s.CanTurnIn(goal.Quest) : s.Status(goal.Quest)!=Stage.Active) || s.Bag is {Eating:true} or {Drinking:true})
        {
            Clear();
            return null;
        }
        // A late image is not movement evidence. The next fresh sample must
        // still satisfy the time and position continuity checks below.
        if(!FieldSafety.Fresh(s.View)) return null;
        string? destination=goal.Job==Job.HandIn?goal.Key:null;
        if(receiver!=destination || s.Seq<=sequence || s.View!.Frames<images || s.Time<last || s.Time-last>.75 ||
            s.Pos.Distance(previous)>18) Clear();
        receiver=destination;
        if(sequence==0) previous=s.Pos;
        sequence=s.Seq;
        images=s.View!.Frames;
        last=s.Time;
        float d=previous.Flat(s.Pos);
        if(d<3) return null;
        walked+=d;
        var next=new Mark(s.Pos,s.Time,walked,(s.Pos.X-previous.X)/d,(s.Pos.Y-previous.Y)/d,goal.Key,remaining,goal.Job==Job.Search);
        previous=s.Pos;
        // A distant receiver can require several corridors. Keep evidence
        // across replans for that receiver only, never across a task change.
        double horizon=receiver!=null?120:40;
        marks.RemoveAll(m=>s.Time-m.At>horizon);
        if(marks.Count>=(receiver!=null?320:160)) marks.RemoveAt(0);
        marks.Add(next);
        for(int i=marks.Count-2;i>0;i--)
        {
            var back=marks[i];
            // A closed circuit comes back in the same direction. Demand a
            // repeated stretch, not just crossing near one point on a bend.
            double lap=walked-back.Distance,seconds=s.Time-back.At;
            if((receiver!=null || next.Search && back.Search) && lap>=64 && seconds>=10 && back.SameDirection(next) &&
                !(back.Key==next.Key && back.Left-next.Left>lap*.5) && RepeatedStretch(i))
                return new(s.Seq,s.Time,goal.Quest,
                    $"повторный круг без прогресса · {seconds:F1} с, пройдено {lap:F0}",
                    seconds,lap,back.Pos.Distance(s.Pos),2);
            if(!back.Opposite(next)) continue;
            for(int j=i-1;j>=0;j--)
            {
                var start=marks[j];
                double duration=s.Time-start.At,span=walked-start.Distance;
                if(!start.Opposite(back) || duration<10 || span<64 || start.Pos.Distance(s.Pos)>7) continue;
                // On a switchback the route may overlap in XY. A proven
                // reduction along the same corridor takes priority.
                if(start.Key==next.Key && start.Left-next.Left>span*.5) continue;
                return new(s.Seq,s.Time,goal.Quest,
                    $"повторный проход без прогресса · 3 пересечения за {duration:F1} с, пройдено {span:F0}",
                    duration,span,start.Pos.Distance(s.Pos),3);
            }
        }
        return null;
    }

    private bool RepeatedStretch(int earlier)
    {
        for(int i=earlier-1,j=marks.Count-2;i>=0 && j>earlier;i--,j--)
        {
            if(!marks[i].SameDirection(marks[j])) return false;
            if(marks[earlier].Distance-marks[i].Distance>=15 && walked-marks[j].Distance>=15) return true;
        }
        return false;
    }

    private sealed record Entry(string session,string mode,Snapshot frame,Answer? answer,string? effect,FieldBuild? bridgeBuild=null);
    private sealed class Pair
    {
        private Entry? previous;
        private readonly Dictionary<long,Snapshot> inputs=[];
        private readonly Queue<long> order=[];
        private Guid? bridge,player;
        private FieldProgress before=new(){RequireObjective=true,ComparePasses=false};
        private FieldProgress after=new(){RequireObjective=true};
        internal Signal? Baseline,Candidate;
        internal int Frames,Samples,Gaps,Matched,WithoutQuest,Delayed,Duplicates;

        internal void Add(ReadOnlySpan<byte> line)
        {
            if(Frames==0 && line.StartsWith("\uFEFF"u8)) line=line[3..];
            var row=JsonSerializer.Deserialize<Entry>(line)??throw new InvalidDataException("Missing field row");
            if(row.frame==null || string.IsNullOrEmpty(row.session)) throw new InvalidDataException("Invalid field frame");
            Frames++;
            var prev=previous;
            previous=row;
            var b=row.bridgeBuild?.Module;
            var p=row.answer?.PlayerBuild?.Module;
            bool changed=prev==null || prev.session!=row.session || prev.mode!=row.mode ||
                row.frame.Seq<=prev.frame.Seq || row.frame.Time<prev.frame.Time ||
                b!=null && bridge!=null && b!=bridge || p!=null && player!=null && p!=player;
            if(changed)
            {
                before=new(){RequireObjective=true,ComparePasses=false};
                after=new(){RequireObjective=true};
                inputs.Clear();
                order.Clear();
                bridge=player=null;
            }
            bridge=b??bridge;
            player=p??player;
            order.Enqueue(row.frame.Seq);
            inputs.Add(row.frame.Seq,row.frame);
            if(order.Count>256) inputs.Remove(order.Dequeue());
            if(row.answer is not {} reply) return;
            if(!CommandMatch.Matches(row.session,row.frame,reply,row.effect)) {Gaps++;return;}
            if(!inputs.Remove(reply.Seq,out var input))
            {
                if(order.Contains(reply.Seq)) Duplicates++; else Gaps++;
                return;
            }
            Matched++;
            if(reply.Action.Quest==0) WithoutQuest++;
            if(reply.Seq!=prev?.frame.Seq) Delayed++;
            if(row.mode!="f31" || !FieldSafety.Fresh(reply.View)) return;
            if(reply.Action is not {Op:Op.Walk,Quest:>0,Point:{ } step} walk ||
                reply.Agenda?.Quest!=walk.Quest || input.Status(walk.Quest)!=Stage.Active && !input.CanTurnIn(walk.Quest)) return;
            if(row.effect!=null && !new Receipt(reply.Seq,walk,row.effect,row.frame.Time).Issued) return;
            var s=input with {View=reply.View};
            var job=s.CanTurnIn(walk.Quest)?Job.HandIn:walk.Id==0?Job.Search:
                s.Resources?.Any(r=>r.Id==walk.Id)==true?Job.Gather:Job.Hunt;
            var goal=new Goal(job,walk.Quest,step,walk.Id,job+"/"+walk.Quest+"/"+walk.Id,3);
            Samples++;
            before.Primary=after.Primary=walk.Quest;
            // Old logs have the stride endpoint but no remaining path length.
            Baseline??=before.Measure(s,goal,null,0);
            Candidate??=after.Measure(s,goal,null,0);
        }
    }

    // Bound the read to the file length at open. An unfinished final line
    // may be a partially written multibyte character, so split before UTF-8.
    internal static Report Replay(string file)
    {
        using var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        long length=source.Length,complete=0;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var pair=new Pair();
        foreach(var bytes in Committed(source,length))
        {
            complete+=bytes.Length;
            hash.AppendData(bytes.Span);
            pair.Add(bytes.Span);
        }
        return new(Convert.ToHexString(hash.GetHashAndReset()),complete,length-complete,
            pair.Frames,pair.Samples,pair.Gaps,pair.Baseline,pair.Candidate,pair.Matched,pair.WithoutQuest,pair.Delayed,pair.Duplicates);
    }

    internal static IEnumerable<string> Lines(string file)
    {
        using var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        foreach(var bytes in Committed(source,source.Length))
            yield return System.Text.Encoding.UTF8.GetString(bytes.Span).TrimStart('\uFEFF').TrimEnd('\r','\n');
    }

    // The buffer is valid until the enumerator advances.
    private static IEnumerable<ReadOnlyMemory<byte>> Committed(Stream source,long remaining)
    {
        using var line=new MemoryStream();
        byte[] buffer=new byte[65536];
        while(remaining>0)
        {
            int n=source.Read(buffer,0,(int)Math.Min(remaining,buffer.Length));
            if(n==0) throw new EndOfStreamException("Field log truncated during replay");
            remaining-=n;
            int start=0;
            while(start<n)
            {
                int end=Array.IndexOf(buffer,(byte)10,start,n-start);
                line.Write(buffer,start,(end<0?n:end+1)-start);
                if(line.Length>1024*1024) throw new InvalidDataException("Oversized field row");
                if(end<0) break;
                yield return line.GetBuffer().AsMemory(0,(int)line.Length);
                line.SetLength(0);
                start=end+1;
            }
        }
    }
}
