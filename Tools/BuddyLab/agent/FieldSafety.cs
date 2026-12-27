// A selected row belongs to a single opening of one trainer. Opaque row tokens
// can identify a rank in the observed book but never index a spell catalogue.
internal sealed partial record TrainerMenu
{
    internal bool Owns(ulong id,int entry)=>Version>0 && Owner!=0 && Owner==id && Entry>0 && Entry==entry;

    internal static bool Matches(CampFrame town,ulong owner,Lesson lesson)=>
        town.Menu is {} menu && lesson.Menu==menu &&
        town.Shops.Where(n=>n.Id==owner).Take(2).ToArray() is [{Reach:true} npc] &&
        menu.Owns(owner,npc.Entry) && npc.Trade==lesson.Trade &&
        (npc.Trainer || Secondary.Trades.ContainsKey(npc.Trade)) && Listed(town,lesson);

    private static bool Listed(CampFrame town,Lesson lesson)=>town.Loaded &&
        lesson is {Index:>0,Token:>0,Price:>=0} && !string.IsNullOrWhiteSpace(lesson.Name) &&
        town.Lessons.Contains(lesson) && town.Lessons.Count(l=>l.Index==lesson.Index || l.Token==lesson.Token)==1;

    internal static bool CanVisit(CampFrame town,int skill)
    {
        if(town.Skills is not {} known || skill<=0) return false;
        if(Secondary.Trades.ContainsKey(skill)) return true;
        if(!ProfessionFrame.IsPrimary(skill) || town.Professions is not {} observed ||
            observed.Find(skill)?.Known!=known.Contains(skill)) return false;
        if(known.Contains(skill)) return true;
        if(observed.Skills!.Any(x=>ProfessionFrame.IsPrimary(x.Skill) && x.Known!=known.Contains(x.Skill)))
            return false;
        return ProfessionFrame.Selected(known,observed.Primary).Contains(skill);
    }

    internal static bool MayLearn(CampFrame town,ulong owner,Lesson lesson,int level,bool simulation)
    {
        if(lesson.Price>town.Coins || !Matches(town,owner,lesson)) return false;
        if(lesson.Trade==0)
            return lesson.Rank==null && town.KnownLessonTokens?.Contains(lesson.Token)==false;
        if(!CanVisit(town,lesson.Trade)) return false;
        bool known=town.Skills!.Contains(lesson.Trade);
        var fact=town.Professions?.Find(lesson.Trade);
        if(fact?.Known!=known) return false;
        if(lesson.Rank is {} rank)
            return simulation && ValidRank(level,rank,fact,town.Professions!.Book);
        if(known) return false;
        if(Secondary.Trades.ContainsKey(lesson.Trade)) return lesson.Price<=100;
        return simulation && town.Professions!.DruidTrial && lesson.TeachingSpell is >0 &&
            lesson.TeachingLevel is >=0 && level>=lesson.TeachingLevel;
    }

    private static bool ValidRank(int level,TradeRank rank,ProfessionSkill fact,int[]? book)
    {
        if(rank is not {Required:>=0,Cap:>0,Level:>=0,Learned:>0} || level<rank.Level ||
            book?.Contains(rank.Learned)!=false) return false;
        return fact.Known==true
            ? fact is {Value:int value,Cap:>0} && value>=rank.Required && value<=fact.Cap && fact.Cap<rank.Cap
            : fact.Known==false && fact.Value is null or 0 && fact.Cap is null or 0 && rank.Required==0;
    }

    internal static bool Weapon(LocalFrame state,LocalNpc npc,LocalCourse course)
    {
        if(ProfessionFrame.IsPrimary(course.Skill) || Secondary.Trades.ContainsKey(course.Skill) ||
            state.Menu!=npc.Id || state.Npcs.Count(n=>n.Id==npc.Id)!=1 || !npc.Lessons.Contains(course) ||
            npc.Lessons.Count(row=>row.Skill==course.Skill)!=1) return false;
        return state.Trainer is {} menu && menu==course.Menu && menu.Owns(npc.Id,npc.Entry) &&
            course.Index>0 && npc.Lessons.Count(row=>row.Index==course.Index)==1;
    }
}

// A permit is short-lived and bound to the running character and client.
// The bridge checks it independently of both the launcher and the player.
internal sealed record FieldPermit(int Pid,string Character,long Expires,string Owner,int Level,int Map,int Zone)
{
    internal bool Matches(Snapshot s)=>s.Level==Level && s.Map==Map && s.Zone==Zone && FieldSafety.Eligible(s);
    internal bool Bound(int pid,string name,string? key)=>key is {Length:64} &&
        string.Equals(Owner,key,StringComparison.OrdinalIgnoreCase) && Pid>0 && Pid==pid &&
        !string.IsNullOrWhiteSpace(name) && name==Character;
    internal bool Valid(int pid,string name,string? key,long now)=>Bound(pid,name,key) &&
        Expires>now && Expires<=now+900;
}

internal enum LinkState { Ready, Missing, Changed }

// The link belongs to a single observer. Recovery never creates a controller.
internal sealed class FieldLink
{
    internal const double GraceSeconds=8;
    internal const double ReadBudget=.25;
    // The probe is discarded even on success. Only a new, timely frame can authorize an input.
    internal static bool Late(double elapsed,bool probe)=>!(elapsed>=0 && elapsed<(probe?.9:ReadBudget));
    private double stableSince=double.NaN,lastLoss=double.NegativeInfinity;
    private double settle,strictUntil=double.NegativeInfinity;
    private int advances;
    internal bool CanStartFight(double now)=>Ready && previous!=null && now-changedAt is >=0 and <.5 &&
        (settle==0 || advances>=3 && now-stableSince>=settle);
    private void LostContinuity(double now,bool brief=false)
    {
        // A discarded 250–500 ms poll is still a failed frame. Repeated
        // inventory reads must not permanently renew the five-second ban.
        // A real gap, clock reversal or missing client keeps the longer gate.
        if(!brief && (now-lastLoss<=8 || previous!=null && now-changedAt>1)) strictUntil=now+5;
        settle=now<strictUntil?5:1;
        lastLoss=now;
        stableSince=double.NaN;
        advances=0;
    }
    private double quickUntil;
    internal bool Handoff {get;private set;}
    internal bool QuickCheck(double now)=>!stopped && (!Ready || Handoff) && now<quickUntil;
    // A late inventory scan and an absent client have different retry costs.
    // Only reuse a completed, recent inventory on the next game pulse.
    internal double NextCheck(double now)=>QuickCheck(now) ? now : now+(LongOutage(now) && !confirmed ? .75 : .15);
    internal bool SlowRead(double start,double now,bool complete)
    {
        bool brief=Ready && previous!=null && now-start is >=ReadBudget and <=.5 &&
            start-changedAt is >=0 and <.25 && now-changedAt<.75;
        bool retry=Missing(now,brief);
        // Only reuse slow-changing data from a completed poll for this brief
        // verification. Neither a stale frame nor a cached clock is dispatched.
        if(retry && complete && now-start is >=0 and <=1.2) quickUntil=now+.90;
        return retry;
    }
    private double? lostAt;
    private int? previous;
    private double changedAt;
    private int? windowTick;
    private double windowAt;
    private bool background;
    private bool confirmed,stopped;
    internal bool Confirming=>confirmed && !stopped;
    internal bool Ready=>!stopped && lostAt==null;
    internal bool LongOutage(double now)=>lostAt is double start && now-start>=GraceSeconds;
    internal void Stop(){stopped=true;Handoff=false;}

    internal static LinkState Identity(int pid,ulong owner,int? process,ulong guid)
    {
        if(process is >0 && process!=pid || guid!=0 && guid!=owner) return LinkState.Changed;
        return process is not >0 || guid==0?LinkState.Missing:LinkState.Ready;
    }

    internal bool Missing(double now,bool brief=false)
    {
        LostContinuity(now,brief);
        windowTick=null;
        background=false;
        Handoff=false;
        quickUntil=0;
        lostAt??=now;
        confirmed=false;
        return !stopped;
    }

    internal bool Sample(int tick,double now)
    {
        if(stopped) return false;
        Handoff=false;
        // A blocked poll can outlive the normal retry interval. Only advances
        // close together can confirm the same client after an outage.
        if(confirmed && now-changedAt>1) confirmed=false;
        if(previous==tick)
        {
            if(now-changedAt>1) Missing(now);
            return Ready;
        }
        if(previous!=null && (now-changedAt>=.75 || now<changedAt ||
            tick<previous && !(previous>99999000 && tick<1000))) LostContinuity(now);
        previous=tick;
        changedAt=now;
        if(Ready)
        {
            if(double.IsNaN(stableSince)) stableSince=now;
            advances++;
            return true;
        }
        if(!confirmed) {confirmed=true;return false;}
        if(LongOutage(now)) settle=5;
        stableSince=now;
        advances=1;
        lostAt=null;
        confirmed=false;
        Handoff=true;
        return true;
    }

    private FieldWindow interval;
    // Each image-independent interval needs its own pair of advancing game ticks.
    internal FieldWindow Window(bool minimized,double now,bool telemetry=false)
    {
        var pending=minimized?FieldWindow.MinimizedPending:telemetry?FieldWindow.TelemetryPending:FieldWindow.Normal;
        if(interval!=pending) {windowTick=null;interval=pending;}
        if(pending==FieldWindow.Normal || !Ready || previous==null || now-changedAt is <0 or >=.5)
        {
            windowTick=null;
            background=false;
            return pending;
        }
        if(windowTick==null || now-windowAt>=.5) background=false;
        else if(windowTick!=previous) background=previous>windowTick ||
            windowTick>99999000 && previous<1000;
        windowTick=previous;
        windowAt=changedAt;
        return !background?pending:minimized?FieldWindow.MinimizedReady:FieldWindow.TelemetryReady;
    }
}

// One gate per endpoint and running session. No timers, tickets or
// callbacks can start a worker after Stop. A returned frame must be new.
internal sealed class FieldCamera
{
    internal const double RecoverySeconds=8;
    private double? firstFresh;
    internal bool Verifying {get;private set;}
    private long highWater;
    private double? lostAt;
    internal bool Ready=>lostAt==null;
    internal bool Started {get;private set;}

    internal string? Observe(Vision? frame,double time,bool expired=false,bool background=false)
    {
        if(background && !expired && frame==null)
        {
            firstFresh=lostAt=null;
            Verifying=false;
            Started=true;
            return null;
        }
        if(frame!=null && frame.Frames<highWater) return "F3.1 · нарушен порядок кадров";
        if(lostAt is double start)
        {
            if(time-start>=(!Started?2.5:RecoverySeconds)) Verifying=true;
        }
        bool advanced=frame!=null && frame.Frames>highWater;
        if(advanced) highWater=frame!.Frames;
        if(expired || !FieldSafety.Fresh(frame))
        {
            firstFresh=null;
            lostAt??=time;
            return null;
        }
        if(!Ready && !advanced) return null;
        // Keep the same worker in a passive hold on a long image-only outage.
        // Two distinct timely captures must arrive together before replanning.
        if(Verifying && (firstFresh==null || time-firstFresh.Value>.5))
        {
            firstFresh=time;
            return null;
        }
        firstFresh=null;
        Verifying=false;
        lostAt=null;
        Started=true;
        return null;
    }
}

internal sealed class FieldSafety
{
    private readonly FieldCamera camera=new();
    private long backgroundSeq;
    internal static bool Background(Snapshot s)=>s.Window is FieldWindow.MinimizedReady or FieldWindow.TelemetryReady &&
        s.HealthPoints>0 && s.Completed!=null && s.Sources!=null && s.Work!=null &&
        s.Units.Length<=256 && Eligible(s);
    internal long StartedSeq {get;private set;}
    internal void ConfirmStart(Answer answer,Receipt receipt)
    {
        // current.json is throttled. Carry a successful dispatch across later
        // dropped frames, only for the lifetime of this field permit.
        if(StartedSeq==0 && answer.Seq==receipt.Seq && (Fresh(answer.View) ||
            backgroundSeq>0 && backgroundSeq==answer.Seq && !Drop) &&
            answer.Advice!=null && (receipt.Issued || receipt.Effect is "idle" or "following" or "walk"))
            StartedSeq=answer.Seq;
    }
    internal bool Drop {get;private set;}
    private bool telemetryActive,campReady;
    // A newly armed worker cannot inherit the previous worker's camera state.
    // It can establish a clock-only start at a verified, stationary shelter.
    internal bool NeedsTelemetry=>(StartedSeq>0 || campReady) && camera.Verifying;
    internal bool CameraHold=>camera.Verifying && !telemetryActive;
    internal bool AwaitingImage=>(!camera.Started || !camera.Ready) && !telemetryActive;
    internal void Suspend(double elapsed)
    {
        // Before the first usable frame the worker may still be loading.
        // Only an actual reply can establish an initial image outage.
        // Once started, a client handoff always invalidates the last image.
        telemetryActive=campReady=false;
        if(camera.Started) camera.Observe(null,elapsed);
    }

    internal static bool Eligible(Snapshot s)=>s is {Level:>0,Dead:false,Hp:>0,Blocked:false} &&
        s.Journal!=null && s.Vitals!=null && Pilot.LocalPoint(s.Map,s.Pos);

    internal static bool AcceptTicket(bool local,string name)=>local
        ? name is "stop" or "close" or "f31" or "shelter" : name!="f31";

    internal static bool AtCamp(Snapshot s)=>s.Camp?.Shops is {Length:>=2} shops &&
        shops.Any(v=>(v.Vendor || v.Inn || v.Trainer) && v.Pos.Distance(s.Pos)<24);
    internal static bool CanPark(Snapshot s)=>s.Ui.Pane==Pane.None && !s.Casting && s.Travel?.Taxi?.Flying!=true &&
        s.Bag is not ({Eating:true} or {Drinking:true}) && s.Camp?.Kitchen is not {Open:true,Owned:true} &&
        s.Medicine is not {Open:true} and not {Applying:true};
    internal static bool Parked(Snapshot s)=>CanPark(s) && s.Calm && !s.Moving && s.Hp>=90 && s.Mana>=75 &&
        s.Travel is not ({Swimming:true} or {Grounded:false}) && AtCamp(s);

    internal static string Endpoint(string lab,string? executable,string? realm)
    {
        if(string.IsNullOrWhiteSpace(executable) || string.IsNullOrWhiteSpace(realm)) return "";
        bool local=realm.Trim()=="BuddyLab Local";
        var path=System.IO.Path.GetFullPath(local?"clients/wow335a/Wow.exe":"../../Wow.exe",lab);
        return string.Equals(path,executable,StringComparison.OrdinalIgnoreCase)?local?"lab":"external":"";
    }

    internal static bool Fresh(Vision? view)=>view is {Frames:>=2,AgeMs:>=0 and <250};

    internal static double ImageAge(Vision image,double transit,long now)=>
        image.CapturedAt==0?image.AgeMs+transit:
        image.CapturedAt<0 || image.CapturedAt>now?double.PositiveInfinity:
        Math.Max(image.AgeMs,System.Diagnostics.Stopwatch.GetElapsedTime(image.CapturedAt,now).TotalMilliseconds);

    // Defense remains available while waiting for independently verified telemetry.
    internal static bool Defending(Snapshot s)=>Eligible(s) && s.Units.Length<=256 &&
        s.Bag?.BindPrompt!=true && (s.Combat || s.Units.Any(u=>u.Id!=0 && u.Attacker && !u.Dead));

    // 3365 opens an object. 8690 is Hearthstone. Require the observed fishing
    // spell as well as its family, never a guessed cast or a combat heal.
    internal static bool PeacefulCast(Snapshot s,int spell)=>
        spell is 3365 or 8690 ||
        spell is 7620 or 7731 or 7732 or 18248 or 33095 or 51294 && s.Fishing?.Spell==spell;

    internal static bool CanCancel(Snapshot s,int spell)
    {
        if(!s.Casting || spell<=0 || s.Vitals is not {Stunned:false} v || v.CastingId!=spell ||
            s.Dead || s.Blocked || s.Bag?.BindPrompt==true ||
            !s.Combat && !s.Units.Any(u=>!u.Dead && u.Attacker && u.Id!=0)) return false;
        var known=v.Skills.FirstOrDefault(k=>k.Rank==spell);
        if(known!=null) return known.Base==5176 &&
            (s.Hp<80 || s.Units.Count(u=>u.Attacker && !u.Dead)>1);
        return PeacefulCast(s,spell);
    }

    internal static bool InGroupCombat(Snapshot s)
    {
        ulong first=0;
        foreach(var u in s.Units)
        {
            if(!u.Attacker || u.Dead || u.Id==0) continue;
            if(first==0) first=u.Id;
            else if(first!=u.Id) return true;
        }
        return false;
    }

    internal static bool SelfHeal(Snapshot s,int spell)=>spell switch
    {
        774=>s.Vitals is {Hot:false} && (s.Hp<85 || InGroupCombat(s)),
        5185 or 8936=>s.Hp<85,
        _=>false
    };

    internal static bool RecoveryExit(Snapshot s)=>s.LinkRecovering && s.HealthPoints>0 &&
        s.Window is FieldWindow.TelemetryPending or FieldWindow.MinimizedPending &&
        s.Travel is {Grounded:true,Swimming:false} && s.Vitals is {Rooted:false,Stunned:false} &&
        !s.Casting && s.Units.Any(u=>u.Id!=0 && u.Attacker && !u.Dead);

    internal static bool DefenseAllowed(Snapshot s,ActionPlan a)
    {
        if(!Defending(s) || !Allowed(s,a) || a.Forecast!=null || a.GuardedSource!=0 ||
            a.JumpExit!=null || a.Item!=0 || a.Node!=0) return false;
        if(a.Point!=null) return a is {Op:Op.Escape,Id:0,TrailOrigin:null} && RecoveryExit(s);
        if(a.Op is Op.Wait or Op.Halt or Op.Dismount) return true;
        var v=s.Vitals!;
        var skill=v.Skills.FirstOrDefault(k=>k.Rank==a.Spell);
        if(a.Op==Op.CancelCast) return s.Hp<80 || PeacefulCast(s,a.Spell);
        if(s.Casting || v.Stunned || s.Moving && !(a.Op==Op.Heal && skill?.Base==774)) return false;
        if(a.Op is Op.Cast or Op.Heal or Op.Stomp && (v.Silenced || v.Gcd ||
            skill is not {Ready:true,Cost:>=0} || skill.Cost>v.Mana)) return false;
        if(a.Op==Op.Heal) return a.Id==0 && skill!=null && SelfHeal(s,skill.Base);
        if(a.Op==Op.Stomp) return a.Id==0 && s.CanStomp;
        var attacker=s.Units.FirstOrDefault(u=>u.Id!=0 && u.Id==a.Id && u.Attacker && !u.Dead);
        if(attacker==null || !CombatPane(s,a)) return false;
        return a.Op switch
        {
            Op.Focus=>true,
            Op.Melee=>attacker.Melee,
            Op.Cast=>attacker.Sight && skill!.InRange(s.Pos.Distance(attacker.Pos)),
            _=>false
        };
    }

    internal bool WarmupDrop(double elapsed,double ageMs)=>!camera.Started && elapsed<=7 && ageMs>250;

    internal static string? InterruptedStop(Snapshot sent,Answer reply)
    {
        if(reply.Seq!=sent.Seq || reply.Action==null) return "interrupted worker reply missing or out of order";
        if(reply.Action.Op is not (Op.Stop or Op.Done)) return null;
        return string.IsNullOrWhiteSpace(reply.Action.Reason)?"interrupted worker stopped":reply.Action.Reason;
    }

    internal string? Reject(Snapshot sent,Answer reply,double elapsed,double ageMs)
    {
        Drop=false;
        telemetryActive=false;
        backgroundSeq=0;
        if(reply.Seq!=sent.Seq || reply.Action==null) return "out-of-order reply";
        if(reply.Action.Op is Op.Stop or Op.Done) return reply.Action.Reason??"planner stopped";
        if(WarmupDrop(elapsed,ageMs) && camera.Ready) {Drop=true;return null;}
        bool late=ageMs is not (>=0 and <250);
        campReady=!late && StartedSeq==0 && Eligible(sent) && Parked(sent);
        bool expired=late || reply.View is { } image &&
            !(ImageAge(image,ageMs,System.Diagnostics.Stopwatch.GetTimestamp())<250);
        bool background=sent.Window==FieldWindow.MinimizedReady && reply.Capture?.State=="minimized" &&
            reply.View==null && Background(sent);
        // A probe is for camera recovery only. Never use its pixels to plan the
        // telemetry command, and never let a worker grant its own fallback.
        telemetryActive=!late && NeedsTelemetry && sent.Window==FieldWindow.TelemetryReady &&
            reply.Capture?.State=="telemetry" && Background(sent);
        if(sent.Window!=FieldWindow.Normal && !background && !telemetryActive) expired=true;
        var failure=camera.Observe(reply.View,elapsed,expired,background);
        if(failure!=null) return failure;
        if(reply.Action.TelemetryDefense)
        {
            Drop=!camera.Started && StartedSeq==0 || late || !DefenseAllowed(sent,reply.Action);
            return null;
        }
        Drop=!camera.Ready && !telemetryActive;
        if(Drop) return null;
        if(background || telemetryActive) backgroundSeq=sent.Seq;
        if(Allowed(sent,reply.Action)) return null;
        if(PatrolVeto(sent,reply.Action))
        {
            Drop=true;
            return null;
        }
        return "action outside field profile";
    }

    // Classification only. A forecast veto discards the whole action and
    // cancels movement. Only a new snapshot can authorize a different step.
    internal static bool PatrolVeto(Snapshot s,ActionPlan action)=>
        s.ForecastPositions is {Count:>0} && action.Op is Op.Walk or Op.Cast or Op.Interact &&
        !Allowed(s,action) && Allowed(s with {ForecastPositions=null},action);

    internal static bool Landing(Snapshot s,ActionPlan a)=>a.Op==Op.Walk && a.JumpExit is { } exit &&
        a.Point is { } step && s.Calm && s.Hp>=80 && !s.Casting && s.Travel is {Active:false,Grounded:true} &&
        Pilot.LocalPoint(s.Map,exit) && exit.Flat(s.Pos)>=6 && exit.Distance(s.Pos)<=13.5f &&
        Math.Abs(exit.Z-s.Pos.Z)<=.95f && Passage.Clearance(step,s.Pos,exit)<=1.45f && !Passage.Unsafe(s,exit);

    private static bool Weapon(Snapshot s,ActionPlan a)
    {
        if(!s.Calm || s.Moving || s.Casting || s.Local is not {City:>0} frame || a.Id==0 ||
            frame.Npcs.FirstOrDefault(n=>n.Id==a.Id && n.Reach && n.Node==0) is not { } npc ||
            npc.Pos.Distance(s.Pos)>5) return false;
        if(a.Op==Op.VisitMaster) return frame.Menu==0 && s.Ui.Pane is Pane.None or Pane.Gossip;
        if(s.Ui.Pane!=Pane.Trainer || frame.Menu!=a.Id) return false;
        return a.Op==Op.LeaveMaster || frame.Trainer!=null && a.Course is {Cost:>=0} c && s.Level>=c.Level &&
            frame.Reserve>=0 && (long)c.Cost+frame.Reserve<=frame.Coins &&
            !frame.Skills.Contains(c.Skill) && TrainerMenu.Weapon(frame,npc,c);
    }

    private static bool Service(Snapshot s,ActionPlan a,bool simulation)
    {
        if(!s.Calm || s.Moving || s.Casting || s.Camp is not { } c) return false;
        if(a.Op is Op.StudyRecipe or Op.InspectBook)
            return s.Ui.Pane==Pane.None && a.Book is { } book && book.Item==a.Item && c.Recipes?.Contains(book)==true;
        if(a.Op==Op.EquipBag)
            return !s.Guarding && !s.Returning && s.Ui.Pane==Pane.None && a.Pouch is {CanEquip:true} bag &&
                bag.Item==a.Item && bag==c.Pouch;
        if(a.Id==0 || c.Shops.FirstOrDefault(x=>x.Id==a.Id && x.Reach) is not { } shop) return false;
        bool teacher=shop.Trade==0?shop.Trainer:Secondary.Trades.ContainsKey(shop.Trade) ||
            simulation && shop.Trainer && TrainerMenu.CanVisit(c,shop.Trade);
        bool market=shop.Vendor && s.Ui.Pane==Pane.Merchant && c.Loaded;
        return a.Op switch
        {
            Op.VisitVendor=>shop.Vendor && s.Ui.Pane==Pane.None,
            Op.VisitTrainer=>teacher && s.Ui.Pane==Pane.None,
            Op.VisitInn=>shop.Inn && s.Ui.Pane==Pane.None,
            Op.ConfirmHome=>shop.Inn && s.Bag?.BindPrompt==true,
            Op.ChooseService=>s.Ui.Pane==Pane.Gossip && !s.Ui.Greeting,
            Op.LeaveService=>s.Ui.Pane is Pane.Gossip or Pane.Trainer or Pane.Merchant,
            Op.Learn=>teacher && s.Ui.Pane==Pane.Trainer && a.Training is {} lesson &&
                TrainerMenu.MayLearn(c,a.Id,lesson,s.Level,simulation),
            Op.BuyRecipe=>market && a.Book is {Price:>0} r && r.Item==a.Item && r.Price<=c.Coins && c.Recipes?.Contains(r)==true,
            Op.BuyBag=>market && a.Pouch is { } pouch && pouch==c.Pouch && pouch.Item==a.Item && pouch.CanBuy(s),
            Op.Sell=>market && a.Sale is {Count:>0,Guid:>0} j && j.Item==a.Item && c.Junk.Contains(j) &&
                s.Work?.Any(w=>w.Item==j.Item)!=true,
            Op.StockWater=>market && a.Pack is { } p && p.Item==a.Item && p.Fits(s) && c.Water?.Contains(p)==true,
            _=>false
        };
    }

    internal static bool CacheClear(Snapshot s,Resource site)=>site.Cache && !s.Combat &&
        !s.Guarding && !s.Returning && !s.Parking && !s.LinkRecovering && s.Hp>=85 &&
        !Passage.Unsafe(s,site.Pos) && !s.Units.Any(u=>!u.Dead && (u.Attacker ||
            u.Hostile && Math.Min(u.Pos.Flat(site.Pos),s.Ahead(u).Flat(site.Pos))<Passage.Buffer(u)+2));

    internal static bool Guarded(Snapshot s,int quest,ulong id,Actor mob)
    {
        if(id==0 || quest<0 || s.Guarding || s.Returning || s.Parking || s.Work==null) return false;
        if(quest==0)
            return s.CarefulHunt && s.Slots>1 && s.Hp>=90 && s.Mana>=85 && !s.MissingBuff &&
                s.Resources?.FirstOrDefault(r=>r.Id==id) is {Cache:true} cache &&
                cache.Pos.Distance(s.Pos)<=45 && Passage.Screens(s,mob,cache.Pos);
        if(s.Sources?.FirstOrDefault(x=>x.Id==id) is {Reach:false} source)
            return (source.Available && s.CanAccept(quest) || source.TurnIn && s.CanTurnIn(quest)) &&
                Passage.Screens(s,mob,source.Pos);
        return s.CarefulHunt && !s.Parking && s.Slots>=2 && !s.CanTurnIn(quest) &&
            s.Resources?.FirstOrDefault(r=>r.Id==id) is {Cache:false} node &&
            s.Wants(quest,node.Entry,true) && Passage.GuardsPath(s,mob,node.Pos);
    }

    internal static bool ResourceGuard(Snapshot s,ulong id)=>id!=0 &&
        s.Resources?.Any(r=>r.Id==id && !r.Cache)==true;

    private static bool GuardReady(Snapshot s,ulong source,Actor mob)=>ResourceGuard(s,source)
        ?s.CanEngage(mob,true,true):s.CanEngage(mob,true) && s.Neighbors(mob)==0;

    // The same body, source and objective must still justify both the stride
    // and the spell. A training journey can identify its own target only.
    private static bool Purpose(Snapshot s,ActionPlan a,Actor mob,ulong journeyTarget)
    {
        if(a.LootGuard!=0 && (s.Slots<2 || !s.Units.Any(u=>u.Id==a.LootGuard &&
            u.Dead && u.OwnLoot && (a.RoadEnd==null || u.Pos==a.RoadEnd) &&
            Math.Min(Passage.Clearance(mob.Pos,s.Pos,u.Pos),Passage.Clearance(s.Ahead(mob),s.Pos,u.Pos))<Passage.Buffer(mob)))) return false;
        if(a.RoadEnd is Point end)
            return a.Quest==0 && !a.ExperiencePull && a.GuardedSource==0 && Passage.RoadCandidate(s,mob,end);
        if(a.GuardedSource!=0)
            return !a.ExperiencePull && !a.HuntApproach && a.LootGuard==0 && Guarded(s,a.Quest,a.GuardedSource,mob);
        if(a.ExperiencePull || a.HuntApproach && a.Quest==0)
            return a.Quest==0 && !s.Objective(mob) && s.ExperienceCandidate(mob,approach:a.Op==Op.Walk);
        return s.Wants(a.Quest,mob.Entry) || journeyTarget==mob.Id;
    }

    private static bool Approach(Snapshot s,ActionPlan a,Actor mob,Point at)
    {
        if(a.GuardedSource==0)
            return a.HuntApproach && s.CanPosition(mob,a.RoadEnd) && !Passage.Unsafe(s,at) &&
                (a.RoadEnd==null || at.Distance(mob.Pos)<=s.OpeningRange && at.Flat(mob.Pos)<s.Pos.Flat(mob.Pos));
        // Only a final firing position can enter a verified sentry's buffer.
        if(a.JumpExit!=null || !GuardReady(s,a.GuardedSource,mob) || Passage.Unsafe(s,at,mob.Id)) return false;
        var there=s with {Pos=at};
        float clearance=Math.Min(Passage.Clearance(mob.Pos,s.Pos,at),Passage.Clearance(s.Ahead(mob),s.Pos,at));
        return clearance>=mob.Aggro+5 && GuardReady(there,a.GuardedSource,mob) &&
            (there.GuardInRange(mob) || !s.GuardInRange(mob) && !Passage.Unsafe(s,at));
    }

    // A fresh frame is mandatory even after a successful approach. A positive
    // stride verdict is never a lease to fire. Defense has its own permission.
    internal static PullAdmission Admission(Snapshot s,ActionPlan a,ulong journeyTarget=0)
    {
        if(s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead)) return PullAdmission.Defend;
        if(s.Work==null || s.Journal==null || s.LinkRecovering || s.Vitals is not {Max:>0,MaxHealth:>0} v ||
            a.Id==0 || s.Units.FirstOrDefault(u=>u.Id==a.Id) is not {Level:>0,Health:>0} mob)
            return PullAdmission.Missing;
        if(s.Blocked || s.Dead || s.Guarding || s.Returning || s.Parking || s.Ui.Pane!=Pane.None ||
            !TravelState.Allowed(s,a) || s.Bag?.BindPrompt==true || mob.Dead || !mob.Free)
            return PullAdmission.Unavailable;
        // A neutral creature can be observed or isolated by a safe stride.
        // CanPosition and the entire projected aggro corridor still apply.
        // A visible target needs zero helpers at the proposed firing point.
        bool scouting=a is {Op:Op.Walk,HuntApproach:true,Quest:>0,GuardedSource:0,RoadEnd:null,LootGuard:0,Point:Point atGoal} &&
            !mob.Hostile && (!mob.Sight || (s with {Pos=atGoal}).Neighbors(mob)==0);
        if(mob.Elite || !scouting && s.Neighbors(mob)!=(a.Forecast?.Plan==null?0:1)) return PullAdmission.Threat;
        if(!Purpose(s,a,mob,journeyTarget)) return PullAdmission.Purpose;
        if(a.Op==Op.Walk)
            return a.Forecast==null && a.Point is Point at && at.Distance(s.Pos)<=13.5f && Pilot.Inside(s.Map,at) &&
                Approach(s,a,mob,at)?PullAdmission.Approach:PullAdmission.Threat;
        if(a.Op!=Op.Cast || a.Forecast is not {} f ||
            v.Skills.FirstOrDefault(k=>k.Rank==a.Spell && k.Base is 5176 or 8921) is not {} skill)
            return PullAdmission.Missing;
        if(!mob.Sight || s.Moving || DecisionV2.Unavailable(skill,v,s)!=null ||
            !skill.InRange(mob.Pos.Distance(s.Pos),a.GuardedSource==0) ||
            a.GuardedSource!=0 && !s.GuardInRange(mob) ||
            a.RoadEnd!=null && mob.Pos.Distance(s.Pos)>s.OpeningRange)
            return PullAdmission.Unavailable;
        var verdict=f.Validate(s,mob);
        if(verdict!=PullAdmission.Open) return verdict;
        bool ready=f.Plan is {} plan ? plan.Allows(s,mob,a) :
            s.CanEngage(mob,a.GuardedSource!=0,ResourceGuard(s,a.GuardedSource),a.RoadEnd);
        return ready ? PullAdmission.Open : PullAdmission.Threat;
    }

    internal static bool ClearWalk(Snapshot s,ActionPlan a,Point at)=>
        a.HuntApproach || a.GuardedSource!=0 || a.LootGuard!=0 || a.RoadEnd!=null
            ? a.Point==at && Admission(s,a)==PullAdmission.Approach
            : !Passage.Unsafe(s,at,margin:s.LinkRecovering?5:0);

    internal static bool Opening(Snapshot s,ActionPlan a)=>Admission(s,a)==PullAdmission.Open;

    // Shared by Player and Bridge. Always test once more against a newer
    // snapshot before execution, including the target and dialog identity.
    // Revalidate withdrawal against the fresh frame even when the planning
    // frame had an attacker that is no longer visible.
    internal static bool EscapeStep(Snapshot s,ActionPlan action,Point step)=>
        action.TrailOrigin is Point origin
            ? action.Op==Op.Escape && action.Id==0 && s.SafeTrailEscape(step,origin)
            : s.SafeEscape(step);

    // No interaction or trade is dispatched during defense. Unrecognized UI
    // and bind prompts remain under manual control.
    internal static bool CombatPane(Snapshot s,ActionPlan action)=>
        !s.Blocked && !s.Dead && s.Hp>0 && s.Bag?.BindPrompt!=true &&
        (s.Ui.Pane==Pane.None ||
         s.Ui.Pane is Pane.Gossip or Pane.Offer or Pane.Progress or Pane.Reward or Pane.Loot or Pane.Merchant or Pane.Trainer &&
         action.Op is Op.Cast or Op.Melee or Op.Focus or Op.Escape or Op.Kite &&
         (s.Units.Any(u=>u.Attacker && !u.Dead && u.Id!=0 && (action.Op==Op.Escape || u.Id==action.Id)) ||
          action is {Op:Op.Escape,TrailOrigin:not null,Point:Point exit} && EscapeStep(s,action,exit)));

    // One checked stride toward an already engaged opponent. Ordinary Walk
    // is still prohibited in combat. Check the live attacker and patrols again.
    private static bool Closing(Snapshot s,ActionPlan a,Point to)
    {
        if(!s.Combat || s.Hp<70 || s.Casting || s.Ui.Pane!=Pane.None || s.Bag?.BindPrompt==true ||
            s.Vitals is not {Rooted:false,Stunned:false,Silenced:false} v ||
            s.Travel is {Swimming:true} or {Grounded:false} || a.Id==0 || !Pilot.Inside(s.Map,to) ||
            s.Pos.Distance(to) is <1 or >10.5f || s.Units.Any(u=>!u.Dead && u.Attacker && u.Id!=a.Id) ||
            s.Units.FirstOrDefault(u=>u.Id==a.Id) is not
                {Attacker:true,Dead:false,Elite:false,Sight:true,Melee:false} foe ||
            foe.Level>s.Level+Snapshot.QuestLevelGap ||
            v.Skills.FirstOrDefault(k=>k.Rank==a.Spell && k.Base is 5176 or 8921) is not {Ready:true,Range:>0} skill ||
            skill.Cost>v.Mana || Passage.Unsafe(s,to,a.Id)) return false;
        float distance=s.Pos.Distance(foe.Pos);
        return distance>skill.Range && distance<=skill.Range+8 && skill.InRange(to.Distance(foe.Pos)) &&
            to.Distance(foe.Pos)>=skill.Range-4 && Math.Abs(to.Z-s.Pos.Z)<=to.Flat(s.Pos)*.45f &&
            !(s.Motion is {State:"blocked" or "stalled"} motion && motion.Requested.Flat(to)<.6f);
    }

    // These stacks have already passed the adapter's protected-item,
    // quest, equipment, food and profession filters. Compare whole stacks.
    internal static Junk? CheapestTrash(Snapshot s)
    {
        if(s.Camp is not { } camp || s.Bag is not { } bag || s.Work==null) return null;
        return camp.Junk.Where(j=>j is {Guid:>0,Item:>0,Quality:0,Kind:"junk",Price:>0,Count:>0,Bag:>=0 and <=4,Slot:>0} &&
            j.Item!=6948 && !WaterPack.Standard(j.Item) && !FieldKitchenSafety.Staple(j.Item) &&
            j.Item!=bag.Wear?.Item && j.Item!=bag.Drink && j.Item!=bag.Food && j.Item!=bag.Weapon &&
            j.Item!=bag.Chest && bag.Equipped?.Contains(j.Item)!=true && j.Item!=camp.Kitchen?.Food &&
            j.Item!=camp.Pouch?.Item && camp.Ingredients?.Contains(j.Item)!=true && !s.Work.Any(w=>w.Item==j.Item))
            .OrderBy(j=>(long)j.Price*j.Count).ThenBy(j=>j.Guid).FirstOrDefault();
    }

    // An open loot pane is not a lease on the original unit. Resource
    // containers have no Actor and keep the existing gather/readback path.
    internal static bool BodyAccess(Snapshot s,Actor body)=>!s.LinkRecovering && !s.Casting &&
        s.CanLoot(body) && !Passage.Unsafe(s,s.Pos);

    internal static bool ObjectAccess(Snapshot s)=>!s.LinkRecovering && !s.Casting && !Passage.Unsafe(s,s.Pos);

    private static bool OwnWindow(Snapshot s,ActionPlan action)
    {
        if(!ObjectAccess(s)) return false;
        var actor=s.Units.FirstOrDefault(u=>u.Id==action.Id);
        return actor==null ? action.Identity?.Life==null : BodyAccess(s,actor);
    }

    internal static int QuestLoot(Snapshot s)=>s.Ui is {Pane:Pane.Loot,LootId:>0,LootItems:{Length:>0} ids} &&
        s.Work!=null ? s.Work.FirstOrDefault(w=>w.Item>0 && w.Current<w.Need &&
            s.Status(w.Quest)==Stage.Active && ids.Contains(w.Item))?.Item??0 : 0;

    internal static bool CanCraft(Snapshot s,MedicalStock m)=>m.Open && m.CanTrain && m.Row>0 &&
        MedicalStock.ClothFor(m.Recipe)==m.Cloth && m.Cloth>0 && m.Material>=m.Required && m.Required is 1 or 2 &&
        m.Owned<20 && s.Work!=null && !s.Work.Any(w=>w.Item==m.Cloth) &&
        s.Camp?.Skills?.Contains(129)==true && s.Slots>=2 && s.Calm && s.Hp>=90 && s.Mana>=75 &&
        !s.Moving && !s.Returning && !s.Guarding && !s.Parking && !s.LocalLoot;

    private static bool MedicalAction(Snapshot s,ActionPlan a,bool danger)
    {
        if(a.Op is Op.OpenAid or Op.MakeBandage && a.DeferredBodies is {Length:>0 and <=32})
            s=s with {DeferredLoot=a.DeferredBodies};
        if(s.Medicine is not {} m || s.LinkRecovering || s.Casting || s.Blocked || s.Vitals is not {Stunned:false} ||
            s.Bag?.BindPrompt==true || s.Ui.Pane!=Pane.None || s.Travel is {Active:true} or {Summoning:true} or {Swimming:true}) return false;
        if(a.Op==Op.Potion) return danger && s.Hp<=38 && m.PotionReady && m.Potions>0 &&
            a.Item==m.Potion && MedicalStock.PotionsByGrade.Contains(a.Item) && !s.WorkItem(a.Item);
        if(danger) return false;
        if(a.Op==Op.CloseAid) return m.Open;
        if(!s.Calm || s.Moving || s.Guarding || s.Returning || s.Parking || s.Vitals.Gcd || m.Applying ||
            s.Bag is not {Drinking:false,Eating:false} || s.Camp?.Kitchen?.Open==true) return false;
        return a.Op switch
        {
            Op.Bandage=>!m.Open && s.Hp is >=40 and <=72 && s.Mana<45 && !m.RecentlyTreated &&
                m.Bandages>0 && a.Item==m.Bandage && MedicalStock.ClothFor(a.Item)>0 && !s.WorkItem(a.Item),
            Op.OpenAid=>!m.Open && m.Material>0 && m.Cloth>0 && !s.WorkItem(m.Cloth) &&
                m.Bandages<20 && s.Work!=null && s.Slots>=2 && s.Hp>=90 && s.Mana>=75 && s.Camp?.Skills?.Contains(129)==true &&
                !s.LocalLoot && s.Sources?.Any(x=>x.Reach && x.TurnIn)!=true,
            Op.MakeBandage=>a.Item==m.Recipe && CanCraft(s,m),
            _=>false
        };
    }

    internal static bool Allowed(Snapshot s,ActionPlan action)=>Allowed(s,action,simulation:false);

    internal static bool Allowed(Snapshot s,ActionPlan action,bool simulation)
    {
        if(action.Op is Op.Stop or Op.Done or Op.Halt or Op.Wait) return true;
        if(!Eligible(s) || action.JumpExit!=null && !Landing(s,action) || !TravelState.Allowed(s,action)) return false;
        if(action.Trade!=null) return simulation && TradeEvidence.Allowed(s,action);
        if(action.DeferredOffer && (action.Op is not (Op.SelectOffer or Op.Accept) ||
            s.Journal==null || s.Completed==null || s.Slots<2 || s.Moving || s.Casting ||
            s.Returning || s.Parking || s.Guarding || s.LinkRecovering || Passage.Unsafe(s,s.Pos))) return false;
        bool danger=s.Combat || s.Units.Any(u=>u.Attacker && !u.Dead);
        bool attacker=action.Id!=0 && s.Units.Any(u=>u.Id==action.Id && u.Attacker && !u.Dead);
        int? spell=s.Vitals?.Skills.FirstOrDefault(k=>k.Rank==action.Spell)?.Base;
        bool step=action.Point is { } point && point.Distance(s.Pos)<=13.5f && Pilot.LocalPoint(s.Map,point);
        return action.Op switch
        {
            Op.Potion or Op.Bandage or Op.OpenAid or Op.MakeBandage or Op.CloseAid=>MedicalAction(s,action,danger),
            Op.MergeWater=>!danger && !s.Casting && !s.Moving && !s.LinkRecovering &&
                s.Bag is {Drinking:false,Eating:false,BindPrompt:false} && action.Merge is {Fits:true} move &&
                s.Camp?.Merge==move && (s.Ui.Pane==Pane.None && action.Id==0 ||
                    s.Ui.Pane==Pane.Loot && s.Ui.LootId==action.Id && action.Id!=0),
            Op.MakeRoom=>!danger && !s.Casting && !s.Moving && !s.LinkRecovering && s.Hp>=60 &&
                s.Bag is {Drinking:false,Eating:false,BindPrompt:false} && s.Camp?.Merge==null &&
                s.Slots==0 && action.Id!=0 && action.Id==s.Ui.LootId && action.Item>0 && action.Item==QuestLoot(s) &&
                action.Sale!=null && action.Sale==CheapestTrash(s),
            Op.Mount or Op.TravelForm or Op.Dismount or Op.OpenFlight or Op.TakeFlight or Op.CloseFlight=>true,
            Op.VisitMaster or Op.StudySkill or Op.LeaveMaster=>Weapon(s,action),
            Op.Fish or Op.Reel=>s.Calm && !s.Returning && !s.Guarding && s.Ui.Pane==Pane.None && s.Slots>=3 &&
                !s.Moving && s.Fishing is {Spell:>0} fish && s.Travel is {Outdoors:true,Grounded:true,Swimming:false} &&
                (action.Op==Op.Fish ? fish.Bobber==0 && action.Spell==fish.Spell && s.Vitals?.Gcd==false &&
                    !s.Casting && s.Hp>=90 && s.Camp?.Skills?.Contains(356)==true :
                    fish.Bobber!=0 && action.Id==fish.Bobber && fish.Bite),
            Op.UseQuestItem=>!danger && !s.Guarding && !s.Returning && s.Ui.Pane==Pane.None && !s.Moving &&
                !s.Casting && s.Vitals?.Gcd==false && Pilot.ItemUses.Any(t=>t.Quest==action.Quest && t.Item==action.Item &&
                    t.Spell==action.Spell && s.ItemReady(t) && s.Units.Any(u=>u.Id==action.Id && u.Entry==t.Target &&
                        u.Sight && !u.Hostile && !u.Dead && u.Pos.Distance(s.Pos)<=t.Range && !Passage.Unsafe(s,u.Pos))),
            Op.VisitVendor or Op.VisitTrainer or Op.VisitInn or Op.ConfirmHome or Op.ChooseService or Op.LeaveService or
                Op.BuyBag or Op.EquipBag or Op.Sell or Op.Learn or Op.StockWater or Op.BuyRecipe or Op.InspectBook or Op.StudyRecipe=>Service(s,action,simulation),
                Op.Equip=>s.Calm && s.Ui.Pane==Pane.None && action.Item>0 && s.Bag?.Wear?.Item==action.Item,
                Op.Hearth=>s.Calm && !HearthState.Moving(s) && !s.Casting && s.Ui.Pane==Pane.None && action.Item==6948 && s.Bag?.CanHearth==true,
                Op.StockReagent or
                Op.OpenKitchen or Op.Cook or Op.CloseKitchen or Op.EatBuff or Op.LightCampfire=>FieldKitchenSafety.Allowed(s,action),
            Op.Walk=>step && !danger && s.Ui.Pane==Pane.None && s.Hp>=60 && ClearWalk(s,action,action.Point!.Value),
            Op.CloseRange=>step && Closing(s,action,action.Point!.Value),
            Op.Interact=>!danger && s.Ui.Pane==Pane.None && action.Id!=0 &&
                (s.Units.FirstOrDefault(u=>u.Id==action.Id && u.Dead) is {} body ? BodyAccess(s,body) :
                    action.Identity?.Life==null && s.Sources?.Any(u=>u.Id==action.Id && u.Reach)==true),
            Op.Gather=>!danger && s.Ui.Pane==Pane.None && s.Slots>0 && action.Id!=0 && ObjectAccess(s) &&
                s.Resources?.Any(r=>r.Id==action.Id && r.Reach && !Passage.Unsafe(s,r.Pos) && (s.Wants(action.Quest,r.Entry,true) ||
                    action.Quest==0 && CacheClear(s,r)))==true,
            Op.TakeLoot or Op.LeaveLoot=>!danger && s.Ui.Pane==Pane.Loot && action.Id!=0 && action.Id==s.Ui.LootId &&
                (action.Op==Op.LeaveLoot || OwnWindow(s,action)) && (action.Item==0 || action.Item==QuestLoot(s)),
            Op.Drink=>!danger && s.Mana<80 && action.Item>0 && action.Item==s.Bag?.Drink,
            Op.Eat=>!danger && s.Hp<88 && action.Item>0 && action.Item==s.Bag?.Food,
            Op.SelectOffer=>!danger && s.Ui.Pane==Pane.Gossip && s.CanAccept(action.Quest) &&
                s.Ui.Offers?.Contains(action.Quest)==true,
            Op.Accept=>!danger && s.Ui.Pane==Pane.Offer && s.Ui.Quest==action.Quest && s.CanAccept(action.Quest),
            Op.SelectTurnIn=>!danger && s.Ui.Pane==Pane.Gossip && s.CanTurnIn(action.Quest) &&
                s.Ui.TurnIns?.Contains(action.Quest)==true,
            Op.Continue or Op.Claim=>!danger && s.CanTurnIn(action.Quest) && action.Quest==s.Ui.Quest &&
                s.Ui.Pane==(action.Op==Op.Claim?Pane.Reward:Pane.Progress),
            Op.Close=>!danger && s.Ui.Pane is Pane.Gossip or Pane.Offer or Pane.Progress or Pane.Reward,
            Op.Heal=>spell is 5185 or 8936 || spell==774 && SelfHeal(s,774) || !danger && spell is 1126 or 467,
            Op.Focus or Op.Melee=>attacker,
            Op.Cast when spell==339=>attacker && !s.Casting && !s.Moving && !s.LinkRecovering &&
                s.Vitals is {Gcd:false,Silenced:false,Stunned:false} v && s.Hp>=60 &&
                v.Skills.Any(k=>k.Rank==action.Spell && k.Ready && v.Mana>=k.Cost &&
                    s.Units.Any(u=>u.Id==action.Id && u.Sight && !u.Rooted && !u.Stunned && !u.Dotted &&
                        k.InRange(s.Pos.Distance(u.Pos)))) &&
                s.Units.Any(u=>u.Attacker && !u.Dead && u.Id!=action.Id),
            Op.Cast=>attacker && action.Forecast==null && spell is 5176 or 8921 ||
                !danger && spell is 5176 or 8921 && Opening(s,action),
            Op.Stomp=>danger && action.Spell==20549 && s.CanStomp,
            Op.Escape=>danger && step && CombatPane(s,action) && EscapeStep(s,action,action.Point!.Value),
            Op.Kite=>attacker && step && s.SafeEscape(action.Point!.Value),
            Op.CancelCast=>CanCancel(s,action.Spell),
            _=>false
        };
    }
}
