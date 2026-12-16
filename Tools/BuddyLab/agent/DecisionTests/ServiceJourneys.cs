internal static class ServiceJourneys
{
    internal static void Run()
    {
        var maps=new Dictionary<int,AreaIndex>();
        var paths=new Pathfinder();
        foreach(var p in LocalServiceCatalog.Sites)
        {
            int zone=LocalServiceCatalog.CampaignZone(p.Map,p.Pos);
            if(zone!=(p.Map==1?p.Zone:0)) throw new Exception($"Unexpected service area at {p.Entry}");
        }
        var state=new ServiceProfile(6000,2500,[22,99],[54,136]);
        void Visit(int entry,int[] flights,int[] skills,int cost,Point? origin=null)
        {
            var at=LocalServiceCatalog.Sites.Single(x=>x.Entry==entry);
            if(!maps.TryGetValue(at.Map,out var map)) maps.Add(at.Map,map=AreaIndex.Load(at.Map));
            var start=origin??at.Pos with {X=at.X+(at.City==0?72:14)};
            var spec=new TrialSpec("services",at.Map,at.Zone,24,600,500,[],[],[],30,15,Start:start,Services:state);
            var data=new TrialData(spec,new([],[],[],[]),[],map);
            var world=new TrialWorld(data,8101,paths);
            var director=new Director(spec.Map,data.Contacts,map,new(),CombatExperience.Empty(),null){ServiceVisit=true};
            for(int tick=1;tick<=3200;tick++)
            {
                world.Advance(tick*.1,.1);
                var s=world.Observe(tick);
                var cmd=director.Step(s);
                if(cmd.Op==Op.Stop) throw new Exception($"{entry}: {cmd.Reason} {s.Pos}");
                if(cmd.Op!=Op.Done)
                {
                    string effect=world.Apply(s,cmd);
                    if(world.Denied>0) throw new Exception($"{entry}: {cmd} {effect} {s.Pos}");
                    continue;
                }
                var end=s.Local!;
                var plan=director.Services!;
                Console.WriteLine($"NPC {entry}, {world.Distance:F1} yd, confirmed {plan.ConfirmedFlights} nodes, {plan.ConfirmedSkills} skills, spent {state.Coins-end.Coins}");
                if(end.Menu!=0 || plan.Pending || plan.Dropped+plan.Rejected+plan.Unconfirmed!=0 ||
                   plan.ConfirmedSkills!=skills.Length || plan.ConfirmedFlights!=flights.Length ||
                   end.Coins!=state.Coins-cost || !end.Nodes.Order().SequenceEqual(state.Nodes.Concat(flights).Order()) ||
                   !end.Skills.Order().SequenceEqual(state.Skills.Concat(skills).Order()) ||
                   (skills.Length+flights.Length>0 ? world.Distance<1 : world.Distance>0))
                    throw new Exception($"Failed service stop at {entry}, {s.Pos}");
                state=state with {Coins=end.Coins,Nodes=end.Nodes,Skills=end.Skills};
                return;
            }
            throw new Exception($"Timeout at {entry}");
        }
        Visit(10378,[77],[],0);
        Visit(3615,[25],[],0);
        Visit(3615,[],[],0);
        Visit(11869,[],[160],1000);
        Visit(11869,[],[],0);
        Visit(11868,[23],[173,473],2000);
        Visit(11868,[],[],0);
        state=state with {Skills=[54,136]};
        Visit(11869,[],[],0);
        state=state with {Coins=15000,Skills=[54,136,160,173,473]};
        Visit(11870,[11],[229],10000);
        // One origin is separated by the city wall. No contact through it.
        Visit(16192,[],[],0);
        var gate=LocalServiceCatalog.Sites.Single(p=>p.Node==82).Pos;
        Visit(16192,[82],[],0,gate with {X=gate.X-72});
        Visit(16621,[],[],0);
        state=state with {Coins=15000,Skills=[54,136,160,173,473]};
        Visit(16621,[],[229],10000);
        // Logged-out location and observed skills from the local lesson.
        Point arrival=new(-1242.34f,59.174f,127.007f);
        state=new(114262,2500,[22,25,77,99],[54,136,160]);
        Visit(11869,[],[],0,arrival);
        state=state with {Skills=[54,136]};
        Visit(11869,[],[160],1000,arrival);
    }
}
