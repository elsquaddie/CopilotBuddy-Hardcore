using Styx.WoWInternals;

// The client is re-read inside the same Lua call that can spend money. No
// localized text is interpolated into executable code. A missing NPC GUID,
// price, status, rank identity or complete menu prevents the operation.
internal sealed class TrainerDesk
{
    private readonly TrainerWindow window=new();
    private string? query;
    internal string? ReadState {get;private set;}
    // TrainerWindow serializes localized text as hex. Even a short list of
    // ranks can exceed one SDK return value. One Lua call, one ordered menu.
    private const string ReadMenu="""
        local parts={tostring(#menu)}
        for first=1,#menu,480 do
            if #parts>128 then return 'oversize' end
            parts[#parts+1]=#parts..':'..string.sub(menu,first,first+479)
        end
        return unpack(parts)
        """;
    private int generation,observed;
    // Closing and reopening an identical menu can fit between two polls.
    // The client callback invalidates the quote without touching owned state.
    internal void MenuChanged()=>Interlocked.Increment(ref generation);
    internal TrainerMenu? Menu=>window.Current;
    internal void Clear()
    {
        ReadState=null;
        query=null;
        window.Clear();
    }

    internal Lesson[] Lessons(ulong owner,int entry,int trade)
    {
        if(trade==0) Read(owner,entry,"if IsTradeskillTrainer and IsTradeskillTrainer() then return '' end key=0");
        else if(Secondary.Trades.TryGetValue(trade,out var pair))
            Read(owner,entry,$"if name==GetSpellInfo({pair.spell}) or name==GetSpellInfo({pair.lesson}) then key={trade} end");
        else Clear();
        return window.Lessons(trade);
    }

    internal LocalCourse[] Courses(ulong owner,int entry,LocalCourse[] catalog)
    {
        string ids=string.Join(",",catalog.Select(c=>c.Spell).Distinct());
        Read(owner,entry,$$"""
            for _,spell in ipairs({ {{ids}} }) do
                if GetSpellInfo(spell)==name then
                    if key~=-1 then return '' end
                    key=spell
                end
            end
            """);
        return window.Courses(catalog);
    }

    private void Read(ulong owner,int entry,string match)
    {
        int current=Volatile.Read(ref generation);
        if(current!=observed) window.Clear();
        observed=current;
        query=$$"""
            if not ClassTrainerFrame or not ClassTrainerFrame:IsVisible() or
                UnitAffectingCombat('player') or not UnitGUID then return 'not-ready' end
            local npc=UnitGUID('npc')
            if not npc or string.lower(npc):gsub('^0x',''):gsub('^0+','')~='{{owner:x}}' then return 'owner-mismatch' end
            local function hex(text)
                return (text:gsub('.',function(b) return string.format('%02X',string.byte(b)) end))
            end
            local count=GetNumTrainerServices()
            if not count or count<1 then return 'empty' end
            local rows={count}
            for i=1,count do
                local name,rank,status=GetTrainerServiceInfo(i)
                if not name or not status then return 'incomplete-row' end
                local key=-1
                local cost=GetTrainerServiceCost(i)
                if status=='available' then
                    if not cost then return 'unpriced' end
                    {{match}}
                end
                table.insert(rows,table.concat({cost or 0,key,hex(name),hex(rank or ''),hex(status)},','))
            end
            local menu=table.concat(rows,'|')

            """;
        var parts=Lua.GetReturnValues(query+ReadMenu);
        string? raw=PollReply.Join(parts);
        window.Read(owner,entry,raw);
        ReadState=window.Current!=null?null:raw!=null?"invalid-menu":
            parts is {Count:1} && parts[0] is "oversize" or "not-ready" or "owner-mismatch" or "empty"
                or "incomplete-row" or "unpriced" ? parts[0] : "incomplete-reply";
        if(observed!=Volatile.Read(ref generation)) Clear();
    }

    internal bool Buy(TrainerMenu? menu,int index,int price,int coins,int reserve,System.Action authorize)
    {
        if(query==null || menu==null || Menu!=menu || window.Signature is not {} expected ||
            !window.Rows.Any(r=>r.Index==index && r.Price==price) || reserve<0 || (long)price+reserve>coins)
            return false;
        string code=query+$"""
            if menu~='{expected}' or GetMoney()~={coins} or GetTrainerServiceCost({index})~={price}
                or UnitAffectingCombat('player') then return '' end
            BuyTrainerService({index})
            return 'sent'
            """;
        authorize();
        if(observed!=Volatile.Read(ref generation)) return false;
        bool issued=Lua.GetReturnVal<string>(code,0)=="sent";
        Clear();
        return issued;
    }
}
