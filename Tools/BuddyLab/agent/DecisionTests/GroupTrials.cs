using System.Text.Json;

// Separate worlds for every policy and case. Outcome is witnessed, never
// inferred from a requested escape or from an attacker leaving view.
internal static class GroupTrials
{
    private sealed record Result(int seed,int level,int count,int damage,int initialMana,string outcome,
        int kills,int evaded,int extra,int hp,int mana,int minimumMana,int retreatAt,int reserveAt,
        int heals,int unsafeActions,int ticks);

    private static Result Play(AreaIndex index,Pathfinder paths,TrialSpec spec,int seed,
        Snapshot? source=null,double control=0,int hotTicks=5)
    {
        var data=new TrialData(spec,new([],[],[],[]),[],index);
        var world=new TrialWorld(data,seed,paths);
        if(source!=null) world.RestoreFight(source,control,hotTicks);
        var director=new Director(spec.Map,data.Contacts,index,new(),CombatExperience.Empty(),null);
        int first=-1,at=-1,low=spec.Mana,unsafeActions=0;
        var s=world.Observe(0);
        int initial=s.Vitals!.Mana;
        int tick=0;
        while(tick<900)
        {
            world.Advance(++tick*.1,.1);
            s=world.Observe(tick);
            low=Math.Min(low,s.Vitals!.Mana);
            if(world.Dead || world.Won) break;
            var cmd=director.Step(s);
            if(director.Retiring && first<0) {first=tick;at=s.Vitals.Mana;}
            var effect=world.Apply(s,cmd);
            if(effect is "invalid-step" or "unknown" or "unsafe") unsafeActions++;
            world.RecordCombat(s,cmd,director.Retiring,effect);
        }
        var stats=world.CombatStats!;
        int count=spec.Encounter!.Enemies.Count(e=>!e.Ambient);
        string outcome=world.Dead?"death":!world.Won?"timeout":stats.Evaded>0?"escape":
            world.Kills>=count?"win":throw new InvalidDataException("Unconfirmed encounter");
        return new(seed,spec.Level,count,spec.Damage,initial,outcome,world.Kills,stats.Evaded,stats.Extra,
            world.MinHp,s.Vitals!.Mana,low,first,at,stats.Heals,Math.Max(world.BadCommands,unsafeActions),tick);
    }

    private static IEnumerable<Result> Matrix(AreaIndex index,Pathfinder paths,int start)
    {
        var areas=CampaignAreas.Load(1,index);
        int seed=start;
        foreach(int level in new[]{6,10,14,18,24,30})
        {
            var basis=new TrialSpec("pressure",1,areas.Zone(level),level,1,1,[],[],[],1,1,Start:areas.Start(level));
            var hero=CampaignStats.Profile(basis,level,StudyCatalog.ClassThrough(level));
            foreach(int size in new[]{1,2,3})
            foreach(int mana in new[]{30,55,90})
            foreach(double scale in new[]{.75,1,1.25})
            for(int variant=0;variant<8;variant++)
            {
                var random=new Random(++seed);
                var actors=new AttackerSpec[size];
                float bearing=random.NextSingle()*MathF.Tau;
                for(int i=0;i<size;i++)
                {
                    float d=(variant+i)%2==0?3.5f:random.Next(7,18);
                    float angle=bearing+i*1.9f;
                    actors[i]=new(random.Next(2,6)*hero.Hit,d*MathF.Cos(angle),d*MathF.Sin(angle),
                        RankDelta:random.Next(-1,2),Speed:4+random.NextSingle()*2,Swing:1.6f+random.NextSingle()*.8f);
                }
                var spec=hero with {InitialMana=mana,Damage=(int)Math.Round(hero.Damage*scale),
                    Encounter=new(actors,0,InitialHp:random.Next(60,101))};
                yield return Play(index,paths,spec,seed);
            }
        }
    }

    private static IEnumerable<Result> Fork(AreaIndex index,Pathfinder paths,Snapshot s,int start)
    {
        var life=s.Vitals!;
        var actors=s.Units.Where(u=>!u.Dead && (u.Hostile || u.Attacker)).Select(u=>
            new AttackerSpec(u.Health,u.Pos.X-s.Pos.X,u.Pos.Y-s.Pos.Y,u.Level-s.Level,u.Elite,Ambient:!u.Attacker)).ToArray();
        var template=new TrialSpec("archive",s.Map,s.Zone,s.Level,life.MaxHealth,life.Max,[],[],life.Skills,
            1,1,Start:s.Pos,Encounter:new(actors,0));
        var profile=CampaignStats.Profile(template,s.Level,life.Skills.Select(k=>k.Rank));
        int seed=start;
        foreach(double scale in new[]{.75,1,1.25})
        foreach(double control in new[]{0,3})
        foreach(int ticks in life.Hot?new[]{1,3,5}:new[]{5})
        for(int i=0;i<4;i++)
            yield return Play(index,paths,template with {Hit=profile.Hit,Damage=(int)Math.Round(profile.Damage*scale)},
                ++seed,s,control,ticks);
    }

    internal static void Run(int seed,string[] inputs)
    {
        var index=AreaIndex.Load(1);
        var paths=new Pathfinder();
        var archive=new List<Result[]>();
        foreach(var input in inputs)
        {
            int split=input.LastIndexOf('#');
            if(split<1 || !int.TryParse(input[(split+1)..],out int line) || line<1)
                throw new ArgumentException("Expected archive#row");
            var row=FieldRow.Read(File.ReadLines(input[..split]).ElementAt(line-1));
            if(!row.Battle) throw new InvalidDataException("Incomplete combat input");
            archive.Add(Fork(index,paths,row.Frame,seed+10000+archive.Count*1000).ToArray());
        }
        var cases=Matrix(index,paths,seed).ToArray();
        if(cases.Length!=1296 || cases.Any(c=>c.unsafeActions!=0 || c.extra!=0))
            throw new InvalidDataException("Incomplete or unsafe matrix");
        Console.WriteLine(JsonSerializer.Serialize(new {cases,archive}));
    }
}
