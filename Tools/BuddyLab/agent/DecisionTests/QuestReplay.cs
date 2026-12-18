using System.Text.Json;

// The bridge records the live snapshot at dispatch. The camera, however, saw
// the earlier snapshot named by answer.Seq. Never pair a pin with a later pose.
internal static class QuestReplay
{
    public static void Run(string[] paths)
    {
        if(paths.Length==0) throw new ArgumentException("Expected field archives");
        var report=new Report(QuestEligibility.Load());
        for(int i=0;i<paths.Length;i++)
        {
            var run=new Session(report,i+1);
            int row=0;
            foreach(string line in File.ReadLines(paths[i]))
            {
                row++;
                using var doc=JsonDocument.Parse(line);
                var root=doc.RootElement;
                var frame=root.GetProperty("frame");
                var s=frame.Deserialize<Snapshot>()
                    ?? throw new InvalidDataException($"Missing snapshot in input {i+1}, row {row}");
                run.Observe(row,s,root.GetProperty("answer").Deserialize<Answer>(),
                    root.GetProperty("effect").GetString(),frame.TryGetProperty("Last",out _));
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(report.Summary(paths.Length)));
    }

    private sealed record Visit(int Row,double Time,Source Source,bool Receipt,bool NearPin);
    private sealed record Attempt(int Row,double Time,int Quest,bool Claim,bool Receipt,Visit? Visit);

    private sealed class Report(QuestEligibility rules)
    {
        public int frames,history,npcs,objects,radar,views,pins,unalignedPins,projected,nearSource;
        public int providers,unmatched,legacy,accepts,claims,accepted,rewarded,dialogGaps;
        public int npcChains,objectChains,legacyChains,pinChains,catalogChains;
        public int levels,levelsWithHistory,afterLevel,afterReward,offersAfterReward;
        public int offers,eligible,notEvaluated,acceptedEligible,acceptedRejected;
        private readonly Dictionary<string,int> rejected=[];
        private object? npcExample,objectExample;

        public object Summary(int files)=>new {
            files,frames,
            coverage=new {history,npcs,objects,radar,views,pins,unalignedPins},
            recorded=new {providers,unmatched,legacy,accepts,claims,dialogGaps,accepted,rewarded,
                unconfirmedAccepts=accepts-accepted,unconfirmedClaims=claims-rewarded,
                npcChains,objectChains,legacyChains,levels,levelsWithHistory,
                providerWithin30s=new {afterLevel,afterReward},offersAfterReward,
                npcExample,objectExample},
            calculated=new {projected,nearSource,pinChains,catalogChains,offers,eligible,
                notEvaluated,rejected,acceptedEligible,acceptedRejected}
        };

        public void Offer(Snapshot s,int quest)
        {
            offers++;
            if(s.Journal==null || s.Completed==null) { notEvaluated++; return; }
            if(rules.Reject(s,quest) is not { } reason) { eligible++; return; }
            rejected[reason]=rejected.GetValueOrDefault(reason)+1;
        }

        public void Confirm(int input,int row,Snapshot s,Attempt action)
        {
            if(action.Claim) rewarded++;
            else accepted++;
            if(action.Visit is not { } v) return;
            bool receipts=v.Receipt && action.Receipt;
            if(!receipts) legacyChains++;
            var example=new {input,provider=v.Row,operation=action.Claim?"claim":"accept",
                dialog=action.Row,confirmed=row,receipts};
            if(v.Source.Object) { objectChains++; objectExample??=example; }
            else { npcChains++; npcExample??=example; }
            if(v.NearPin) pinChains++;
            if(QuestCatalog.Known(s.Map).Any(c=>c.Quest==action.Quest &&
                (action.Claim?c.End:c.Start)?.Matches(v.Source)==true)) catalogChains++;
        }

        public void AcceptedOffer(Snapshot s,int quest)
        {
            if(rules.Reject(s,quest)==null) acceptedEligible++;
            else acceptedRejected++;
        }
    }

    private sealed class Session(Report report,int input)
    {
        private Snapshot? previous;
        private Visit? visit;
        private readonly Dictionary<int,Attempt> pending=[];
        private HashSet<int> visible=[];
        private double? levelAt,rewardAt,followUpAt;

        public void Observe(int row,Snapshot s,Answer? answer,string? effect,bool hasLast)
        {
            if(previous is { } old && (old.Map!=s.Map || old.Seq>=s.Seq || old.Time>=s.Time) || s.Dead)
            {
                pending.Clear();
                visit=null;
                previous=null;
                visible.Clear();
                levelAt=rewardAt=followUpAt=null;
            }
            Count(s);
            var marks=Locate(answer);
            previous=s;
            if(visit is { } v && (s.Time-v.Time>12 ||
                s.Sources?.Any(p=>p.Id==v.Source.Id && p.Reach)!=true)) visit=null;
            Confirm(row,s);
            ObserveOffers(s);
            if(effect=="close") visit=null;
            if(effect is not ("provider" or "accept" or "claim")) return;
            if(answer==null || answer.Seq>=s.Seq ||
                hasLast && (s.Last is not {Issued:true} r || r.Seq!=answer.Seq ||
                    r.At<s.Time || r.Effect!=effect || r.Command!=answer.Action))
            {
                report.unmatched++;
                return;
            }
            // Older recordings lack Last. Keep the row's effect and later
            // journal transition as evidence, without inventing a receipt.
            if(!hasLast) report.legacy++;
            var a=answer.Action;
            if(effect=="provider" && a.Op==Op.Interact)
                Provider(row,s,a.Id,hasLast,marks);
            else if(effect=="accept" && a.Op==Op.Accept || effect=="claim" && a.Op==Op.Claim)
                Dialog(row,s,a,hasLast);
            else report.unmatched++;
        }

        private void Count(Snapshot s)
        {
            report.frames++;
            bool history=s.Journal!=null && s.Completed!=null;
            if(history) report.history++;
            if(s.Sources?.Any(p=>!p.Object)==true) report.npcs++;
            if(s.Sources?.Any(p=>p.Object)==true) report.objects++;
            if(s.Radar!=null) report.radar++;
            if(previous==null || s.Level<=previous.Level) return;
            report.levels++;
            if(history) report.levelsWithHistory++;
            levelAt=s.Time;
        }

        private HashSet<ulong>? Locate(Answer? answer)
        {
            if(answer?.View is not { } view) return null;
            report.views++;
            if(view.Pins is not {Length:>0}) return null;
            report.pins++;
            if(previous==null || previous.Seq!=answer.Seq) { report.unalignedPins++; return null; }
            var pins=MinimapReader.Locations(previous with {View=view});
            if(pins.Length==0) return null;
            report.projected++;
            var nearby=(previous.Sources??[]).Where(p=>pins.Any(m=>m.Flat(p.Pos)<13))
                .Select(p=>p.Id).ToHashSet();
            if(nearby.Count>0) report.nearSource++;
            return nearby;
        }

        private void Provider(int row,Snapshot s,ulong id,bool receipt,HashSet<ulong>? marks)
        {
            visit=null;
            if(id==0 || s.Sources?.FirstOrDefault(p=>p.Id==id && p.Reach) is not { } source)
            {
                report.unmatched++;
                return;
            }
            report.providers++;
            visit=new(row,s.Time,source,receipt,marks?.Contains(id)==true);
            visible.Clear();
            if(s.Time-levelAt<=30) report.afterLevel++;
            if(s.Time-rewardAt<=30) report.afterReward++;
            levelAt=rewardAt=null;
        }

        private void ObserveOffers(Snapshot s)
        {
            var ids=s.Ui.Pane switch {
                Pane.Gossip=>s.Ui.Offers??[],
                Pane.Offer=>new[]{s.Ui.Quest},
                _=>Array.Empty<int>()
            };
            if(ids.Length==0) { visible.Clear(); return; }
            var current=ids.Where(q=>q>0).ToHashSet();
            foreach(int id in current.Except(visible)) report.Offer(s,id);
            visible=current;
            if(current.Count==0 || !(s.Time-followUpAt<=30)) return;
            report.offersAfterReward++;
            followUpAt=null;
        }

        private void Dialog(int row,Snapshot s,ActionPlan a,bool receipt)
        {
            bool claim=a.Op==Op.Claim;
            if(claim) report.claims++;
            else report.accepts++;
            int q=a.Quest;
            if(q<=0 || s.Ui.Quest!=q || s.Ui.Pane!=(claim?Pane.Reward:Pane.Offer) ||
                s.Journal==null || s.Completed==null || s.Completed.Contains(q) ||
                (claim ? !s.Journal.Any(j=>j.Id==q && j.Phase is Stage.Active or Stage.Ready)
                       : s.Journal.Any(j=>j.Id==q)))
            {
                report.dialogGaps++;
                return;
            }
            if(!claim) report.AcceptedOffer(s,q);
            pending[q]=new(row,s.Time,q,claim,receipt,visit);
        }

        private void Confirm(int row,Snapshot s)
        {
            if(pending.Count==0 || s.Journal==null || s.Completed==null) return;
            foreach(var (q,a) in pending.ToArray())
            {
                if(s.Time-a.Time>12) { pending.Remove(q); continue; }
                bool done=s.Completed.Contains(q);
                var entry=s.Journal.FirstOrDefault(j=>j.Id==q);
                if(a.Claim ? !done || entry!=null : done || entry?.Phase is not (Stage.Active or Stage.Ready))
                    continue;
                pending.Remove(q);
                report.Confirm(input,row,s,a);
                if(a.Claim) rewardAt=followUpAt=s.Time;
            }
        }
    }
}
