using System.Text.Json;

// Snapshot data is scoped to one owner, not a command or a grant to resume Auto.
// Deadlines are relative so a different local clock cannot prolong a pause.
internal sealed partial class IntentSession
{
    private sealed record Pause(IntentKind Kind,ulong Target,double Seconds);
    private sealed record State(int Version,string Owner,int Map,QuestStep? Step,IntentKind Kind,
        string Reason,string Success,double Remaining,double? Missing,double? Absent,Pause[] Pauses);

    public byte[] Save(string owner,double now)
    {
        if(string.IsNullOrWhiteSpace(owner) || !double.IsFinite(now) || now<lastTime || Current==null)
            throw new InvalidOperationException("Expected a current local intent");
        var pauses=avoided.Where(p=>p.Value>now).Select(p=>new Pause(p.Key.Kind,p.Key.Target,p.Value-now)).ToArray();
        return JsonSerializer.SerializeToUtf8Bytes(new State(1,owner,map,step,Current.Choice.Kind,
            Current.Reason,Current.Success,Math.Max(0,Current.ReviewAt-now),now-missingSince,now-absentSince,pauses));
    }

    private static bool ValidStep(QuestStep step)
    {
        if(step.Quest<=0 || step.Current<0 || step.Current>=step.Need || string.IsNullOrEmpty(step.Key)) return false;
        if(step.Key=="turn-in") return step.Phase is Stage.Active or Stage.Ready && step.Need==1;
        return step.Phase==Stage.Active && step.Key.Split(':') is ["item" or "kill",var code] &&
            int.TryParse(code,out int id) && id>0;
    }

    public static IntentSession Restore(byte[] data,string owner,double now)
    {
        if(string.IsNullOrWhiteSpace(owner) || !double.IsFinite(now) || now<0 || data.Length>65536)
            throw new InvalidDataException("Invalid intent scope");
        State state;
        try {state=JsonSerializer.Deserialize<State>(data)??throw new InvalidDataException("Missing intent");}
        catch(JsonException e) {throw new InvalidDataException("Malformed intent",e);}
        if(state.Version!=1 || state.Owner!=owner || !Enum.IsDefined(state.Kind) ||
           string.IsNullOrEmpty(state.Reason) || state.Pauses==null || state.Remaining is <0 or >Recheck ||
           state.Missing<0 || state.Absent<0 || state.Kind==IntentKind.Quest && state.Step==null ||
           state.Step is { } step && !ValidStep(step))
            throw new InvalidDataException("Untrusted intent");
        var current=new IntentDecision(state.Step?.Quest??0,state.Step,new(state.Kind),state.Reason,now+state.Remaining);
        if(state.Success!=current.Success) throw new InvalidDataException("Changed success condition");
        var resumed=new IntentSession {map=state.Map,step=state.Step,restored=true,Current=current,
            missingSince=now-state.Missing,absentSince=now-state.Absent,lastTime=now};
        foreach(var p in state.Pauses)
        {
            if(p==null || p.Kind is not (IntentKind.Cache or IntentKind.Loot) || p.Target==0 ||
               p.Seconds is <=0 or >30 || !resumed.avoided.TryAdd(new(p.Kind,p.Target),now+p.Seconds))
                throw new InvalidDataException("Invalid interruption cooldown");
        }
        return resumed;
    }
}
