internal static partial class ManualSession
{
    private sealed record CombatSample(int? Energy,int? Combo,int? RakeMs,int? RipMs,int? LifeMs,
        int? SwingMs,int Fact,int Spell,int Damage,int Reason,int Health,int Flight)
    {
        private static int? Decode(int n)=>n==0?null:n-1;
        internal static CombatSample Decode(ReadOnlySpan<int> n)=>new(Decode(n[0]),Decode(n[1]),
            Decode(n[2]),Decode(n[3]),n[4]==0?null:n[4],Decode(n[5]),n[6],n[7],n[8],n[9],n[10],n[11]);

        internal bool Valid(Frame f)
        {
            if(Fact==0 && (Spell!=0 || Damage!=0) || Fact>0 && (f.Kind!=0 || f.Spell!=0 || f.Advice!=0 ||
                Reason!=0 || Fact%2==0 && Damage!=0 || (Fact<=2?Spell!=0:!CatSpell(Spell) && Spell!=5221)))
                return false;
            if(Reason==0) return f.Advice<=3;
            if(f.Kind!=0 || f.Spell!=0 || !f.Combat || f.Form==0 || f.Hp<70 ||
                Energy==null || Combo==null || RakeMs==null || RipMs==null || Health<=0) return false;
            if(Reason is 5 or 6 && Flight is not (1 or 3)) return false;
            return Reason switch
            {
                1=>f.Advice is 1082 or 3029,
                2 or 5=>f.Advice==1822 && RakeMs==0,
                3 or 6=>f.Advice is 1079 or 9492 && RipMs==0 && Combo>0,
                4=>f.Advice==0,
                _=>false
            };
        }
    }

    private static bool Bleed(int spell)=>spell is 1822 or 1079 or 9492;

    // Record what was visible after a cast. A successful cast does not prove
    // application, and even a final tick is not proof that it killed the target.
    private static object BleedWindow(List<Frame> rows,int i,int segment,Frame? before)
    {
        var cast=rows[i];
        int impacts=0,misses=0,ticks=0,tickDamage=0,whileLeaving=0;
        bool Continues(Frame a,Frame b)=>b.Kind==0 && a.Kind==0 && !b.Gap(a) && cast.SameTarget(b) &&
            cast.SameTarget(a) && !a.TargetDead && !a.Dead;
        void Impact(Frame f)
        {
            if(f.Observation is not { } o || o.Spell!=cast.Success || Math.Abs(cast.Ms-f.Ms)>GapMs) return;
            if(o.Fact==3) impacts++;
            if(o.Fact==4) misses++;
        }
        for(int j=i-1;j>=0 && i-j<=32 && cast.Ms-rows[j].Ms<=GapMs;j--)
        {
            if(!Continues(rows[j],rows[j+1]) || rows[j].Spell!=0) break;
            Impact(rows[j]);
        }
        for(int j=i+1;j<rows.Count && j-i<=512 && rows[j].Ms-cast.Ms<=HorizonMs;j++)
        {
            var f=rows[j];
            if(!Continues(rows[j-1],f) || Bleed(f.Success) && (f.Success==1822)==(cast.Success==1822)) break;
            Impact(f);
            if(f.Observation is {Fact:5} o && o.Spell==cast.Success)
            {
                ticks++;
                tickDamage+=o.Damage;
                if(o.Flight==1) whileLeaving+=o.Damage;
            }
            if(!f.Combat || f.Dead || f.TargetDead) break;
        }
        string impact=impacts+misses>1?"ambiguous":misses==1?"miss":impacts==1?"damage":"unknown";
        return new {segment,seq=cast.Seq,spell=cast.Success,impact,ticks,tickDamage,whileLeaving,
            prior=before?.Observation,priorHp=before?.TargetHp};
    }

    private static bool Notification(Frame f)=>f.Observation is {Fact:>0} ||
        f.Defense is {Event:>0 and not 11} && f.Spell==0;

    // Damage notifications can arrive between the last policy sample and the spell event.
    // Never look past a selection change, another cast, a gap or a fresh abstention.
    private static (Frame Source,bool Gap) Source(List<Frame> rows,int i)
    {
        var current=rows[i];
        var original=(rows[i-1],current.Gap(rows[i-1]));
        for(int j=i-1;j>0 && j>=i-32;j--)
        {
            var row=rows[j];
            if(!Notification(row)) return original;
            if(current.Gap(row) || !current.SameTarget(row) || row.Form!=current.Form ||
               row.Dead || row.TargetDead || row.Combat!=current.Combat || row.Gap(rows[j-1]) ||
               !row.SameTarget(rows[j-1]) || row.Form!=rows[j-1].Form) return original;
            current=row;
            if(!Notification(rows[j-1]))
            {
                var prior=rows[j-1];
                return rows[i].Ms-prior.Ms<=GapMs?(prior,false):original;
            }
        }
        return original;
    }
}
