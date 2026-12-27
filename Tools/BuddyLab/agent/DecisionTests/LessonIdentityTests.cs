using System.Text;
using System.Text.Json;

internal static class LessonIdentityTests
{
    private static void Check(bool condition,string message)
    {
        if(!condition) throw new InvalidDataException("M07 training "+message);
    }

    private static Snapshot At(Shop teacher,Lesson lesson,int[] skills)=>new(1,1,Pilot.Origin,
        Stage.Unknown,Stage.Unknown,[],new(Pane.Trainer),Level:10,
        Journal:[],Vitals:new(100,100,[],false,false,false,0,false),
        Camp:new([teacher],[],500,[lesson],true,skills));

    private static Snapshot Training(int trade,int[] known,int[]? selected=null,ulong owner=44,int token=913)
    {
        var teacher=new Shop(owner,55,Pilot.Origin,true,false,true,Trade:trade);
        var menu=new TrainerMenu(owner,teacher.Entry,1);
        var lesson=new Lesson(1,token,"apprentice",80,trade)
            {Menu=menu,Rank=ProfessionFrame.IsPrimary(trade)?new(0,75,5,trade==171?2259:2366):null};
        var observed=ProfessionFrame.Observe(known.Select(x=>(x,(int?)55,(int?)75)).ToArray(),[],null);
        var s=At(teacher,lesson,known);
        return s with {Camp=s.Camp! with {Menu=menu,Professions=observed with {Primary=selected},KnownLessonTokens=[]}};
    }

    private static ActionPlan Buy(Snapshot s)=>new(Op.Learn,"observed",Id:s.Camp!.Shops[0].Id,Training:s.Camp.Lessons[0]);

    private static void Preferences()
    {
        foreach(int skill in new[]{171,182})
        {
            var teacher=new Shop(44,55,Pilot.Origin,true,false,true,Trade:skill);
            var lesson=new Lesson(1,913,"apprentice",80,skill);
            var action=new ActionPlan(Op.Learn,"unselected",Id:teacher.Id,Training:lesson);
            Check(FieldSafety.Eligible(At(teacher,lesson,[])),"invalid fixture");
            Check(!FieldSafety.Allowed(At(teacher,lesson,[]),action),"unselected primary profession");
            Check(!FieldSafety.Allowed(At(teacher,lesson,[164,197]),action),"third primary profession");
            var chosen=Training(skill,[164],[skill]);
            var selected=Buy(chosen);
            Check(!FieldSafety.Allowed(chosen,selected),"primary reached field");
            Check(FieldSafety.Allowed(chosen,selected,simulation:true),"selected apprentice");
            var incomplete=chosen with {Camp=chosen.Camp! with {Lessons=[selected.Training! with {Rank=null}]}};
            Check(!FieldSafety.Allowed(incomplete,Buy(incomplete),true) &&
                !FieldSafety.Allowed(chosen with {Level=4},selected,true),"unverified apprentice requirements");
            foreach(var forbidden in new[]{Training(skill,[]),Training(skill,[],[]),Training(skill,[164,197],[skill]),
                Training(skill,[164],[197,skill]),Training(skill,[skill],[skill]),
                chosen with {Camp=chosen.Camp! with {Skills=null}},
                chosen with {Camp=chosen.Camp! with {Professions=new([new(skill,null)],Primary:[skill])}}})
                Check(!FieldSafety.Allowed(forbidden,Buy(forbidden),simulation:true),"no verifiable free slot");

            var state=Training(skill,[164,skill]);
            var rank=new TradeRank(50,150,10,8877);
            var next=state.Camp!.Lessons[0] with {Rank=rank,Price=300};
            state=state with {Camp=state.Camp with {Lessons=[next]}};
            Check(rank.Learned!=next.Token && FieldSafety.Allowed(state,Buy(state),simulation:true) &&
                !FieldSafety.Allowed(state,Buy(state)),"rank of known profession");
            var profession=state.Camp!.Professions!;
            var line=profession.Find(skill)!;
            foreach(var invalid in new[]{profession with {Book=null},profession with {Book=[rank.Learned]},
                profession with {Skills=[line with {Value=null}]},profession with {Skills=[line with {Cap=null}]},
                profession with {Skills=[line with {Value=49}]},profession with {Skills=[line with {Cap=150}]}})
                Check(!FieldSafety.Allowed(state with {Camp=state.Camp with {Professions=invalid}},Buy(state),true),
                    "rank without evidence");
            Check(!FieldSafety.Allowed(state with {Level=9},Buy(state),true),"rank level");
        }
        Console.WriteLine("M07-04 primaries=171,182 selected=2 unselected=0 third=0 field=0 existing_rank=2");
    }

    private static string Hex(string value)=>Convert.ToHexString(Encoding.UTF8.GetBytes(value));
    private static string Row(int cost,int key,string name,string rank="1",string status="available")=>
        $"{cost},{key},{Hex(name)},{Hex(rank)},{Hex(status)}";

    private static void Menu()
    {
        var desk=new TrainerWindow();
        string cooking=Row(80,185,"Кулинария"),other=Row(30,-1,"Не выбран","2","unavailable");
        var raw="2|"+other+"|"+cooking;
        var s=Training(185,[]);
        var town=s.Camp!;
        var npc=town.Shops[0];
        Snapshot Read(string? prompt,ulong? actor=null,int? entry=null)
        {
            var teacher=npc with {Id=actor??npc.Id,Entry=entry??npc.Entry};
            desk.Read(teacher.Id,teacher.Entry,prompt);
            return s with {Camp=town with {Shops=[teacher],Menu=desk.Current,Lessons=desk.Lessons(185)}};
        }
        var observed=Read(raw);
        var action=Buy(observed);
        var row=action.Training!;
        Check(row.Index==2 && row.Token==InventoryEvidence.Token("Кулинария","1") && row.TeachingSpell==null &&
            row.Menu!=null && FieldSafety.Allowed(Read(raw),action),"stable field row");
        var original=observed.Camp!;
        foreach(var altered in new[]{original with {Loaded=false},original with {Menu=null},
            original with {Professions=null},original with {Coins=79},original with {Shops=[]},
            original with {Shops=[npc,npc]},original with {Menu=original.Menu! with {Version=0}},
            original with {Lessons=[row with {Index=1}]},original with {Lessons=[row with {Price=90}]},
            original with {Lessons=[row with {Token=row.Token+1}]},
            original with {Lessons=[row,row with {Index=1}]},original with {Skills=[185]}})
            Check(!FieldSafety.Allowed(observed with {Camp=altered},action),"stale or ambiguous quote");
        Check(!FieldSafety.Allowed(observed with {Combat=true},action),"paid during combat");
        var price=Read("2|"+other+"|"+Row(85,185,"Кулинария"));
        Check(!FieldSafety.Allowed(price,action) && FieldSafety.Allowed(price,Buy(price)),"price change");
        var moved=Read("2|"+cooking+"|"+other);
        Check(!FieldSafety.Allowed(moved,action) && Buy(moved).Training?.Index==1,"row reordered");
        var changed=Read("2|"+Row(31,-1,"Не выбран","2","unavailable")+"|"+cooking);
        Check(!FieldSafety.Allowed(changed,action) && Buy(changed).Training!.Token==row.Token,"other row revised");
        Check(!FieldSafety.Allowed(Read(raw,45),action) && !FieldSafety.Allowed(Read(raw,44,56),action),
            "owner or trainer replaced");
        var before=Read(raw);
        desk.Clear();
        Check(!FieldSafety.Allowed(Read(raw),Buy(before)),"reopened identical menu");
        foreach(string? malformed in new[]{null,"","2|"+cooking,"1|10,185,zz,00,01","1|"+Row(-1,185,"bad"),
            "1|"+Row(80,185,"bad",status:"unavailable")})
            Check(Read(malformed).Camp is {Menu:null,Lessons.Length:0},"partial menu retained");
        var empty=Read("0");
        Check(empty.Camp is {Menu:not null,Lessons.Length:0},"empty versus unavailable");
        Console.WriteLine("M07-04 field-menu position=2->1 price=80->85 other-row,teacher,entry,reopen,partial rejected");
    }

    private static void Weapon()
    {
        var window=new TrainerWindow();
        var lesson=new LocalCourse(77,32,10,100);
        var s=Training(0,[]);
        Snapshot Read(string data)
        {
            window.Read(44,55,data);
            var npc=new LocalNpc(44,55,s.Pos,true,0,window.Courses([lesson]));
            return s with {Local=new(9,500,400,[],[],[npc],44){Trainer=window.Current}};
        }
        string weapon=Row(100,lesson.Spell,"Weapon"),other=Row(60,-1,"Other");
        var original=Read("2|"+other+"|"+weapon);
        var offer=original.Local!.Npcs.Single().Lessons.Single();
        var old=new ActionPlan(Op.StudySkill,"weapon",Id:44,Course:offer);
        Check(FieldSafety.Allowed(original,old) && offer.Index==2,"verified weapon");
        Check(!FieldSafety.Allowed(original with {Local=original.Local with {Trainer=null}},old),
            "weapon version absent");
        var moved=Read("2|"+weapon+"|"+other);
        var updated=Read("2|"+other+"|"+Row(90,lesson.Spell,"Weapon"));
        Check(!FieldSafety.Allowed(moved,old) && !FieldSafety.Allowed(updated,old),"stale weapon order or price");
        Check(FieldSafety.Allowed(updated,old with {Course=updated.Local!.Npcs[0].Lessons.Single()}),
            "fresh weapon discount");
        Check(Read("2|"+weapon+"|"+weapon).Local!.Npcs[0].Lessons.Length==0,"duplicate weapon");
        var forged=offer with {Skill=171};
        var fake=original.Local with {Npcs=[original.Local.Npcs[0] with {Lessons=[forged]}]};
        Check(!FieldSafety.Allowed(original with {Local=fake},old with {Course=forged}),"weapon grants profession");
        Console.WriteLine("M07-04 weapon equal-price reorder,duplicate,missing version,wrong skill rejected, fresh discount accepted");
    }

    private static void Identity()
    {
        int[] book=StudyCatalog.ClassThrough(4);
        var simulated=StudyCatalog.Offers(6,book,[]).Single(l=>l.Token==467);
        StudyPlan Review(Lesson offer)=>StudyPlan.Review(6,1000,book,[],[],null,[offer]);
        var actual=JsonSerializer.Deserialize<Lesson>(JsonSerializer.Serialize(simulated))!;
        Check(actual.TeachingSpell==null && Review(actual).Next==null && Review(simulated).Next!=null,
            "serialized opaque token crossed the catalogue boundary");
        Check(Review(simulated with {Price=150}).Due==250 && Review(simulated with {Price=80}).Due==180,
            "observed class price");
        var collision=Training(0,[],token:467);
        var lesson=Buy(collision);
        Check(FieldSafety.Allowed(collision,lesson) && Review(lesson.Training!).Next==null,"opaque class token");
        Check(!FieldSafety.Allowed(collision with {Camp=collision.Camp! with {KnownLessonTokens=null}},lesson),
            "missing book");
        var unbound=collision with {Camp=collision.Camp! with {Menu=null}};
        var camp=new Camp();
        camp.Dispatched(unbound,new(unbound.Seq,new(Op.VisitTrainer,"open",Id:lesson.Id),"VisitTrainer",1));
        Check(camp.Continue(unbound with {Time=1.3}).Op==Op.Wait &&
            camp.Continue(unbound with {Time=2.3}).Op==Op.Wait && !camp.Answered,"unknown opening accepted");
        foreach(int skill in Secondary.Trades.Keys)
        {
            var secondary=Training(skill,[164,197]);
            Check(FieldSafety.Allowed(secondary,Buy(secondary)),"secondary blocked by primary slots");
        }
        Console.WriteLine("M07 class token collision isolated, class reserve=250/180, secondary=3/3");
    }

    private static void Facts()
    {
        var zero=string.Join(",",new int[18]);
        Check(ProfessionFrame.Gear(zero) is {Length:18} && ProfessionFrame.Gear(zero.Replace('0','?'))==null &&
            ProfessionFrame.Gear("0")==null && CampFrame.ReadCoins("0")==0 && CampFrame.ReadCoins(null)<0 &&
            CampFrame.ReadCoins("?")<0 && CampFrame.ReadCoins("-1")<0,"unknown wallet or equipment");
        var unknown=ProfessionFrame.Observe(null,null,null);
        var empty=ProfessionFrame.Observe([],[],[]);
        Check(unknown.Find(185)?.Known==null && unknown.Book==null && empty.Find(185)?.Known==false &&
            empty.Book is {Length:0} && empty.Find(185)?.Value==null,"unknown vs empty");
        var recipe=new Recipe(11,default,25,33,185,0,0,80,1,false,false,true);
        var known=recipe with {Spell=34,Known=true};
        var facts=ProfessionFrame.Observe([(185,0,75),(171,51,null)],[34],[known,recipe],[6256],[6256],[160426]);
        var field=Training(185,[185]);
        var camp=field.Camp! with {Professions=facts,Stock=new(){[55]=0}};
        var snapshot=JsonSerializer.Deserialize<Snapshot>(JsonSerializer.Serialize(field with {Camp=camp}))!;
        var observed=snapshot.Camp!.Professions!;
        Check(observed.Find(185) is {Known:true,Value:0,Cap:75,Recipes:[34],Available:[33]} &&
            observed.Find(171) is {Known:true,Value:51,Cap:null,Recipes:null,Available:null} &&
            observed is {Tools:[6256],Equipment:[6256],Stations:[160426],Book:[34],Primary:null} &&
            snapshot.Camp.Stock![55]==0 && snapshot.Level==10 && snapshot.Camp.Coins==500,"contract roundtrip");
        Check(ProfessionFrame.Observe([(185,10,75),(185,15,75)],[],null).Find(185)?.Known==null,
            "ambiguous line promoted to known");
        Console.WriteLine("M07 observation 11 primary + 3 secondary, null/false/zero, cap, recipe, tools, gear, station, stock roundtrip");
    }

    private static void Village()
    {
        var spec=VillageProfile.Load().First(v=>v.Level==6);
        var village=spec.Village!;
        var data=new TrialData(spec,new([],[],[],[]),[],AreaIndex.Load(spec.Map));
        var world=new VillageWorld(data);
        var presenter=village.Teachers.Single(n=>n.Value==185);
        var point=data.Stops[Array.IndexOf(village.Residents,presenter.Key)];
        var ui=new Dialog();
        var bag=new Supplies(false,"",0,false,null,0);
        int coins=500,water=10,slots=5;
        Snapshot Read(long seq)
        {
            var town=new CampFrame([],[],coins,[],true);
            world.Observe(point,ui,ref bag,ref town);
            return new(seq,seq*.25,point,Stage.Absent,Stage.Absent,[],ui,Level:spec.Level,Zone:spec.Zone,
                Journal:[],Vitals:new(100,100,[],false,false,false,0,false),Camp:town);
        }
        string? Send(Snapshot state,ActionPlan a)=>world.Dispatch(state,a,ref ui,ref coins,ref water,ref slots);
        var first=Read(1);
        var open=new ActionPlan(Op.VisitTrainer,"cooking",Id:(ulong)presenter.Key);
        Check(Send(first,open)=="VisitTrainer","missing virtual teacher");
        var offer=Read(2);
        var town=offer.Camp!;
        var row=town.Lessons.Single();
        var action=new ActionPlan(Op.Learn,"cooking",Id:open.Id,Training:row);
        var field=Training(185,[]);
        Check(town.Professions is {DruidTrial:true} && town.Professions.Find(185)==field.Camp!.Professions!.Find(185) &&
            FieldSafety.Allowed(offer,action) && FieldSafety.Allowed(field,Buy(field)),"observation parity");
        Check(Send(offer,action with {Training=row with {Price=row.Price-1}})==null && coins==500,
            "virtual adapter accepted a different price");
        Check(Send(offer,action)=="Learn","virtual payment");
        var result=Read(3);
        Check(ServiceEvidence.Confirmed(offer,result,action) && result.Camp!.Professions!.Find(185) is
            {Known:true,Value:1,Cap:null} && result.Camp.Menu!=town.Menu,"virtual skill and new menu");
        Check(Send(result,action)==null && coins==500-row.Price,"old menu bought twice");
        Console.WriteLine($"M07 parity village skill=185 absent->1 cap=unknown price={row.Price} confirmed=1 duplicates=0 "+
            "seconds=0.50 yards=0 Work=0 Reward=0 empty_returns=0 minHP=100 decisionMs=n/a direct_adapter");
    }

    private static void Delayed(int trade)
    {
        var timing=new DecisionTiming();
        var camp=new Camp{KeepVisits=true};
        var ledger=new PendingPayments();
        int submitted=0;
        var original=Training(trade,[]);
        void Dispatch(Snapshot s,ActionPlan a)
        {
            var receipt=new Receipt(s.Seq,a,a.Op.ToString(),s.Time);
            camp.Dispatched(s,receipt);
            ledger.Sent(s,receipt);
            if(a.Op==Op.Learn) submitted++;
            timing.Applied(s,a,a.Op.ToString());
        }
        ActionPlan Step(Snapshot s)=>timing.Decide(camp.FinishVisit,s);
        void Open(Snapshot s)
        {
            Dispatch(s,new(Op.VisitTrainer,"open",Id:s.Camp!.Shops.Single().Id));
            Check(Step(s with {Time=s.Time+.3,Seq=s.Seq+1}).Op==Op.Wait,"no settle");
        }
        Open(original);
        var before=original with {Seq=3,Time=2};
        var command=Step(before);
        Check(command.Op==Op.Learn && FieldSafety.Allowed(before,command),"missing lesson");
        Dispatch(before,command);
        var uncertain=original with {Time=3,Seq=4,Camp=original.Camp! with {Lessons=[]}};
        Check(Step(uncertain).Op==Op.Wait,"retry before debit");
        var charged=uncertain with {Time=4,Seq=5,Camp=uncertain.Camp! with {Coins=420}};
        Check(Step(charged).Op==Op.Wait && !ServiceEvidence.Confirmed(before,charged,command),"debit alone");
        Check(Step(charged with {Time=6,Seq=6}).Op==Op.LeaveService,"unresolved window");
        var other=Training(trade,[],owner:45,token:914);
        other=other with {Time=70,Seq=7,Camp=other.Camp! with {Coins=420}};
        Open(other);
        Check(ledger.Blocked(other,Buy(other)) && Step(other with {Time=71,Seq=9}).Op==Op.LeaveService,
            "second payment after token change");
        var settled=other with {Time=72,Seq=10,Camp=other.Camp! with {
            KnownLessonTokens=trade==0?[command.Training!.Token]:[],Skills=trade==0?[]:[trade],
            Professions=ProfessionFrame.Observe(trade==0?[]:[(trade,1,75)],[],null)}};
        Check(ServiceEvidence.Confirmed(before,settled,command) && !ledger.Blocked(settled,Buy(other)),
            "late book/skill and exact debit");
        Open(settled);
        var next=Step(settled with {Time=73,Seq=12});
        Check(trade==0?next.Op==Op.Learn && next.Training!.Token!=command.Training!.Token:
            next.Op==Op.LeaveService,"reconciliation failed");
        Check(submitted==1,"repeated submission");
        Console.WriteLine($"M07-04 pending trade={trade} paid={submitted} debit={original.Camp!.Coins-settled.Camp!.Coins} "+
            $"duplicates={submitted-1} settled=1 provider_changed=1 "+
            $"seconds=72 yards=0 Work=0 Reward=0 empty_returns=0 minHP=100 {timing.Report()}");
    }

    public static int Run()
    {
        Pilot.UseLocalIndex();
        Preferences();
        Menu();
        Weapon();
        Identity();
        Facts();
        Village();
        Delayed(0);
        Delayed(185);
        return 0;
    }
}
