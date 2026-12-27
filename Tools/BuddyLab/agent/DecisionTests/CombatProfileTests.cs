internal static partial class CombatProfileTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("M05 profiles: "+why);
    }

    internal static void Build()
    {
        var root=new DirectoryInfo(Paths.Root);
        Check(root is {Name:"BuddyLab",Parent.Name:"ModernLab"} &&
            File.Exists(Path.Combine(root.FullName,"reports","modernization","CASES.csv")) &&
            !File.Exists(Path.Combine(root.FullName,"BuddyLab.cmd")),"use the isolated ModernLab only");
        var destination=new FileInfo(Path.Combine(AreaIndex.Folder,Assistance.CombatFile));
        for(var dir=destination.Directory;dir!=null;dir=dir.Parent)
            Check(dir.Exists && !dir.Attributes.HasFlag(FileAttributes.ReparsePoint),"unsafe destination");
        Check(!destination.Exists || !destination.Attributes.HasFlag(FileAttributes.ReparsePoint),"linked profile");
        var (catalog,file)=Compile();
        Check(catalog.Values.Any(v=>v.Profile.Role==Assistance.Role.Shooter) &&
            catalog.Values.Any(v=>v.Profile.Role==Assistance.Role.Caster),"incomplete script catalog");
        if(!destination.Exists) File.Move(file,destination.FullName,false);
        else Check(File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(destination.FullName)),"a different file exists");
        Pilot.UseLocalIndex();
        Check(catalog.All(kv=>Assistance.CombatFor(kv.Key)==kv.Value.Profile),"standard profile loader");
        Console.WriteLine($"validated {Assistance.CombatFile} via Pilot.UseLocalIndex()");
    }

    private static (Dictionary<int,WorldCompiler.CombatTemplate> Catalog,string File) Compile()
    {
        Check(File.Exists(Path.Combine(AreaIndex.Folder,"local-threats.json")),"missing spell data");
        var path=Directory.CreateDirectory(Path.Combine(Paths.Root,"builds","offline","profiles","index")).FullName;
        var catalog=WorldCompiler.BuildCombatIndex(path);
        Check(File.ReadAllBytes(Path.Combine(AreaIndex.Folder,Assistance.MeleeFile))
            .SequenceEqual(File.ReadAllBytes(Path.Combine(path,Assistance.MeleeFile))),"v1 melee file changed");
        return (catalog,Path.Combine(path,Assistance.CombatFile));
    }

    private static void DefenseWithoutProfile()
    {
        TrialSpec seed=new("profile-defense",1,215,HeroLevel,1,1,[],[],[],1,1,Start:ClearFloor,
            Encounter:new([new(80,4,0,Entry:2152),new(80,5,1,Entry:2162)],2));
        var spec=CampaignStats.Profile(seed,HeroLevel,[5178,5186,1062]);
        var empty=new AreaIndex([]);
        var data=new TrialData(spec,new([],[],[],[]),[],empty);
        var world=new TrialWorld(data,Seed,new()){IndexedProfiles=true,SocialAggro=true,Outdoors=true};
        var d=new Director(spec.Map,data.Contacts,empty,new(),CombatExperience.Empty(),null){FieldQuests=true};
        world.StartWith();
        int tick=0;
        while(!world.Won && !world.Dead && ++tick<=300)
        {
            world.Advance(tick*.1,.1);
            var s=world.Observe(tick);
            if(tick==1) Check(s.Combat && s.Units.Count(u=>u.Attacker && !u.KnownMelee)==2,"missing attackers");
            if(world.Won) break;
            var cmd=d.Step(s);
            Check(cmd.Forecast?.Plan==null && (cmd.Op!=Op.Cast || s.Combat && FieldSafety.Allowed(s,cmd)),
                "unauthorized defense");
            world.Apply(s,cmd);
        }
        Console.WriteLine($"invalid profile forced defense synthetic peak=2 kills={world.Kills} hpMin={world.MinHp} " +
            $"seconds={tick*.1:F1} manaSpent={world.SpentMana} bad={world.BadCommands} dead={world.Dead}");
        Check(world.Won && world.Kills==2 && world.BadCommands==0,"defense requires voluntary profiles");
    }

    private static void MissingProfiles()
    {
        var path=Directory.CreateDirectory(Path.Combine(Paths.Root,"builds","offline","profiles","invalid-"+Environment.ProcessId)).FullName;
        foreach(string name in new[]{Assistance.FileName,Assistance.MeleeFile})
            File.Copy(Path.Combine(AreaIndex.Folder,name),Path.Combine(path,name),true);
        var a=new Actor(1,2152,default,Hostile:true);
        var b=new Actor(2,2162,new(6,0,0),Hostile:true);
        var file=Path.Combine(path,Assistance.CombatFile);
        try
        {
            foreach(var (name,content) in new[]{("legacy-only",(string?)null),("empty","{}"),
                ("partial","{\"2152\":{\"Role\":1}}"),("malformed","{")})
            {
                if(content==null) File.Delete(file);
                else File.WriteAllText(file,content);
                Assistance.Load(path);
                Check(!Assistance.KnownMelee(a.Entry) && !Assistance.KnownMelee(b.Entry) &&
                    Assistance.Radius(a,b)==10,"unsafe or missing social response for "+name);
                Console.WriteLine($"index={name} admitted=0 assistance=10");
            }
            DefenseWithoutProfile();
        }
        finally
        {
            Pilot.UseLocalIndex();
            foreach(string name in new[]{Assistance.FileName,Assistance.MeleeFile,Assistance.CombatFile})
                File.Delete(Path.Combine(path,name));
            Directory.Delete(path);
        }
    }

    private static void ReadProfiles()
    {
        var (catalog,file)=Compile();
        Check(File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(Path.Combine(AreaIndex.Folder,Assistance.CombatFile))),
            "regenerate isolated combat index");
        Pilot.UseLocalIndex();
        Assistance.Load(Path.Combine(Paths.Root,"builds","offline","profiles","index"));
        Check(!catalog.Keys.Any(Assistance.KnownMelee),"missing social data granted a melee role");
        MissingProfiles();
        Check(catalog.All(kv=>Assistance.CombatFor(kv.Key)==kv.Value.Profile),"loaded combat roles differ from SQL");
        var legacy=Read<int[]>(Path.Combine(AreaIndex.Folder,Assistance.MeleeFile)).ToHashSet();
        Check(!catalog.Keys.Any(e=>Assistance.KnownMelee(e) && !legacy.Contains(e)),"melee set expanded");
        foreach(var (entry,expected) in new[]{(2949,Assistance.Role.Caster),(2950,Assistance.Role.Caster),
            (2152,Assistance.Role.Melee),(2162,Assistance.Role.Melee),
            (1725,Assistance.Role.Shooter),(3265,Assistance.Role.Shooter),(0,Assistance.Role.Unknown)})
        {
            var actual=Assistance.CombatFor(entry);
            Console.WriteLine($"entry={entry} expected={expected} actual={actual.Role} ranged={actual.Ranged} gaps={catalog.GetValueOrDefault(entry)?.Gaps}");
            Check(actual.Role==expected && actual.Plain==(expected==Assistance.Role.Melee),"unexpected role for "+entry);
        }
        var spell=catalog[2949].Casts.Single();
        var heal=catalog[2950].Casts.Single();
        var shot=catalog[1725].Casts.Single();
        Check(spell is {Spell:9739,Target:2,Chance:100,Ability:{Range:40,Cast:2,Ranged:true}} &&
            spell.InitialMs==(1300,3200) && spell.RepeatMs==(9800,13400) && Assistance.Ranged(2949),"combat timer");
        Check(heal is {Spell:774,Target:1,Chance:100,RepeatMs:null} && heal.HealthPct==(20,40) &&
            catalog[2950].Gaps.HasFlag(WorldCompiler.CombatGap.SpellEffect) && !Assistance.Ranged(2950),"health trigger");
        Check(shot is {Spell:6660,Target:2,Projectile:true} && shot.RangeYards==(5,30) &&
            shot.RepeatMs==(2000,2000) && Assistance.Ranged(1725),"shooter range trigger");
        foreach(var c in new[]{spell,heal,shot})
            Console.WriteLine($"cast={c.Spell} event={c.Event} target={c.Target} chance={c.Chance}% flags={c.EventFlags} " +
                $"initialMs={c.InitialMs} repeatMs={c.RepeatMs} hp={c.HealthPct} rangeYd={c.RangeYards} knownEffect={c.Ability!=null}");
        var narrowed=legacy.Where(e=>!Assistance.KnownMelee(e)).ToArray();
        Check(narrowed.All(e=>catalog[e].Gaps!=0),"unexplained loss of a melee template");
        Console.WriteLine($"missing-social=0 narrowed={narrowed.Length} auras={narrowed.Count(e=>catalog[e].Gaps.HasFlag(WorldCompiler.CombatGap.Aura))}");
        foreach(var group in catalog.Values.GroupBy(t=>t.Profile.Role).OrderBy(g=>g.Key))
            Console.WriteLine($"sql class={group.Key} entries={group.Count()} gaps={group.Count(c=>c.Gaps!=0)} scripts={group.Sum(c=>c.Casts.Length)}");
        Console.WriteLine($"v1 byte-identical, admitted={catalog.Keys.Count(Assistance.KnownMelee)}/{legacy.Count}");
    }

    internal static void Run()
    {
        Check(NativeReady(),"no native victory");
        AutoPairs.CheckIndexedProfiles();
        Console.WriteLine("PASS M05 profiles, native and translated pairs, blocked approach and next objective");
    }
}

internal static partial class AutoPairs
{
    internal static void CheckIndexedProfiles()=>CompareFixtures();
}
