using System.Security.Cryptography;
using System.Text.Json;

// A single-use branch. The first command is always computed by the same Director.
// No prediction, score or file-supplied command is accepted here.
internal sealed class AdvisorReplay
{
    private static readonly string Build=Convert.ToHexStringLower(SHA256.HashData(
        File.ReadAllBytes(typeof(AdvisorReplay).Assembly.Location)));
    private readonly AdvisorCase item;
    private readonly TrialWorld world;
    private readonly Director director;
    private readonly Snapshot start;
    private readonly ActionPlan rule;
    private readonly AdvisorOption[] options;
    private int tick,mana;
    private bool played,unsafeCommand;
    private readonly List<object> events=[];
    public readonly string Initial,Control,Catalog;
    public readonly string[] Actions;
    private string Stream=>"dotnet10/"+item.Seed;

    public AdvisorReplay(AdvisorCase scenario,AreaIndex map,Pathfinder terrain)
    {
        item=scenario;
        var data=new TrialData(item.Spec,new([],[],[],[]),[],map);
        world=new(data,item.Seed,terrain);
        director=new(item.Spec.Map,data.Contacts,map,new(),CombatExperience.Empty(),null);
        start=Next();
        rule=director.Step(start);
        if(rule.Op==Op.Focus)
        {
            Apply(start,rule);
            start=Next();
            rule=director.Step(start);
        }
        options=AdvisorOptions.Allowed(start,rule,terrain);
        Control=options.Length==0?"rules":AdvisorOptions.Key(rule);
        Actions=options.Length==0?[Control]:options.Select(o=>o.Id).ToArray();
        var state=new {Build,item.Spec,item.Seed,start,start.ForecastPositions,rule,options};
        Initial=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state)));
        Catalog=JsonSerializer.Serialize(new {
            @case=item.Id,group=item.Group,split=item.Split,initial=Initial,rng=Stream,build=Build,
            level=start.Level,hp=start.Hp,mana=start.Mana,point=start.Pos,rule=rule.Op,
            control=Control,allowed=Actions,candidates=options.Select(Describe)
        });
    }

    private object Describe(AdvisorOption option)
    {
        var life=start.Vitals!;
        var spell=life.Skills.Single(k=>k.Rank==option.Command.Spell);
        var target=start.Units.Single(u=>u.Id==option.Command.Id);
        var enemies=start.Units.Where(u=>!u.Dead && u.Attacker).ToArray();
        double[] x=[start.Level,start.Hp,start.Mana,life.MaxHealth,enemies.Length,
            enemies.Sum(u=>u.Health),enemies.Count(u=>u.Melee),enemies.Min(u=>u.Pos.Distance(start.Pos)),
            target.Health,target.Level-start.Level,target.Pos.Distance(start.Pos),target.Melee?1:0,
            spell.Base==8921?1:0,spell.Cost,life.Mana-spell.Cost,spell.CastMs,
            option.Step?.Flat(start.Pos)??0,option.Step?.Distance(target.Pos)??0];
        return new {id=option.Id,target=target.Id,spell=spell.Base,rank=spell.Rank,
            at=option.FightAt,targetAt=option.TargetAt,step=option.Step,count=enemies.Length,x};
    }

    private Snapshot Next()
    {
        world.Advance(++tick*.1,.1);
        return world.Observe(tick);
    }

    private string Apply(Snapshot s,ActionPlan action)
    {
        var effect=world.Apply(s,action);
        world.RecordCombat(s,action,director.Retiring,effect);
        if(effect is "cast" or "heal" or "buff")
            mana+=s.Vitals!.Skills.Single(k=>k.Rank==action.Spell).Cost;
        unsafeCommand|=effect is "unsafe" or "invalid-step" or "unknown";
        if(events.Count==0 || action.Op!=Op.Wait || s.Hp<=25)
            events.Add(new {tick,s.Hp,s.Mana,s.Pos,action.Op,action.Id,action.Spell,action.Point,effect});
        return effect;
    }

    public string Play(string action)
    {
        if(played || !Actions.Contains(action)) throw new InvalidDataException("Invalid or reused branch");
        played=true;
        var chosen=options.SingleOrDefault(o=>o.Id==action);
        var first=chosen?.Command??rule;
        int before=start.Units.FirstOrDefault(u=>u.Id==first.Id)?.Health??0;
        bool cast=Apply(start,first)=="cast";
        bool pending=cast,hit=false,stepped=false,walking=false;
        var s=start;
        while(tick<900)
        {
            s=Next();
            if(pending && !s.Casting)
            {
                pending=false;
                hit=s.Units.Any(u=>u.Id==first.Id && u.Health<before) && s.Target==first.Id;
            }
            if(walking && chosen?.Step is { } end)
            {
                stepped=s.Pos.Flat(end)<.5f && s.Pos.Flat(start.Pos)>3;
                walking=!stepped && s.Moving;
            }
            if(world.Dead || world.Won || tick==900) break;
            var command=director.Step(s);
            if(tick==start.Seq+1 && hit && chosen?.Step!=null && command.Op is Op.Wait or Op.Kite &&
               AdvisorOptions.Follow(s,chosen) is { } follow)
                walking=Apply(s,follow)=="walk";
            else if(walking && command.Op==Op.Kite && chosen?.Step is { } goal && s.SafeEscape(goal,false))
                Apply(s,command with {Point=goal});
            else
            {
                if(command.Op!=Op.Wait) walking=false;
                Apply(s,command);
            }
        }
        var stats=world.CombatStats!;
        bool confirmed=chosen==null || hit && (chosen.Step==null || stepped);
        string outcome=world.Dead?"died":!world.Won?"timeout":stats.Evaded>0?"escaped":
            world.Kills==item.Spec.Encounter!.Enemies.Length?"won":"unknown";
        return JsonSerializer.Serialize(new {
            @case=item.Id,attempt=item.Id+"/"+action,initial=Initial,rng=Stream,action,confirmed,outcome,
            min_hp=world.MinHp,seconds=tick/10.0,mana_spent=mana,kills=world.Kills,
            @unsafe=unsafeCommand || world.BadCommands>0 || stats.Extra>0,
            denied=world.Denied,stats,hit,stepped,events
        });
    }
}
