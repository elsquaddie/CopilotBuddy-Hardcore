// World scans may be several seconds apart. Recheck only known contacts near
// the player and contacts still marked in range. No dialogue or world scan.
internal sealed class SourceReach
{
    private int cursor;
    internal Source[] Update(Source[] sources,Point feet,bool combat,Func<Source,bool> probe)
    {
        if(combat || sources.Length==0) return sources;
        var result=sources;
        int budget=3;
        for(int n=0;n<sources.Length && budget>0;n++)
        {
            if(cursor>=sources.Length) cursor=0;
            int i=cursor++;
            var source=sources[i];
            if(!source.Reach && feet.Distance(source.Pos)>9) continue;
            budget--;
            bool now=probe(source);
            if(now==source.Reach) continue;
            if(ReferenceEquals(result,sources)) result=(Source[])sources.Clone();
            result[i]=source with {Reach=now};
        }
        return result;
    }
}
