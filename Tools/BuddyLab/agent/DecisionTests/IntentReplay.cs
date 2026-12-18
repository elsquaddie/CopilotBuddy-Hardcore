using System.Text.Json;

// Offline only. Orders issued by the old adapter and decisions on equal-cost
// offers are independent traces. Neither is evidence of a successful command.
internal static class IntentReplay
{
    public static void Run(string[] paths)
    {
        if(paths.Length==0) throw new ArgumentException("Expected field archives");
        var observed=new Episodes();
        var replay=new Episodes();
        int frames=0,withJournalWork=0,cacheFrames=0,attackedFrames=0,tiedFrames=0;
        for(int file=0;file<paths.Length;file++)
        {
            var session=new IntentSession();
            int line=0;
            observed.Reset();
            replay.Reset();
            foreach(string row in File.ReadLines(paths[file]))
            {
                line++;
                using var doc=JsonDocument.Parse(row);
                var s=doc.RootElement.GetProperty("frame").Deserialize<Snapshot>()
                    ?? throw new InvalidDataException($"Missing snapshot in input {file+1}, row {line}");
                frames++;
                if(s.Resources?.Any(r=>r.Cache)==true) cacheFrames++;
                if(s.Units.Any(u=>u.Attacker && !u.Dead)) attackedFrames++;
                if(s.Journal!=null && s.Work!=null) withJournalWork++;

                var offers=Offers(s);
                if(offers.Length>1) tiedFrames++;
                if(line%2==0) Array.Reverse(offers);
                var result=session.Decide(s,s.Time,offers);
                var step=result.Choice.Kind==IntentKind.Quest && result.Step?.Quest==result.Quest
                    ? result.Step : null;
                replay.Observe(s,file+1,line,result.Choice.Kind,step);
                var kind=Recorded(doc.RootElement,s,out var actual);
                observed.Observe(s,file+1,line,kind,actual);
            }
        }
        observed.Reset();
        replay.Reset();
        Console.WriteLine(JsonSerializer.Serialize(new {
            files=paths.Length,frames,withJournalWork,cacheFrames,attackedFrames,tiedFrames,
            recordedReceipts=observed.Summary(),equalCostDecisions=replay.Summary()
        }));
    }

    private static QuestOffer[] Offers(Snapshot s)=>(s.Journal??[])
        .Where(j=>j.Phase==Stage.Ready || j.Phase==Stage.Active &&
            s.Work?.Any(p=>p.Quest==j.Id && p.Current<p.Need)==true)
        .Where(j=>IntentJournal.Read(s,j.Id)!=null)
        .Select(j=>new QuestOffer(j.Id,s.Map,1)).ToArray();

    private static IntentKind Recorded(JsonElement row,Snapshot s,out QuestStep? step)
    {
        step=null;
        // The previous receipt may persist across multiple frames.
        if(s.Last is not {Issued:true} receipt || receipt.Seq>=s.Seq || receipt.At<s.Time ||
           !row.TryGetProperty("answer",out var answer) || answer.ValueKind!=JsonValueKind.Object ||
           !answer.TryGetProperty("Seq",out var seq) || seq.GetInt64()!=receipt.Seq ||
           !row.TryGetProperty("effect",out var effect) || effect.GetString()!=receipt.Effect ||
           !answer.TryGetProperty("Action",out var action) || action.Deserialize<ActionPlan>()!=receipt.Command)
            return IntentKind.Wait;
        var a=receipt.Command;
        if(a.Op==Op.Heal && receipt.Effect=="heal") return IntentKind.Recover;
        bool body=s.Units.Any(u=>u.Id==a.Id && u.Dead && u.OwnLoot);
        if(body && a.Op is Op.Interact or Op.TakeLoot) return IntentKind.Loot;
        // A walk targeting a corpse can carry the quest number too.
        if(body || s.Combat || a.Quest<=0 || a.Op is not (Op.Walk or Op.Cast or Op.Gather))
            return IntentKind.Wait;
        if(s.Work?.Count(p=>p.Quest==a.Quest && p.Current<p.Need)==1 &&
            IntentJournal.Read(s,a.Quest) is {Phase:Stage.Active} unique) step=unique;
        return IntentKind.Quest;
    }

    private sealed class Episodes
    {
        private QuestStep? anchor;
        private int map,start,attack,recover,loot;
        private int interruptions,sameStep,otherStep,ordered,progress;
        private object? example,firstUnresolved;
        private int source;

        public object Summary()=>new {
            interruptions,sameStep,otherStep,unresolved=interruptions-sameStep-otherStep,
            recoveryThenLootThenSameStep=ordered,withCounterIncrease=progress,example,firstUnresolved
        };

        public void Reset(string reason="end_of_input")
        {
            if(attack!=0) firstUnresolved??=new {input=source,start,attack,reason};
            anchor=null;
            attack=recover=loot=0;
        }

        public void Observe(Snapshot s,int input,int row,IntentKind kind,QuestStep? step)
        {
            if(s.Dead || s.Hp<=0 || kind==IntentKind.Stop) { Reset("stop_or_death"); return; }
            if(anchor!=null && (map!=s.Map || !Matches(IntentJournal.Read(s,anchor.Quest,anchor.Key))))
                Reset(map!=s.Map?"map_changed":"step_no_longer_verified");
            bool attacked=s.Units.Any(u=>u.Attacker && !u.Dead);
            if(anchor!=null && attack==0 && attacked)
            {
                attack=row;
                interruptions++;
            }
            if(attack!=0 && kind==IntentKind.Recover && recover==0) recover=row;
            if(recover!=0 && row>recover && kind==IntentKind.Loot && loot==0) loot=row;
            if(kind!=IntentKind.Quest || attacked || s.Combat) return;
            if(attack!=0 && step!=null)
            {
                Finish(input,row,step);
                attack=0;
            }
            Reset("ambiguous_action");
            source=input;
            anchor=step;
            map=s.Map;
            start=row;
        }

        private bool Matches(QuestStep? step)=>anchor!=null && step!=null &&
            step.Quest==anchor.Quest && step.Key==anchor.Key && step.Need==anchor.Need &&
            step.Phase==anchor.Phase && step.Current>=anchor.Current;

        private void Finish(int input,int row,QuestStep step)
        {
            if(!Matches(step)) { otherStep++; return; }
            sameStep++;
            if(loot==0) return;
            ordered++;
            bool increased=step.Current>anchor!.Current;
            if(increased) progress++;
            if(example==null || increased && progress==1)
                example=new {input,start,attack,recover,loot,resume=row,counterIncreased=increased};
        }
    }
}
