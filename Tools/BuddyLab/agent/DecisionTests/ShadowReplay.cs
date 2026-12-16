using System.Text.Json;

// A later row may confirm an observation, but never supplies features to a past prediction.
internal sealed class ShadowReplay
{
    internal sealed record Sample(long Seq,int Hp,int Mana,string Image,ShadowAdvice Advice,int Observed,
        string Comparison)
    {
        public string Outcome {get;set;}="incomplete";
        public int Floor {get;set;}=Hp;
    }

    private sealed record Open(Sample Event,ulong Target,double Until);
    private readonly List<Open> pending=[];
    internal List<Sample> Dispatches {get;}=[];
    internal List<Sample> Events {get;}=[];
    private readonly Dictionary<string,int> images=[],advice=[];
    private CombatExperience memory=CombatExperience.Empty();
    private FieldRow? last;
    private ShadowAdvice? before;
    private int frames,gaps,starts,matched,learned;
    private readonly List<object> changes=[];
    private (string Kind,int Spell,string Reason)? prior;

    internal static bool Link(FieldRow a,FieldRow b)=>a.Session==b.Session && a.Mode==b.Mode &&
        a.Frame.Map==b.Frame.Map && a.Frame.Zone==b.Frame.Zone &&
        b.Frame.Seq==a.Frame.Seq+1 && b.Frame.Time-a.Frame.Time is >0 and <=.25;

    // View belongs to the answer's source. Its age at inspection is bounded by
    // camera age at sampling + elapsed time from request to the age check.
    internal static string Image(FieldRow a,FieldRow b)
    {
        if(b.Reply?.View is not { } v) return "absent";
        if(!Link(a,b) || b.Reply.Seq!=a.Frame.Seq) return "unlinked";
        if(b.Age is not { } age || !double.IsFinite(age) || age+.001<(b.Frame.Time-a.Frame.Time)*1000 ||
           v.Frames<1 || !double.IsFinite(v.AgeMs) || v.AgeMs<0) return "clock";
        return age+v.AgeMs>250?"stale":"fresh";
    }

    private static void Count(Dictionary<string,int> counts,string key)=>counts[key]=counts.GetValueOrDefault(key)+1;

    private void Advance(Snapshot s)
    {
        for(int i=pending.Count-1;i>=0;i--)
        {
            var p=pending[i];
            var e=p.Event;
            if(s.Time>p.Until) e.Outcome="window";
            else
            {
                e.Floor=Math.Min(e.Floor,s.Hp);
                if(s.Dead || s.Hp==0) e.Outcome="dead";
                else if(s.Units.Any(u=>u.Id==p.Target && u.Dead && u.OwnLoot)) e.Outcome="loot";
                else if(s.Target!=p.Target) e.Outcome="target";
                else continue;
            }
            pending.RemoveAt(i);
        }
    }

    // The historical executor's dispatch is different from a visible spell onset.
    // Require the same checked inputs and never label a receipt as a successful spell.
    private void Dispatch(FieldRow a,FieldRow b,string image)
    {
        if(before is not { } guess || guess.Kind=="skip" || !a.Battle || !b.Battle ||
            !FieldReplay.Linked(b) || b.Frame.Last is not {Issued:true} receipt ||
            FieldReplay.Gate(a,b,0)!="ready") return;
        var command=receipt.Command;
        if(command.Op is not (Op.Cast or Op.Stomp or Op.Heal) || command.Spell<=0 ||
            command.Op==Op.Cast && (a.Frame.Target==0 || command.Id!=a.Frame.Target ||
                command.Id!=b.Frame.Target)) return;
        var s=a.Frame;
        var sample=new Sample(s.Seq,s.Hp,s.Mana,image,guess,command.Spell,
            guess.Spell==command.Spell?"same":"different");
        Dispatches.Add(sample);
        if(s.Target>0) pending.Add(new(sample,s.Target,receipt.At+8));
    }

    private void Compare(FieldRow a,FieldRow b,string image)
    {
        var s=a.Frame;
        var next=b.Frame;
        if(!a.Battle || !b.Battle || s.Casting || s.Vitals?.CastingId!=0 ||
            next.Vitals is not {CastingId:>0} v || !next.Casting) return;
        starts++;
        if(s.Target==0 || next.Target!=s.Target || !s.Units.Any(u=>u.Id==s.Target && !u.Dead) ||
            !s.Vitals.Skills.Any(k=>k.Rank==v.CastingId) || before is not { } guess) return;
        string result=guess.Kind=="skip"?"unknown":guess.Spell==v.CastingId?"same":"different";
        if(result!="unknown") matched++;
        var sample=new Sample(s.Seq,s.Hp,s.Mana,image,guess,v.CastingId,result);
        Events.Add(sample);
        pending.Add(new(sample,s.Target,next.Time+8));
    }

    internal void Add(FieldRow row)
    {
        frames++;
        var s=row.Frame with {Last=null,View=null};
        if(last is { } a)
        {
            string image=Image(a,row);
            Count(images,image);
            if(!Link(a,row))
            {
                foreach(var item in pending) item.Event.Outcome="gap";
                pending.Clear();
                memory=CombatExperience.Empty();
                prior=null;
                gaps++;
            }
            else
            {
                Compare(a,row,image);
                Advance(s);
                Dispatch(a,row,image);
            }
        }
        before=row.Battle?ShadowAdvice.Evaluate(s,memory):new("skip",0,"incomplete");
        Count(advice,before.Reason);
        var key=(before.Kind,before.Spell,before.Reason);
        if(prior!=key && before.Kind!="skip")
            changes.Add(new {s.Seq,s.Hp,s.Mana,advice=before});
        prior=key;
        if(!row.Battle) memory=CombatExperience.Empty();
        else if(memory.Observe(s)!=null) learned++;
        last=row;
    }

    internal object Summary()=>new {frames,gaps,images,advice,learned,changes,starts,matched,events=Events,dispatches=Dispatches};

    internal static void Run(string[] paths)
    {
        var result=new List<object>();
        FieldReplay.Archives(paths,()=>
        {
            var replay=new ShadowReplay();
            return (replay.Add,hash=>result.Add(new {hash,source="field",report=replay.Summary()}));
        });
        Console.WriteLine(JsonSerializer.Serialize(result));
    }
}
