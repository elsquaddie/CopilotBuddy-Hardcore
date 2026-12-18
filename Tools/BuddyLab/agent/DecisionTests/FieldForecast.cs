// One archive, no world index, learned history, executor or future frames.
// Cost at the first visible attacker is a diagnostic, never permission to pull.
internal sealed class FieldForecast
{
    private sealed class Errors
    {
        private int count,lossUnder;
        private double seconds,loss,mana;

        internal void Add(Forecast expected,double duration,int observedLoss,int spent)
        {
            count++;
            if(observedLoss>expected.DamagePct) lossUnder++;
            seconds+=Math.Abs(expected.Seconds-duration);
            loss+=Math.Abs(expected.DamagePct-observedLoss);
            mana+=Math.Abs(expected.Mana-spent);
        }

        private double? Mean(double sum)=>count==0?null:Math.Round(sum/count,3);
        internal object Summary()=>new {count,lossUnder,meanSecondsError=Mean(seconds),
            meanLossError=Mean(loss),meanManaError=Mean(mana)};
    }

    // Replay each observed HP drop independently. Use only two fresh frames,
    // keeping the original mana, cooldowns and attackers, with no carry-over.
    private sealed class Recovery
    {
        private int heal,halt,wait;

        internal void Sample(Snapshot before,Snapshot after)
        {
            var druid=new Druid();
            druid.Threat(before);
            druid.Threat(after);
            switch(druid.Recover(after,true)?.Op)
            {
                case Op.Heal: heal++;break;
                case Op.Halt: halt++;break;
                case Op.Wait: wait++;break;
                case null: break;
                default: throw new InvalidDataException("Unexpected recovery action");
            }
        }

        internal object Summary()=>new {heal,halt,wait};
    }

    private sealed class Pressure
    {
        private int compared,skipped;
        private readonly Recovery lower=new(),observed=new(),higher=new();

        internal void Observe(Snapshot before,Snapshot after,bool fresh)
        {
            int damage=before.Hp-after.Hp;
            if(damage<=0) return;
            int delta=(int)Math.Ceiling(damage*.25);
            if(!fresh || after.Hp<=delta || before.Casting || after.Casting)
            {
                skipped++;
                return;
            }
            compared++;
            lower.Sample(before,after with {Hp=after.Hp+delta});
            observed.Sample(before,after);
            higher.Sample(before,after with {Hp=after.Hp-delta});
        }

        internal object Summary()=>new {compared,skipped,lower=lower.Summary(),
            observed=observed.Summary(),higher=higher.Summary()};
    }

    private readonly Pressure pressure=new();
    private readonly CombatExperience memory=CombatExperience.Empty();
    private readonly Errors dense=new(),sparse=new();
    private int windows,estimated,unresolved,missing,multiple,recorded;
    private int refused,higherBlocks,lowerEases,addedBlocks,crowdTrials,crowdBlocks;
    private bool active;
    private Window? current;

    internal void Observe(Snapshot s,ActionPlan? proposal)
    {
        if(proposal?.Forecast!=null) recorded++;
        var attackers=s.Units.Where(u=>u.Attacker && !u.Dead).ToArray();
        if(!active)
        {
            if(attackers.Length==0) return;
            windows++;
            active=true;
            if(attackers.Length>1) {multiple++;return;}
            var enemy=attackers[0];
            if(!Valid(s,enemy)) {missing++;return;}
            var forecast=BattleForecast.Estimate(s,enemy,memory);
            estimated++;
            Stress(s,enemy,forecast);
            current=new(s,enemy,forecast);
            return;
        }

        current?.Advance(s,attackers,pressure);
        if(!s.Dead && (s.Combat || attackers.Length>0)) return;
        if(current!=null)
        {
            if(!current.Comparable) unresolved++;
            else current.Record(dense,sparse);
        }
        current=null;
        active=false;
    }

    private static bool Valid(Snapshot s,Actor enemy)
    {
        if(s.Dead || s.Level<=0 || s.Hp is <=0 or >100 || enemy.Level<=0 || enemy.Health<=0 ||
            enemy.Id==0 || enemy.Entry<=0 || !double.IsFinite(s.Time) ||
            !float.IsFinite(s.Pos.Distance(enemy.Pos))) return false;
        if(s.Vitals is not {MaxHealth:>0,Max:>0,Skills:{Length:>0}} v || v.Mana<0 || v.Mana>v.Max)
            return false;
        if(v.Skills.Any(k=>k.Cost<0 || k.CastMs<0) ||
            v.Skills.Count(k=>k.Base==5176)!=1) return false;
        return v.Skills.Any(k=>k.Base==5176 && k.Rank>0 && k.Cost>0) &&
            s.Units.Count(u=>u.Id==enemy.Id)==1;
    }

    private void Stress(Snapshot s,Actor enemy,Forecast forecast)
    {
        bool Refused(Forecast f)=>BattleForecast.Refuse(s,enemy,f)!=null;
        bool baseline=Refused(forecast);
        bool lower=Refused(forecast with {DamagePct=(int)Math.Floor(forecast.DamagePct*.75)});
        bool higher=Refused(forecast with {DamagePct=(int)Math.Ceiling(forecast.DamagePct*1.25)});

        ulong id=ulong.MaxValue;
        while(s.Units.Any(u=>u.Id==id)) id--;
        var extra=enemy with {Id=id,Pos=s.Pos with {X=s.Pos.X+3},Hostile=true,Attacker=true,Melee=true};
        var crowded=s with {Units=[..s.Units,extra],Combat=true};
        var risk=BattleForecast.Estimate(crowded,enemy,memory);
        bool added=BattleForecast.Refuse(crowded,enemy,risk)!=null;
        if(risk.Neighbors!=forecast.Neighbors+1 || risk.Risk<forecast.Risk ||
            risk.DamagePct<forecast.DamagePct || baseline && (!higher || !added) || !baseline && lower)
            throw new InvalidDataException("Non-monotonic forecast guard");
        if(baseline) refused++;
        if(!baseline && higher) higherBlocks++;
        if(baseline && !lower) lowerEases++;
        if(!baseline && added) addedBlocks++;
        // Older schemas without Work don't implement the crowd check in CanEngage.
        if(s.Work==null) return;
        crowdTrials++;
        if(crowded.CanEngage(enemy)) throw new InvalidDataException("New hostile ignored by opening guard");
        if(s.CanEngage(enemy)) crowdBlocks++;
    }

    // Compare only against observed downward steps. Healing or regeneration
    // between reports can mask damage and spending, especially in sparse traces.
    private sealed class Window(Snapshot start,Actor enemy,Forecast forecast)
    {
        private Snapshot previous=start;
        private readonly double since=start.Time;
        private int loss,mana;
        private bool gap,owned,invalid;
        internal bool Comparable=>!invalid && owned;

        internal void Advance(Snapshot s,Actor[] attackers,Pressure pressure)
        {
            if(invalid) return;
            double age=(s.Time-previous.Time)*1000;
            if(s.Dead || s.Map!=previous.Map || s.Level!=previous.Level || s.Hp is <=0 or >100 ||
                !double.IsFinite(age) || age<0 || s.Seq<=previous.Seq ||
                s.Vitals is not { } life || life.MaxHealth!=previous.Vitals!.MaxHealth ||
                life.Max!=previous.Vitals.Max || life.Mana<0 || life.Mana>life.Max ||
                attackers.Any(u=>u.Id!=enemy.Id))
            {
                invalid=true;
                return;
            }
            bool fresh=DecisionV2.Gate(age,s.Seq==previous.Seq+1)=="ready";
            gap|=!fresh;
            pressure.Observe(previous,s,fresh && attackers.Length==1 &&
                previous.Units.Any(u=>u.Id==enemy.Id && u.Attacker && !u.Dead));
            owned|=s.Units.Any(u=>u.Id==enemy.Id && u.Entry==enemy.Entry && u.Dead && u.OwnLoot);
            loss+=Math.Max(0,previous.Hp-s.Hp);
            mana+=Math.Max(0,previous.Vitals!.Mana-life.Mana);
            previous=s;
        }

        internal void Record(Errors dense,Errors sparse)=>
            (gap?sparse:dense).Add(forecast,previous.Time-since,loss,mana);
    }

    internal object Summary()=>new {windows,recorded,estimated,missing,multiple,unresolved,
        pending=current!=null,refused,higherBlocks,lowerEases,addedBlocks,crowdTrials,crowdBlocks,
        dense=dense.Summary(),sparse=sparse.Summary(),drops=pressure.Summary()};
}
