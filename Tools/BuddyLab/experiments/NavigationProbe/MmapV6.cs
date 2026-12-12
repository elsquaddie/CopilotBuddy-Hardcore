using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Detour.Io;

// The Buddy container is a sequence of length-prefixed Detour v7 blobs, not an MSET.
internal static class MmapV6
{
    public static DtNavMesh Open(string directory,int mapId=1)
    {
        using var paramReader = new BinaryReader(File.OpenRead(Path.Combine(directory, $"{mapId:000}.mmap")));
        var parameters = new DtNavMeshParams
        {
            orig = new RcVec3f(paramReader.ReadSingle(), paramReader.ReadSingle(), paramReader.ReadSingle()),
            tileWidth = paramReader.ReadSingle(),
            tileHeight = paramReader.ReadSingle(),
            maxTiles = paramReader.ReadInt32(),
            maxPolys = paramReader.ReadInt32()
        };
        var mesh = new DtNavMesh();
        Check(mesh.Init(parameters, 6), "Init");
        return mesh;
    }

    public static int AddTiles(DtNavMesh mesh, string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x4D4D4150 || reader.ReadUInt32() != 7 || reader.ReadUInt32() != 6
            || reader.ReadUInt32() != 16 || reader.ReadUInt32() != 1)
            throw new InvalidDataException($"Unexpected v6 container header in {Path.GetFileName(path)}.");

        var tileReader = new DtMeshDataReader();
        int loaded = 0;
        for (int slot = 0; slot < 16; slot++)
        {
            uint size = reader.ReadUInt32();
            if (size == 0) continue;
            if (size > stream.Length - stream.Position || size > 64 * 1024 * 1024)
                throw new InvalidDataException($"Truncated tile {Path.GetFileName(path)} slot {slot}.");
            var buffer = new RcByteBuffer(reader.ReadBytes((int)size));
            DtMeshData data = tileReader.Read(buffer, 6);
            if (buffer.Position() != size)
                throw new InvalidDataException($"DotRecast consumed {buffer.Position()} of {size} bytes in {Path.GetFileName(path)} slot {slot}.");
            Check(mesh.AddTile(data, 0, 0, out _), "AddTile");
            loaded++;
        }
        if (stream.Position != stream.Length)
            throw new InvalidDataException($"Trailing bytes in {Path.GetFileName(path)}.");
        return loaded;
    }

    private static void Check(DtStatus status, string operation)
    {
        if (status.Value != DtStatus.DT_SUCCESS.Value)
            throw new InvalidDataException($"{operation}: DotRecast status 0x{status.Value:X8}.");
    }
}
