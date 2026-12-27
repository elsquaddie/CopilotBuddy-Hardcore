using Styx.WoWInternals;

// KnownSpells supplies membership, but its English SDK labels do not identify
// localized trainer rows. Hash the client's UTF-8 bytes as InventoryEvidence.Token
// does, including the separating space when a spell has no rank.
internal static class LocalizedBook
{
    internal static int[]? Read(int[] spells)
    {
        string ids=string.Join(",",spells);
        string code=$$"""
            local tokens={}
            for i,id in ipairs({ {{ids}} }) do
                local name,rank=GetSpellInfo(id)
                if not name or name=='' then return 'incomplete-book' end
                local text=name..' '..(rank or '')
                local token=0
                for j=1,#text do token=(token*131+string.byte(text,j))%2147483629 end
                tokens[i]=tostring(token)
            end
            local book=table.concat(tokens,',')
            local parts={tostring(#book)}
            for first=1,#book,480 do
                if #parts>128 then return 'oversize' end
                parts[#parts+1]=#parts..':'..string.sub(book,first,first+479)
            end
            return unpack(parts)
            """;
        var fields=PollReply.Join(Lua.GetReturnValues(code))?.Split(',');
        if(fields==null || fields.Length!=spells.Length) return null;
        int[] tokens=new int[fields.Length];
        for(int i=0;i<fields.Length;i++)
            if(!int.TryParse(fields[i],out tokens[i]) || tokens[i] is <0 or >=2147483629) return null;
        return tokens.Distinct().ToArray();
    }
}
