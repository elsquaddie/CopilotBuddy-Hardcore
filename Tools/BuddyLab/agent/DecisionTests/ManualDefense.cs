internal static partial class ManualSession
{
    // Serials are local to one visit. Never persist a GUID or a localized
    // error string. Only a numeric client signal can identify a failure.
    private sealed record DefenseSample(int Event,int Source,int Entry,int Spell,int Amount,int Attackers,
        int Control,int Failure,int Advice,int SuggestedSpell,int? RootsMs,int Pressure,int Role,int Subject)
    {
        internal static DefenseSample Decode(ReadOnlySpan<int> a)=>new(a[0],a[1],a[2],a[3],a[4],a[5],
            a[6],a[7],a[8],a[9],a[10]==0?null:a[10]-1,a[11],a[12],a[13]);

        internal bool Valid(Frame f)
        {
            if((Subject>0)!=(f.Entry>0) || Subject==0 && RootsMs.HasValue) return false;
            if(Event!=0 && (f.Kind!=0 || f.Observation is not {Fact:0} || f.Advice!=0 ||
                Advice!=0 || f.Success!=0 || f.Start!=0)) return false;
            if(Event!=11 && (Failure!=0 || f.Failed!=0)) return false;
            if(Event is not (1 or 3 or 5) && Amount!=0) return false;
            if(Event==11) return Source==0 && Entry==0 && Failure!=0 && SuggestedSpell==0 &&
                (f.Failed==0 || f.Failed==Spell);
            if(Event==0 && (Source!=0 || Entry!=0 || Spell!=0)) return false;
            if(Event>0 && (Source==0 || Entry==0 || ((Event is 1 or 2 or 12)!=(Spell==0)))) return false;
            if(Advice==0) return SuggestedSpell==0;
            if(f.Kind!=0 || f.Spell!=0 || f.Advice!=0 || !f.Combat || f.Dead || f.Hp==0 ||
                f.Observation is not {Fact:0,Reason:0}) return false;
            return Advice switch
            {
                1=>SuggestedSpell==5487,
                2 or 7 or 8=>SuggestedSpell==0,
                3=>SuggestedSpell==20549,
                4=>SuggestedSpell is 8936 or 8938 or 8939 or 8940,
                5=>SuggestedSpell is 774 or 1058 or 1430 or 2090 or 2091,
                6=>SuggestedSpell is 339 or 1062 or 5195,
                _=>false
            };
        }
    }

    private static object DefenseReview(List<Frame> rows,out int differences)
    {
        var observations=new List<object>();
        var responses=new List<object>();
        Frame? hint=null,last=null;
        long incomingDamage=0;
        int segment=0,interruptions=0;
        differences=0;
        foreach(var f in rows)
        {
            if(f.Kind==1) {segment++;hint=null;}
            if(last!=null && f.Gap(last)) hint=null;
            last=f;
            if(f.Defense is not { } d) continue;
            observations.Add(new {segment,seq=f.Seq,ms=f.Ms,health=f.Hp,mana=f.Mp,combat=f.Combat,sample=d});
            incomingDamage+=d.Amount;
            if(d.Failure==2) interruptions++;
            // Match a single action onset against a preceding, unexpired
            // decision. Starting a spell is not proof of its effect.
            if(hint?.Defense is { } prior && f.Kind==0 && f.Ms>hint.Ms && f.Ms-hint.Ms<=GapMs &&
                f.Combat && !f.Dead && f.Failed==0 && d.Event!=11)
            {
                int spell=f.Start!=0?f.Start:f.Success;
                bool dropped=prior.Advice==2 && d.Role==1 && prior.Role is 2 or 3 or 4;
                bool switched=prior.Advice==8 && prior.Subject>0 && d.Subject>0 && prior.Subject!=d.Subject;
                if(dropped || switched || prior.SuggestedSpell!=0 && spell!=0 &&
                    (prior.Advice!=6 || prior.Subject!=0 && prior.Subject==d.Subject))
                {
                    string match=dropped || switched || spell==prior.SuggestedSpell?"same":"different";
                    if(match=="different") differences++;
                    responses.Add(new {segment,seq=f.Seq,priorSeq=hint.Seq,prior.Advice,prior.SuggestedSpell,spell,match});
                    hint=null;
                }
            }
            if(!Notification(f) || f.Dead || !f.Combat || f.Kind!=0)
                hint=d.Advice>0?f:null;
        }
        return new {observations,responses,interruptions,incomingDamage,differences,
            failureSignals=rows.Count(f=>f.Defense?.Event==11)};
    }
}
