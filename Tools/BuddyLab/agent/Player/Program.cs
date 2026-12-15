using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
Console.OutputEncoding=new UTF8Encoding(false);
Console.InputEncoding=new UTF8Encoding(false);
try
{
    if(args is ["tactics",..]) return Campaign.Tactics(args[1..]);
    if(args is ["advisor",..]) return AdvisorTrial.Run(args[1..]);
    if(args is ["campaign",..]) return Campaign.Run(args[1..]);
    if(args is ["expedition",..]) return Expedition.Run(args[1..]);
    if(args is ["recheck",var report]) return Expedition.Recheck(report);
    if(args is ["lifts",var file]) return LiftTrials.Run(file);
    if(args is ["index"]) {WorldCompiler.Build();return 0;}
    if(args.Length is 7 or 8 && args[0]=="areas") return AreaIndex.Show(args);
    if(args is ["vision",var pid])
    {
        using var view=new WindowVision(int.Parse(pid));
        for(int i=0;i<5;i++)
        {
            Thread.Sleep(1000);
            Console.WriteLine(JsonSerializer.Serialize(new {Frame=view.Latest(),view.Failure}));
        }
        return view.Latest() is {AgeMs:<500}?0:1;
    }
    if(args is ["serve"] or ["serve","pair" or "preview" or "scout" or "rite" or "camp" or "village" or "home" or "guard" or "auto" or "level"])
    {
        Director? director=null;
        Point? origin=null;
        int map=-1;
        double? missingSince=null;
        double zoningUntil=0;
        bool needsWindow=Environment.GetEnvironmentVariable("BUDDYLAB_GAME")!=null;
        var mode=args.Last();
        using var camera=new CameraFeed();
        var experience=CombatExperience.Load(needsWindow && mode=="auto");
        var agenda=new QuestAgenda(needsWindow && mode=="auto"?Environment.GetEnvironmentVariable("BUDDYLAB_OWNER"):null);
        if(mode is "level" or "auto" or "village" or "camp") Vendors.Preload();
        while(Console.ReadLine() is { } line)
        {
            if(line.Length>128000) throw new InvalidDataException("Oversized observation");
            var frame=JsonSerializer.Deserialize<Snapshot>(line) ?? throw new InvalidDataException();
            // A walk-only probe must not route back to the trainer it just left.
            if(mode=="scout") frame=frame with {Camp=null};
            camera.Configure(frame.Radar);
            var view=camera.Current;
            frame=frame with {View=view,RepeatingScene=view is {Repeated:true,AgeMs:<150}};
            if(map!=frame.Map)
            {
                // A coordinate or NPC from the old continent cannot survive a transfer.
                map=frame.Map;
                director=null;
                origin=null;
                if(needsWindow && mode is not ("home" or "guard")) _=QuestCatalog.For(map);
            }
            director??=new Director(mode=="pair",experience:experience,campOnly:mode is "camp" or "village",secondary:mode=="village",autonomous:mode=="auto",rite:mode is "auto" or "rite" or "camp" or "village" or "home" or "level" ||
                mode is "scout" or "preview" && frame.Rite is Stage.Ready or Stage.Active){Agenda=agenda};
            if(needsWindow || mode=="auto") director.Warm(frame);
            origin??=frame.Pos;
            var start=Stopwatch.GetTimestamp();
            bool missing=needsWindow && (view==null || view.Frames<2 || view.AgeMs>500);
            missingSince=missing ? missingSince??frame.Time : null;
            var result=missing ?
                new ActionPlan(frame.Time>zoningUntil && frame.Time-missingSince!.Value>2.5?Op.Stop:Op.Wait,"нет свежих кадров WoW"):
                director.Step(frame);
            if(result.Op==Op.Hearth) zoningUntil=frame.Time+17;
            if(!missing && mode=="scout" && (frame.Pos.Flat(origin.Value)>=29 ||
                result.Op is not (Op.Walk or Op.Wait or Op.Halt) ||
                frame.Units.Any(u=>!u.Dead && u.Hostile && u.Pos.Distance(result.Point??frame.Pos)<28)))
                result=new(Op.Stop,"конец проверки движения");
            Console.WriteLine(JsonSerializer.Serialize(new Answer(frame.Seq,result,
                Stopwatch.GetElapsedTime(start).TotalMilliseconds,view,director.Plans,
                mode=="auto"?agenda.Describe(frame,result):null)));
        }
        return 0;
    }
    string output=Path.Combine(Paths.Root,"datasets","agent");
    Directory.CreateDirectory(output);
    if(args is ["learn"]) return CombatExperience.Learn(output);
    if(args is ["replay"]) return Replay.Run(output)?0:1;
    if(args is ["ravine"])
    {
        bool pass=true;
        for(int i=0;i<3;i++) pass&=new Practice(false,i==2,i).Run(Path.Combine(output,$"ravine-{i}.json"));
        return pass?0:1;
    }
    if(args is ["practice"])
    {
        bool a=new Practice(false,false).Run(Path.Combine(output,"practice.json"));
        bool b=new Practice(true,true).Run(Path.Combine(output,"interruption.json"));
        return a && b ? 0:1;
    }
    Console.Error.WriteLine("Use recheck summary.json, lifts TransportAnimation.dbc, expedition [--scenario NAME --runs N --seed N --rate X --seconds N --hz N --workers N], index, areas MAP LEVEL QUEST X Y Z [GROUPS], practice, replay, learn or serve [pair|preview|scout|rite|camp|village|home|guard|auto|level].");
    return 2;
}
catch(Exception error)
{
    Console.Error.WriteLine(error.ToString());
    return 1;
}
