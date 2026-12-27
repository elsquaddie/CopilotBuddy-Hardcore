using System.Globalization;
using System.Text;

// The SDK reads up to 512 UTF-8 bytes per return value. Each response belongs
// to a single poll. Never treat a truncated quest list as a complete journal.
internal static class PollReply
{
    internal static string? Join(IReadOnlyList<string>? parts)
    {
        if(parts is not {Count:>=2 and <=129} ||
            !int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out int size) ||
            size is <=0 or >128*480) return null;
        var result=new StringBuilder(size);
        for(int i=1;i<parts.Count;i++)
        {
            string prefix=i.ToString(CultureInfo.InvariantCulture)+":";
            if(parts[i] is not {} part || !part.StartsWith(prefix,StringComparison.Ordinal)) return null;
            var data=part.AsSpan(prefix.Length);
            if(data.IsEmpty || data.Contains('\uFFFD') || Encoding.UTF8.GetByteCount(data)>480) return null;
            result.Append(data);
        }
        var text=result.ToString();
        return Encoding.UTF8.GetByteCount(text)==size?text:null;
    }
}
