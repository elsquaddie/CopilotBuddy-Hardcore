// Offline-only itinerary. City visits and test containers never change the
// installed live regions or masquerade as real quest-log rewards.
internal sealed record TourSpec(int[] Residents,int[]? Caches=null,Point[]? Sites=null,int[]? Zones=null,int? Lift=null,float MinNarrow=0);
internal sealed record TourStats(int Visited,int Planned,int Confirmed,int[] CacheTypes,
    Dictionary<int,int> Items,float Low,float High,int[] VisitedZones,int[] Missing,
    int FloorChecks,float NarrowYards,float LongestNarrow,int DriftTests,int DriftBlocked,RideStats? Ride);
internal sealed class TrialTour
{
    private readonly TrialData data;
    private readonly Point[] points;
    private readonly int[] zones;
    public int Zone=>zones[lastConfirmed];
    public TrialRide? Ride {get;}
    private readonly int dock=-1;
    private int lastConfirmed;
    private readonly HashSet<ulong> opened=[];
    private readonly List<int> collected=[];
    private readonly Dictionary<int,int> items=[];
    private int visited,confirmed;
    private readonly HashSet<int> reached=[];
    private (int slots,int water,int entry)? pending;
    private float low=float.PositiveInfinity,high=float.NegativeInfinity;
    private double started;
    private int attempts;
    private double retryAt;
    private readonly List<int> missing=[];
    private int floorChecks,driftTests,driftBlocked;
    private float narrowYards,narrowRun,longestNarrow,nextTest=4;

    // Measure constricted passages. Lack of navmesh can also mean a wall,
    // so the result is not a count of cliffs. Never move the actor out of bounds.
    public void Measure(Terrain map,Point from,Point to)
    {
        floorChecks++;
        float distance=from.Flat(to);
        float nx=-(to.Y-from.Y)/distance,ny=(to.X-from.X)/distance;
        Point Side(float width)=>new(to.X+nx*width,to.Y+ny*width,to.Z);
        if(map.TrialFloor(Side(-3.5f)) || map.TrialFloor(Side(3.5f)))
        {
            narrowRun=0;
            nextTest=4;
            return;
        }
        narrowYards+=distance;
        narrowRun+=distance;
        longestNarrow=Math.Max(longestNarrow,narrowRun);
        if(narrowRun<nextTest) return;
        nextTest+=5;
        // Inject bad lateral targets into the same footprint check used by
        // the adapter. Keep the regular route separate from these controls.
        foreach(int direction in new[]{-1,1})
        {
            driftTests++;
            if(!Footing.Sweep(to,Side(3.5f*direction),.4f).All(map.TrialFloor)) driftBlocked++;
        }
    }

    public Spawn[] Caches {get;}
    public Point Start=>points[0];
    public bool FinalLeg=>visited==points.Length-1;
    public int NextEntry=>data.Spec.Tour!.Residents.ElementAtOrDefault(visited);
    public bool Complete=>(Ride==null || Ride.Arrived) && reached.Count==points.Length && confirmed==Caches.Length && pending==null;
    public TourStats Stats=>new(reached.Count,points.Length,confirmed,collected.ToArray(),items,low,high,
        reached.Order().Select(i=>zones[i]).Distinct().ToArray(),missing.Select(i=>i+1).ToArray(),
        floorChecks,narrowYards,longestNarrow,driftTests,driftBlocked,Ride?.Stats);
    public bool Valid(int map,int zone)=>map==data.Spec.Map && zone==Zone;
    public bool Contains(int map,Point p)=>map==data.Spec.Map && float.IsFinite(p.X+p.Y+p.Z) &&
        points.Any(q=>q.Distance(p)<1250);

    public static Point[] Coordinates(TrialSpec spec,AreaIndex map)
    {
        if(spec.Tour is not { } route) return [];
        if(spec.Quests.Length!=0 || spec.Encounter!=null) throw new InvalidDataException("A tour is a separate navigation test");
        if(route.Zones is { } zones && zones.Length!=route.Residents.Length+(route.Sites?.Length??0))
            throw new InvalidDataException("Each itinerary site needs one zone label");
        var points=new List<Point>();
        foreach(int entry in route.Residents)
        {
            int zone=route.Zones?[points.Count]??spec.Zone;
            var at=QuestCatalog.Known(spec.Map).Where(c=>c.Zone==zone && c.Start?.Entry==entry)
                .Select(c=>(Point?)c.Start!.Pos).FirstOrDefault();
            var locations=map.Sources(entry).Where(s=>!s.Optional).ToArray();
            // A return exercise can start beside the closest indexed member
            // of a group, even when that entry is not a unique landmark.
            if(spec.Village!=null && points.Count>0 && locations.Length>1)
                at=locations.MinBy(x=>x.Pos.Distance(points[0])).Pos;
            if(at==null && locations.Length!=1) throw new InvalidDataException($"Missing unique landmark {entry}");
            points.Add(at??locations[0].Pos);
        }
        points.AddRange(route.Sites??[]);
        if(points.Count<2) throw new InvalidDataException("A tour requires at least two locations");
        return points.ToArray();
    }

    public TrialTour(TrialData input,int seed)
    {
        data=input;
        points=input.Stops;
        zones=input.Spec.Tour!.Zones??Enumerable.Repeat(input.Spec.Zone,points.Length).ToArray();
        if(input.Spec.Tour.Caches is not {Length:>0} entries)
        {
            if((seed&1)!=0 && input.Spec.Village==null)
            {
                points=points.Reverse().ToArray();
                zones=zones.Reverse().ToArray();
            }
            if(input.Ride is { } plan)
            {
                bool down=(seed&1)==0;
                dock=down?points.Length-3:1;
                Ride=new TrialRide(plan,down,seed);
            }
            Caches=[];
            return;
        }
        // Model a particular populated pool, never every alternative at once.
        Caches=entries.Select((entry,i)=>
        {
            if(!input.Loot.Any(l=>l.Cache==entry)) throw new InvalidDataException($"Unverified cache {entry}");
            var near=points[Math.Min(points.Length-1,i)];
            var source=input.Map.Sources(-entry).OrderBy(s=>s.Pos.Distance(near)).FirstOrDefault();
            if(source.Entry==0 || source.Pos.Distance(near)>=40)
                throw new InvalidDataException($"No indexed cache {entry} in observation range");
            return source;
        }).ToArray();
    }

    public static Point SpawnPoint(Terrain terrain,Point origin)
    {
        for(float dist=0;dist<=4;dist+=.65f)
            for(int i=0;i<(dist==0?1:16);i++)
            {
                float a=i*MathF.PI/8;
                var p=origin with {X=origin.X+dist*MathF.Cos(a),Y=origin.Y+dist*MathF.Sin(a)};
                try
                {
                    var ground=terrain.Ground(p);
                    if(Math.Abs(ground.Z-origin.Z)<2.2f) return ground;
                }
                catch(InvalidDataException) { }
            }
        throw new InvalidDataException("No supported starting floor at landmark");
    }

    public void Observe(Point pos,int slots,int water)
    {
        low=Math.Min(pos.Z,low);
        high=Math.Max(pos.Z,high);
        if(pending is { } loot && (slots<loot.slots || water>loot.water))
        {
            collected.Add(loot.entry);
            confirmed++;
            pending=null;
        }
    }

    // Limited to the local, direct, non-quest loot rows in trial-tables.json.
    public bool Loot(Resource cache,ref int slots,ref int water,Random rng)
    {
        if(pending!=null || slots<=0 || !cache.Cache || !opened.Add(cache.Id)) return false;
        var options=data.Loot.Where(l=>l.Cache==cache.Entry).ToArray();
        var drops=new List<TrialLoot>();
        foreach(var group in options.GroupBy(l=>l.Group))
        {
            if(group.Key==0){drops.AddRange(group.Where(l=>rng.NextDouble()*100<l.Chance));continue;}
            double roll=rng.NextDouble()*100;
            var pick=group.FirstOrDefault(l=>l.Chance>0 && (roll-=l.Chance)<0);
            var equal=group.Where(l=>l.Chance==0).ToArray();
            if(pick==null && equal.Length>0) pick=equal[rng.Next(equal.Length)];
            if(pick!=null) drops.Add(pick);
        }
        if(drops.Count==0) return false;
        pending=(slots,water,cache.Entry);
        foreach(var loot in drops)
        {
            if(slots==0) break;
            int count=rng.Next(loot.Min,loot.Max+1);
            if(loot.Item==159) water+=count;
            else slots--;
            items[loot.Item]=items.GetValueOrDefault(loot.Item)+count;
        }
        return true;
    }

    public ActionPlan Next(Snapshot s,Travel travel)
    {
        if(visited>=points.Length && missing.Count!=0)
        {
            if(attempts>=1) return new(Op.Stop,$"нет пути к ориентиру {missing[0]+1} после повторной проверки");
            visited=missing[0];
            attempts++;
            started=s.Time;
        }
        if(visited>=points.Length)
            return Complete?new(Op.Done,"маршрут подтверждён"):new(Op.Stop,"нет подтверждённой добычи из контейнера");
        if(s.Time<retryAt) return new(s.Moving?Op.Halt:Op.Wait,"жду повторной проверки пути");
        var point=points[visited];
        string key=$"visit/{s.Map}/{visited}";
        if(Ride is {Arrived:false} && visited==dock+1)
        {
            if(!reached.Contains(dock)) return new(Op.Stop,"нет пути к площадке подъёмника");
            Ride.Request(s.Time);
            return new(Op.Wait,$"подъёмник {Ride.Stats.State}");
        }
        bool boarding=visited==dock;
        if(s.Pos.Distance(point)<=(boarding?.8f:4.2f))
        {
            travel.Complete();
            lastConfirmed=visited;
            reached.Add(visited);
            missing.Remove(visited);
            visited=attempts>0?points.Length:visited+1;
            started=s.Time;
            return new(s.Moving?Op.Halt:Op.Wait,$"точка {lastConfirmed+1} из {points.Length} подтверждена");
        }
        if(s.Time-started>Math.Max(240,(visited==0?0:point.Flat(points[visited-1]))*.45)) return new(Op.Stop,$"маршрут не достиг точки {visited+1}");
        var act=travel.Go(s,[new(Job.PickUp,0,point,0,key,boarding?.7f:3.8f)]);
        if(act.Op==Op.Stop)
        {
            if(attempts>0) return act with {Reason=$"нет подтверждённого пути к точке {visited+1} на карте {s.Map}"};
            missing.Add(visited);
            travel.Complete();
            visited++;
            started=s.Time;
            retryAt=s.Time+1;
            return new(s.Moving?Op.Halt:Op.Wait,"недоступный ориентир отложен, проверяю другие");
        }
        return act.Op==Op.Walk?act with {Reason=$"ориентир {visited+1}"}:act;
    }
}
