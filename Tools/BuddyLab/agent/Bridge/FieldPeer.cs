using System.IO;
using System.Text.Json;

// The launcher's receipt comes after startup. Pin the peer before any field action.
internal sealed class FieldPeer
{
    private readonly string schema;
    private readonly Guid player;
    private FieldPeer(string schema,Guid player) {this.schema=schema;this.player=player;}

    internal static FieldPeer Parse(string text,FieldBuild bridge)
    {
        using var document=JsonDocument.Parse(text);
        var release=document.RootElement;
        var id=release.GetProperty("Player").GetProperty("Module").GetGuid();
        if(id==Guid.Empty || bridge.Module==Guid.Empty || bridge.Schema!=release.GetProperty("Schema").GetString() ||
            bridge.Module!=release.GetProperty("Bridge").GetProperty("Module").GetGuid())
            throw new InvalidDataException("Field release mismatch");
        return new(bridge.Schema,id);
    }
    internal bool Accepts(FieldBuild? build,int pid)=>pid>0 && build is not null &&
        build.Pid==pid && build.Module==player && build.Schema==schema;
}
